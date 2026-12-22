import { Observable, defer, throwError } from 'rxjs';
import { catchError, retry, switchMap } from 'rxjs/operators';
import { MAX_CHUNK_TRIES, backoffMs, classifyFailure, statusOf } from './chunked-upload-retry';
import { RETRYING_MESSAGE, SessionGoneError, UploadEnv } from './chunked-upload-core';
import { ProgressTracker } from './chunked-upload-progress-tracker';

/**
 * The wait before the next try. After a 401 the app is first asked for a fresh access token (the library also
 * renews it on its own timer; this covers a tab that slept), and the retry's request then carries the new
 * token, because the ABP interceptor reads the current one for every request.
 */
export function pauseBeforeRetry(
  env: UploadEnv,
  err: unknown,
  attempt: number,
  retryAfterMs: number | null,
): Observable<unknown> {
  const wait = env.timer(backoffMs(attempt, retryAfterMs, env.random));
  return statusOf(err) === 401 ? env.refreshAuth().pipe(switchMap(() => wait)) : wait;
}

/**
 * Runs a call, retrying a transient failure (network, 5xx, 408, 429, 401) with backoff, up to the try limit. A
 * 404 means the server no longer knows the session, unless `mapGone` is off.
 */
export function retrying<T>(
  env: UploadEnv,
  tracker: ProgressTracker,
  op: () => Observable<T>,
  alsoRetry: readonly number[] = [],
  mapGone = true,
): Observable<T> {
  return defer(op).pipe(
    retry({
      delay: (err, count) => {
        const failure = classifyFailure(err, alsoRetry);
        if (!failure.retry || count >= MAX_CHUNK_TRIES) {
          return throwError(() => err);
        }
        tracker.noteRetry(RETRYING_MESSAGE);
        return pauseBeforeRetry(env, err, count, failure.retryAfterMs);
      },
    }),
    catchError((err) =>
      throwError(() => (mapGone && statusOf(err) === 404 ? new SessionGoneError() : err)),
    ),
  );
}
