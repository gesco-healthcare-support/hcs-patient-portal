using System;
using System.IO;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Handlers;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.Logging;
using Volo.Abp.BlobStoring;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.EventBus.Local;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The background half of an upload (2026-12-17, large uploads): scans one held file and decides
/// what becomes of it.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><b>Clean</b>: the file goes into storage, the document takes it over (recording the file a
///   replacement supersedes), becomes Accepted or Uploaded, and only NOW are the "document uploaded"
///   notices sent and, for an accepted file, the Case Tracker intake re-sent.</item>
///   <item><b>Virus, or too complex to check fully</b>: the document becomes Quarantined, the held file
///   moves to quarantine (kept 14 days for IT, never in storage), uploader and office are told.</item>
///   <item><b>Held file gone</b>: UploadLost, and the uploader is asked to upload again. Never a virus message.
///   Decided only when the held-files folder itself can be read.</item>
///   <item><b>Scanner unavailable, or the held-files folder unreadable</b>: nothing changes but the attempt
///   count; the sweeper tries again, and the stuck alert fires after an hour. The file is never stored
///   unscanned (fail closed) and never thrown away (no data loss).</item>
/// </list>
/// <para>At most <see cref="DocumentScanConsts.ConcurrentScanSlots"/> checks run at once, and one check
/// never runs twice at the same moment (a per-check lock), so a rerun and a sweeper pickup cannot race.</para>
/// </remarks>
public class DocumentScanProcessor : DomainService
{
    public const string SlotLockPrefix = "doc-scan-slot-";
    public const string ScanLockPrefix = "doc-scan-";

    private readonly IRepository<AppointmentDocumentScan, Guid> _scanRepository;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IRepository<Appointment, Guid> _appointmentRepository;
    private readonly AppointmentDocumentManager _documentManager;
    private readonly IUploadStagingStore _stagingStore;
    private readonly IUploadScanner _scanner;
    private readonly IBlobContainer<AppointmentDocumentsContainer> _blobContainer;
    private readonly IAbpDistributedLock _distributedLock;
    private readonly ILocalEventBus _localEventBus;
    private readonly AppointmentChangedHandler _caseTrackerRePush;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    private readonly IClock _clock;

    public DocumentScanProcessor(
        IRepository<AppointmentDocumentScan, Guid> scanRepository,
        IRepository<AppointmentDocument, Guid> documentRepository,
        IRepository<Appointment, Guid> appointmentRepository,
        AppointmentDocumentManager documentManager,
        IUploadStagingStore stagingStore,
        IUploadScanner scanner,
        IBlobContainer<AppointmentDocumentsContainer> blobContainer,
        IAbpDistributedLock distributedLock,
        ILocalEventBus localEventBus,
        AppointmentChangedHandler caseTrackerRePush,
        IUnitOfWorkManager unitOfWorkManager,
        IClock clock)
    {
        _scanRepository = scanRepository;
        _documentRepository = documentRepository;
        _appointmentRepository = appointmentRepository;
        _documentManager = documentManager;
        _stagingStore = stagingStore;
        _scanner = scanner;
        _blobContainer = blobContainer;
        _distributedLock = distributedLock;
        _localEventBus = localEventBus;
        _caseTrackerRePush = caseTrackerRePush;
        _unitOfWorkManager = unitOfWorkManager;
        _clock = clock;
    }

    /// <summary>Processes one check; returns what happened, for the job's log and the tests.</summary>
    /// <remarks>
    /// Three steps, so no database transaction stays open while a large file is scanned: a short unit
    /// of work records the attempt, the scan and the store run outside any transaction, and a second
    /// short unit of work records the verdict and sends the notices.
    /// </remarks>
    public virtual async Task<DocumentScanOutcome> ProcessAsync(Guid scanId)
    {
        await using var scanLock = await _distributedLock.TryAcquireAsync(ScanLockPrefix + scanId.ToString("N"), TimeSpan.Zero);
        if (scanLock == null)
        {
            return DocumentScanOutcome.AlreadyRunning;
        }

        await using var slot = await TryAcquireSlotAsync();
        if (slot == null)
        {
            // Every slot is busy: the check stays Queued and the sweeper picks it up within a minute.
            // A rush waits here instead of loading the scanner.
            return DocumentScanOutcome.NoFreeSlot;
        }

        var start = await StartAttemptAsync(scanId);
        if (start.Outcome != null)
        {
            return start.Outcome.Value;
        }

        var verdict = await ScanAndStoreAsync(scanId, start.StagedFileId!, start.TargetBlobName!, start.FileSize, start.PriorTimeouts);

        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var scan = await _scanRepository.GetAsync(scanId);
        var outcome = DocumentScanOutcome.ScannerUnavailable;
        if (!scan.IsFinished)
        {
            var document = await _documentRepository.FindAsync(scan.AppointmentDocumentId);
            if (verdict.TimedOut)
            {
                outcome = await RecordTimeoutAsync(scan, document);
            }
            else if (verdict.Unavailable)
            {
                outcome = DocumentScanOutcome.ScannerUnavailable;
            }
            else if (verdict.StagingUnavailable)
            {
                outcome = DocumentScanOutcome.StagingUnavailable;
            }
            else if (document == null)
            {
                outcome = await FinishDocumentGoneAsync(scan);
            }
            else if (verdict.Lost)
            {
                outcome = await FinishLostAsync(scan, document);
            }
            else if (verdict.Signature != null)
            {
                outcome = await FinishBlockedAsync(scan, document, verdict.Signature);
            }
            else
            {
                outcome = await FinishCleanAsync(scan, document, verdict.ContentSha256);
            }
        }

        await uow.CompleteAsync();
        return outcome;
    }

    /// <summary>Records the attempt in its own short unit of work; returns an outcome when there is nothing to scan.</summary>
    private async Task<(DocumentScanOutcome? Outcome, string? StagedFileId, string? TargetBlobName, long FileSize, int PriorTimeouts)> StartAttemptAsync(Guid scanId)
    {
        using var uow = _unitOfWorkManager.Begin(requiresNew: true, isTransactional: true);
        var scan = await _scanRepository.FindAsync(scanId);
        if (scan == null || scan.IsFinished)
        {
            await uow.CompleteAsync();
            return (DocumentScanOutcome.AlreadyFinished, null, null, 0, 0);
        }

        var document = await _documentRepository.FindAsync(scan.AppointmentDocumentId);
        if (document == null)
        {
            var gone = await FinishDocumentGoneAsync(scan);
            await uow.CompleteAsync();
            return (gone, null, null, 0, 0);
        }

        scan.RecordAttempt(_clock.Now);
        await _scanRepository.UpdateAsync(scan);
        await uow.CompleteAsync();
        return (null, scan.StagedFileId, scan.TargetBlobName, scan.FileSize, scan.ScanTimeouts);
    }

    /// <summary>
    /// Scans the held file and, when clean, stores it. No database work here. The stored copy is
    /// written under the check's own key, so a rerun after a crash overwrites the same bytes.
    /// </summary>
    /// <remarks>
    /// The SHA-256 of the stored bytes is taken in the same pass: a <see cref="HashingReadStream"/> sits
    /// between the held file and <see cref="PreScannedStream"/>, so the hash is of exactly what the storage
    /// client read. If that pass was not one clean read of the whole file, no hash is recorded (null, with a
    /// warning) rather than a wrong one.
    /// </remarks>
    private async Task<ScanVerdict> ScanAndStoreAsync(Guid scanId, string stagedFileId, string targetBlobName, long fileSize, int priorTimeouts)
    {
        Stream? held;
        try
        {
            held = _stagingStore.OpenRead(stagedFileId);
        }
        catch (UploadStagingUnavailableException ex)
        {
            // Our storage, not the upload: keep waiting (the stuck alert fires after an hour) rather
            // than tell every uploader to upload again.
            Logger.LogWarning(ex, "DocumentScanProcessor: the held-uploads folder cannot be read; the check stays queued and is retried.");
            return new ScanVerdict(StagingUnavailable: true);
        }

        if (held == null)
        {
            return new ScanVerdict(Lost: true);
        }

        await using (held)
        {
            UploadScanResult result;
            try
            {
                result = await _scanner.ScanAsync(held, DocumentScanConsts.ScanTimeoutFor(fileSize, priorTimeouts));
            }
            catch (UploadScanTimedOutException ex)
            {
                // clamd took the file but ran out of time: counted against the file (see RecordTimeoutAsync).
                Logger.LogWarning(ex, "DocumentScanProcessor: the scan ran out of time; the check is retried with a longer budget.");
                return new ScanVerdict(TimedOut: true);
            }
            catch (UploadScanUnavailableException ex)
            {
                Logger.LogWarning(ex, "DocumentScanProcessor: scanner unavailable; the check stays queued and is retried.");
                return new ScanVerdict(Unavailable: true);
            }

            if (!result.IsClean)
            {
                return new ScanVerdict(Signature: result.Signature);
            }

            held.Position = 0;
            var hashing = new HashingReadStream(held);
            await _blobContainer.SaveAsync(targetBlobName, new PreScannedStream(hashing), overrideExisting: true);
            var contentSha256 = hashing.TryGetHash(fileSize);
            if (contentSha256 == null)
            {
                Logger.LogWarning(
                    "DocumentScanProcessor: no content hash recorded for scan {ScanId}; the storage read was not one sequential pass over the {FileSize} expected bytes ({BytesHashed} hashed).",
                    scanId, fileSize, hashing.BytesHashed);
            }

            return new ScanVerdict(ContentSha256: contentSha256);
        }
    }

    /// <summary>
    /// A scan that clamd took but did not finish in time. The check stays queued with a longer budget next time;
    /// after <see cref="DocumentScanConsts.MaxScanTimeouts"/> of them the file is quarantined as too complex to check,
    /// with the usual problem notice, rather than tried for ever.
    /// </summary>
    private async Task<DocumentScanOutcome> RecordTimeoutAsync(AppointmentDocumentScan scan, AppointmentDocument? document)
    {
        var usedEveryAttempt = scan.RecordScanTimeout();
        await _scanRepository.UpdateAsync(scan);
        if (!usedEveryAttempt)
        {
            return DocumentScanOutcome.ScanTimedOut;
        }

        if (document == null)
        {
            return await FinishDocumentGoneAsync(scan);
        }

        return await FinishBlockedAsync(scan, document, DocumentScanConsts.ScanTimeLimitSignature);
    }

    private async Task<DocumentScanOutcome> FinishDocumentGoneAsync(AppointmentDocumentScan scan)
    {
        // Deleted while it waited. Nothing to tell anyone; just drop the held file.
        scan.MarkLost(_clock.Now);
        await _scanRepository.UpdateAsync(scan);
        DeleteHeldFileAfterCommit(scan.StagedFileId);
        return DocumentScanOutcome.DocumentGone;
    }

    private async Task<IAbpDistributedLockHandle?> TryAcquireSlotAsync()
    {
        for (var slot = 0; slot < DocumentScanConsts.ConcurrentScanSlots; slot++)
        {
            var handle = await _distributedLock.TryAcquireAsync(SlotLockPrefix + slot, TimeSpan.Zero);
            if (handle != null)
            {
                return handle;
            }
        }

        return null;
    }

    private async Task<DocumentScanOutcome> FinishCleanAsync(AppointmentDocumentScan scan, AppointmentDocument document, string? contentSha256)
    {
        if (scan.IsReplacement)
        {
            // The version records the replaced file as it WAS. The row has shown a check status since
            // the upload, so put back the status its stored file had; with no stored file there is
            // nothing to record (a first upload that never passed its check).
            if (scan.ReplacedFileStatus is { } replacedStatus)
            {
                document.Status = replacedStatus;
                // Reads the document's CURRENT file, so it must run before the fields below change.
                await _documentManager.RecordReplacedFileAsync(document, scan.UploadedByUserId);
            }

            document.BlobName = scan.TargetBlobName;
            document.FileName = scan.FileName;
            document.ContentType = scan.ContentType;
            document.FileSize = scan.FileSize;
            document.UploadedByUserId = scan.UploadedByUserId ?? Guid.Empty;
            document.RejectionReason = null;
            document.RejectedByUserId = null;
        }

        // Always set here, AFTER RecordReplacedFileAsync above has copied the replaced file's hash onto its version
        // row: the document now describes the new file, whose hash is null when the scan pass could not vouch for it.
        document.ContentSha256 = contentSha256;

        document.Status = scan.StatusWhenClean;
        if (scan.StatusWhenClean == DocumentStatus.Accepted)
        {
            // A staff upload lands Accepted, as it always has; its emailed upload link retires.
            document.ResponsibleUserId = scan.UploadedByUserId;
            document.VerificationCode = null;
        }

        scan.MarkClean(_clock.Now);
        await _documentRepository.UpdateAsync(document);
        await _scanRepository.UpdateAsync(scan);
        DeleteHeldFileAfterCommit(scan.StagedFileId);

        if (scan.StatusWhenClean == DocumentStatus.Accepted)
        {
            await RePushIntakeAsync(document.AppointmentId);
        }

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = document.AppointmentId,
            AppointmentDocumentId = document.Id,
            TenantId = document.TenantId,
            IsAdHoc = scan.IsAdHoc,
            IsJointDeclaration = scan.IsJointDeclaration,
            UploadedByUserId = scan.UploadedByUserId,
            OccurredAt = _clock.Now,
        });

        return DocumentScanOutcome.Clean;
    }

    private async Task<DocumentScanOutcome> FinishBlockedAsync(
        AppointmentDocumentScan scan, AppointmentDocument document, string signature)
    {
        var tooComplex = signature.StartsWith(DocumentScanConsts.LimitsExceededSignaturePrefix, StringComparison.Ordinal);
        if (tooComplex)
        {
            scan.MarkTooComplex(signature, _clock.Now);
        }
        else
        {
            scan.MarkInfected(signature, _clock.Now);
        }

        document.Status = DocumentStatus.Quarantined;
        await _documentRepository.UpdateAsync(document);
        await _scanRepository.UpdateAsync(scan);

        // After the commit: if the save failed, the file must still be where a retry looks for it.
        var stagedFileId = scan.StagedFileId;
        AfterCommit(() => _stagingStore.MoveToQuarantine(stagedFileId));

        // The signature and container only; never the file name, which an uploader chose. The
        // signature came from outside the process (clamd), so control characters are stripped.
        Logger.LogWarning(
            "DocumentScanProcessor: upload blocked ({State}), signature {Signature}, scan {ScanId}.",
            scan.State, ScanSignatureLogText.ForLog(scan.Signature), scan.Id);

        await PublishProblemAsync(scan, document,
            tooComplex ? DocumentUploadProblemReason.TooComplexToCheck : DocumentUploadProblemReason.VirusFound);
        return tooComplex ? DocumentScanOutcome.TooComplex : DocumentScanOutcome.Infected;
    }

    private async Task<DocumentScanOutcome> FinishLostAsync(AppointmentDocumentScan scan, AppointmentDocument document)
    {
        scan.MarkLost(_clock.Now);
        document.Status = DocumentStatus.UploadLost;
        await _documentRepository.UpdateAsync(document);
        await _scanRepository.UpdateAsync(scan);

        Logger.LogError(
            "DocumentScanProcessor: the held file for scan {ScanId} is gone; the document is marked UploadLost and the uploader is asked to upload again.",
            scan.Id);

        await PublishProblemAsync(scan, document, DocumentUploadProblemReason.Lost);
        return DocumentScanOutcome.Lost;
    }

    private Task PublishProblemAsync(AppointmentDocumentScan scan, AppointmentDocument document, DocumentUploadProblemReason reason) =>
        _localEventBus.PublishAsync(new AppointmentDocumentUploadProblemEto
        {
            AppointmentId = document.AppointmentId,
            AppointmentDocumentId = document.Id,
            TenantId = document.TenantId,
            UploadedByUserId = scan.UploadedByUserId,
            Reason = reason,
            FileName = scan.FileName,
            OccurredAt = _clock.Now,
        });

    /// <summary>
    /// Saves first so the handler's reads see the document as just written, then re-sends the
    /// appointment's Case Tracker intake (whose payload lists the accepted documents). Same reason as
    /// the upload request used to: a staff file lands Accepted and raises no accept event.
    /// </summary>
    private async Task RePushIntakeAsync(Guid appointmentId)
    {
        if (_unitOfWorkManager.Current != null)
        {
            await _unitOfWorkManager.Current.SaveChangesAsync();
        }

        var appointment = await _appointmentRepository.FindAsync(appointmentId);
        if (appointment != null)
        {
            await _caseTrackerRePush.HandleEventAsync(new EntityUpdatedEventData<Appointment>(appointment));
        }
    }

    private void DeleteHeldFileAfterCommit(string stagedFileId) =>
        AfterCommit(() => _stagingStore.Delete(stagedFileId));

    private void AfterCommit(Action action)
    {
        void Run()
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The orphan sweep or the quarantine purge tidies up later.
                Logger.LogWarning(ex, "DocumentScanProcessor: held-file housekeeping failed; the sweep will retry it.");
            }
        }

        var uow = _unitOfWorkManager.Current;
        if (uow == null)
        {
            Run();
            return;
        }

        uow.OnCompleted(() =>
        {
            Run();
            return Task.CompletedTask;
        });
    }
}

/// <summary>What one run of <see cref="DocumentScanProcessor.ProcessAsync"/> did.</summary>
public enum DocumentScanOutcome
{
    Clean = 1,
    Infected = 2,
    TooComplex = 3,
    Lost = 4,
    ScannerUnavailable = 5,
    NoFreeSlot = 6,
    AlreadyRunning = 7,
    AlreadyFinished = 8,
    DocumentGone = 9,
    StagingUnavailable = 10,

    /// <summary>clamd took the file but gave no verdict in time; the check stays queued with a longer budget.</summary>
    ScanTimedOut = 11,
}

/// <summary>What the scan step found: lost, scanner or staging unavailable, a signature, or (none of those) clean and stored, with the stored file's SHA-256 when it could be vouched for.</summary>
internal readonly record struct ScanVerdict(
    bool Lost = false, bool Unavailable = false, string? Signature = null, bool StagingUnavailable = false, bool TimedOut = false,
    string? ContentSha256 = null);
