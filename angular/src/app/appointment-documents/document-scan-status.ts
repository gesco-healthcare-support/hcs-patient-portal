import { DocumentStatus } from '../proxy/appointment-documents/document-status.enum';

/**
 * 2026-12-17 (large uploads, release 1): every upload is now held and virus-checked in the
 * background before it is stored. That adds three statuses the panels must understand:
 *
 * - Scanning: the file arrived and is waiting for, or going through, its check.
 * - Quarantined: the check blocked it (a virus, or a file too complex to check).
 * - UploadLost: the held file disappeared before its check (very rare). Upload it again.
 *
 * None of the three has a file anyone can open: the server refuses download, approve and
 * reject on them with a 409 that says why, so the panels hide those buttons rather than offer
 * a click that can only fail. Quarantined and UploadLost rows can be replaced in place, exactly
 * like a rejected one.
 *
 * The server stays the authority on all of this; these helpers only decide what to SHOW.
 */

/** Statuses whose file cannot be opened or reviewed yet, or at all. */
const NOT_CLEARED: ReadonlySet<DocumentStatus | undefined> = new Set([
  DocumentStatus.Scanning,
  DocumentStatus.Quarantined,
  DocumentStatus.UploadLost,
]);

/** True while the upload waits for its virus check: the panels refresh until it ends. */
export function isBeingChecked(status: DocumentStatus | undefined): boolean {
  return status === DocumentStatus.Scanning;
}

/** True when the file has not cleared its virus check (waiting, blocked or lost). */
export function isNotCleared(status: DocumentStatus | undefined): boolean {
  return NOT_CLEARED.has(status);
}

/** True when the row can take a replacement file in place. */
export function canBeReplaced(status: DocumentStatus | undefined): boolean {
  return (
    status === DocumentStatus.Rejected ||
    status === DocumentStatus.Quarantined ||
    status === DocumentStatus.UploadLost
  );
}

/** The badge text for the three check statuses, or null for every other status. */
export function scanStatusLabel(status: DocumentStatus | undefined): string | null {
  switch (status) {
    case DocumentStatus.Scanning:
      return 'Checking for viruses';
    case DocumentStatus.Quarantined:
      return 'Blocked';
    case DocumentStatus.UploadLost:
      return 'Upload lost';
    default:
      return null;
  }
}

/** The badge colour for the three check statuses, or null for every other status. */
export function scanStatusBadgeClass(status: DocumentStatus | undefined): string | null {
  switch (status) {
    case DocumentStatus.Scanning:
      return 'bg-warning text-dark';
    case DocumentStatus.Quarantined:
    case DocumentStatus.UploadLost:
      return 'bg-danger';
    default:
      return null;
  }
}

/** One line telling the reader what happens next, or null when nothing needs saying. */
export function scanStatusNote(status: DocumentStatus | undefined): string | null {
  switch (status) {
    case DocumentStatus.Scanning:
      return 'We are checking this file for viruses. It is usually ready within a minute; very large files take a few minutes.';
    case DocumentStatus.Quarantined:
      return 'Our virus check blocked this file, so nobody can open it. Upload a replacement. If the file is very large or complex, split it into smaller files.';
    case DocumentStatus.UploadLost:
      return 'This upload did not finish on our side. Please upload the file again.';
    default:
      return null;
  }
}
