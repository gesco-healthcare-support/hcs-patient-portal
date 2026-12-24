import { HttpErrorResponse } from '@angular/common/http';
import { ChunkedUploadError, UploadTarget } from './chunked-upload.models';
import { statusOf } from './chunked-upload-retry';

export const BUSY_MESSAGE =
  'The upload service is busy right now. Please try again in a little while.';

export const WAITING_MESSAGE =
  'Waiting for a free upload slot. We will keep trying; you do not need to do anything.';

export const INTERRUPTED_MESSAGE =
  'The upload was interrupted. Choose the same file again to carry on where it stopped.';

const GENERIC_MESSAGE = 'Sorry, we could not upload your document. Please try again.';
const LINK_INVALID_MESSAGE =
  'This upload link is invalid or has expired, or the appointment is no longer accepting documents.';

/** The localized plain-English text ABP puts in an error body, when there is one. */
export function serverMessageOf(err: unknown): string | null {
  if (!(err instanceof HttpErrorResponse)) {
    return null;
  }
  const message = (err.error as { error?: { message?: unknown } } | null)?.error?.message;
  return typeof message === 'string' && message.trim() ? message.trim() : null;
}

/** The ABP error code of an error body (for example `CaseEvaluation:Uploads.Incomplete`), or null. */
export function serverCodeOf(err: unknown): string | null {
  if (!(err instanceof HttpErrorResponse)) {
    return null;
  }
  const code = (err.error as { error?: { code?: unknown } } | null)?.error?.code;
  return typeof code === 'string' ? code : null;
}

/**
 * The words for a refusal. On the emailed-link page the server's own message is shown only for 400, 413 and
 * 422: those happen only after the link was accepted, so they reveal nothing about a wrong code. Everything
 * else there keeps the generic, status-driven text. For a signed-in user a 4xx message from the server is shown.
 */
export function refusalMessage(err: unknown, target: UploadTarget): string {
  const status = statusOf(err);
  const serverMessage = serverMessageOf(err);
  if (target.kind === 'link') {
    if ((status === 400 || status === 413 || status === 422) && serverMessage) {
      return serverMessage;
    }
    return status === 403 || status === 404 ? LINK_INVALID_MESSAGE : GENERIC_MESSAGE;
  }
  if (status === 403) {
    return 'You do not have permission to upload this document.';
  }
  return status >= 400 && status < 500 && serverMessage ? serverMessage : GENERIC_MESSAGE;
}

export function refusal(err: unknown, target: UploadTarget): ChunkedUploadError {
  return new ChunkedUploadError(refusalMessage(err, target), 'refused', statusOf(err));
}

export function interrupted(err: unknown): ChunkedUploadError {
  return new ChunkedUploadError(INTERRUPTED_MESSAGE, 'interrupted', statusOf(err));
}

export function busy(): ChunkedUploadError {
  return new ChunkedUploadError(BUSY_MESSAGE, 'busy', 429);
}
