import { HttpErrorResponse } from '@angular/common/http';

/**
 * Retry rules of the chunked upload, as small pure functions so they can be tested without a network.
 *
 * Retried: a network error (status 0), any 5xx, 408, 429 and 401. A 401 is the access token running out in the
 * middle of a long upload (it lives 15 minutes): the app renews it in the background, so the next try works.
 * A 409 is retried only where the caller says so (complete, "a chunk is still arriving"). Every other 4xx is a
 * refusal and is never retried.
 */

/** Tries per chunk, counting the first. After this the upload stops and the session is kept for resume. */
export const MAX_CHUNK_TRIES = 6;

export const BACKOFF_BASE_MS = 1000;
export const BACKOFF_CAP_MS = 30_000;

export interface FailureClass {
  retry: boolean;
  /** What the server asked us to wait, from Retry-After, in milliseconds. */
  retryAfterMs: number | null;
}

export function statusOf(err: unknown): number {
  return err instanceof HttpErrorResponse ? err.status : 0;
}

/** Seconds from a Retry-After header (the form the server sends); null when absent or not a number. */
export function retryAfterMsOf(err: unknown): number | null {
  if (!(err instanceof HttpErrorResponse)) {
    return null;
  }
  const raw = err.headers?.get('Retry-After');
  if (raw === null || raw === undefined) {
    return null;
  }
  const seconds = Number(raw);
  return Number.isFinite(seconds) && seconds >= 0 ? seconds * 1000 : null;
}

export function classifyFailure(err: unknown, alsoRetry: readonly number[] = []): FailureClass {
  const status = statusOf(err);
  const retry =
    status === 0 ||
    status >= 500 ||
    status === 401 ||
    status === 408 ||
    status === 429 ||
    alsoRetry.includes(status);
  return { retry, retryAfterMs: retry ? retryAfterMsOf(err) : null };
}

/**
 * How long to wait before try number `attempt + 1` (attempt counts from 1 = the try that just failed):
 * 1 s doubling to a 30 s cap, with jitter between half and all of it, and never shorter than Retry-After.
 */
export function backoffMs(
  attempt: number,
  retryAfterMs: number | null,
  random: () => number = Math.random,
): number {
  const exponential = Math.min(BACKOFF_CAP_MS, BACKOFF_BASE_MS * 2 ** Math.max(0, attempt - 1));
  const jittered = exponential * (0.5 + random() * 0.5);
  return Math.max(jittered, retryAfterMs ?? 0);
}
