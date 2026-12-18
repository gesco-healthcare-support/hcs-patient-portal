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
/// 14 days, and removes held files that no waiting check refers to any more.
/// </summary>
/// <remarks>
/// <para>A held file is only an orphan when NO office has a Queued check for it AND it is older than
/// <see cref="DocumentScanConsts.OrphanAfter"/>. Both conditions, so a file whose check is waiting
/// (scanner down for a day) is never removed, and a file written seconds ago, whose row has not
/// committed yet, is never mistaken for an orphan.</para>
/// <para>Orphans come from a clean or blocked check whose after-commit housekeeping failed, and from
/// an upload cut off mid-write (a <c>.part</c> file).</para>
/// </remarks>
public class UploadStagingHousekeepingJob : ITransientDependency
{
    public const string RecurringJobId = "upload-staging-housekeeping";

    /// <summary>03:15 every day, server time: after the nightly backup, outside office hours.</summary>
    public const string CronExpression = "15 3 * * *";

    private readonly ITenantWorkRunner _tenantWorkRunner;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scanRepository;
    private readonly IUploadStagingStore _stagingStore;
    private readonly IClock _clock;
    private readonly ILogger<UploadStagingHousekeepingJob> _logger;

    public UploadStagingHousekeepingJob(
        ITenantWorkRunner tenantWorkRunner,
        IRepository<AppointmentDocumentScan, Guid> scanRepository,
        IUploadStagingStore stagingStore,
        IClock clock,
        ILogger<UploadStagingHousekeepingJob> logger)
    {
        _tenantWorkRunner = tenantWorkRunner;
        _scanRepository = scanRepository;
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
        await _tenantWorkRunner.ForEachOfficeAsync(async officeId =>
        {
            try
            {
                var queryable = await _scanRepository.GetQueryableAsync();
                var ids = await _scanRepository.AsyncExecuter.ToListAsync(
                    queryable.Where(s => s.State == DocumentScanState.Queued).Select(s => s.StagedFileId));
                waiting.UnionWith(ids);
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
            "UploadStagingHousekeepingJob: purged {Purged} quarantined file(s), removed {Removed} orphaned held file(s).",
            purged, removed);
    }
}
