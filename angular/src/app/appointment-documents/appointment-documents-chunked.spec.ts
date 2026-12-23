import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { PermissionService, RestService } from '@abp/ng.core';
import { ToasterService } from '@abp/ng.theme.shared';
import { Subject, of } from 'rxjs';
import { AppointmentDocumentService } from '../proxy/appointment-documents/appointment-document.service';
import { DocumentStatus } from '../proxy/appointment-documents/document-status.enum';
import type { AppointmentDocumentDto } from '../proxy/appointment-documents/models';
import { AppointmentDocumentsComponent } from './appointment-documents.component';
import { ChunkedUploader } from './chunked-uploader';
import {
  ChunkedUploadError,
  ChunkedUploadHandle,
  ChunkedUploadRequest,
  UploadOutcomeLike,
  UploadProgress,
} from './chunked-upload.models';
import {
  LargeUploadSettings,
  chooseUploadRoute,
  uploadLimitBytes,
} from './document-upload-routing';
import { UploadPolicyService } from './upload-policy.service';

const MiB = 1024 * 1024;

/**
 * The documents panel and large files (release 2): a file over 10 MB goes in chunks ONLY when the office has
 * switched large files on; everything else keeps today's single request, byte for byte. Synthetic names only.
 */
describe('AppointmentDocumentsComponent large uploads', () => {
  let toaster: { success: jasmine.Spy; error: jasmine.Spy };
  let rest: { request: jasmine.Spy };
  let uploader: { start: jasmine.Spy };
  let started: ChunkedUploadRequest[];
  let result: Subject<UploadOutcomeLike>;
  let handle: ChunkedUploadHandle & { cancel: jasmine.Spy; detach: jasmine.Spy };
  let settings: LargeUploadSettings;
  let changed: number;

  function create() {
    changed = 0;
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
    uploader = {
      start: jasmine.createSpy('start').and.callFake((r: ChunkedUploadRequest) => {
        started.push(r);
        return handle;
      }),
    };
    toaster = { success: jasmine.createSpy('success'), error: jasmine.createSpy('error') };
    rest = { request: jasmine.createSpy('request').and.returnValue(of({})) };
    TestBed.configureTestingModule({
      imports: [AppointmentDocumentsComponent],
      providers: [
        {
          provide: AppointmentDocumentService,
          useValue: {
            getList: () => of([]),
            getMissingRequiredDocuments: () => of(null),
          },
        },
        { provide: ToasterService, useValue: toaster },
        { provide: PermissionService, useValue: { getGrantedPolicy: () => true } },
        { provide: RestService, useValue: rest },
        { provide: ChunkedUploader, useValue: uploader },
        {
          provide: UploadPolicyService,
          useValue: {
            choose: (size: number) => chooseUploadRoute(size, settings),
            limitBytes: () => uploadLimitBytes(settings),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(AppointmentDocumentsComponent);
    const c = fixture.componentInstance;
    c.appointmentId = 'appt-1';
    c.documentsChanged.subscribe(() => (changed += 1));
    return { fixture, c };
  }

  const file = (bytes: number, name = 'TEST-file.pdf') => {
    const f = new File(['x'], name, { lastModified: 5 });
    Object.defineProperty(f, 'size', { value: bytes });
    return f;
  };
  const on = (maxMegabytes = '512'): LargeUploadSettings => ({ enabled: 'true', maxMegabytes });
  const doc = (over: Partial<AppointmentDocumentDto> = {}): AppointmentDocumentDto =>
    ({
      id: 'doc-1',
      documentName: 'Intake form',
      status: DocumentStatus.Rejected,
      ...over,
    }) as AppointmentDocumentDto;

  beforeEach(() => {
    settings = { enabled: undefined, maxMegabytes: undefined };
  });
  afterEach(() => TestBed.resetTestingModule());

  describe('a new upload', () => {
    it('keeps a small file on the single request even when large files are on', () => {
      settings = on();
      const { c } = create();
      c.selectedFile = file(5 * MiB);
      c.upload();
      expect(uploader.start).not.toHaveBeenCalled();
      expect(rest.request).toHaveBeenCalledTimes(1);
      expect(rest.request.calls.mostRecent().args[0].url).toBe(
        '/api/app/appointments/appt-1/documents',
      );
    });

    it("refuses a file over 10 MB with today's words when large files are off, and sends nothing", () => {
      const { c } = create();
      c.selectedFile = file(11 * MiB);
      c.upload();
      expect(toaster.error).toHaveBeenCalledWith('File exceeds the 10 MB upload cap.');
      expect(uploader.start).not.toHaveBeenCalled();
      expect(rest.request).not.toHaveBeenCalled();
    });

    it('sends a file over 10 MB in chunks when large files are on, with the form fields', () => {
      settings = on();
      const { c } = create();
      c.selectedFile = file(500 * MiB);
      c.documentName = 'Records';
      c.selectedDocumentTypeId = 'type-1';
      c.upload();
      expect(rest.request).not.toHaveBeenCalled();
      expect(started.length).toBe(1);
      expect(started[0].target).toEqual({ kind: 'signed', appointmentId: 'appt-1' });
      expect(started[0].fields).toEqual({
        documentName: 'Records',
        appointmentDocumentTypeId: 'type-1',
        otherDocumentTypeName: null,
      });
      expect(c.isUploading).toBeTrue();
    });

    it('sends the typed "Other" label, not a type id', () => {
      settings = on();
      const { c } = create();
      c.selectedFile = file(50 * MiB);
      c.selectedDocumentTypeId = c.OTHER_TYPE_VALUE;
      c.otherDocumentTypeName = 'Imaging';
      c.upload();
      expect(started[0].fields?.otherDocumentTypeName).toBe('Imaging');
      expect(started[0].fields?.appointmentDocumentTypeId).toBeNull();
    });

    it('refuses a file over the office limit with the limit in the words', () => {
      settings = on('500');
      const { c } = create();
      c.selectedFile = file(501 * MiB);
      c.upload();
      expect(toaster.error).toHaveBeenCalledWith('File exceeds the 500 MB upload limit.');
      expect(uploader.start).not.toHaveBeenCalled();
    });

    it('treats a finished chunked upload like a finished single one', () => {
      settings = on();
      const { c } = create();
      let provided = 0;
      c.documentProvided.subscribe(() => provided++);
      c.selectedFile = file(50 * MiB);
      c.upload();
      result.next({ document: doc(), alreadyUploaded: false });
      result.complete();
      expect(toaster.success).toHaveBeenCalledWith(
        'Document uploaded. We are checking it for viruses; it will be ready shortly.',
      );
      expect(c.selectedFile).toBeNull();
      expect(c.isUploading).toBeFalse();
      expect(c.chunkedHandle).toBeNull();
      expect(changed).toBe(1);
      expect(provided).toBe(1);
    });

    it('says so when the file had already been uploaded', () => {
      settings = on();
      const { c } = create();
      c.selectedFile = file(50 * MiB);
      c.upload();
      result.next({ document: null, alreadyUploaded: true });
      result.complete();
      expect(toaster.success).toHaveBeenCalledWith('This file was already uploaded.');
      expect(changed).toBe(1);
    });

    it('shows the plain message on failure and keeps the file so Upload again resumes', () => {
      settings = on();
      const { c } = create();
      const picked = file(50 * MiB);
      c.selectedFile = picked;
      c.upload();
      result.error(new ChunkedUploadError('The upload was interrupted.', 'interrupted', 0));
      expect(toaster.error).toHaveBeenCalledWith('The upload was interrupted.');
      expect(c.selectedFile).toBe(picked);
      expect(c.isUploading).toBeFalse();
    });

    it('shows the progress bar with Cancel, and Cancel stops the upload', () => {
      settings = on();
      const { fixture, c } = create();
      c.selectedFile = file(50 * MiB);
      c.upload();
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;
      expect(el.querySelector('app-chunked-upload-progress')).not.toBeNull();
      const cancel = Array.from(el.querySelectorAll('app-chunked-upload-progress button')).find(
        (b) => b.textContent?.includes('Cancel'),
      ) as HTMLButtonElement;
      cancel.click();
      expect(handle.cancel).toHaveBeenCalled();
      fixture.detectChanges();
      expect(c.isUploading).toBeFalse();
      expect(el.querySelector('app-chunked-upload-progress')).toBeNull();
    });

    it('leaving the page keeps the session (detach, not cancel)', () => {
      settings = on();
      const { fixture, c } = create();
      c.selectedFile = file(50 * MiB);
      c.upload();
      fixture.destroy();
      expect(handle.detach).toHaveBeenCalled();
      expect(handle.cancel).not.toHaveBeenCalled();
    });
  });

  describe('replacing a rejected document', () => {
    it('keeps a small replacement on the single request', () => {
      settings = on();
      const { c } = create();
      c.replace(doc(), file(5 * MiB));
      expect(uploader.start).not.toHaveBeenCalled();
      expect(rest.request.calls.mostRecent().args[0].url).toBe(
        '/api/app/appointments/appt-1/documents/doc-1/replace',
      );
    });

    it('sends a large replacement in chunks, naming the document being replaced', () => {
      settings = on();
      const { c } = create();
      c.replace(doc(), file(50 * MiB));
      expect(rest.request).not.toHaveBeenCalled();
      expect(started[0].fields).toEqual({ replaceDocumentId: 'doc-1' });
      expect(c.replacingDoc?.id).toBe('doc-1');
      result.next({ document: doc(), alreadyUploaded: false });
      result.complete();
      expect(toaster.success).toHaveBeenCalledWith(
        'Replacement uploaded. We are checking it for viruses; it will be ready shortly.',
      );
      expect(c.replacingDoc).toBeNull();
      expect(changed).toBe(1);
    });

    it("refuses a large replacement with today's words when large files are off", () => {
      const { c } = create();
      c.replace(doc(), file(50 * MiB));
      expect(toaster.error).toHaveBeenCalledWith('File exceeds the 10 MB upload cap.');
      expect(c.replacingDoc).toBeNull();
    });
  });

  describe('the size hint', () => {
    it('is shown only when large files are on', () => {
      const off = create();
      off.fixture.detectChanges();
      expect(
        (off.fixture.nativeElement as HTMLElement).querySelector(
          '[data-testid="large-file-limit"]',
        ),
      ).toBeNull();
      TestBed.resetTestingModule();

      settings = on();
      const onOne = create();
      onOne.fixture.detectChanges();
      expect(
        (onOne.fixture.nativeElement as HTMLElement).querySelector(
          '[data-testid="large-file-limit"]',
        )?.textContent,
      ).toContain('512 MB');
    });
  });
});
