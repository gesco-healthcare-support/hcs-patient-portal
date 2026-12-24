import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import {
  BACKOFF_BASE_MS,
  BACKOFF_CAP_MS,
  backoffMs,
  classifyFailure,
  retryAfterMsOf,
} from './chunked-upload-retry';

const failure = (status: number, retryAfter?: string) =>
  new HttpErrorResponse({
    status,
    headers: retryAfter ? new HttpHeaders({ 'Retry-After': retryAfter }) : undefined,
  });

describe('chunked upload retry rules', () => {
  it('retries a network error, 5xx, 408, 429 and 401 (the sign-in running out mid-upload)', () => {
    for (const status of [0, 500, 502, 503, 504, 401, 408, 429]) {
      expect(classifyFailure(failure(status)).retry)
        .withContext(`status ${status}`)
        .toBeTrue();
    }
  });

  it('does not retry a refusal', () => {
    for (const status of [400, 403, 404, 409, 413, 422]) {
      expect(classifyFailure(failure(status)).retry)
        .withContext(`status ${status}`)
        .toBeFalse();
    }
  });

  it('retries a 409 only when the caller asks for it (complete: a chunk is still arriving)', () => {
    expect(classifyFailure(failure(409), [409]).retry).toBeTrue();
  });

  it('reads Retry-After in seconds', () => {
    expect(retryAfterMsOf(failure(429, '7'))).toBe(7000);
    expect(retryAfterMsOf(failure(429))).toBeNull();
    expect(retryAfterMsOf(failure(429, 'soon'))).toBeNull();
    expect(classifyFailure(failure(429, '7')).retryAfterMs).toBe(7000);
  });

  it('backs off exponentially with jitter up to a cap', () => {
    const full = () => 1;
    const half = () => 0;
    expect(backoffMs(1, null, full)).toBe(BACKOFF_BASE_MS);
    expect(backoffMs(2, null, full)).toBe(BACKOFF_BASE_MS * 2);
    expect(backoffMs(3, null, full)).toBe(BACKOFF_BASE_MS * 4);
    expect(backoffMs(3, null, half)).toBe(BACKOFF_BASE_MS * 2);
    expect(backoffMs(20, null, full)).toBe(BACKOFF_CAP_MS);
  });

  it('never waits less than the server asked', () => {
    expect(backoffMs(1, 60_000, () => 0)).toBe(60_000);
    expect(backoffMs(5, 1000, () => 1)).toBe(16_000);
  });
});
