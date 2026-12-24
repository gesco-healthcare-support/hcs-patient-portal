import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';
import { AppointmentDocumentService } from '../proxy/appointment-documents/appointment-document.service';
import { AppointmentDocumentUrls } from './appointment-document-urls';

/**
 * Downloads an uploaded document without holding it in browser memory (large-uploads plan, PR-5a).
 *
 * The old way fetched the whole file as a Blob through HttpClient, because a plain link cannot carry
 * the bearer token. That keeps up to the whole file in memory twice (the Blob, then the object URL),
 * which does not scale to the large-file ceiling of release 2 (512 MB per office).
 *
 * Now: an authorized POST issues a one-time ticket (same permission and checks as the old GET; valid
 * 60 s, single use, bound to this user, document and office; the PHI access row is written at issue).
 * The browser then follows a plain link to the ticket route, and its own download manager streams the
 * file to disk with its own progress bar. The server answers with `Content-Disposition: attachment`,
 * so the page stays where it is.
 *
 * <para>Why a same-tab link and not a hidden iframe: the SPA's Content-Security-Policy has no
 * `frame-src` for the API origin, and a navigation is not governed by it. Why no `download`
 * attribute: it is ignored cross-origin; the server's header names the file.</para>
 *
 * <para>The ticket is never logged or stored here: it lives only in the link for the moment it is
 * followed, and the server redacts it from its own logs.</para>
 */
@Injectable({ providedIn: 'root' })
export class DocumentTicketDownloader {
  private readonly documents = inject(AppointmentDocumentService);
  private readonly urls = inject(AppointmentDocumentUrls);

  /**
   * Issues a ticket and follows it. Errors (no permission, document not downloadable, network)
   * reach the subscriber; ABP's own error dialog is skipped so the caller's toast is the only message.
   */
  download(appointmentId: string, documentId: string): Observable<void> {
    return this.documents
      .issueDownloadTicket(appointmentId, documentId, { skipHandleError: true })
      .pipe(
        map((issued) => {
          if (!issued?.ticket) {
            throw new Error('The server did not return a download ticket.');
          }
          followLink(this.urls.buildTicketDownload(issued.ticket));
        }),
      );
  }
}

function followLink(href: string): void {
  const a = document.createElement('a');
  a.href = href;
  a.rel = 'noopener noreferrer';
  a.style.display = 'none';
  document.body.appendChild(a);
  a.click();
  a.remove();
}
