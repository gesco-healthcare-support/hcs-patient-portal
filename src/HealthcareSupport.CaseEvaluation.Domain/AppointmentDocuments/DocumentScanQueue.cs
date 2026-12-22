using System;
using System.IO;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The request side of the background virus check (2026-12-17, large uploads): holds an uploaded
/// file in the staging store, records the check, marks the document <see cref="DocumentStatus.Scanning"/>
/// and queues the scan once the request commits.
/// </summary>
/// <remarks>
/// <para>The upload request no longer talks to the scanner at all, so a busy or restarting scanner can
/// never refuse an upload: the file waits in the queue instead ("never refuse because OUR side is busy
/// or down", Levon, 2026-12-17).</para>
/// <para>If the request's unit of work rolls back, the held file is removed, so a failed upload leaves
/// nothing behind. The job is enqueued only after the commit, so it can never start before the rows it
/// reads exist (the 2026-11-03 lesson from the packet job).</para>
/// </remarks>
public class DocumentScanQueue : DomainService
{
    private readonly IUploadStagingStore _stagingStore;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scanRepository;
    private readonly IBackgroundJobManager _backgroundJobManager;
    private readonly IUnitOfWorkManager _unitOfWorkManager;

    public DocumentScanQueue(
        IUploadStagingStore stagingStore,
        IRepository<AppointmentDocumentScan, Guid> scanRepository,
        IBackgroundJobManager backgroundJobManager,
        IUnitOfWorkManager unitOfWorkManager)
    {
        _stagingStore = stagingStore;
        _scanRepository = scanRepository;
        _backgroundJobManager = backgroundJobManager;
        _unitOfWorkManager = unitOfWorkManager;
    }

    /// <summary>
    /// Holds <paramref name="content"/> and queues its check. <paramref name="document"/> is set to
    /// <see cref="DocumentStatus.Scanning"/>; its file fields are NOT touched here. For a new document
    /// the caller has already written them; for a replacement they change only when the check comes
    /// back clean, so a blocked replacement never points the row at a file that was not stored.
    /// </summary>
    public virtual async Task<AppointmentDocumentScan> StageAsync(
        AppointmentDocument document,
        Stream content,
        string targetBlobName,
        string fileName,
        string? contentType,
        long fileSize,
        Guid? uploadedByUserId,
        DocumentStatus statusWhenClean,
        bool isReplacement)
    {
        // Read before the row turns Scanning, and before a waiting check is superseded below.
        var replacedFileStatus = isReplacement ? await ResolveReplacedFileStatusAsync(document) : null;

        await SupersedeWaitingChecksAsync(document.Id);

        var stagedFileId = await _stagingStore.WriteAsync(content);
        RemoveHeldFileIfRolledBack(stagedFileId);

        return await RegisterAsync(
            document, stagedFileId, targetBlobName, fileName, contentType, fileSize,
            uploadedByUserId, statusWhenClean, isReplacement, replacedFileStatus);
    }

    /// <summary>
    /// The same as <see cref="StageAsync"/> for a file that is ALREADY in the staging store: a chunked upload
    /// writes its chunks straight into a held file, so at complete there is nothing to copy and nothing for
    /// this to read (release 2, large uploads).
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="StageAsync"/> it does NOT remove the held file if the request's unit of work rolls
    /// back: the upload session still owns the file and its row is still Open after the rollback, so the
    /// uploader can ask to complete again. Removing the file would turn a transient failure into a lost upload.
    /// </remarks>
    public virtual async Task<AppointmentDocumentScan> StageHeldFileAsync(
        AppointmentDocument document,
        string stagedFileId,
        string targetBlobName,
        string fileName,
        string? contentType,
        long fileSize,
        Guid? uploadedByUserId,
        DocumentStatus statusWhenClean,
        bool isReplacement)
    {
        var replacedFileStatus = isReplacement ? await ResolveReplacedFileStatusAsync(document) : null;

        await SupersedeWaitingChecksAsync(document.Id);

        return await RegisterAsync(
            document, stagedFileId, targetBlobName, fileName, contentType, fileSize,
            uploadedByUserId, statusWhenClean, isReplacement, replacedFileStatus);
    }

    private async Task<AppointmentDocumentScan> RegisterAsync(
        AppointmentDocument document,
        string stagedFileId,
        string targetBlobName,
        string fileName,
        string? contentType,
        long fileSize,
        Guid? uploadedByUserId,
        DocumentStatus statusWhenClean,
        bool isReplacement,
        DocumentStatus? replacedFileStatus)
    {
        var scan = new AppointmentDocumentScan(
            GuidGenerator.Create(),
            document.TenantId,
            document.Id,
            document.AppointmentId,
            stagedFileId,
            targetBlobName,
            fileName,
            contentType,
            fileSize,
            uploadedByUserId,
            statusWhenClean,
            isReplacement,
            document.IsAdHoc,
            document.IsJointDeclaration,
            replacedFileStatus);
        await _scanRepository.InsertAsync(scan);

        document.Status = DocumentStatus.Scanning;

        await EnqueueAfterCommitAsync(new ScanUploadedDocumentArgs { ScanId = scan.Id, TenantId = document.TenantId });
        return scan;
    }

    /// <summary>
    /// The status of the stored file the document names right now, or null when it names none.
    /// </summary>
    /// <remarks>
    /// A document in a check state (Scanning, Quarantined, UploadLost) no longer shows its file's own
    /// status. Its latest check tells: if that check was a replacement, the row still names the file
    /// that check would have replaced, so the status carries over. If it was a first upload, the row
    /// names a file that was never stored, so there is nothing to record.
    /// </remarks>
    private async Task<DocumentStatus?> ResolveReplacedFileStatusAsync(AppointmentDocument document)
    {
        if (document.Status is not (DocumentStatus.Scanning or DocumentStatus.Quarantined or DocumentStatus.UploadLost))
        {
            return document.Status;
        }

        var latest = (await _scanRepository.GetListAsync(s => s.AppointmentDocumentId == document.Id))
            .OrderByDescending(s => s.CreationTime)
            .FirstOrDefault();
        return latest is { IsReplacement: true } ? latest.ReplacedFileStatus : null;
    }

    /// <summary>
    /// A second upload onto a document whose first is still waiting: the newer file is the one the
    /// uploader meant, so the waiting check is cancelled and its held file removed after the commit.
    /// Without this, whichever check finished LAST would win, which can be the older file.
    /// </summary>
    private async Task SupersedeWaitingChecksAsync(Guid documentId)
    {
        var waiting = await _scanRepository.GetListAsync(
            s => s.AppointmentDocumentId == documentId && s.State == DocumentScanState.Queued);
        foreach (var older in waiting)
        {
            older.MarkSuperseded(Clock.Now);
            await _scanRepository.UpdateAsync(older);

            var heldFileId = older.StagedFileId;
            var uow = _unitOfWorkManager.Current;
            if (uow == null)
            {
                _stagingStore.Delete(heldFileId);
            }
            else
            {
                uow.OnCompleted(() =>
                {
                    _stagingStore.Delete(heldFileId);
                    return Task.CompletedTask;
                });
            }
        }
    }

    private void RemoveHeldFileIfRolledBack(string stagedFileId)
    {
        var uow = _unitOfWorkManager.Current;
        if (uow == null)
        {
            return;
        }

        uow.Failed += (_, _) =>
        {
            try
            {
                _stagingStore.Delete(stagedFileId);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The orphan sweep removes it later; never mask the original failure.
                Logger.LogWarning(ex, "DocumentScanQueue: could not remove held file {StagedFileId} after a rollback.", stagedFileId);
            }
        };
    }

    private async Task EnqueueAfterCommitAsync(ScanUploadedDocumentArgs args)
    {
        var uow = _unitOfWorkManager.Current;
        if (uow == null)
        {
            await _backgroundJobManager.EnqueueAsync(args);
            return;
        }

        var tenantId = CurrentTenant.Id;
        uow.OnCompleted(async () =>
        {
            using (CurrentTenant.Change(tenantId))
            {
                try
                {
                    await _backgroundJobManager.EnqueueAsync(args);
                }
                catch (Exception ex)
                {
                    // The row is committed as Queued, so the sweeper picks it up within minutes.
                    Logger.LogWarning(ex, "DocumentScanQueue: enqueue of scan {ScanId} failed; the sweeper will pick it up.", args.ScanId);
                }
            }
        });
    }
}
