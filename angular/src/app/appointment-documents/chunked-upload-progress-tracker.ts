import { signal } from '@angular/core';
import { UploadPhase, UploadProgress } from './chunked-upload.models';

/**
 * What the progress bar shows. Bytes are counted when a chunk is acknowledged, plus the part of each chunk
 * still on the wire (from the browser's upload events). The "never 100% before it is really done" cap lives in
 * `progressPercent`, which the bar uses.
 */
export class ProgressTracker {
  readonly progress = signal<UploadProgress>({
    phase: 'creating',
    ackedBytes: 0,
    totalBytes: 0,
    message: null,
  });

  private readonly inflight = new Map<number, number>();
  private phase: UploadPhase = 'creating';
  private message: string | null = null;
  private acked = 0;

  constructor(private readonly totalBytes: number) {
    this.emit();
  }

  get currentPhase(): UploadPhase {
    return this.phase;
  }

  setPhase(phase: UploadPhase, message: string | null): void {
    this.phase = phase;
    this.message = message;
    this.emit();
  }

  /** A short plain line while a call is being retried; the "waiting for a slot" line is left alone. */
  noteRetry(message: string): void {
    if (this.phase !== 'waiting') {
      this.message = message;
      this.emit();
    }
  }

  /** Starts counting from this many acknowledged bytes (a resumed or restarted session). */
  resetAcked(bytes: number): void {
    this.acked = bytes;
    this.inflight.clear();
    this.emit();
  }

  setInflight(index: number, loaded: number): void {
    this.inflight.set(index, loaded);
    this.emit();
  }

  chunkAcknowledged(index: number, bytes: number): void {
    this.inflight.delete(index);
    this.acked += bytes;
    if (this.phase !== 'waiting') {
      this.message = null;
    }
    this.emit();
  }

  private emit(): void {
    let sent = this.acked;
    this.inflight.forEach((loaded) => (sent += loaded));
    this.progress.set({
      phase: this.phase,
      ackedBytes: Math.min(sent, this.totalBytes),
      totalBytes: this.totalBytes,
      message: this.message,
    });
  }
}
