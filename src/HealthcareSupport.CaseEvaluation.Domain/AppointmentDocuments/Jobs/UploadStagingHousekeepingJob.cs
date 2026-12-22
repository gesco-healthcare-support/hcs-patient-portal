using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;

/// <summary>
/// Daily tidy-up of the staging store (2026-12-17, large uploads): purges quarantined files after
/// 14 days, removes held files that no waiting check refers to any more, and (release 2) expires chunked
/// upload sessions that went idle or reached their end, removing their files.
/// </summary>
/// <remarks>
/// <para>A held file is only an orphan when NO office has a Queued check for it AND it is older than
/// <see cref="DocumentScanConsts.OrphanAfter"/>. Both conditions, so a file whose check is waiting
/// (scanner down for a day) is never removed, and a file written seconds ago, whose row has not
/// committed yet, is never mistaken for an orphan.</para>
/// <para>Orphans come from a clean or blocked check whose after-commit housekeeping failed, and from
/// an upload cut off mid-write (a <c>.part</c> file).</para>
/// <para>The held file of an OPEN chunked upload session is never an orphan, however old it is: a session may
/// live for 7 days and the orphan age is 2. A session is expired only by <see cref="AppointmentDocumentUploadSession.IsPastItsTime"/>,
/// so an active session is never touched.</para>
/// </remarks>
public class UploadStagingHousekeepingJob : ITransientDependency
{
    public const string RecurringJobId = "upload-staging-housekeeping";

    /// <summary>03:15 every day, server time: after the nightly backup, outside office hours.</summary>
    public const string CronExpression = "15 3 * * *";

    private readonly ITenantWorkRunner _tenantWorkRunner;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scanRepository;
    private readonly IRepository<AppointmentDocumentUploadSession, Guid> _sessionRepository;
    private readonly IUploadStagingStore _stagingStore;
    private readonly IClock _clock;
    private readonly ILogger<UploadStagingHousekeepingJob> _logger;

    public UploadStagingHousekeepingJob(
        ITenantWorkRunner tenantWorkRunner,
        IRepository<AppointmentDocumentScan, Guid> scanRepository,
        IRepository<AppointmentDocumentUploadSession, Guid> sessionRepository,
        IUploadStagingStore stagingStore,
        IClock clock,
        ILogger<UploadStagingHousekeepingJob> logger)
    {
        _tenantWorkRunner = tenantWorkRunner;
        _scanRepository = scanRepository;
        _sessionRepository = sessionRepository;
        _stagingStore = stagingStore;
        _clock = clock;
        _logger = logger;
    }

    [UnitOfWork]
    public virtual async Task ExecuteAsync()
    {
        var now = _clock.Now.ToUniversalTime();
        var purged = _stagingStore.PurgeQuarantine(now - DocumentScanConsts.QuarantineRetention);

        // Every office's waiting files. If ANY office cannot be read, remove nothing this run: a file
        // whose check we could not see must be assumed to be waiting.
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        var allRead = true;
        var expiredSessions = 0;
        await _tenantWorkRunner.ForEachOfficeAsync(async officeId =>
        {
            try
            {
                var queryable = await _scanRepository.GetQueryableAsync();
                var ids = await _scanRepository.AsyncExecuter.ToListAsync(
                    queryable.Where(s => s.State == DocumentScanState.Queued).Select(s => s.StagedFileId));
                waiting.UnionWith(ids);

                // Open chunked uploads: expire the ones past their time (their file goes with them), and
                // protect the files of the rest from the orphan sweep below.
                expiredSessions += await ExpireSessionsAsync(waiting, now);
            }
            catch (Exception ex)
            {
                allRead = false;
                _logger.LogError(ex, "UploadStagingHousekeepingJob: office {OfficeId} could not be read; no orphans are removed this run.", officeId);
            }
        });

        var removed = 0;
        if (allRead)
        {
            var orphanBefore = now - DocumentScanConsts.OrphanAfter;
            foreach (var file in _stagingStore.ListStaged().Where(f => !waiting.Contains(f.StagedFileId) && f.LastWriteUtc < orphanBefore))
            {
                _stagingStore.Delete(file.StagedFileId);
                removed++;
            }
        }

        _logger.LogInformation(
            "UploadStagingHousekeepingJob: purged {Purged} quarantined file(s), removed {Removed} orphaned held file(s), expired {Expired} upload session(s).",
            purged, removed, expiredSessions);
    }

    /// <summary>
    /// For the office in scope: marks Open sessions past their time Expired and removes their held files, and adds
    /// the files of the sessions still open to <paramref name="protectedFiles"/>. Returns how many it expired.
    /// </summary>
    private async Task<int> ExpireSessionsAsync(HashSet<string> protectedFiles, DateTime now)
    {
        var open = await _sessionRepository.GetListAsync(s => s.Status == UploadSessionStatus.Open);
        var expired = 0;
        foreach (var session in open)
        {
            if (!session.IsPastItsTime(now))
            {
                protectedFiles.Add(session.StagedFileId);
                continue;
            }

            session.MarkExpired(now);
            await _sessionRepository.UpdateAsync(session, autoSave: true);
            _stagingStore.Delete(session.StagedFileId);
            expired++;
        }

        return expired;
    }
}
