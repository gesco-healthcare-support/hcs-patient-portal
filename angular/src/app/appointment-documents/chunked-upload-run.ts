import { Signal } from '@angular/core';
import { EMPTY, Observable, ReplaySubject, Subscription, defer, of, throwError } from 'rxjs';
import { catchError, map, switchMap } from 'rxjs/operators';
import type { AppointmentDocumentUploadSessionStatusDto } from '../proxy/appointment-documents/models';
import { serverCodeOf, interrupted, refusal } from './chunked-upload-messages';
import { BUSY_MESSAGE } from './chunked-upload-messages';
import {
  INCOMPLETE_CODE,
  SessionGoneError,
  SessionInfo,
  UploadEnv,
  UploadOutcome,
  bytesOfChunks,
  resumeTargetKey,
} from './chunked-upload-core';
import { ALREADY_UPLOADED, SessionOpener } from './chunked-upload-opener';
import { ProgressTracker } from './chunked-upload-progress-tracker';
import { retrying } from './chunked-upload-retrying';
import { classifyFailure } from './chunked-upload-retry';
import { ChunkSender } from './chunked-upload-sender';
import {
  ChunkedUploadError,
  ChunkedUploadHandle,
  ChunkedUploadRequest,
  UploadProgress,
  UploadTransport,
} from './chunked-upload.models';

// Kept importable from here for the specs and the uploader.
export {
  CHUNK_CONCURRENCY,
  DEFAULT_RETRY_AFTER_MS,
  MAX_CREATE_WAITS,
  readChunk,
  resumeTargetKey,
} from './chunked-upload-core';
export type { UploadEnv, UploadOutcome } from './chunked-upload-core';

/**
 * One chunked upload, from picking the file to the finished document: open (resume or create), send, complete.
 * The pieces live in small collaborators ({@link SessionOpener}, {@link ChunkSender}, {@link ProgressTracker});
 * this class decides what happens on success, refusal, interruption, cancel and detach. See {@link ChunkedUploader}.
 */
export class ChunkedUploadRun implements ChunkedUploadHandle {
  private readonly tracker: ProgressTracker;
  readonly progress: Signal<UploadProgress>;

  private readonly results = new ReplaySubject<UploadOutcome>(1);
  readonly result$ = this.results.asObservable();

  private readonly subscription = new Subscription();
  private readonly key: string;
  private readonly opener: SessionOpener;
  private readonly sender: ChunkSender;
  private sessionId: string | null = null;
  private restarted = false;
  private resynced = false;
  private finished = false;

  constructor(
    private readonly transport: UploadTransport,
    private readonly env: UploadEnv,
    private readonly request: ChunkedUploadRequest,
  ) {
    this.key = resumeTargetKey(request);
    this.tracker = new ProgressTracker(request.file.size);
    this.progress = this.tracker.progress;
    this.opener = new SessionOpener(transport, env, request, this.key, this.tracker);
    this.sender = new ChunkSender(transport, env, request.file, this.tracker);
  }

  start(): this {
    this.subscription.add(
      this.run().subscribe({
        next: (outcome) => this.finishOk(outcome),
        error: (err) => this.finishError(err),
      }),
    );
    return this;
  }

  cancel(): void {
    if (this.finished) {
      return;
    }
    this.finished = true;
    this.subscription.unsubscribe();
    if (this.sessionId) {
      this.abortQuietly(this.sessionId);
    }
    this.forget();
    this.tracker.setPhase('cancelled', null);
    this.results.complete();
  }

  detach(): void {
    if (this.finished) {
      return;
    }
    this.finished = true;
    this.subscription.unsubscribe();
    this.results.complete();
  }

  // ------------------------------------------------------------------ the pipeline

  private run(): Observable<UploadOutcome> {
    return defer(() => this.opener.open()).pipe(
      switchMap((opened) => {
        if (opened === ALREADY_UPLOADED) {
          return of<UploadOutcome>({ document: null, alreadyUploaded: true });
        }
        this.sessionId = opened.sessionId;
        return this.sender.sendAll(opened).pipe(switchMap(() => this.completeWithRetry(opened)));
      }),
      catchError((err) => this.recover(err)),
    );
  }

  private recover(err: unknown): Observable<UploadOutcome> {
    if (err instanceof SessionGoneError && !this.restarted) {
      this.restarted = true;
      this.forget();
      this.sessionId = null;
      this.tracker.resetAcked(0);
      return this.run();
    }
    return throwError(() => this.toUploadError(err));
  }

  private toUploadError(err: unknown): ChunkedUploadError {
    if (err instanceof ChunkedUploadError) {
      return err;
    }
    if (err instanceof SessionGoneError) {
      return new ChunkedUploadError(
        'Sorry, we could not upload your document. Please try again.',
        'unknown',
        404,
      );
    }
    // Still failing after every retry (network, server trouble, an expired sign-in): the session stays so the
    // same file can carry on. Anything else was refused.
    return classifyFailure(err, [409]).retry ? interrupted(err) : refusal(err, this.request.target);
  }

  private completeWithRetry(info: SessionInfo): Observable<UploadOutcome> {
    this.tracker.setPhase('completing', null);
    return retrying(
      this.env,
      this.tracker,
      () => this.transport.complete(info.sessionId),
      [409],
    ).pipe(
      map((document) => ({ document, alreadyUploaded: false })),
      catchError((err) => this.resyncOnce(err, info)),
    );
  }

  /** "Not every chunk arrived": ask what is missing, send exactly that, complete again. Once only. */
  private resyncOnce(err: unknown, info: SessionInfo): Observable<UploadOutcome> {
    if (this.resynced || serverCodeOf(err) !== INCOMPLETE_CODE) {
      return throwError(() => err);
    }
    this.resynced = true;
    return retrying(this.env, this.tracker, () => this.transport.status(info.sessionId)).pipe(
      switchMap((status: AppointmentDocumentUploadSessionStatusDto) => {
        const fresh: SessionInfo = {
          sessionId: info.sessionId,
          chunkSize: status.chunkSize ?? info.chunkSize,
          totalChunks: status.totalChunks ?? info.totalChunks,
          missing: [...(status.missingChunks ?? [])],
        };
        const size = this.request.file.size;
        this.tracker.resetAcked(size - bytesOfChunks(size, fresh, fresh.missing));
        return this.sender.sendAll(fresh).pipe(map(() => fresh));
      }),
      switchMap((fresh) => this.completeWithRetry(fresh)),
    );
  }

  // ------------------------------------------------------------------ finishing

  private finishOk(outcome: UploadOutcome): void {
    this.finished = true;
    this.forget();
    this.tracker.setPhase('done', null);
    this.results.next(outcome);
    this.results.complete();
  }

  private finishError(err: ChunkedUploadError): void {
    this.finished = true;
    if (err.kind === 'refused' || err.kind === 'unknown') {
      // A refusal ends the session on the server too; an interrupted upload keeps both, so it can resume.
      if (this.sessionId) {
        this.abortQuietly(this.sessionId);
      }
      this.forget();
    }
    this.tracker.setPhase('failed', err.kind === 'busy' ? BUSY_MESSAGE : err.userMessage);
    this.results.error(err);
  }

  private forget(): void {
    this.env.store.clear(this.key);
  }

  private abortQuietly(sessionId: string): void {
    this.transport
      .abort(sessionId)
      .pipe(catchError(() => EMPTY))
      .subscribe();
  }
}
