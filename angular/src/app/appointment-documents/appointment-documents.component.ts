import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  EventEmitter,
  HostListener,
  Input,
  OnChanges,
  OnDestroy,
  Output,
  SimpleChanges,
  ViewChild,
  inject,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ToasterService } from '@abp/ng.theme.shared';
import { PermissionService, RestService } from '@abp/ng.core';
import { ChunkedUploadProgressComponent } from './chunked-upload-progress.component';
import { ChunkedUploader } from './chunked-uploader';
import {
  ChunkedUploadError,
  ChunkedUploadHandle,
  ChunkedUploadRequest,
} from './chunked-upload.models';
import { fileTooLargeMessage, uploadLimitText } from './document-upload-routing';
import { UploadPolicyService } from './upload-policy.service';
import { AppointmentDocumentService } from '../proxy/appointment-documents/appointment-document.service';
import {
  AppointmentDocumentDto,
  MissingRequiredDocumentDto,
  MissingRequiredDocumentsResultDto,
} from '../proxy/appointment-documents/models';
import { RequiredDocumentState } from '../proxy/appointment-documents/required-document-state.enum';
import { LookupDto } from '../proxy/shared/models';
import { DocumentStatus } from '../proxy/appointment-documents/document-status.enum';
import { DocumentTicketDownloader } from './document-ticket-downloader';
import {
  canBeReplaced,
  isBeingChecked,
  isNotCleared,
  scanStatusBadgeClass,
  scanStatusLabel,
  scanStatusNote,
} from './document-scan-status';
import { FileDropZoneDirective } from './file-drop-zone.directive';
import { PacificDatePipe } from '../shared/pipes/pacific-date.pipe';
import {
  ALLOWED_DOCUMENT_EXTENSIONS,
  MAX_DOCUMENT_UPLOAD_BYTES,
} from './document-upload.constants';

/**
 * Mirrors the backend AppointmentDocumentTypeConsts.PanelStrikeListName. Used to
 * suppress the standalone strike-list flag badge when the category badge already
 * shows the same text (QA item J -- avoids two identical "Panel Strike List" badges).
 */
const PANEL_STRIKE_LIST_LABEL = 'Panel Strike List';

/**
 * 2026-12-17: while any row is "Checking for viruses" the list refreshes itself on this interval,
 * so the reader sees it become ready (or blocked) without reloading the page.
 */
export const SCAN_POLL_INTERVAL_MS = 10_000;

/**
 * And stops after this long, so a panel left open on a stuck check does not poll for ever. The
 * row then keeps its "Checking for viruses" note; reloading the page shows the latest state.
 * The server alerts the technical team itself when a check waits over an hour.
 */
export const SCAN_POLL_MAX_MS = 30 * 60_000;

/**
 * W1-3 + W2-11 appointment-documents UI. Embedded inside appointment-view
 * as a standalone child block. Lists existing documents with status badges,
 * exposes upload + Approve/Reject for internal users (gated on the
 * AppointmentDocuments.Approve permission), and emits documentsChanged so
 * the parent can refresh the packet panel after an approve/reject action.
 */
@Component({
  selector: 'app-appointment-documents',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.Default,
  imports: [
    PacificDatePipe,
    CommonModule,
    FormsModule,
    FileDropZoneDirective,
    ChunkedUploadProgressComponent,
  ],
  templateUrl: './appointment-documents.component.html',
  styles: [
    `
      .doc-row {
        padding: 8px 12px;
        border-bottom: 1px solid #e9ecef;
        display: flex;
        align-items: center;
        gap: 12px;
      }
      .doc-row:last-child {
        border-bottom: none;
      }
      .doc-meta {
        color: #6c757d;
        font-size: 0.85em;
      }
      .doc-rejection {
        color: #842029;
        font-size: 0.85em;
        margin-top: 2px;
      }
      .upload-form {
        display: flex;
        gap: 8px;
        align-items: end;
        flex-wrap: wrap;
        padding: 12px;
        background: #f8f9fa;
        border-radius: 4px;
      }
      .badge-status {
        font-size: 0.75em;
        padding: 4px 8px;
      }
      .reject-modal-backdrop {
        position: fixed;
        inset: 0;
        background: rgba(0, 0, 0, 0.5);
        z-index: 1050;
        display: flex;
        align-items: center;
        justify-content: center;
      }
      .reject-modal {
        background: #fff;
        border-radius: 8px;
        max-width: 480px;
        width: 90%;
        padding: 20px;
      }
    `,
  ],
})
export class AppointmentDocumentsComponent implements OnChanges, OnDestroy {
  @Input() appointmentId: string | null = null;
  @Output() readonly documentsChanged = new EventEmitter<void>();
  /**
   * 2026-10-14: fires only when a file was actually PROVIDED -- a new upload or a replacement --
   * unlike documentsChanged, which also fires on approve, reject and delete. The external fix-it
   * flow marks its "documents" item done from this instead of from a self-reported click.
   */
  @Output() readonly documentProvided = new EventEmitter<void>();

  private readonly service = inject(AppointmentDocumentService);
  private readonly toaster = inject(ToasterService);
  private readonly permission = inject(PermissionService);
  // Direct REST + URL helper bypass the auto-generated upload() / download
  // helpers on AppointmentDocumentService. The proxy generator emits a
  // typed multipart wrapper (UploadAppointmentDocumentForm with IFormFile)
  // that does not produce a valid browser FormData request, and the
  // hand-edited buildDownloadUrl helper does not survive regeneration.
  // See docs/research/proxy-regen-doc-flow-fix.md (Q2).
  private readonly restService = inject(RestService);
  private readonly ticketDownloader = inject(DocumentTicketDownloader);
  // Large uploads (release 2): a file over 10 MB goes in chunks, only when the office has switched it on.
  private readonly uploader = inject(ChunkedUploader);
  private readonly policy = inject(UploadPolicyService);

  /** The chunked upload in flight (new document or replacement), or null. */
  chunkedHandle: ChunkedUploadHandle | null = null;
  chunkedLabel: string | null = null;

  documents: AppointmentDocumentDto[] = [];
  isLoading = false;
  isUploading = false;
  documentName = '';
  /**
   * True while `documentName` holds a name WE derived from the chosen file rather than one
   * the user typed (#612).
   *
   * <p>Without this the two are indistinguishable, and the derive step has to guess. It used
   * to guess by emptiness -- "only fill the name if the box is blank" -- which is right on the
   * first pick and wrong on every one after it: a failed upload deliberately keeps the form
   * populated so the user can retry, so the box is no longer blank, so choosing a DIFFERENT
   * file left the previous file's name in place and uploaded the new file under it.</p>
   */
  private isDocumentNameAutoDerived = false;
  selectedFile: File | null = null;

  // G-03-03 (PR2): document-type picker. Options are the active, non-system
  // categories the admin created for this appointment's type; '' = no type,
  // OTHER_TYPE_VALUE = the "Other" free-text option.
  documentTypes: LookupDto<string>[] = [];
  selectedDocumentTypeId = '';
  otherDocumentTypeName = '';
  readonly OTHER_TYPE_VALUE = '__other__';

  // PR3 type filter (client-side over the loaded list). '' = all types;
  // OTHER_FILTER = the "Other / Uncategorized" bucket (free-text-labelled and
  // untyped documents, i.e. those with no admin category id).
  readonly ALL_FILTER = '';
  readonly OTHER_FILTER = '__other_uncat__';
  selectedFilterTypeId: string = this.ALL_FILTER;

  // PR3 missing-required indicator. Null until loaded / on error (then hidden).
  requiredStatus: MissingRequiredDocumentsResultDto | null = null;

  readonly isNotCleared = isNotCleared;
  readonly canBeReplaced = canBeReplaced;
  readonly scanStatusNote = scanStatusNote;

  private pollTimer: ReturnType<typeof setTimeout> | null = null;
  private pollStartedAt: number | null = null;

  rejectingDoc: AppointmentDocumentDto | null = null;
  rejectionReason = '';
  isSubmittingReject = false;

  // AF7 / BUG-025: align the client cap to the authoritative 10 MB server cap.
  readonly maxBytes = MAX_DOCUMENT_UPLOAD_BYTES;

  /**
   * Item G (2026-08-22): this picker had no `accept` at all, so it offered every file on the disk
   * and only found out at the server. Derived from the shared list so it cannot drift from the
   * other two upload surfaces.
   */
  readonly acceptAttribute = ALLOWED_DOCUMENT_EXTENSIONS.join(',');
  readonly DocumentStatus = DocumentStatus;

  get canApprove(): boolean {
    return this.permission.getGrantedPolicy('CaseEvaluation.AppointmentDocuments.Approve');
  }

  /** Whoever may upload may replace a rejected document (the server re-checks, with the party guard). */
  get canUpload(): boolean {
    return this.permission.getGrantedPolicy('CaseEvaluation.AppointmentDocuments.Create');
  }

  /** The rejected document an "Upload replacement" is in flight for, or null. */
  replacingDoc: AppointmentDocumentDto | null = null;

  // Distinct admin categories present in the loaded documents (only those whose
  // label resolves), for the filter dropdown.
  get filterTypeOptions(): { id: string; label: string }[] {
    const byId = new Map<string, string>();
    for (const doc of this.documents) {
      const id = doc.appointmentDocumentTypeId;
      if (!id || byId.has(id)) {
        continue;
      }
      const label = this.documentTypes.find((t) => t.id === id)?.displayName;
      if (label) {
        byId.set(id, label);
      }
    }
    return [...byId.entries()].map(([id, label]) => ({ id, label }));
  }

  // True when any loaded document has no admin category (free-text "Other" or untyped).
  get hasUncategorized(): boolean {
    return this.documents.some((doc) => !doc.appointmentDocumentTypeId);
  }

  get filteredDocuments(): AppointmentDocumentDto[] {
    if (this.selectedFilterTypeId === this.ALL_FILTER) {
      return this.documents;
    }
    if (this.selectedFilterTypeId === this.OTHER_FILTER) {
      return this.documents.filter((doc) => !doc.appointmentDocumentTypeId);
    }
    return this.documents.filter(
      (doc) => doc.appointmentDocumentTypeId === this.selectedFilterTypeId,
    );
  }

  get requiredCount(): number {
    return this.requiredStatus?.requiredCount ?? 0;
  }

  get missingRequired(): MissingRequiredDocumentDto[] {
    return this.requiredStatus?.missing ?? [];
  }

  // True only when the appointment type has required documents and all are Accepted.
  get allRequiredReceived(): boolean {
    return this.requiredCount > 0 && this.missingRequired.length === 0;
  }

  requiredStateLabel(state: RequiredDocumentState | undefined): string {
    switch (state) {
      case RequiredDocumentState.AwaitingReview:
        return 'Awaiting review';
      case RequiredDocumentState.Rejected:
        return 'Rejected';
      default:
        return 'Not uploaded';
    }
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['appointmentId'] && this.appointmentId) {
      this.stopPolling();
      this.refresh();
      this.loadDocumentTypeOptions();
    }
  }

  loadDocumentTypeOptions(): void {
    if (!this.appointmentId) {
      return;
    }
    // RestService (not the generated proxy method): ABP mis-types the
    // List<LookupDto<Guid>> return as a single object, so call it directly
    // with the correct array type -- same RestService pattern this component
    // uses for the multipart upload below.
    this.restService
      .request<null, LookupDto<string>[]>(
        {
          method: 'GET',
          url: `/api/app/appointments/${this.appointmentId}/documents/document-type-options`,
        },
        { apiName: 'Default' },
      )
      .subscribe({
        next: (rows) => {
          this.documentTypes = rows ?? [];
        },
        error: () => {
          // Non-fatal: the picker simply offers no admin-defined types.
          this.documentTypes = [];
        },
      });
  }

  ngOnDestroy(): void {
    this.stopPolling();
    // Leaving the page keeps the server session, so choosing the same file again resumes.
    this.chunkedHandle?.detach();
  }

  /**
   * Reloads the list and the required-documents indicator. A quiet refresh (the "checking for
   * viruses" poll) leaves the loading flag alone, so the list does not blink every 10 seconds.
   */
  refresh(quiet = false): void {
    if (!this.appointmentId) {
      return;
    }
    if (!quiet) {
      this.isLoading = true;
    }
    const wasChecking = this.documents.some((d) => isBeingChecked(d.status));
    this.service.getList(this.appointmentId).subscribe({
      next: (rows) => {
        this.documents = rows ?? [];
        this.isLoading = false;
        const stillChecking = this.documents.some((d) => isBeingChecked(d.status));
        if (quiet && wasChecking && !stillChecking) {
          // A check finished: a staff upload may now be accepted, so the parent's packet panel
          // and required-documents state can change.
          this.documentsChanged.emit();
        }
        this.schedulePoll(stillChecking);
      },
      error: () => {
        this.isLoading = false;
        // A failed poll is not the end of the check: try again on the next tick.
        this.schedulePoll(quiet);
      },
    });
    this.loadMissingRequired();
  }

  /** Arms the next quiet refresh while something is being checked; stops otherwise. */
  private schedulePoll(keepGoing: boolean): void {
    if (this.pollTimer !== null) {
      clearTimeout(this.pollTimer);
      this.pollTimer = null;
    }
    if (!keepGoing) {
      this.pollStartedAt = null;
      return;
    }
    const now = Date.now();
    this.pollStartedAt ??= now;
    if (now - this.pollStartedAt >= SCAN_POLL_MAX_MS) {
      this.pollStartedAt = null;
      return;
    }
    this.pollTimer = setTimeout(() => {
      this.pollTimer = null;
      this.refresh(true);
    }, SCAN_POLL_INTERVAL_MS);
  }

  private stopPolling(): void {
    this.schedulePoll(false);
  }

  // Outstanding required documents for the indicator. Reloaded with the list so
  // it reflects each approve / reject / upload / delete. Proxy types the return
  // correctly here (unlike document-type-options), so the generated method is used.
  loadMissingRequired(): void {
    if (!this.appointmentId) {
      return;
    }
    this.service.getMissingRequiredDocuments(this.appointmentId).subscribe({
      next: (result) => {
        this.requiredStatus = result;
      },
      error: () => {
        // Non-fatal: hide the indicator rather than block the panel.
        this.requiredStatus = null;
      },
    });
  }

  /**
   * Derives the document name from the chosen file, without ever clobbering one the user
   * typed themselves (#612). An empty box and a box we filled are both fair game; a name the
   * user entered is theirs and survives any number of file changes.
   */
  private deriveDocumentNameFrom(file: File): void {
    if (this.documentName.trim() && !this.isDocumentNameAutoDerived) {
      return;
    }
    this.documentName = file.name.replace(/\.[^.]+$/, '');
    this.isDocumentNameAutoDerived = true;
  }

  /** Anything typed into the name box is the user's, so stop treating it as ours (#612). */
  onDocumentNameInput(value: string): void {
    this.documentName = value;
    this.isDocumentNameAutoDerived = false;
  }

  onFileSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.selectedFile = input.files?.[0] ?? null;
    if (this.selectedFile) {
      this.deriveDocumentNameFrom(this.selectedFile);
    }
  }

  /**
   * Item H (2026-08-22): dropping a file does exactly what picking one does, including deriving the
   * document name, so the two routes cannot behave differently.
   */
  onFilesDropped(files: File[]): void {
    if (this.isUploading || files.length === 0) {
      return;
    }
    // One document per upload here, so a multi-file drop takes the first.
    this.selectedFile = files[0];
    this.deriveDocumentNameFrom(this.selectedFile);
  }

  upload(): void {
    if (!this.appointmentId || !this.selectedFile || this.isUploading) {
      return;
    }
    const choice = this.policy.choose(this.selectedFile.size);
    if (choice.route === 'single' && this.selectedFile.size > choice.limitBytes) {
      this.toaster.error(this.oversizeMessage(choice.limitBytes));
      return;
    }
    if (
      this.selectedDocumentTypeId === this.OTHER_TYPE_VALUE &&
      !this.otherDocumentTypeName.trim()
    ) {
      this.toaster.error('Enter a label for the "Other" document type.');
      return;
    }

    if (choice.route === 'chunked') {
      this.isUploading = true;
      this.startChunked(
        {
          file: this.selectedFile,
          target: { kind: 'signed', appointmentId: this.appointmentId },
          fields: {
            documentName: this.documentName.trim() || this.selectedFile.name,
            appointmentDocumentTypeId:
              this.selectedDocumentTypeId && this.selectedDocumentTypeId !== this.OTHER_TYPE_VALUE
                ? this.selectedDocumentTypeId
                : null,
            otherDocumentTypeName:
              this.selectedDocumentTypeId === this.OTHER_TYPE_VALUE
                ? this.otherDocumentTypeName.trim()
                : null,
          },
        },
        this.selectedFile.name,
        (already) => this.onUploadSucceeded(already),
      );
      return;
    }

    const form = new FormData();
    form.append('file', this.selectedFile, this.selectedFile.name);
    form.append('documentName', this.documentName.trim() || this.selectedFile.name);
    if (this.selectedDocumentTypeId === this.OTHER_TYPE_VALUE) {
      form.append('otherDocumentTypeName', this.otherDocumentTypeName.trim());
    } else if (this.selectedDocumentTypeId) {
      form.append('appointmentDocumentTypeId', this.selectedDocumentTypeId);
    }

    this.isUploading = true;
    this.restService
      .request<FormData, AppointmentDocumentDto>(
        {
          method: 'POST',
          url: `/api/app/appointments/${this.appointmentId}/documents`,
          body: form,
        },
        { apiName: 'Default' },
      )
      .subscribe({
        next: () => this.onUploadSucceeded(),
        error: () => {
          this.isUploading = false;
        },
      });
  }

  /** What happens after a new document went up, by either route: toast, clear the form, refresh, tell the parent. */
  private onUploadSucceeded(alreadyUploaded = false): void {
    this.toaster.success(
      alreadyUploaded
        ? 'This file was already uploaded.'
        : 'Document uploaded. We are checking it for viruses; it will be ready shortly.',
    );
    this.documentName = '';
    this.isDocumentNameAutoDerived = false;
    this.selectedFile = null;
    this.selectedDocumentTypeId = '';
    this.otherDocumentTypeName = '';
    const input = document.getElementById('document-file-input') as HTMLInputElement | null;
    if (input) {
      input.value = '';
    }
    this.refresh();
    this.documentsChanged.emit();
    this.documentProvided.emit();
    this.isUploading = false;
  }

  /** The text for a file over the office limit: today's words while large files are off. */
  private oversizeMessage(limitBytes: number): string {
    return limitBytes === this.maxBytes
      ? `File exceeds the ${this.maxBytes / (1024 * 1024)} MB upload cap.`
      : fileTooLargeMessage(limitBytes);
  }

  /** The office limit in words ("512 MB") when large files are on, else null (nothing new is shown while the switch is off). */
  get largeFileLimitText(): string | null {
    const limit = this.policy.limitBytes();
    return limit > this.maxBytes ? uploadLimitText(limit) : null;
  }

  /**
   * Starts a chunked upload and shows its progress bar with Cancel. A failure shows the plain message and
   * leaves the form filled, so choosing Upload again carries on where it stopped (resume).
   *
   * <p>A resumed NEW-document upload keeps the document name, type and label typed on its first attempt:
   * those live on the server's session and are deliberately never kept in the browser.</p>
   */
  private startChunked(
    request: ChunkedUploadRequest,
    label: string,
    onSuccess: (alreadyUploaded: boolean) => void,
  ): void {
    const handle = this.uploader.start(request);
    this.chunkedHandle = handle;
    this.chunkedLabel = label;
    handle.result$.subscribe({
      next: (outcome) => onSuccess(outcome.alreadyUploaded),
      error: (err: ChunkedUploadError) => {
        this.toaster.error(err.userMessage);
        this.endChunked(handle);
      },
      complete: () => this.endChunked(handle),
    });
  }

  private endChunked(handle: ChunkedUploadHandle): void {
    if (this.chunkedHandle === handle) {
      this.chunkedHandle = null;
      this.chunkedLabel = null;
    }
    this.isUploading = false;
    this.replacingDoc = null;
  }

  cancelChunked(): void {
    this.chunkedHandle?.cancel();
  }

  /**
   * 2026-10-14 -- "Upload replacement" on a rejected row: remembers the row, then opens the
   * shared hidden file picker. The choice arrives in onReplacementSelected.
   */
  startReplace(doc: AppointmentDocumentDto, picker: HTMLInputElement): void {
    if (this.replacingDoc) {
      return;
    }
    this.replacingDoc = doc;
    picker.value = '';
    picker.click();
  }

  onReplacementSelected(event: Event): void {
    const file = (event.target as HTMLInputElement).files?.[0] ?? null;
    const doc = this.replacingDoc;
    if (!file || !doc) {
      this.replacingDoc = null;
      return;
    }
    this.replace(doc, file);
  }

  /**
   * Replaces a REJECTED document's file in place (POST .../documents/{id}/replace). The server
   * keeps the replaced file on record and clears the rejection; the same row then waits for
   * review again, so a required document counts once it is accepted. Before this the only fix was
   * a NEW upload, which left the rejected row and its requirement outstanding.
   */
  replace(doc: AppointmentDocumentDto, file: File): void {
    if (!this.appointmentId || !doc.id) {
      this.replacingDoc = null;
      return;
    }
    const choice = this.policy.choose(file.size);
    if (choice.route === 'single' && file.size > choice.limitBytes) {
      this.toaster.error(this.oversizeMessage(choice.limitBytes));
      this.replacingDoc = null;
      return;
    }
    this.replacingDoc = doc;
    if (choice.route === 'chunked') {
      this.startChunked(
        {
          file,
          target: { kind: 'signed', appointmentId: this.appointmentId },
          fields: { replaceDocumentId: doc.id },
        },
        `Replacement for ${doc.documentName ?? file.name}`,
        (already) => this.onReplacementSucceeded(already),
      );
      return;
    }
    const form = new FormData();
    form.append('file', file, file.name);
    this.restService
      .request<FormData, AppointmentDocumentDto>(
        {
          method: 'POST',
          url: `/api/app/appointments/${this.appointmentId}/documents/${doc.id}/replace`,
          body: form,
        },
        { apiName: 'Default' },
      )
      .subscribe({
        next: () => this.onReplacementSucceeded(),
        error: () => {
          this.replacingDoc = null;
        },
      });
  }

  private onReplacementSucceeded(alreadyUploaded = false): void {
    this.toaster.success(
      alreadyUploaded
        ? 'This file was already uploaded.'
        : 'Replacement uploaded. We are checking it for viruses; it will be ready shortly.',
    );
    this.replacingDoc = null;
    this.refresh();
    this.documentsChanged.emit();
    this.documentProvided.emit();
  }

  download(doc: AppointmentDocumentDto): void {
    // A file still being checked, blocked or lost has nothing to download (the server says so too).
    if (!this.appointmentId || !doc.id || isNotCleared(doc.status)) {
      return;
    }
    // A one-time ticket, then a plain link: the browser streams the file to disk instead of
    // holding it in memory as a Blob. See DocumentTicketDownloader.
    this.ticketDownloader.download(this.appointmentId, doc.id).subscribe({
      error: () => {
        this.toaster.error('Could not download document.');
      },
    });
  }

  delete(doc: AppointmentDocumentDto): void {
    if (!this.appointmentId) {
      return;
    }
    if (!confirm(`Delete "${doc.documentName}"?`)) {
      return;
    }
    if (!doc.id) {
      return;
    }
    this.service.delete(this.appointmentId, doc.id).subscribe({
      next: () => {
        this.toaster.success('Document deleted.');
        this.refresh();
        this.documentsChanged.emit();
      },
      // ABP's RestService already reported this failure; settle the rethrown copy.
      error: () => undefined,
    });
  }

  approve(doc: AppointmentDocumentDto): void {
    if (!this.appointmentId || !this.canApprove) {
      return;
    }
    if (!doc.id || isNotCleared(doc.status)) {
      return;
    }
    this.service.approve(this.appointmentId, doc.id).subscribe({
      next: () => {
        this.toaster.success('Document approved.');
        this.refresh();
        this.documentsChanged.emit();
      },
      // ABP's RestService already reported this failure; settle the rethrown copy.
      error: () => undefined,
    });
  }

  openRejectModal(doc: AppointmentDocumentDto): void {
    if (!this.canApprove || isNotCleared(doc.status)) {
      return;
    }
    this.rejectingDoc = doc;
    this.rejectionReason = doc.rejectionReason ?? '';
  }

  /**
   * Escape closes the document reject modal.
   *
   * It could previously be dismissed only with the mouse, which is what Sonar's
   * MouseEventWithoutKeyboardEquivalentCheck reports on the `.reject-modal-backdrop` and its `.reject-modal` container. The keyboard
   * equivalent belongs on the document: a div is not focusable, so
   * `(keydown.escape)` bound to it would never fire, and a tabindex would put a
   * tab stop on a decorative overlay. Pattern from #622.
   *
   * Routed through closeRejectModal rather than setting the state directly, so its existing
   * guard is inherited and Escape cannot do something the backdrop click will
   * not. closeRejectModal also clears isSubmittingReject, which
   * is why Escape must not bypass it.
   */
  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.rejectingDoc) {
      this.closeRejectModal();
    }
  }

  @ViewChild('scrim') private readonly scrim?: ElementRef<HTMLElement>;

  /**
   * Closes the modal when a click lands on its backdrop. This replaced the backdrop's own (click)
   * binding, which was mouse-only; Escape is the keyboard path (onEscapeKey above). A click
   * inside the dialog targets the dialog or its content, never the backdrop element, so it leaves
   * the modal open.
   */
  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (event.target === this.scrim?.nativeElement) {
      this.closeRejectModal();
    }
  }

  closeRejectModal(): void {
    this.rejectingDoc = null;
    this.rejectionReason = '';
    this.isSubmittingReject = false;
  }

  submitReject(): void {
    if (!this.appointmentId || !this.rejectingDoc) {
      return;
    }
    const reason = this.rejectionReason.trim();
    if (!reason) {
      this.toaster.error('Rejection reason is required.');
      return;
    }
    if (reason.length > 500) {
      this.toaster.error('Rejection reason exceeds 500 characters.');
      return;
    }
    if (!this.rejectingDoc.id) {
      return;
    }
    this.isSubmittingReject = true;
    this.service.reject(this.appointmentId, this.rejectingDoc.id, { reason }).subscribe({
      next: () => {
        this.toaster.success('Document rejected.');
        this.closeRejectModal();
        this.refresh();
        this.documentsChanged.emit();
      },
      error: () => {
        this.isSubmittingReject = false;
      },
    });
  }

  statusLabel(status: DocumentStatus): string {
    const scanLabel = scanStatusLabel(status);
    if (scanLabel) {
      return scanLabel;
    }
    switch (status) {
      case DocumentStatus.Accepted:
        return 'Approved';
      case DocumentStatus.Rejected:
        return 'Rejected';
      default:
        return 'Uploaded';
    }
  }

  statusBadgeClass(status: DocumentStatus): string {
    const scanClass = scanStatusBadgeClass(status);
    if (scanClass) {
      return scanClass;
    }
    switch (status) {
      case DocumentStatus.Accepted:
        return 'bg-success';
      case DocumentStatus.Rejected:
        return 'bg-danger';
      default:
        return 'bg-secondary';
    }
  }

  formatBytes(bytes: number): string {
    if (bytes < 1024) return `${bytes} B`;
    if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
    return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  }

  documentTypeLabel(doc: AppointmentDocumentDto): string | null {
    if (doc.otherDocumentTypeName) {
      return doc.otherDocumentTypeName;
    }
    if (doc.appointmentDocumentTypeId) {
      const match = this.documentTypes.find((t) => t.id === doc.appointmentDocumentTypeId);
      return match?.displayName ?? null;
    }
    return null;
  }

  /**
   * QA item J: the panel-strike-list status surfaces two ways -- the document
   * category label and the IsPanelStrikeList flag -- which rendered two identical
   * badges for a strike-list-categorized document. Show the standalone flag badge
   * only when the category badge does not already say "Panel Strike List", so the
   * status appears exactly once. It still appears when a document carries the flag
   * under a different or absent category.
   */
  showStrikeListFlagBadge(doc: AppointmentDocumentDto): boolean {
    return !!doc.isPanelStrikeList && this.documentTypeLabel(doc) !== PANEL_STRIKE_LIST_LABEL;
  }
}
