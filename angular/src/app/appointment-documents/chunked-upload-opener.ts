import { EMPTY, Observable, defer, of, throwError } from 'rxjs';
import { catchError, map, retry, switchMap, tap } from 'rxjs/operators';
import type {
  AppointmentDocumentUploadSessionCreateDto,
  AppointmentDocumentUploadSessionDto,
  AppointmentDocumentUploadSessionStatusDto,
} from '../proxy/appointment-documents/models';
import { UploadSessionStatus } from '../proxy/appointment-documents/upload-session-status.enum';
import { busy } from './chunked-upload-messages';
import { ProgressTracker } from './chunked-upload-progress-tracker';
import { retrying, pauseBeforeRetry } from './chunked-upload-retrying';
import { MAX_CHUNK_TRIES, classifyFailure, retryAfterMsOf, statusOf } from './chunked-upload-retry';
import {
  DEFAULT_RETRY_AFTER_MS,
  MAX_CREATE_WAITS,
  SessionInfo,
  UploadEnv,
  bytesOfChunks,
} from './chunked-upload-core';
import { WAITING_MESSAGE } from './chunked-upload-messages';
import { ResumeEntry } from './chunked-upload-resume-store';
import { ChunkedUploadRequest, UploadTransport } from './chunked-upload.models';

/** The file was uploaded in full on an earlier try (its complete reply was lost): nothing is left to send. */
export const ALREADY_UPLOADED = Symbol('already uploaded');

/**
 * Opens the server session of a chunked upload: resumes the one this tab remembers (same file, still open, same
 * name on the server), or creates a new one, waiting by itself while the server says it is busy.
 */
export class SessionOpener {
  constructor(
    private readonly transport: UploadTransport,
    private readonly env: UploadEnv,
    private readonly request: ChunkedUploadRequest,
    private readonly key: string,
    private readonly tracker: ProgressTracker,
  ) {}

  open(): Observable<SessionInfo | typeof ALREADY_UPLOADED> {
    const entry = this.env.store.load(this.key);
    const file = this.request.file;
    if (!entry) {
      return this.createSession();
    }
    if (entry.size !== file.size || entry.lastModified !== file.lastModified) {
      this.discardStale(entry.sessionId);
      return this.createSession();
    }
    return this.tryResume(entry);
  }

  private tryResume(entry: ResumeEntry): Observable<SessionInfo | typeof ALREADY_UPLOADED> {
    return retrying(
      this.env,
      this.tracker,
      () => this.transport.status(entry.sessionId),
      [],
      false,
    ).pipe(
      map((status) => this.classify(entry.sessionId, status)),
      catchError((err) => (statusOf(err) === 404 ? of(null) : throwError(() => err))),
      switchMap((found) => {
        if (found === ALREADY_UPLOADED) {
          return of(found);
        }
        if (found) {
          this.tracker.resetAcked(
            this.request.file.size - bytesOfChunks(this.request.file.size, found, found.missing),
          );
          return of(found);
        }
        this.discardStale(entry.sessionId);
        return this.createSession();
      }),
    );
  }

  /** The server's session, if it is this file and still open; "already uploaded" if it completed; else null. */
  private classify(
    sessionId: string,
    status: AppointmentDocumentUploadSessionStatusDto,
  ): SessionInfo | typeof ALREADY_UPLOADED | null {
    const file = this.request.file;
    if (status.fileName !== file.name || status.fileSize !== file.size) {
      return null;
    }
    if (status.status === UploadSessionStatus.Completed) {
      return ALREADY_UPLOADED;
    }
    if (
      status.status !== UploadSessionStatus.Open ||
      !(status.chunkSize ?? 0) ||
      !(status.totalChunks ?? 0)
    ) {
      return null;
    }
    return {
      sessionId,
      chunkSize: status.chunkSize ?? 0,
      totalChunks: status.totalChunks ?? 0,
      missing: [...(status.missingChunks ?? [])],
    };
  }

  private discardStale(sessionId: string): void {
    this.env.store.clear(this.key);
    this.transport
      .abort(sessionId)
      .pipe(catchError(() => EMPTY))
      .subscribe();
  }

  private createSession(): Observable<SessionInfo> {
    this.tracker.setPhase('creating', null);
    return this.createWithWait().pipe(
      map((dto) => ({
        sessionId: dto.sessionId ?? '',
        chunkSize: dto.chunkSize ?? 0,
        totalChunks: dto.totalChunks ?? 0,
        missing: Array.from({ length: dto.totalChunks ?? 0 }, (_, i) => i),
      })),
      tap((info) => {
        const file = this.request.file;
        this.tracker.resetAcked(0);
        this.env.store.save(this.key, {
          sessionId: info.sessionId,
          size: file.size,
          lastModified: file.lastModified,
          chunkCount: info.totalChunks,
        });
      }),
    );
  }

  /**
   * Create, waiting by itself while the server says it is busy (429): the user does nothing. Other transient
   * failures use the normal backoff. Gives up after about an hour of waiting.
   */
  private createWithWait(): Observable<AppointmentDocumentUploadSessionDto> {
    let waits = 0;
    let failures = 0;
    return defer(() => this.transport.create(this.createDto())).pipe(
      retry({
        delay: (err) => {
          if (statusOf(err) === 429) {
            waits++;
            if (waits > MAX_CREATE_WAITS) {
              return throwError(() => busy());
            }
            this.tracker.setPhase('waiting', WAITING_MESSAGE);
            return this.env.timer(retryAfterMsOf(err) ?? DEFAULT_RETRY_AFTER_MS);
          }
          failures++;
          const failure = classifyFailure(err);
          if (!failure.retry || failures >= MAX_CHUNK_TRIES) {
            return throwError(() => err);
          }
          return pauseBeforeRetry(this.env, err, failures, failure.retryAfterMs);
        },
      }),
    );
  }

  private createDto(): AppointmentDocumentUploadSessionCreateDto {
    const file = this.request.file;
    const base = { fileName: file.name, fileSize: file.size };
    if (this.request.target.kind === 'link') {
      return base;
    }
    const fields = this.request.fields ?? {};
    return {
      ...base,
      documentName: fields.documentName ?? null,
      appointmentDocumentTypeId: fields.appointmentDocumentTypeId ?? null,
      otherDocumentTypeName: fields.otherDocumentTypeName ?? null,
      isPanelStrikeList: fields.isPanelStrikeList ?? false,
      replaceDocumentId: fields.replaceDocumentId ?? null,
    };
  }
}
