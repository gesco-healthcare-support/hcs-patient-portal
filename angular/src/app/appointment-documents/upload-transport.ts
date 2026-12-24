import { Rest, RestService } from '@abp/ng.core';
import { HttpEvent, HttpEventType } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, filter, map } from 'rxjs';
import { DocumentUploadSessionsService } from '../proxy/appointment-documents/document-upload-sessions.service';
import { PublicDocumentUploadSessionsService } from '../proxy/appointment-documents/public-document-upload-sessions.service';
import { UploadTarget, UploadTransport } from './chunked-upload.models';

/**
 * Own the error UX: the uploader turns every failure into one plain message, and the emailed-link page has no
 * app shell to host ABP's global error modal.
 */
const QUIET: Partial<Rest.Config> = { skipHandleError: true };

/** The chunk PUT path under the target's routes (the generated proxy cannot carry a raw body). */
function chunkUrl(target: UploadTarget, sessionId: string, index: number): string {
  return target.kind === 'signed'
    ? `/api/app/appointments/${target.appointmentId}/document-uploads/${sessionId}/chunks/${index}`
    : `/api/public/appointment-documents/${target.documentId}/upload-by-code/${target.verificationCode}/sessions/${sessionId}/chunks/${index}`;
}

/**
 * The real network side of a chunked upload. Session create, status, complete and abort go through the
 * generated proxy services; only the chunk PUT is written by hand, because it is a raw octet-stream body with
 * upload progress.
 */
@Injectable({ providedIn: 'root' })
export class UploadTransportFactory {
  private readonly signed = inject(DocumentUploadSessionsService);
  private readonly link = inject(PublicDocumentUploadSessionsService);
  private readonly rest = inject(RestService);

  forTarget(target: UploadTarget): UploadTransport {
    const sendChunk = (sessionId: string, index: number, body: Blob): Observable<number> =>
      this.rest
        .request<Blob, HttpEvent<unknown>>(
          {
            method: 'PUT',
            url: chunkUrl(target, sessionId, index),
            body,
            headers: { 'Content-Type': 'application/octet-stream' },
            reportProgress: true,
          },
          { ...QUIET, observe: 'events' as unknown as Rest.Observe },
        )
        .pipe(
          filter(
            (event) =>
              event.type === HttpEventType.UploadProgress || event.type === HttpEventType.Response,
          ),
          map((event) =>
            event.type === HttpEventType.UploadProgress ? (event.loaded ?? 0) : body.size,
          ),
        );

    if (target.kind === 'signed') {
      const id = target.appointmentId;
      return {
        create: (input) => this.signed.create(id, input, QUIET),
        status: (sessionId) => this.signed.get(id, sessionId, QUIET),
        sendChunk,
        complete: (sessionId) => this.signed.complete(id, sessionId, QUIET),
        abort: (sessionId) => this.signed.abort(id, sessionId, QUIET),
      };
    }
    const { documentId, verificationCode } = target;
    return {
      create: (input) => this.link.create(documentId, verificationCode, input, QUIET),
      status: (sessionId) => this.link.get(documentId, verificationCode, sessionId, QUIET),
      sendChunk,
      complete: (sessionId) => this.link.complete(documentId, verificationCode, sessionId, QUIET),
      abort: (sessionId) => this.link.abort(documentId, verificationCode, sessionId, QUIET),
    };
  }
}
