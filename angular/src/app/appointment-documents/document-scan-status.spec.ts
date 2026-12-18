import { DocumentStatus } from '../proxy/appointment-documents/document-status.enum';
import {
  canBeReplaced,
  isBeingChecked,
  isNotCleared,
  scanStatusBadgeClass,
  scanStatusLabel,
  scanStatusNote,
} from './document-scan-status';

/**
 * 2026-12-17: what the panels show for the three virus-check statuses. Every status is walked so
 * a new one cannot silently fall into the wrong group: the server refuses download, approve and
 * reject on a file that has not cleared its check, so offering those buttons would only produce
 * a refusal.
 */
describe('document scan status helpers', () => {
  const all = [
    DocumentStatus.Uploaded,
    DocumentStatus.Accepted,
    DocumentStatus.Rejected,
    DocumentStatus.Pending,
    DocumentStatus.Scanning,
    DocumentStatus.Quarantined,
    DocumentStatus.UploadLost,
  ];
  const check = [DocumentStatus.Scanning, DocumentStatus.Quarantined, DocumentStatus.UploadLost];

  it('treats exactly the three check statuses as not cleared', () => {
    for (const s of all) {
      expect(isNotCleared(s)).withContext(DocumentStatus[s]).toBe(check.includes(s));
    }
    expect(isNotCleared(undefined)).toBeFalse();
  });

  it('only Scanning is still being checked', () => {
    expect(all.filter((s) => isBeingChecked(s))).toEqual([DocumentStatus.Scanning]);
  });

  it('a rejected, blocked or lost file can be replaced in place, nothing else', () => {
    expect(all.filter((s) => canBeReplaced(s))).toEqual([
      DocumentStatus.Rejected,
      DocumentStatus.Quarantined,
      DocumentStatus.UploadLost,
    ]);
  });

  it('labels and colours the three check statuses and leaves the others to the panel', () => {
    expect(scanStatusLabel(DocumentStatus.Scanning)).toBe('Checking for viruses');
    expect(scanStatusLabel(DocumentStatus.Quarantined)).toBe('Blocked');
    expect(scanStatusLabel(DocumentStatus.UploadLost)).toBe('Upload lost');
    expect(scanStatusBadgeClass(DocumentStatus.Scanning)).toBe('bg-warning text-dark');
    expect(scanStatusBadgeClass(DocumentStatus.Quarantined)).toBe('bg-danger');
    expect(scanStatusBadgeClass(DocumentStatus.UploadLost)).toBe('bg-danger');
    for (const s of all.filter((x) => !check.includes(x))) {
      expect(scanStatusLabel(s)).withContext(DocumentStatus[s]).toBeNull();
      expect(scanStatusBadgeClass(s)).withContext(DocumentStatus[s]).toBeNull();
      expect(scanStatusNote(s)).withContext(DocumentStatus[s]).toBeNull();
    }
  });

  it('every check status tells the reader what happens next', () => {
    expect(scanStatusNote(DocumentStatus.Scanning)).toContain('checking this file for viruses');
    expect(scanStatusNote(DocumentStatus.Quarantined)).toContain('Upload a replacement');
    expect(scanStatusNote(DocumentStatus.Quarantined)).toContain('split it into smaller files');
    expect(scanStatusNote(DocumentStatus.UploadLost)).toContain('upload the file again');
  });
});
