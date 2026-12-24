import { Signal } from '@angular/core';
import { Observable } from 'rxjs';
import type {
  AppointmentDocumentDto,
  AppointmentDocumentUploadSessionCreateDto,
  AppointmentDocumentUploadSessionDto,
  AppointmentDocumentUploadSessionStatusDto,
} from '../proxy/appointment-documents/models';

/** Where a chunked upload goes: a signed-in user's appointment, or the emailed link of one document. */
export type UploadTarget =
  | { kind: 'signed'; appointmentId: string }
  | { kind: 'link'; documentId: string; verificationCode: string };

export interface ChunkedUploadRequest {
  file: File;
  target: UploadTarget;
  /**
   * What the single-request upload sends as form fields. Ignored on the emailed-link page. Never written to
   * storage: a resumed NEW-document upload keeps what was typed on its first attempt, because that text lives
   * on the server's session and is deliberately not kept in the browser.
   */
  fields?: {
    documentName?: string | null;
    appointmentDocumentTypeId?: string | null;
    otherDocumentTypeName?: string | null;
    isPanelStrikeList?: boolean;
    /** Set to replace this REJECTED document in place. */
    replaceDocumentId?: string | null;
  };
}

export type UploadPhase =
  | 'creating'
  | 'waiting'
  | 'sending'
  | 'completing'
  | 'done'
  | 'failed'
  | 'cancelled';

export interface UploadProgress {
  phase: UploadPhase;
  ackedBytes: number;
  totalBytes: number;
  /** A short plain line to show under the bar (waiting for a slot, retrying), or null. */
  message: string | null;
}

export interface ChunkedUploadHandle {
  progress: Signal<UploadProgress>;
  /** Emits the outcome once and completes; errors with a {@link ChunkedUploadError}; completes silently on cancel or detach. */
  result$: Observable<UploadOutcomeLike>;
  /** Stops everything in flight, tells the server to drop the session and forgets the resume entry. */
  cancel(): void;
  /** Stops sending but keeps the session and the resume entry (the page is going away). */
  detach(): void;
}

/** What a finished upload reports: the document, or that this file had already been uploaded in full. */
export interface UploadOutcomeLike {
  document: AppointmentDocumentDto | null;
  alreadyUploaded: boolean;
}

export type ChunkedUploadErrorKind = 'refused' | 'interrupted' | 'busy' | 'unknown';

export class ChunkedUploadError extends Error {
  constructor(
    readonly userMessage: string,
    readonly kind: ChunkedUploadErrorKind,
    readonly status: number,
  ) {
    super(userMessage);
  }
}

/** The one thing the uploader needs from the network, so the algorithm can be tested without HTTP. */
export interface UploadTransport {
  create(
    input: AppointmentDocumentUploadSessionCreateDto,
  ): Observable<AppointmentDocumentUploadSessionDto>;
  status(sessionId: string): Observable<AppointmentDocumentUploadSessionStatusDto>;
  /** Emits the bytes sent so far while the chunk goes out, then completes when the server has stored it. */
  sendChunk(sessionId: string, index: number, body: Blob): Observable<number>;
  complete(sessionId: string): Observable<AppointmentDocumentDto>;
  abort(sessionId: string): Observable<unknown>;
}

/** Percent for the bar: never 100 until the upload really finished. */
export function progressPercent(progress: UploadProgress): number {
  if (progress.phase === 'done') {
    return 100;
  }
  if (progress.totalBytes <= 0) {
    return 0;
  }
  return Math.min(99, Math.floor((progress.ackedBytes / progress.totalBytes) * 100));
}
