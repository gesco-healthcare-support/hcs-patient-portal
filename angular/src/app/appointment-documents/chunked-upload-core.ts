import { Observable } from 'rxjs';
import { ResumeStore } from './chunked-upload-resume-store';
import { ChunkedUploadRequest, UploadOutcomeLike } from './chunked-upload.models';

/** Chunks in flight at once. */
export const CHUNK_CONCURRENCY = 4;

/** Waits at create when the server is busy: 60 x 60 s is about an hour, then a plain "try again later". */
export const MAX_CREATE_WAITS = 60;

/** What the server's own 429 says (`UploadSessionConsts.RetryAfterSeconds`), used when the header cannot be read. */
export const DEFAULT_RETRY_AFTER_MS = 60_000;

export const RETRYING_MESSAGE = 'Connection problem. Retrying...';
export const INCOMPLETE_CODE = 'CaseEvaluation:Uploads.Incomplete';

/** Time, randomness, storage and token renewal of a chunked upload, injected so a spec can run it without waiting. */
export interface UploadEnv {
  random: () => number;
  timer: (ms: number) => Observable<unknown>;
  store: ResumeStore;
  /** Asks the app for a fresh access token (a 401 mid-upload). Emits once and never errors. */
  refreshAuth: () => Observable<unknown>;
}

export interface SessionInfo {
  sessionId: string;
  chunkSize: number;
  totalChunks: number;
  missing: number[];
}

export type UploadOutcome = UploadOutcomeLike;

/** The server no longer knows the session (expired or cleaned up): start a new one, once, silently. */
export class SessionGoneError extends Error {}

/**
 * Reads one chunk of the file. The ONLY place the file's bytes are touched, so a later change (a SHA-256 of
 * the file) has one function to wrap. `slice` is lazy: the browser reads the range when the request goes out.
 */
export function readChunk(file: Blob, index: number, chunkSize: number): Blob {
  const start = index * chunkSize;
  return file.slice(start, Math.min(file.size, start + chunkSize));
}

/** The key a resume entry is stored under. Ids only: no file name, no typed text, no verification code. */
export function resumeTargetKey(request: ChunkedUploadRequest): string {
  const target = request.target;
  if (target.kind === 'link') {
    return `l:${target.documentId}`;
  }
  const fields = request.fields ?? {};
  if (fields.replaceDocumentId) {
    return `a:${target.appointmentId}:r:${fields.replaceDocumentId}`;
  }
  const type =
    fields.appointmentDocumentTypeId || (fields.otherDocumentTypeName ? 'other' : 'none');
  return `a:${target.appointmentId}:new:${type}`;
}

/** Bytes of the given chunks (the last chunk is the remainder). */
export function bytesOfChunks(
  fileSize: number,
  info: Pick<SessionInfo, 'chunkSize' | 'totalChunks'>,
  indexes: readonly number[],
): number {
  return indexes.reduce(
    (sum, i) => sum + (i === info.totalChunks - 1 ? fileSize - i * info.chunkSize : info.chunkSize),
    0,
  );
}
