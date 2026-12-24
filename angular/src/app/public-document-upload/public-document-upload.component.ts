import { ChangeDetectionStrategy, Component, OnDestroy, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ActivatedRoute } from '@angular/router';
import { RestService } from '@abp/ng.core';
import { ALLOWED_DOCUMENT_EXTENSIONS } from '../appointment-documents/document-upload.constants';
import { unsupportedTypeMessage } from '../appointment-documents/document-upload.validation';
import { FileDropZoneDirective } from '../appointment-documents/file-drop-zone.directive';
import { ChunkedUploadProgressComponent } from '../appointment-documents/chunked-upload-progress.component';
import { ChunkedUploader } from '../appointment-documents/chunked-uploader';
import {
  ChunkedUploadError,
  ChunkedUploadHandle,
} from '../appointment-documents/chunked-upload.models';
import {
  fileTooLargeMessage,
  uploadLimitText,
} from '../appointment-documents/document-upload-routing';
import { UploadPolicyService } from '../appointment-documents/upload-policy.service';

type UploadState = 'idle' | 'uploading' | 'success' | 'error';

/**
 * PR4 public document-upload page. Anonymous (no login): reached by the
 * per-document verification-code link emailed to a patient. Reads the
 * document id + code from the route, uploads the chosen file straight to the
 * existing [AllowAnonymous] endpoint, and reports the outcome itself
 * (skipHandleError) rather than via the app-shell error UI -- there is no app
 * shell on this route (eLayoutType.empty). Server gates (code match,
 * appointment open, file format/size, 5/hr rate-limit) are the source of truth;
 * the client checks size/type only for a faster, friendlier message.
 */
@Component({
  selector: 'app-public-document-upload',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.Default,
  imports: [CommonModule, FileDropZoneDirective, ChunkedUploadProgressComponent],
  templateUrl: './public-document-upload.component.html',
  styles: [
    `
      .public-upload {
        min-height: 100vh;
        display: flex;
        align-items: center;
        justify-content: center;
        background: #f1f3f5;
        padding: 24px;
      }
      .card {
        background: #fff;
        border-radius: 8px;
        box-shadow: 0 1px 4px rgba(0, 0, 0, 0.12);
        padding: 28px;
        max-width: 480px;
        width: 100%;
      }
      h1 {
        font-size: 1.4rem;
        margin-bottom: 12px;
        color: #2c3e8c;
      }
      .hint {
        color: #6c757d;
        font-size: 0.9rem;
        margin-bottom: 16px;
      }
      input[type='file'] {
        display: block;
        width: 100%;
        margin-bottom: 16px;
      }
      .msg {
        padding: 10px 12px;
        border-radius: 4px;
        font-size: 0.9rem;
        margin: 12px 0;
      }
      .msg.success {
        background: #d1e7dd;
        color: #0f5132;
      }
      .msg.error {
        background: #f8d7da;
        color: #842029;
      }
      button {
        background: #198754;
        color: #fff;
        border: 0;
        border-radius: 4px;
        padding: 10px 18px;
        cursor: pointer;
      }
      button:disabled {
        opacity: 0.6;
        cursor: default;
      }
    `,
  ],
})
export class PublicDocumentUploadComponent implements OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly restService = inject(RestService);
  private readonly uploader = inject(ChunkedUploader);
  private readonly policy = inject(UploadPolicyService);

  private readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  private readonly verificationCode = this.route.snapshot.paramMap.get('verificationCode') ?? '';

  readonly maxBytes = 10 * 1024 * 1024; // matches the server app-layer cap for the single-request route

  /** True when this file had already been uploaded in full on an earlier try (its reply was lost). */
  alreadyUploaded = false;

  /** The chunked upload in flight, or null. */
  chunkedHandle: ChunkedUploadHandle | null = null;

  /** "10 MB" while large files are off; the office's limit ("512 MB" at most) when they are on. */
  get limitText(): string {
    return uploadLimitText(this.policy.limitBytes());
  }
  /**
   * Item G (2026-08-22): derived from the shared allow-list rather than restated. This local copy
   * had already drifted once -- it is the reason a format widened elsewhere would still be rejected
   * here, client-side, before the request was ever made.
   */
  private readonly acceptedExtensions = ALLOWED_DOCUMENT_EXTENSIONS.map((e) =>
    e.replace(/^\./, ''),
  );

  readonly acceptAttribute = ALLOWED_DOCUMENT_EXTENSIONS.join(',');

  state: UploadState = 'idle';
  errorMessage = '';
  selectedFile: File | null = null;

  get hasValidLink(): boolean {
    return !!this.id && !!this.verificationCode;
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.selectedFile = input.files?.[0] ?? null;
    this.errorMessage = '';
  }

  /**
   * Item H (2026-08-22): dropping selects the file, exactly as picking it does. Validation still
   * happens in upload(), so both routes are checked identically.
   */
  onFilesDropped(files: File[]): void {
    if (this.state === 'uploading' || files.length === 0) {
      return;
    }
    // This surface uploads one document per link, so a multi-file drop takes the first.
    this.selectedFile = files[0];
    this.errorMessage = '';
  }

  upload(): void {
    if (!this.hasValidLink || !this.selectedFile || this.state === 'uploading') {
      return;
    }

    const extension = this.selectedFile.name.split('.').pop()?.toLowerCase() ?? '';
    if (!this.acceptedExtensions.includes(extension)) {
      this.fail(unsupportedTypeMessage(extension ? `.${extension}` : ''));
      return;
    }
    const choice = this.policy.choose(this.selectedFile.size);
    if (choice.route === 'single' && this.selectedFile.size > choice.limitBytes) {
      this.fail(
        choice.limitBytes === this.maxBytes
          ? `File exceeds the ${this.maxBytes / (1024 * 1024)} MB limit.`
          : fileTooLargeMessage(choice.limitBytes),
      );
      return;
    }
    if (choice.route === 'chunked') {
      this.uploadInChunks(this.selectedFile);
      return;
    }

    const form = new FormData();
    form.append('file', this.selectedFile, this.selectedFile.name);

    this.state = 'uploading';
    this.errorMessage = '';
    this.restService
      .request<FormData, unknown>(
        {
          method: 'POST',
          url: `/api/public/appointment-documents/${this.id}/upload-by-code/${this.verificationCode}`,
          body: form,
        },
        // skipHandleError: own the error UX; there is no app shell here to host
        // ABP's global error modal.
        { apiName: 'Default', skipHandleError: true },
      )
      .subscribe({
        next: () => {
          this.state = 'success';
        },
        error: (err: HttpErrorResponse) => {
          this.state = 'error';
          this.errorMessage = this.messageFor(err);
        },
      });
  }

  /**
   * A file over 10 MB goes in chunks (the office switched large files on). Failures show the plain text for
   * the status; choosing Upload again after an interruption carries on where it stopped.
   */
  private uploadInChunks(file: File): void {
    this.state = 'uploading';
    this.errorMessage = '';
    const handle = this.uploader.start({
      file,
      target: { kind: 'link', documentId: this.id, verificationCode: this.verificationCode },
    });
    this.chunkedHandle = handle;
    handle.result$.subscribe({
      next: (outcome) => {
        this.alreadyUploaded = outcome.alreadyUploaded;
        this.state = 'success';
      },
      error: (err: ChunkedUploadError) => {
        this.state = 'error';
        this.errorMessage = err.userMessage;
        this.chunkedHandle = null;
      },
      complete: () => {
        // Cancelled (or the page is closing): back to the picker.
        if (this.state === 'uploading') {
          this.state = 'idle';
        }
        this.chunkedHandle = null;
      },
    });
  }

  cancelUpload(): void {
    this.chunkedHandle?.cancel();
  }

  ngOnDestroy(): void {
    // Leaving the page keeps the server session, so choosing the same file again resumes.
    this.chunkedHandle?.detach();
  }

  private fail(message: string): void {
    this.state = 'error';
    this.errorMessage = message;
  }

  private messageFor(err: HttpErrorResponse): string {
    // Drive the message by status, not the server body: this is an anonymous
    // page, so we avoid leaking which check failed (no enumeration oracle for a
    // bad vs valid code) and never surface ABP's generic/dev-oriented text.
    switch (err.status) {
      case 429:
        return 'Too many attempts. Please wait a while and try again.';
      case 413:
        return `That file is too large. Please upload a file up to ${this.limitText}.`;
      case 403:
      case 404:
        return 'This upload link is invalid or has expired, or the appointment is no longer accepting documents.';
      case 0:
        return 'Network error. Check your connection and try again.';
      default:
        return 'Sorry, we could not upload your document. Please try again.';
    }
  }
}
