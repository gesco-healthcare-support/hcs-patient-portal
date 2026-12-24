import { Injectable, InjectionToken, inject } from '@angular/core';
import { OAuthService } from 'angular-oauth2-oidc';
import { defaultIfEmpty, from, of, timer } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { ChunkedUploadRun, UploadEnv } from './chunked-upload-run';
import { ResumeStore, browserSessionStore } from './chunked-upload-resume-store';
import { ChunkedUploadHandle, ChunkedUploadRequest } from './chunked-upload.models';
import { UploadTransportFactory } from './upload-transport';

/** Time, randomness and storage of a chunked upload; replaced in specs so nothing waits. */
export const CHUNKED_UPLOAD_ENV = new InjectionToken<UploadEnv>('CHUNKED_UPLOAD_ENV', {
  providedIn: 'root',
  factory: () => {
    const oauth = inject(OAuthService, { optional: true });
    let renewing: Promise<unknown> | null = null;
    return {
      random: Math.random,
      timer: (ms: number) => timer(ms),
      store: new ResumeStore(browserSessionStore()),
      // One renewal at a time (four chunks can hit a 401 together). No refresh token (the emailed-link page has
      // no sign-in) or a failed renewal is not an error here: the retry simply goes ahead and fails normally.
      refreshAuth: () => {
        if (!oauth?.getRefreshToken()) {
          return of(null);
        }
        renewing ??= oauth.refreshToken().finally(() => (renewing = null));
        return from(renewing).pipe(
          catchError(() => of(null)),
          defaultIfEmpty(null),
        );
      },
    };
  },
});

/**
 * Uploads a large file in chunks (release 2, large uploads): opens a session, sends the server's chunks four at
 * a time with automatic retry, then completes. Used only when {@link UploadPolicyService} says the file takes
 * the chunked route.
 *
 * See {@link ChunkedUploadRun} for the behaviour: resume in the same tab, waiting for a free slot, cancel.
 */
@Injectable({ providedIn: 'root' })
export class ChunkedUploader {
  private readonly transports = inject(UploadTransportFactory);
  private readonly env = inject(CHUNKED_UPLOAD_ENV);

  start(request: ChunkedUploadRequest): ChunkedUploadHandle {
    return new ChunkedUploadRun(
      this.transports.forTarget(request.target),
      this.env,
      request,
    ).start();
  }
}
