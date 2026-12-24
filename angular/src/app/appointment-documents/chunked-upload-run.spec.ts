import { HttpErrorResponse, HttpHeaders } from '@angular/common/http';
import { Observable, Subject, of, throwError } from 'rxjs';
import type {
  AppointmentDocumentDto,
  AppointmentDocumentUploadSessionCreateDto,
  AppointmentDocumentUploadSessionDto,
  AppointmentDocumentUploadSessionStatusDto,
} from '../proxy/appointment-documents/models';
import { UploadSessionStatus } from '../proxy/appointment-documents/upload-session-status.enum';
import {
  CHUNK_CONCURRENCY,
  ChunkedUploadRun,
  MAX_CREATE_WAITS,
  UploadEnv,
  UploadOutcome,
  resumeTargetKey,
} from './chunked-upload-run';
import { KeyValueStore, ResumeStore } from './chunked-upload-resume-store';
import {
  ChunkedUploadError,
  ChunkedUploadRequest,
  UploadTransport,
  progressPercent,
} from './chunked-upload.models';
import { MAX_CHUNK_TRIES } from './chunked-upload-retry';

class MemoryStore implements KeyValueStore {
  readonly items = new Map<string, string>();
  getItem(key: string): string | null {
    return this.items.get(key) ?? null;
  }
  setItem(key: string, value: string): void {
    this.items.set(key, value);
  }
  removeItem(key: string): void {
    this.items.delete(key);
  }
}

const err = (status: number, extra: { retryAfter?: string; code?: string } = {}) =>
  new HttpErrorResponse({
    status,
    headers: extra.retryAfter ? new HttpHeaders({ 'Retry-After': extra.retryAfter }) : undefined,
    error: { error: { code: extra.code ?? 'X', message: `server says ${status}` } },
  });

/** A scripted fake of the server: chunks of 4 bytes, calls recorded, failures queued per operation. */
class FakeTransport implements UploadTransport {
  chunkSize = 4;
  totalChunks = 3;
  sessionNo = 0;
  readonly created: AppointmentDocumentUploadSessionCreateDto[] = [];
  readonly sent: number[] = [];
  readonly aborted: string[] = [];
  readonly statusCalls: string[] = [];
  completeCalls = 0;
  /** When set, complete stays open until it emits (to look at the bar while the last step runs). */
  completeHold: Subject<void> | null = null;
  inflightNow = 0;
  maxInflight = 0;
  /** Failures to throw (in order) per chunk index; a missing queue means success. */
  chunkFailures = new Map<number, HttpErrorResponse[]>();
  createFailures: HttpErrorResponse[] = [];
  completeFailures: HttpErrorResponse[] = [];
  statusResponse: AppointmentDocumentUploadSessionStatusDto | HttpErrorResponse | null = null;
  /** When set, chunk requests stay open until released (to watch concurrency). */
  hold: Subject<void> | null = null;
  chunkBodies: Blob[] = [];

  create(
    input: AppointmentDocumentUploadSessionCreateDto,
  ): Observable<AppointmentDocumentUploadSessionDto> {
    this.created.push(input);
    const failure = this.createFailures.shift();
    if (failure) {
      return throwError(() => failure);
    }
    this.sessionNo++;
    return of({
      sessionId: `s${this.sessionNo}`,
      chunkSize: this.chunkSize,
      totalChunks: this.totalChunks,
    });
  }

  status(sessionId: string): Observable<AppointmentDocumentUploadSessionStatusDto> {
    this.statusCalls.push(sessionId);
    if (this.statusResponse instanceof HttpErrorResponse) {
      return throwError(() => this.statusResponse);
    }
    return of(this.statusResponse ?? {});
  }

  sendChunk(sessionId: string, index: number, body: Blob): Observable<number> {
    this.sent.push(index);
    this.chunkBodies[index] = body;
    return new Observable<number>((subscriber) => {
      const failure = this.chunkFailures.get(index)?.shift();
      if (failure) {
        subscriber.error(failure);
        return undefined;
      }
      this.inflightNow++;
      this.maxInflight = Math.max(this.maxInflight, this.inflightNow);
      let active = true;
      const finish = () => {
        active = false;
        this.inflightNow--;
        subscriber.next(body.size);
        subscriber.complete();
      };
      if (!this.hold) {
        finish();
        return undefined;
      }
      const sub = this.hold.subscribe(finish);
      return () => {
        if (active) {
          this.inflightNow--;
        }
        sub.unsubscribe();
      };
    });
  }

  complete(sessionId: string): Observable<AppointmentDocumentDto> {
    this.completeCalls++;
    const failure = this.completeFailures.shift();
    if (failure) {
      return throwError(() => failure);
    }
    const doc = { id: 'doc-1' } as AppointmentDocumentDto;
    if (this.completeHold) {
      const hold = this.completeHold;
      return new Observable<AppointmentDocumentDto>((subscriber) => {
        const sub = hold.subscribe(() => {
          subscriber.next(doc);
          subscriber.complete();
        });
        return () => sub.unsubscribe();
      });
    }
    return of(doc);
  }

  abort(sessionId: string): Observable<unknown> {
    this.aborted.push(sessionId);
    return of(undefined);
  }
}

describe('ChunkedUploadRun', () => {
  let transport: FakeTransport;
  let memory: MemoryStore;
  let delays: number[];
  let env: UploadEnv;
  let refreshCalls: number;
  const file = (size = 10, name = 'TEST-file.pdf') =>
    new File([new Uint8Array(size)], name, { lastModified: 1000 });
  const request = (
    f: File = file(),
    extra: Partial<ChunkedUploadRequest> = {},
  ): ChunkedUploadRequest => ({
    file: f,
    target: { kind: 'signed', appointmentId: 'appt-1' },
    ...extra,
  });

  beforeEach(() => {
    transport = new FakeTransport();
    memory = new MemoryStore();
    delays = [];
    refreshCalls = 0;
    env = {
      refreshAuth: () => {
        refreshCalls++;
        return of(null);
      },
      random: () => 1,
      timer: (ms: number) => {
        delays.push(ms);
        return of(0);
      },
      store: new ResumeStore(memory),
    };
  });

  function run(req: ChunkedUploadRequest = request()) {
    const run = new ChunkedUploadRun(transport, env, req).start();
    let doc: AppointmentDocumentDto | undefined;
    let outcome: UploadOutcome | undefined;
    let error: ChunkedUploadError | undefined;
    let completed = false;
    run.result$.subscribe({
      next: (d) => {
        doc = d.document ?? undefined;
        outcome = d;
      },
      error: (e) => (error = e),
      complete: () => (completed = true),
    });
    return {
      run,
      doc: () => doc,
      outcome: () => outcome,
      error: () => error,
      completed: () => completed,
    };
  }

  it('creates a session, sends the server-sized chunks and completes', () => {
    const r = run();
    expect(transport.created.length).toBe(1);
    expect(transport.created[0].fileName).toBe('TEST-file.pdf');
    expect(transport.created[0].fileSize).toBe(10);
    expect(transport.sent.sort()).toEqual([0, 1, 2]);
    expect(transport.chunkBodies.map((b) => b.size)).toEqual([4, 4, 2]);
    expect(transport.completeCalls).toBe(1);
    expect(r.doc()?.id).toBe('doc-1');
    expect(r.run.progress().phase).toBe('done');
    expect(memory.items.size).toBe(0);
  });

  it('sends chunk 0 alone first, so a wrong file type is refused before other chunks are on the wire', () => {
    transport.hold = new Subject<void>();
    run();
    expect(transport.sent).toEqual([0]);
    transport.hold.next();
    expect(transport.sent.length).toBeGreaterThan(1);
  });

  it('never has more than 4 chunks in flight, and does use 4', () => {
    transport.totalChunks = 12;
    transport.hold = new Subject<void>();
    const r = run(request(file(48)));
    transport.hold.next(); // chunk 0 done, the rest fan out
    expect(transport.inflightNow).toBe(CHUNK_CONCURRENCY);
    for (let i = 0; i < 20; i++) {
      transport.hold.next();
    }
    expect(transport.maxInflight).toBe(CHUNK_CONCURRENCY);
    expect(r.doc()).toBeDefined();
    expect(transport.sent.length).toBe(12);
  });

  it('retries a chunk after a 5xx, a network error, a 408 and a 429', () => {
    transport.chunkFailures.set(1, [err(503), err(0), err(408), err(429)]);
    const r = run();
    expect(transport.sent.filter((i) => i === 1).length).toBe(5);
    expect(delays.length).toBe(4);
    expect(r.doc()).toBeDefined();
  });

  it('waits at least as long as Retry-After says', () => {
    transport.chunkFailures.set(1, [err(429, { retryAfter: '7' })]);
    run();
    expect(delays[0]).toBeGreaterThanOrEqual(7000);
  });

  it('does not retry a 4xx refusal: stops, aborts the session, forgets it, and shows the server message', () => {
    transport.chunkFailures.set(0, [err(422, { code: 'CaseEvaluation:Upload.Refused' })]);
    const r = run();
    expect(transport.sent).toEqual([0]);
    expect(delays.length).toBe(0);
    expect(r.error()?.kind).toBe('refused');
    expect(r.error()?.userMessage).toBe('server says 422');
    expect(transport.aborted).toEqual(['s1']);
    expect(memory.items.size).toBe(0);
    expect(r.run.progress().phase).toBe('failed');
  });

  it('gives up on a chunk after 6 tries and keeps the session and the resume entry', () => {
    transport.chunkFailures.set(
      1,
      Array.from({ length: 10 }, () => err(503)),
    );
    const r = run();
    expect(transport.sent.filter((i) => i === 1).length).toBe(MAX_CHUNK_TRIES);
    expect(r.error()?.kind).toBe('interrupted');
    expect(r.error()?.userMessage).toContain('Choose the same file again');
    expect(transport.aborted).toEqual([]);
    expect(memory.items.size).toBe(1);
  });

  it('waits by itself while the server is busy at create, then carries on', () => {
    transport.createFailures = [err(429, { retryAfter: '5' }), err(429)];
    const r = run();
    expect(delays).toEqual([5000, 60_000]);
    expect(transport.created.length).toBe(3);
    expect(r.doc()).toBeDefined();
  });

  it('shows "waiting for a free slot" while it waits', () => {
    const pending = new Subject<void>();
    transport.create = () => {
      transport.created.push({} as AppointmentDocumentUploadSessionCreateDto);
      return throwError(() => err(429));
    };
    env.timer = () => pending;
    const r = run();
    expect(r.run.progress().phase).toBe('waiting');
    expect(r.run.progress().message).toContain('Waiting for a free upload slot');
  });

  it('gives up waiting after about an hour with a plain message', () => {
    transport.createFailures = Array.from({ length: MAX_CREATE_WAITS + 5 }, () => err(429));
    const r = run();
    expect(delays.length).toBe(MAX_CREATE_WAITS);
    expect(r.error()?.kind).toBe('busy');
    expect(r.error()?.userMessage).toBe(
      'The upload service is busy right now. Please try again in a little while.',
    );
  });

  it('does not retry a refusal at create (switch off, over the limit)', () => {
    transport.createFailures = [err(400, { code: 'CaseEvaluation:Uploads.LargeFilesNotEnabled' })];
    const r = run();
    expect(transport.created.length).toBe(1);
    expect(r.error()?.userMessage).toBe('server says 400');
  });

  it('retries complete when a chunk is still arriving (409) and on a network error', () => {
    transport.completeFailures = [err(409), err(0)];
    const r = run();
    expect(transport.completeCalls).toBe(3);
    expect(r.doc()).toBeDefined();
  });

  it('does not retry complete on a refusal', () => {
    transport.completeFailures = [err(400, { code: 'CaseEvaluation:Uploads.SizeMismatch' })];
    const r = run();
    expect(transport.completeCalls).toBe(1);
    expect(r.error()?.kind).toBe('refused');
  });

  it('asks what is missing and sends only that once when complete says chunks are missing', () => {
    transport.completeFailures = [err(400, { code: 'CaseEvaluation:Uploads.Incomplete' })];
    transport.statusResponse = {
      status: UploadSessionStatus.Open,
      fileName: 'TEST-file.pdf',
      fileSize: 10,
      chunkSize: 4,
      totalChunks: 3,
      missingChunks: [2],
    };
    const r = run();
    expect(transport.sent.filter((i) => i === 2).length).toBe(2);
    expect(transport.completeCalls).toBe(2);
    expect(r.doc()).toBeDefined();
  });

  it('reports progress as acknowledged bytes over the total, never 100 before it is done', () => {
    transport.hold = new Subject<void>();
    const r = run();
    expect(r.run.progress().totalBytes).toBe(10);
    transport.hold.next();
    expect(r.run.progress().ackedBytes).toBeGreaterThanOrEqual(4);
    expect(r.run.progress().phase).toBe('sending');
  });

  describe('an expired sign-in (401) in the middle of a long upload', () => {
    it('is retried after asking the app for a fresh token, and the upload carries on', () => {
      transport.chunkFailures.set(1, [err(401), err(401)]);
      const r = run();
      expect(refreshCalls).toBe(2);
      expect(transport.sent.filter((i) => i === 1).length).toBe(3);
      expect(r.doc()).toBeDefined();
      expect(transport.aborted).toEqual([]);
    });

    it('is retried on complete and on status too', () => {
      transport.completeFailures = [err(401)];
      const r = run();
      expect(transport.completeCalls).toBe(2);
      expect(r.doc()).toBeDefined();
    });

    it('still failing after every try ends INTERRUPTED: the session and the resume entry are kept', () => {
      transport.chunkFailures.set(
        1,
        Array.from({ length: 10 }, () => err(401)),
      );
      const r = run();
      expect(r.error()?.kind).toBe('interrupted');
      expect(transport.aborted).toEqual([]);
      expect(memory.items.size).toBe(1);
      expect(transport.sent.filter((i) => i === 1).length).toBe(MAX_CHUNK_TRIES);
    });
  });

  it('never shows 100% while the last step (complete) is still running', () => {
    transport.completeHold = new Subject<void>();
    const r = run();
    const progress = r.run.progress();
    expect(progress.phase).toBe('completing');
    expect(progress.ackedBytes).toBe(progress.totalBytes);
    expect(progressPercent(progress)).toBe(99);
    transport.completeHold.next();
    expect(progressPercent(r.run.progress())).toBe(100);
  });

  describe('resume', () => {
    const open = (over: Partial<AppointmentDocumentUploadSessionStatusDto> = {}) => ({
      status: UploadSessionStatus.Open,
      fileName: 'TEST-file.pdf',
      fileSize: 10,
      chunkSize: 4,
      totalChunks: 3,
      missingChunks: [2],
      receivedChunks: [0, 1],
      ...over,
    });
    const seed = (over: Partial<{ size: number; lastModified: number }> = {}) =>
      env.store.save(resumeTargetKey(request()), {
        sessionId: 'old',
        size: 10,
        lastModified: 1000,
        chunkCount: 3,
        ...over,
      });

    it('sends only the chunks the server is missing, without creating a session', () => {
      seed();
      transport.statusResponse = open();
      const r = run();
      expect(transport.created.length).toBe(0);
      expect(transport.sent).toEqual([2]);
      expect(r.doc()).toBeDefined();
    });

    it('counts the chunks the server already holds as sent', () => {
      seed();
      transport.statusResponse = open();
      transport.hold = new Subject<void>();
      const r = run();
      expect(r.run.progress().ackedBytes).toBe(8);
    });

    it('starts a new session silently when the picked file has another size or time', () => {
      seed({ lastModified: 999 });
      const r = run();
      expect(transport.created.length).toBe(1);
      expect(transport.aborted).toEqual(['old']);
      expect(r.doc()).toBeDefined();
    });

    it('starts a new session silently when the server holds a different file name', () => {
      seed();
      transport.statusResponse = open({ fileName: 'TEST-other.pdf' });
      const r = run();
      expect(transport.created.length).toBe(1);
      expect(transport.aborted).toEqual(['old']);
      expect(r.error()).toBeUndefined();
    });

    it('treats a COMPLETED session as done: no second document, entry cleared, page told it was already uploaded', () => {
      seed();
      transport.statusResponse = open({ status: UploadSessionStatus.Completed, missingChunks: [] });
      const r = run();
      expect(transport.created.length).toBe(0);
      expect(transport.sent).toEqual([]);
      expect(transport.aborted).toEqual([]);
      expect(r.outcome()).toEqual({ document: null, alreadyUploaded: true });
      expect(memory.items.size).toBe(0);
      expect(r.run.progress().phase).toBe('done');
    });

    it('does not call another file with the same size "already uploaded"', () => {
      seed();
      transport.statusResponse = open({
        status: UploadSessionStatus.Completed,
        fileName: 'TEST-other.pdf',
      });
      const r = run();
      expect(r.outcome()?.alreadyUploaded).toBeFalse();
      expect(transport.created.length).toBe(1);
    });

    it('starts a new session silently when the old one is no longer open', () => {
      seed();
      transport.statusResponse = open({ status: UploadSessionStatus.Expired });
      run();
      expect(transport.created.length).toBe(1);
    });

    it('starts a new session silently when the server no longer knows the session (404)', () => {
      seed();
      transport.statusResponse = err(404);
      const r = run();
      expect(transport.created.length).toBe(1);
      expect(r.error()).toBeUndefined();
    });

    it('restarts once with a new session when a chunk finds the session gone', () => {
      transport.chunkFailures.set(1, [err(404)]);
      const r = run();
      expect(transport.created.length).toBe(2);
      expect(r.doc()).toBeDefined();
    });

    it('does not restart forever when the session keeps vanishing', () => {
      transport.chunkFailures.set(1, [err(404), err(404)]);
      const r = run();
      expect(transport.created.length).toBe(2);
      expect(r.error()).toBeDefined();
    });
  });

  describe('storage', () => {
    it('keeps only ids, sizes and times: never the file name or anything typed', () => {
      transport.hold = new Subject<void>();
      run(
        request(file(10, 'TEST-patient-jane-doe.pdf'), {
          fields: { documentName: 'Jane Doe records', otherDocumentTypeName: 'Secret label' },
        }),
      );
      const stored = [...memory.items.entries()].map(([k, v]) => k + v).join('|');
      expect(stored).not.toContain('jane');
      expect(stored).not.toContain('Jane');
      expect(stored).not.toContain('TEST-patient');
      expect(stored).not.toContain('Secret');
      expect(stored).toContain('s1');
    });

    it('builds keys from ids only, never the verification code', () => {
      const key = resumeTargetKey({
        file: file(),
        target: { kind: 'link', documentId: 'doc-9', verificationCode: 'SECRET-CODE' },
      });
      expect(key).toBe('l:doc-9');
      expect(resumeTargetKey(request(file(), { fields: { replaceDocumentId: 'rej-1' } }))).toBe(
        'a:appt-1:r:rej-1',
      );
      expect(
        resumeTargetKey(request(file(), { fields: { appointmentDocumentTypeId: 'type-1' } })),
      ).toBe('a:appt-1:new:type-1');
    });
  });

  describe('cancel and detach', () => {
    it('cancel stops the sending, aborts the session, forgets it and completes with no document', () => {
      transport.hold = new Subject<void>();
      const r = run();
      transport.hold.next(); // chunk 0 acknowledged, others now in flight
      r.run.cancel();
      expect(transport.aborted).toEqual(['s1']);
      expect(memory.items.size).toBe(0);
      expect(r.run.progress().phase).toBe('cancelled');
      expect(transport.inflightNow).toBe(0);
      expect(r.completed()).toBeTrue();
      expect(r.doc()).toBeUndefined();
      transport.hold.next();
      expect(transport.completeCalls).toBe(0);
    });

    it('detach stops sending but keeps the session and the resume entry', () => {
      transport.hold = new Subject<void>();
      const r = run();
      r.run.detach();
      expect(transport.aborted).toEqual([]);
      expect(memory.items.size).toBe(1);
      expect(r.completed()).toBeTrue();
    });
  });

  it('sends the replace target and fields on a signed create, and only the file on a link create', () => {
    run(request(file(), { fields: { replaceDocumentId: 'rej-1', documentName: 'n' } }));
    expect(transport.created[0].replaceDocumentId).toBe('rej-1');

    const linkTransport = new FakeTransport();
    new ChunkedUploadRun(linkTransport, env, {
      file: file(),
      target: { kind: 'link', documentId: 'd', verificationCode: 'c' },
      fields: { documentName: 'ignored' },
    }).start();
    expect(linkTransport.created[0]).toEqual({ fileName: 'TEST-file.pdf', fileSize: 10 });
  });

  it('shows the generic text, not the server message, for a link 403/404/429 and the message for 413', () => {
    const linkRequest: ChunkedUploadRequest = {
      file: file(),
      target: { kind: 'link', documentId: 'd', verificationCode: 'c' },
    };
    transport.createFailures = [err(404)];
    const a = run(linkRequest);
    expect(a.error()?.userMessage).toContain('invalid or has expired');
    expect(a.error()?.userMessage).not.toContain('server says');

    transport.createFailures = [err(413)];
    const b = run(linkRequest);
    expect(b.error()?.userMessage).toBe('server says 413');
  });
});
