import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute } from '@angular/router';
import { RestService } from '@abp/ng.core';
import { Subject, of } from 'rxjs';
import { ChunkedUploader } from '../appointment-documents/chunked-uploader';
import {
  ChunkedUploadError,
  ChunkedUploadHandle,
  ChunkedUploadRequest,
  UploadOutcomeLike,
  UploadProgress,
} from '../appointment-documents/chunked-upload.models';
import {
  LargeUploadSettings,
  chooseUploadRoute,
  uploadLimitBytes,
} from '../appointment-documents/document-upload-routing';
import { UploadPolicyService } from '../appointment-documents/upload-policy.service';
import { PublicDocumentUploadComponent } from './public-document-upload.component';

const MiB = 1024 * 1024;

/**
 * The emailed-link page and large files (release 2). Same rule as the documents panel: chunked only when the
 * office switched large files on AND the file is over 10 MB; otherwise today's single request. This page is
 * anonymous, so it keeps its status-driven messages. Synthetic data only.
 */
describe('PublicDocumentUploadComponent large uploads', () => {
  let request: jasmine.Spy;
  let started: ChunkedUploadRequest[];
  let result: Subject<UploadOutcomeLike>;
  let handle: ChunkedUploadHandle & { cancel: jasmine.Spy; detach: jasmine.Spy };
  let settings: LargeUploadSettings;

  function configure() {
    started = [];
    result = new Subject<UploadOutcomeLike>();
    handle = {
      progress: signal<UploadProgress>({
        phase: 'sending',
        ackedBytes: 0,
        totalBytes: 1,
        message: null,
      }),
      result$: result,
      cancel: jasmine.createSpy('cancel').and.callFake(() => result.complete()),
      detach: jasmine.createSpy('detach'),
    };
    request = jasmine.createSpy('request').and.returnValue(of(undefined));
    TestBed.configureTestingModule({
      imports: [PublicDocumentUploadComponent],
      providers: [
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              paramMap: {
                get: (key: string) =>
                  key === 'id' ? 'doc-1' : key === 'verificationCode' ? 'code-1' : null,
              },
            },
          },
        },
        { provide: RestService, useValue: { request } },
        {
          provide: ChunkedUploader,
          useValue: {
            start: (r: ChunkedUploadRequest) => {
              started.push(r);
              return handle;
            },
          },
        },
        {
          provide: UploadPolicyService,
          useValue: {
            choose: (size: number) => chooseUploadRoute(size, settings),
            limitBytes: () => uploadLimitBytes(settings),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(PublicDocumentUploadComponent);
    return { fixture, cmp: fixture.componentInstance };
  }

  const pick = (cmp: PublicDocumentUploadComponent, bytes: number) => {
    const f = new File(['x'], 'TEST-file.pdf');
    Object.defineProperty(f, 'size', { value: bytes });
    cmp.selectedFile = f;
  };

  beforeEach(() => {
    settings = { enabled: undefined, maxMegabytes: undefined };
  });
  afterEach(() => TestBed.resetTestingModule());

  it("keeps today's words and the single request while large files are off", () => {
    const { cmp, fixture } = configure();
    expect(cmp.limitText).toBe('10 MB');
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('up to 10 MB');
    pick(cmp, 11 * MiB);
    cmp.upload();
    expect(cmp.errorMessage).toBe('File exceeds the 10 MB limit.');
    expect(started.length).toBe(0);
    expect(request).not.toHaveBeenCalled();

    pick(cmp, 5 * MiB);
    cmp.upload();
    expect(request).toHaveBeenCalledTimes(1);
    expect(request.calls.mostRecent().args[0].url).toBe(
      '/api/public/appointment-documents/doc-1/upload-by-code/code-1',
    );
  });

  it('says the office limit in the hint when large files are on', () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { fixture } = configure();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain('up to 2 GB');
  });

  it('uploads a file over 10 MB in chunks to the emailed-link routes, with no form fields', () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { cmp } = configure();
    pick(cmp, 300 * MiB);
    cmp.upload();
    expect(request).not.toHaveBeenCalled();
    expect(started[0].target).toEqual({
      kind: 'link',
      documentId: 'doc-1',
      verificationCode: 'code-1',
    });
    expect(started[0].fields).toBeUndefined();
    expect(cmp.state).toBe('uploading');
    result.next({ document: null, alreadyUploaded: false });
    result.complete();
    expect(cmp.state).toBe('success');
    expect(cmp.alreadyUploaded).toBeFalse();
  });

  it('says so when the file had already been uploaded', () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { cmp, fixture } = configure();
    pick(cmp, 300 * MiB);
    cmp.upload();
    result.next({ document: null, alreadyUploaded: true });
    result.complete();
    fixture.detectChanges();
    expect((fixture.nativeElement as HTMLElement).textContent).toContain(
      'This file was already uploaded.',
    );
  });

  it('refuses a file over the office limit with the limit in the words', () => {
    settings = { enabled: 'true', maxMegabytes: '500' };
    const { cmp } = configure();
    pick(cmp, 501 * MiB);
    cmp.upload();
    expect(cmp.errorMessage).toBe('File exceeds the 500 MB upload limit.');
    expect(started.length).toBe(0);
  });

  it("shows the uploader's plain message on failure and lets the person press Upload again", () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { cmp } = configure();
    pick(cmp, 300 * MiB);
    cmp.upload();
    result.error(new ChunkedUploadError('The upload was interrupted.', 'interrupted', 0));
    expect(cmp.state).toBe('error');
    expect(cmp.errorMessage).toBe('The upload was interrupted.');
    expect(cmp.selectedFile).not.toBeNull();
  });

  it('shows the progress bar with Cancel; Cancel goes back to the picker', () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { cmp, fixture } = configure();
    pick(cmp, 300 * MiB);
    cmp.upload();
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('app-chunked-upload-progress')).not.toBeNull();
    (el.querySelector('app-chunked-upload-progress button') as HTMLButtonElement).click();
    expect(handle.cancel).toHaveBeenCalled();
    expect(cmp.state).toBe('idle');
    fixture.detectChanges();
    expect(el.querySelector('app-chunked-upload-progress')).toBeNull();
  });

  it('leaving the page keeps the session (detach, not cancel)', () => {
    settings = { enabled: 'true', maxMegabytes: '2048' };
    const { cmp, fixture } = configure();
    pick(cmp, 300 * MiB);
    cmp.upload();
    fixture.destroy();
    expect(handle.detach).toHaveBeenCalled();
    expect(handle.cancel).not.toHaveBeenCalled();
  });

  it('words the 413 with the current limit', () => {
    settings = { enabled: 'true', maxMegabytes: '500' };
    const { cmp } = configure();
    expect(cmp.limitText).toBe('500 MB');
  });
});
