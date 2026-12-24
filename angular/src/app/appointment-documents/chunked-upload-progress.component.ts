import { ChangeDetectionStrategy, Component, EventEmitter, Input, Output } from '@angular/core';
import { UploadProgress, progressPercent } from './chunked-upload.models';

const MEGABYTE = 1024 * 1024;

/** "123 of 1,900 MB" for the line under the bar. */
export function sizeLine(progress: UploadProgress): string {
  const mb = (bytes: number) => Math.round(bytes / MEGABYTE).toLocaleString('en-US');
  return `${mb(progress.ackedBytes)} of ${mb(progress.totalBytes)} MB`;
}

/**
 * The progress bar of a large upload: percent, size, a plain waiting or retrying line, and a Cancel button
 * that acts at once (no confirmation: a cancelled upload can simply be started again). Shown on the documents
 * panel and on the emailed-link page.
 */
@Component({
  selector: 'app-chunked-upload-progress',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.Default,
  template: `
    <div class="chunked-upload-progress my-2" data-testid="chunked-upload-progress">
      @if (label) {
        <div class="small text-muted mb-1">{{ label }}</div>
      }
      <div
        class="progress"
        role="progressbar"
        aria-label="Upload progress"
        [attr.aria-valuenow]="percent"
        aria-valuemin="0"
        aria-valuemax="100"
      >
        <div class="progress-bar" [style.width.%]="percent">{{ percent }}%</div>
      </div>
      <div class="d-flex justify-content-between align-items-center mt-1">
        <span class="small" data-testid="chunked-upload-size">{{ size }}</span>
        <button type="button" class="btn btn-outline-secondary btn-sm" (click)="cancelled.emit()">
          Cancel
        </button>
      </div>
      @if (progress.message) {
        <div class="small text-muted mt-1" data-testid="chunked-upload-message">
          {{ progress.message }}
        </div>
      }
    </div>
  `,
})
export class ChunkedUploadProgressComponent {
  @Input({ required: true }) progress!: UploadProgress;
  /** A short line above the bar, for example which document a replacement is for. */
  @Input() label: string | null = null;
  @Output() readonly cancelled = new EventEmitter<void>();

  get percent(): number {
    return progressPercent(this.progress);
  }

  get size(): string {
    return sizeLine(this.progress);
  }
}
