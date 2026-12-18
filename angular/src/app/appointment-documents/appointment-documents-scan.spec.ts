import { TestBed, fakeAsync, tick, discardPeriodicTasks } from '@angular/core/testing';
import { HttpClient } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { PermissionService, RestService } from '@abp/ng.core';
import { ToasterService } from '@abp/ng.theme.shared';

import {
  AppointmentDocumentsComponent,
  SCAN_POLL_INTERVAL_MS,
  SCAN_POLL_MAX_MS,
} from './appointment-documents.component';
import { AppointmentDocumentUrls } from './appointment-document-urls';
import { AppointmentDocumentService } from '../proxy/appointment-documents/appointment-document.service';
import { DocumentStatus } from '../proxy/appointment-documents/document-status.enum';
import type { AppointmentDocumentDto } from '../proxy/appointment-documents/models';

/**
 * 2026-12-17 (large uploads, release 1): every upload is held and virus-checked in the
 * background before it is stored. The panel must
 *
 * - say a file is being checked, blocked or lost, and what to do next;
 * - not offer download, approve or reject on such a file (the server refuses all three);
 * - offer "Upload replacement" on a blocked or lost file, as on a rejected one;
 * - refresh itself while a check runs, quietly, and stop when it ends or after a cap.
 *
 * All names and identifiers are synthetic.
 */
describe('AppointmentDocumentsComponent and the virus check', () => {
  let service: Record<string, jasmine.Spy>;
  let toaster: { success: jasmine.Spy; error: jasmine.Spy };
  let http: { get: jasmine.Spy };
  let granted: boolean;
  let changed: number;

  function doc(over: Partial<AppointmentDocumentDto> = {}): AppointmentDocumentDto {
    return {
      id: 'doc-1',
      documentName: 'Intake form',
      fileName: 'intake-form.pdf',
      status: DocumentStatus.Scanning,
      ...over,
    } as AppointmentDocumentDto;
  }

  function create(canAct = true) {
    granted = canAct;
    changed = 0;
    service = {
      getList: jasmine.createSpy('getList').and.returnValue(of([])),
      getMissingRequiredDocuments: jasmine
        .createSpy('getMissingRequiredDocuments')
        .and.returnValue(of(null)),
      approve: jasmine.createSpy('approve').and.returnValue(of(undefined)),
    };
    toaster = { success: jasmine.createSpy('success'), error: jasmine.createSpy('error') };
    http = { get: jasmine.createSpy('get').and.returnValue(of({ body: new Blob(['x']) })) };

    TestBed.configureTestingModule({
      imports: [AppointmentDocumentsComponent],
      providers: [
        { provide: AppointmentDocumentService, useValue: service },
        { provide: ToasterService, useValue: toaster },
        { provide: PermissionService, useValue: { getGrantedPolicy: () => granted } },
        { provide: RestService, useValue: { request: () => of([]) } },
        { provide: AppointmentDocumentUrls, useValue: { build: () => 'https://api.test/doc' } },
        { provide: HttpClient, useValue: http },
      ],
    });
    const fixture = TestBed.createComponent(AppointmentDocumentsComponent);
    const c = fixture.componentInstance;
    c.appointmentId = 'appt-1';
    c.documentsChanged.subscribe(() => (changed += 1));
    return { fixture, c };
  }

  afterEach(() => TestBed.resetTestingModule());

  describe('what a row shows', () => {
    const cases: [DocumentStatus, string, string][] = [
      [DocumentStatus.Scanning, 'Checking for viruses', 'checking this file for viruses'],
      [DocumentStatus.Quarantined, 'Blocked', 'Upload a replacement'],
      [DocumentStatus.UploadLost, 'Upload lost', 'upload the file again'],
    ];

    for (const [status, label, note] of cases) {
      it(`${DocumentStatus[status]}: says so, says what next, and offers no download or review`, () => {
        const { fixture, c } = create(true);
        c.documents = [doc({ status })];
        fixture.detectChanges();
        const el = fixture.nativeElement as HTMLElement;

        expect(el.querySelector('.badge-status')?.textContent?.trim()).toBe(label);
        expect(el.querySelector('.doc-scan-note')?.textContent).toContain(note);
        expect(el.querySelector('.download-btn')).toBeNull();
        expect(el.querySelector('button[title="Approve"]')).toBeNull();
        expect(el.querySelector('button[title="Reject"]')).toBeNull();
      });
    }

    it('a cleared file keeps its download and review buttons and no note', () => {
      const { fixture, c } = create(true);
      c.documents = [doc({ status: DocumentStatus.Uploaded })];
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;

      expect(el.querySelector('.doc-scan-note')).toBeNull();
      expect(el.querySelector('.download-btn')).not.toBeNull();
      expect(el.querySelector('button[title="Approve"]')).not.toBeNull();
      expect(el.querySelector('button[title="Reject"]')).not.toBeNull();
    });

    it('offers "Upload replacement" on a blocked or lost file, not on one still being checked', () => {
      const { fixture, c } = create(true);
      c.documents = [
        doc({ id: 'a', status: DocumentStatus.Quarantined }),
        doc({ id: 'b', status: DocumentStatus.UploadLost }),
        doc({ id: 'c', status: DocumentStatus.Scanning }),
      ];
      fixture.detectChanges();
      expect((fixture.nativeElement as HTMLElement).querySelectorAll('.replace-btn').length).toBe(
        2,
      );
    });
  });

  describe('a stale click on a file that has not cleared', () => {
    it('does not download, approve or open the reject box', () => {
      const { c } = create(true);
      const blocked = doc({ status: DocumentStatus.Quarantined });

      c.download(blocked);
      c.approve(blocked);
      c.openRejectModal(blocked);

      expect(http.get).not.toHaveBeenCalled();
      expect(service['approve']).not.toHaveBeenCalled();
      expect(c.rejectingDoc).toBeNull();
    });
  });

  describe('refreshing while a check runs', () => {
    it('refreshes quietly every interval while a file is being checked, then stops', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc()]));
      c.refresh();
      expect(service['getList']).toHaveBeenCalledTimes(1);

      tick(SCAN_POLL_INTERVAL_MS - 1);
      expect(service['getList']).toHaveBeenCalledTimes(1);
      // The poll must not blink the list: a quiet refresh leaves the loading flag alone.
      service['getList'].and.callFake(() => {
        expect(c.isLoading).toBeFalse();
        return of([doc()]);
      });
      tick(1);
      expect(service['getList']).toHaveBeenCalledTimes(2);

      // The check ends: one more refresh shows it, the parent hears about it, polling stops.
      service['getList'].and.returnValue(of([doc({ status: DocumentStatus.Uploaded })]));
      tick(SCAN_POLL_INTERVAL_MS);
      expect(service['getList']).toHaveBeenCalledTimes(3);
      expect(changed).toBe(1);

      tick(SCAN_POLL_INTERVAL_MS * 3);
      expect(service['getList']).toHaveBeenCalledTimes(3);
    }));

    it('does not poll at all when nothing is being checked', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc({ status: DocumentStatus.Accepted })]));
      c.refresh();
      tick(SCAN_POLL_INTERVAL_MS * 3);
      expect(service['getList']).toHaveBeenCalledTimes(1);
      expect(changed).toBe(0);
    }));

    it('keeps trying after a failed poll', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc()]));
      c.refresh();
      service['getList'].and.returnValue(throwError(() => new Error('offline')));
      tick(SCAN_POLL_INTERVAL_MS);
      expect(service['getList']).toHaveBeenCalledTimes(2);
      service['getList'].and.returnValue(of([doc()]));
      tick(SCAN_POLL_INTERVAL_MS);
      expect(service['getList']).toHaveBeenCalledTimes(3);
      c.ngOnDestroy();
    }));

    it('gives up after the cap, so a panel left open does not poll for ever', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc()]));
      c.refresh();
      tick(SCAN_POLL_MAX_MS + SCAN_POLL_INTERVAL_MS);
      const calls = service['getList'].calls.count();
      tick(SCAN_POLL_INTERVAL_MS * 5);
      expect(service['getList'].calls.count()).toBe(calls);
      expect(calls).toBeLessThanOrEqual(SCAN_POLL_MAX_MS / SCAN_POLL_INTERVAL_MS + 2);
      discardPeriodicTasks();
    }));

    it('stops when the panel is destroyed', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc()]));
      c.refresh();
      c.ngOnDestroy();
      tick(SCAN_POLL_INTERVAL_MS * 3);
      expect(service['getList']).toHaveBeenCalledTimes(1);
    }));

    it('starts over for a different appointment', fakeAsync(() => {
      const { c } = create();
      service['getList'].and.returnValue(of([doc()]));
      c.refresh();
      c.appointmentId = 'appt-2';
      service['getList'].and.returnValue(of([doc({ status: DocumentStatus.Accepted })]));
      c.ngOnChanges({ appointmentId: {} as never });
      tick(SCAN_POLL_INTERVAL_MS * 3);
      // One load per appointment, and the first appointment's poll was cancelled.
      expect(service['getList'].calls.allArgs()).toEqual([['appt-1'], ['appt-2']]);
    }));
  });

  it('the upload toast says the file is being checked', () => {
    const { c } = create(true);
    c.selectedFile = new File([new Uint8Array(10)], 'scan.pdf');
    c.documentName = 'Scan';
    c.upload();
    expect(toaster.success).toHaveBeenCalledWith(
      'Document uploaded. We are checking it for viruses; it will be ready shortly.',
    );
  });
});
