using System;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using Microsoft.Extensions.Logging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Local;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;

/// <summary>
/// Every minute, per office (2026-12-17, large uploads): queues again every virus check that is
/// still waiting, and raises one technical alert for uploads waiting more than an hour.
/// </summary>
/// <remarks>
/// <para>This is the retry. A check that found every scan slot busy, or found the scanner down,
/// simply stays Queued, and this sweep hands it to a worker again. It is safe to queue a check that
/// is already running or finished: the processor's per-check lock and its finished-check skip make
/// the extra job a no-op. So Hangfire's own "5 retries then Failed" never strands an upload.</para>
/// <para>The alert goes to the technical list once per upload (<c>StuckAlertedAt</c>), so a long
/// scanner outage is one email per office, not one per minute.</para>
/// </remarks>
public class DocumentScanSweepJob : ITransientDependency
{
    public const string RecurringJobId = "document-scan-sweep";

    public const string CronExpression = "* * * * *";

    /// <summary>At most this many checks are handed out per office per minute.</summary>
    public const int MaxRequeuedPerOffice = 100;

    private readonly ITenantWorkRunner _tenantWorkRunner;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scanRepository;
    private readonly IBackgroundJobManager _backgroundJobManager;
    private readonly ILocalEventBus _localEventBus;
    private readonly ITenantStore _tenantStore;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;
    private readonly ILogger<DocumentScanSweepJob> _logger;

    public DocumentScanSweepJob(
        ITenantWorkRunner tenantWorkRunner,
        IRepository<AppointmentDocumentScan, Guid> scanRepository,
        IBackgroundJobManager backgroundJobManager,
        ILocalEventBus localEventBus,
        ITenantStore tenantStore,
        ICurrentTenant currentTenant,
        IClock clock,
        ILogger<DocumentScanSweepJob> logger)
    {
        _tenantWorkRunner = tenantWorkRunner;
        _scanRepository = scanRepository;
        _backgroundJobManager = backgroundJobManager;
        _localEventBus = localEventBus;
        _tenantStore = tenantStore;
        _currentTenant = currentTenant;
        _clock = clock;
        _logger = logger;
    }

    [UnitOfWork]
    public virtual async Task ExecuteAsync()
    {
        await _tenantWorkRunner.ForEachOfficeAsync(async officeId =>
        {
            try
            {
                await SweepOfficeAsync(officeId);
            }
            catch (Exception ex)
            {
                // One broken office must not stop the others' checks.
                _logger.LogError(ex, "DocumentScanSweepJob: office {OfficeId} failed; continuing with the next office.", officeId);
            }
        });
    }

    private async Task SweepOfficeAsync(Guid officeId)
    {
        var now = _clock.Now;
        var retryBefore = now - DocumentScanConsts.RequeueAfter;
        var queryable = await _scanRepository.GetQueryableAsync();

        var due = await _scanRepository.AsyncExecuter.ToListAsync(
            queryable
                .Where(s => s.State == DocumentScanState.Queued
                            && (s.LastAttemptAt ?? s.CreationTime) <= retryBefore)
                .OrderBy(s => s.CreationTime)
                .ThenBy(s => s.Id)
                .Select(s => s.Id)
                .Take(MaxRequeuedPerOffice));
        foreach (var scanId in due)
        {
            await _backgroundJobManager.EnqueueAsync(new ScanUploadedDocumentArgs { ScanId = scanId, TenantId = _currentTenant.Id });
        }

        var stuckBefore = now - DocumentScanConsts.StuckAlertAfter;
        var stuck = await _scanRepository.AsyncExecuter.ToListAsync(
            queryable
                .Where(s => s.State == DocumentScanState.Queued
                            && s.StuckAlertedAt == null
                            && s.CreationTime <= stuckBefore)
                .OrderBy(s => s.CreationTime)
                .ThenBy(s => s.Id));
        if (stuck.Count == 0)
        {
            return;
        }

        // The tenant STORE for the name: ForEachOfficeAsync enters the office by id only.
        var tenant = await _tenantStore.FindAsync(officeId);
        await _localEventBus.PublishAsync(new DocumentScanStuckEto
        {
            OfficeId = officeId,
            OfficeName = tenant?.Name ?? string.Empty,
            WaitingCount = stuck.Count,
            OldestWaitingSince = stuck[0].CreationTime,
            MaxAttempts = stuck.Max(s => s.Attempts),
            OccurredAt = now,
        });

        // Stamped only after the event is published, so a crash re-alerts rather than staying silent.
        foreach (var scan in stuck)
        {
            scan.MarkStuckAlerted(now);
            await _scanRepository.UpdateAsync(scan);
        }

        _logger.LogWarning(
            "DocumentScanSweepJob: {Count} upload(s) in office {OfficeId} have waited over an hour for the virus check.",
            stuck.Count, officeId);
    }
}
