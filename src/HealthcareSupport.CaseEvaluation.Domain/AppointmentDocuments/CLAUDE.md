# AppointmentDocuments -- uploaded files and generated PDF packets

Two aggregate roots, two managers. Blobs for both live in containers declared in
`BlobContainers/` (full list in the Domain layer CLAUDE.md).

## What lives here

| File | Purpose |
|---|---|
| `AppointmentDocument.cs` | Uploaded-file aggregate; `CreateQueued()` static factory |
| `AppointmentDocumentManager.cs` | Upload guard (`CreateAsync`) + queued-row factory (`CreateQueuedAsync`) + replaced-file record (`RecordReplacedFileAsync`) |
| `AppointmentDocumentVersion.cs` | Append-only record of a file an upload replaced; the only place its storage key and metadata survive |
| `AppointmentDocumentScan.cs` | One queued background virus check of an uploaded file: the new file's details until it comes back clean (2026-12-17) |
| `DocumentScanQueue.cs` | Request side: holds the file, records the check, sets the document `Scanning`, enqueues on commit, supersedes an older waiting check |
| `DocumentScanProcessor.cs` | Background side: scans, then Clean (store, apply, notify, CT re-push), Quarantined or UploadLost. Declares `DocumentScanOutcome` |
| `Jobs/ScanUploadedDocumentJob.cs` | Runs one check; no unit of work of its own (the processor opens short ones around the scan) |
| `Jobs/DocumentScanSweepJob.cs` | Every minute: hands waiting checks to a worker again; one alert per upload waiting over an hour |
| `Jobs/UploadStagingHousekeepingJob.cs` | Daily: purges quarantined files after 14 days and orphaned held files; expires chunked-upload sessions past their time and never treats the file of an open session as an orphan |
| `AppointmentDocumentUploadSession.cs` | One chunked, resumable upload in progress (release 2): declared size, received-chunk bitmap, the held file, owner (user, or the emailed link's document). Expires after 48 h idle or 7 days; a completed one remembers its document |
| `UploadSessionActivityGate.cs` | In-process (the api is one instance): no chunk write overlaps a complete, no second complete overlaps the first, and one holder at a time updates a session's bitmap |
| `UploadSessionBackPressure.cs` | The 429 limits on opening a session: open per user, link, address and office; the staged-bytes quota (declared sizes, all offices); the staging drive's free-space floor |
| `AppointmentPacket.cs` | Generated-PDF aggregate; one row per (TenantId, AppointmentId, Kind) |
| `AppointmentPacketManager.cs` | `EnsureGeneratingAsync` / `MarkGeneratedAsync` / `MarkFailedAsync` / `ReplaceGeneratedFileAsync` |
| `AppointmentPacketVersion.cs` | Append-only record of a packet file a re-render replaced; the packet counterpart of `AppointmentDocumentVersion` |
| `Jobs/GenerateAppointmentPacketJob.cs` | Hangfire async job; renders HTML via the WeasyPrint packet-renderer sidecar -> fillable PDF |
| `Handlers/PacketGenerationOnApprovedHandler.cs` | Subscribes to `AppointmentStatusChangedEto`; enqueues job on UoW commit |
| `Templates/` | Token map, context + resolver shared by the HTML renderer (the templates themselves live in the packet-renderer sidecar, not here) |
| `Pdf/WeasyPrintPacketRenderer.cs` | HTTP call to the packet-renderer sidecar (HTML -> fillable PDF); transport failures propagate for Hangfire retry |
| `IPacketAttachmentProvider.cs` | Email-side surface for the packet generator: the email session fetches attachment bytes here and reports back via `NotifySendCompletedAsync`. Also declares `PacketAttachment` (bytes, file name, content type) |
| `PacketAttachmentProvider.cs` | Default implementation. Reads the (appointment, kind) row, streams the blob, and builds the OLD-style filename `{ConfirmationNumber}_{KindName}_{ddMMyyyy_hhmmss}.pdf` |
| `JointDeclarationCutoff.cs` | Pure cutoff predicate for the JDF overdue job (Phase 14, 2026-05-04): an AME appointment with no uploaded JDF is overdue when its due date is within `SystemParameter.JointDeclarationUploadCutoffDays` of today. No DI, no IO, so it is unit-testable away from the job |
| `RequiredDocumentEvaluator.cs` | Works out which required documents are still outstanding. Declares `MissingRequiredDocument` -- one outstanding master `Document` the active package template expects, with its current state. `DocumentId` is internal; the UI shows `Name` |

## Enums (all in `Domain.Shared/AppointmentDocuments/`)

`DocumentStatus` -- `Uploaded=1 / Accepted=2 / Rejected=3 / Pending=4`. Internal-user
uploads land as Accepted; external uploads land as Uploaded pending office review; queued
rows start as Pending.

`PacketKind` -- `Patient=1 / Doctor=2 / AttorneyClaimExaminer=3`. All three are generated
for every appointment type (gate removed 2026-05-29). Doctor kind is generated and stored
but never emailed -- mirrors OLD asymmetry. The legacy file that carried the `DoctorPacket`
email-send logic was AppointmentDocumentDomain.cs, which belongs to OLD and does NOT exist in
this repository; it is written without backticks for that reason, since a backticked path here
is a claim CI verifies.

`PacketGenerationStatus` -- `Generating=1 / Generated=2 / Failed=3`. UI shows spinner /
Download button / error + Regenerate button respectively.

## Conventions

### AppointmentDocument: queued-row path

`CreateQueuedAsync` (manager) calls `AppointmentDocument.CreateQueued()` (static factory),
which sets `Status = Pending`, `VerificationCode = Guid.NewGuid()`, and placeholder
sentinels `"(pending-upload)"` for `BlobName` and `FileName`. On patient upload via
`UploadByVerificationCodeAsync`, the AppService overwrites the placeholder fields and flips
status to Uploaded. Do NOT attempt a blob fetch on any row where `Status == Pending`; the
`BlobName` is a sentinel, not a real blob key.

The `VerificationCode` lets the patient upload through an emailed link without an
authenticated session. Anonymous uploads require an explicit `_currentTenant.Change(tenantId)`
scope -- see the Domain layer CLAUDE.md blob-container section for why.

PR4: that link points at the guard-free SPA page `public/document-upload/:id/:verificationCode`
(Angular `eLayoutType.empty`, no auth guard) which POSTs to the existing `[AllowAnonymous]`
`PublicDocumentUploadController` (per-code 5/hr rate-limited). `IAccountUrlBuilder.BuildPublicDocumentUploadUrlAsync`
composes the tenant-aware link; wiring it into a request email is deferred (the future email
handler calls it). Restores the legacy "Click here to upload" flow.

### AppointmentDocument: a replaced file is kept, never deleted

Documents are kept seven years, so no upload path deletes the file it replaces. A re-upload
overwrites the document row's file fields in place, so before it does, `RecordReplacedFileAsync`
writes an `AppointmentDocumentVersion` holding the old storage key and metadata (including the
rejection reason the re-upload clears). Without that row the kept object is an orphan nobody can
find. A queued row's placeholder is not a file and is never recorded.

Since 2026-12-17 this all happens when the background virus check is clean
(`DocumentScanProcessor`), in that order and one unit of work: store the new file, THEN record the
old one, THEN reassign. A blocked or lost replacement therefore leaves no record and no row naming a
file that was never stored; the row keeps its previous file. Do not reintroduce a delete of the
replaced blob: it used to run before the commit, and a failed commit then lost both files.

The version must record the replaced file AS IT WAS, but the row shows a check status from the upload on.
So the queue saves that file's own status on the check (`AppointmentDocumentScan.ReplacedFileStatus`) and
the processor puts it back just for the version record. It is null when the row names no stored file (a
placeholder, or a first upload that never passed its check), and then no version is written.

### Replacing a rejected document (2026-10-14)

"Upload replacement" on a rejected row calls `ReplaceRejectedDocumentAsync`
(`POST api/app/appointments/{aid}/documents/{id}/replace`). It replaces the file IN PLACE, as OLD
did (parity-v2 E6), for any kind of row (ad-hoc, package, joint declaration), so the row keeps its
`SourceDocumentId` and a replaced required document counts once accepted. It goes through the same
`OverwriteUploadedFileAsync` (held for the virus check; version row at clean time), the read guard and
the status gate. `DocumentUploadGate.EnsureRejected` keeps it to Rejected rows (and, since 2026-12-17,
rows the check blocked or lost); `EnsurePackageRow` now keeps the
package path to package rows. The status gate also admits InfoRequested, because a staff send-back
can flag "documents" to ask for exactly this. Before this, the UI's only fix was a NEW upload: no
version row, the rejected row stayed Rejected, and the requirement stayed outstanding.

### Uploads are virus-checked in the background (2026-12-17)

The upload request never talks to the scanner. Instead:

- `DocumentScanQueue` writes the file to the staging store (not MinIO).
- It records an `AppointmentDocumentScan` and sets the document `Scanning`.
- `ScanUploadedDocumentJob` runs after the commit.

Outcomes:

- **Clean:**
  - the file goes into MinIO under the check's key;
  - a replacement's previous file is recorded as a version (it is never deleted);
  - the document becomes Accepted (staff) or Uploaded, as before.
  - **Only then** are `AppointmentDocumentUploadedEto` and the Case Tracker re-push sent.
- **Virus, or too complex to check:** the document becomes `Quarantined`.
- **Held file gone:** the document becomes `UploadLost`. This is decided only when the held-files folder itself can
  be read; an unreadable folder is our problem, so the check stays queued instead.

In both of those cases the uploader and the office are emailed what happened and what to do.

Rules:

- **None of `Scanning`, `Quarantined` or `UploadLost` can be downloaded, accepted or rejected**
  (`DocumentUploadGate.EnsureFileChecked`).
- The Case Tracker only ever sees `Accepted`.
- A replacement leaves the row's file fields alone until clean, so a blocked replacement never points the row at an
  unstored file.
- At most two checks run at once (named distributed-lock slots), one check never runs twice at the same moment, and
  the every-minute sweep is the retry.
- A document deleted after its clean file was stored leaves the object in storage under its own key, as every
  delete does (documents are kept seven years).
- "On file" for the Panel QME strike list and the AME joint declaration is ONE rule, `DocumentOnFile`: a file
  still being checked counts; a rejected, blocked or lost one does not.

### Which files an upload may be (2026-12-18)

The allow-list lives in the Application layer, `AppointmentDocuments/UploadFileTypes.cs`, one row per
type: PDF, JPG/JPEG, PNG, TIF/TIFF, HEIC, DOCX, XLSX, DOC and TXT. Not `.xls`, `.zip`, macro-enabled
Office files or anything else. The cap is still 10 MB (`AppointmentDocumentConsts.MaxFileSizeBytes`);
`UploadCeilingBytes` (2 GB) is declared for the later resumable upload and nothing reads it yet.

- Order of checks: the LAST dot segment of the name (so `x.pdf.exe` is an `.exe`), the size cap, the
  header must match THAT extension's row, then the row's deep check (the `.docx` / `.xlsx` package
  structure through `OoxmlContainerValidator`, the `WordDocument` stream of a `.doc` through
  `CompoundFileDirectory`, valid UTF-8 with no NUL for `.txt`).
- The content type STORED on the row is the row's, never the browser's.
- This is a TYPE check, not a malware check: a file that really starts like a PDF passes as a PDF.
  Every accepted upload is then held and scanned by clamd (above); macros in a `.doc` are decided
  there, not here.
- Every refusal is a plain-words `CaseEvaluation:AppointmentDocument.*` message in `en.json` that says
  what to do. The Angular `ALLOWED_DOCUMENT_EXTENSIONS` mirrors the list as a courtesy.

### Document-type + required-document tracking (PR2/PR3)

`AppointmentDocument` carries three nullable columns from the document-type feature:
`AppointmentDocumentTypeId` (chosen admin category), `OtherDocumentTypeName` (free-text
label when the uploader picks "Other"), and `SourceDocumentId` (the master `Document` a
queued package row was generated from; null for ad-hoc uploads).

The **missing-required-documents** read
(`AppointmentDocumentsAppService.GetMissingRequiredDocumentsAsync`) defines "required" as
the active `PackageDetail`(s) for the appointment's type (union of their active
`DocumentPackage` -> active `Document` rows). A requirement is **satisfied** only when the
appointment has an `AppointmentDocument` whose `SourceDocumentId` matches the master
Document id AND whose `Status == Accepted`; otherwise it is reported in its most-actionable
state (`RequiredDocumentState`: AwaitingReview > Rejected > NotUploaded). The pure matching
state logic lives in `RequiredDocumentEvaluator` and is unit-tested; the AppService only
fetches the inputs and wraps them in `MissingRequiredDocumentsResultDto` (required count +
missing list) so the UI can distinguish "no package", "all received", and "outstanding".
The "required docs for a type" resolution is duplicated with `PackageDocumentQueueHandler`
(flagged tech-debt: consolidate when next touched).

### AppointmentPacket: generation lifecycle

`EnsureGeneratingAsync` is idempotent: if a row already exists for
(AppointmentId, Kind) it flips it back to Generating (regenerate path). IMPORTANT: always
call `EnsureGeneratingAsync` before writing the blob so `MarkFailedAsync` has a row to
update if the render or PDF conversion throws.

Packet job enqueue must happen in `OnCompleted` of the approve UoW, not directly inside
it -- Hangfire's `IBackgroundJobManager` enqueues immediately and can dequeue before the
approve commit. `PacketGenerationOnApprovedHandler` already does this; match the pattern
for any new job-enqueue paths.

### AppointmentPacket: re-rendered after a party change, the old file kept (2026-10-21)

A Generated kind is never rendered again by a retry, a sweep or Regenerate (the T1 idempotency
skip). The ONE exception is `GenerateAppointmentPacketArgs.ReRender` with a `Kind`, which
`AppointmentPartiesAppService` queues when staff change the attorneys or the claim examiner on a live
appointment, because the attorney and claim examiner packet names them. Then the job:

- renders to a NEW key and saves it with `overrideExisting: false`, so no stored file is ever
  overwritten;
- calls `ReplaceGeneratedFileAsync`, which writes an `AppointmentPacketVersion` holding the old key
  and repoints the row. The row stays Generated on the old file until then, so the packet can be
  downloaded throughout;
- announces `PacketGeneratedEto` after the commit. The email goes once per address, so only a new
  party is mailed, with the new copy, and nobody gets the old copy first.

A permanent render failure leaves the row as it was (NOT Failed: its file is still good) and still
announces it, so a new party is not left with nothing. A renderer outage propagates for Hangfire's
retry. A patient email correction re-renders nothing.

### The patient packet's DEU questionnaire (2026-11-24)

For a Panel QME appointment (first evaluation or re-evaluation) whose patient has NO applicant attorney, the
patient packet is rendered from `patient-deu` instead of `patient`: the same 12 pages, then the DWC Employee's
Disability Questionnaire (DEU form 100). `GenerateAppointmentPacketJob.IncludesDeuForm` decides it; "represented"
is `PacketTokenContext.HasApplicantAttorney`, a live applicant-attorney link OR a typed applicant-attorney email.

- It is still ONE `PacketKind.Patient` packet: same blob path, same file name, same Case Tracker entry. Only the
  template differs.
- Its 19 pre-filled values are `Templates/DeuFormValues.cs` (the `##Deu.*##` tokens): trimmed, and `""` when
  unknown, because the template renders an empty fillable field under the field's old name for an empty value.
- Decided when the packet is generated. A packet already sent is kept as sent if an attorney is added or removed
  later (staff decision); nothing re-renders the patient packet.
- Since the same change, the packet employer tokens (every packet) come from the NEWEST live employer row, the Case
  Tracker intake's rule.

### PDF replaces DOCX (parity note)

OLD generated `.docx` reports. NEW renders HTML templates (owned by the WeasyPrint
packet-renderer sidecar) to a fillable `.pdf` before persisting; the legacy
DOCX -> Gotenberg path was removed 2026-06-10. The immutability reason: recipients
cannot edit a PDF. Report business logic (data shown, role access, column layout)
still matches OLD exactly.

### Blob containers used

- `appointment-documents` -- uploaded files.
- `appointment-packets` -- generated PDF packets.
- `anonymous-uploads` -- temporary landing zone for unauthenticated patient uploads before
  they are moved to `appointment-documents`.

## Gotchas

- `PacketGenerationStatus` enum starts at 1 to avoid the `default(int) = 0` trap
  mapping an unset enum to a valid value. Do not add a `0` member.
- `GenerateAppointmentPacketJob` catches `IOException | InvalidOperationException |
  ArgumentException | AbpDbConcurrencyException` per kind and calls `MarkFailedAsync`
  WITHOUT rethrowing, so one failing kind does not block the others. Transport failures
  from the packet-renderer sidecar are NOT caught -- they propagate and let Hangfire
  retry the whole job.
- Composite unique index `(TenantId, AppointmentId, Kind)` on `AppointmentPackets` is
  filtered; `EnsureGeneratingAsync` relies on it for safe upsert.
- `PacketGeneratedEto` publish is deferred to `UoW.OnCompleted` inside the job to avoid
  the email handler querying the packet row before `MarkGeneratedAsync` commits.

- **A chunked upload hands its held file to the same queue** (`DocumentScanQueue.StageHeldFileAsync`): the chunks are
  written into a staged file as they arrive, so complete copies nothing. Unlike `StageAsync` it does not delete the
  file when the request rolls back, because the session still owns it and the uploader can complete again.
  The switch (`Uploads.LargeFilesEnabled`, per office, default off) is read when a session is CREATED, never later.

## Related

- docs/business-domain/APPOINTMENT-LIFECYCLE.md
- docs/parity/_parity-flags.md
