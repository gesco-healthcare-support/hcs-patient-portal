using System;
using System.Threading.Tasks;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.DependencyInjection;
using Volo.Abp.MultiTenancy;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;

[Serializable]
public class ScanUploadedDocumentArgs
{
    public Guid ScanId { get; set; }

    public Guid? TenantId { get; set; }
}

/// <summary>
/// Runs one queued virus check (2026-12-17, large uploads). All the work is in
/// <see cref="DocumentScanProcessor"/>; this only enters the office and opens the unit of work.
/// </summary>
/// <remarks>
/// <para>Runs in the api only: the AuthServer sets <c>IsJobExecutionEnabled = false</c>, and only the
/// api mounts the staging volume the held file lives on. Keep it that way.</para>
/// <para>A long scan is not handed to a second worker while it runs: Hangfire's SQL storage uses a
/// SLIDING invisibility timeout (5 minutes, renewed while the job is alive; HttpApi host module), so
/// a job reappears only if the api process dies. The rerun is safe: a finished check is skipped, and
/// an unfinished one starts again from the held file, which nothing changes before the verdict.</para>
/// </remarks>
public class ScanUploadedDocumentJob :
    AsyncBackgroundJob<ScanUploadedDocumentArgs>,
    ITransientDependency
{
    private readonly DocumentScanProcessor _processor;
    private readonly ICurrentTenant _currentTenant;

    public ScanUploadedDocumentJob(DocumentScanProcessor processor, ICurrentTenant currentTenant)
    {
        _processor = processor;
        _currentTenant = currentTenant;
    }

    // No [UnitOfWork] here on purpose: the processor opens its own short units of work around the
    // scan, so no database transaction stays open while a large file is scanned.
    public override async Task ExecuteAsync(ScanUploadedDocumentArgs args)
    {
        using (_currentTenant.Change(args.TenantId))
        {
            await _processor.ProcessAsync(args.ScanId);
        }
    }
}
