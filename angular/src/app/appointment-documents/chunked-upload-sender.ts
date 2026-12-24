import { Observable, concat, from } from 'rxjs';
import { concatMap, endWith, ignoreElements, mergeMap, tap, toArray } from 'rxjs/operators';
import { CHUNK_CONCURRENCY, SessionInfo, UploadEnv, readChunk } from './chunked-upload-core';
import { ProgressTracker } from './chunked-upload-progress-tracker';
import { retrying } from './chunked-upload-retrying';
import { UploadTransport } from './chunked-upload.models';

/** Sends the missing chunks of a session: chunk 0 alone first, then four at a time, each with its own retries. */
export class ChunkSender {
  constructor(
    private readonly transport: UploadTransport,
    private readonly env: UploadEnv,
    private readonly file: File,
    private readonly tracker: ProgressTracker,
  ) {}

  sendAll(info: SessionInfo): Observable<unknown> {
    this.tracker.setPhase('sending', null);
    const missing = [...info.missing].sort((a, b) => a - b);
    // Chunk 0 goes alone first: the server type-checks the file on it, so a wrong type is refused before
    // three more chunks are on the wire.
    const first = missing.filter((i) => i === 0);
    const rest = missing.filter((i) => i !== 0);
    return concat(
      from(first).pipe(concatMap((i) => this.sendChunk(info, i))),
      from(rest).pipe(mergeMap((i) => this.sendChunk(info, i), CHUNK_CONCURRENCY)),
    ).pipe(toArray());
  }

  private sendChunk(info: SessionInfo, index: number): Observable<number> {
    const body = readChunk(this.file, index, info.chunkSize);
    return retrying(this.env, this.tracker, () =>
      this.transport.sendChunk(info.sessionId, index, body).pipe(
        tap({
          next: (loaded) => this.tracker.setInflight(index, Math.min(loaded, body.size)),
          error: () => this.tracker.setInflight(index, 0),
        }),
      ),
    ).pipe(
      ignoreElements(),
      endWith(index),
      tap(() => this.tracker.chunkAcknowledged(index, body.size)),
    );
  }
}
