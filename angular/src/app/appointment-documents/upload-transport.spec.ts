import { RestService } from '@abp/ng.core';
import { HttpEventType } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Subject } from 'rxjs';
import { DocumentUploadSessionsService } from '../proxy/appointment-documents/document-upload-sessions.service';
import { PublicDocumentUploadSessionsService } from '../proxy/appointment-documents/public-document-upload-sessions.service';
import { UploadTransportFactory } from './upload-transport';

describe('UploadTransportFactory', () => {
  let requests: { request: Record<string, unknown>; config: Record<string, unknown> }[];
  let events: Subject<unknown>;
  let factory: UploadTransportFactory;

  beforeEach(() => {
    requests = [];
    events = new Subject<unknown>();
    TestBed.configureTestingModule({
      providers: [
        {
          provide: RestService,
          useValue: {
            request: (request: Record<string, unknown>, config: Record<string, unknown>) => {
              requests.push({ request, config });
              return events;
            },
          },
        },
        { provide: DocumentUploadSessionsService, useValue: {} },
        { provide: PublicDocumentUploadSessionsService, useValue: {} },
      ],
    });
    factory = TestBed.inject(UploadTransportFactory);
  });

  it('PUTs a signed-in chunk as a raw octet-stream body to the appointment route, quietly, with progress', () => {
    const body = new Blob([new Uint8Array(4)]);
    const seen: number[] = [];
    factory
      .forTarget({ kind: 'signed', appointmentId: 'appt-1' })
      .sendChunk('s1', 2, body)
      .subscribe((n) => seen.push(n));
    const { request, config } = requests[0];
    expect(request['method']).toBe('PUT');
    expect(request['url']).toBe('/api/app/appointments/appt-1/document-uploads/s1/chunks/2');
    expect(request['body']).toBe(body);
    expect(request['headers']).toEqual({ 'Content-Type': 'application/octet-stream' });
    expect(request['reportProgress']).toBeTrue();
    expect(config['skipHandleError']).toBeTrue();
    expect(config['observe']).toBe('events');

    events.next({ type: HttpEventType.Sent });
    events.next({ type: HttpEventType.UploadProgress, loaded: 3, total: 4 });
    events.next({ type: HttpEventType.Response });
    expect(seen).toEqual([3, 4]);
  });

  it('PUTs an emailed-link chunk to the public route', () => {
    factory
      .forTarget({ kind: 'link', documentId: 'doc-1', verificationCode: 'code-1' })
      .sendChunk('s9', 0, new Blob([]))
      .subscribe();
    expect(requests[0].request['url']).toBe(
      '/api/public/appointment-documents/doc-1/upload-by-code/code-1/sessions/s9/chunks/0',
    );
  });

  it('routes the session calls through the generated proxy for the right target, quietly', () => {
    const calls: unknown[][] = [];
    const proxy =
      (name: string) =>
      (...args: unknown[]) => {
        calls.push([name, ...args]);
        return new Subject();
      };
    const signed = TestBed.inject(DocumentUploadSessionsService) as unknown as Record<
      string,
      unknown
    >;
    Object.assign(signed, {
      create: proxy('create'),
      get: proxy('get'),
      complete: proxy('complete'),
      abort: proxy('abort'),
    });

    const transport = factory.forTarget({ kind: 'signed', appointmentId: 'a1' });
    transport.create({ fileName: 'f', fileSize: 1 });
    transport.status('s1');
    transport.complete('s1');
    transport.abort('s1');
    expect(calls.map((c) => c[0])).toEqual(['create', 'get', 'complete', 'abort']);
    expect(calls[0][1]).toBe('a1');
    expect(calls[1]).toEqual(['get', 'a1', 's1', { skipHandleError: true }]);
  });
});
