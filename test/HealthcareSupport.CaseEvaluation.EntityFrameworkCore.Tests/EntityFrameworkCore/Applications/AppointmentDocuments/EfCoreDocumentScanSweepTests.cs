using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.TestData;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The every-minute sweep (the retry for a waiting virus check, and the one-hour alert) and the daily
/// tidy-up of the staging store (2026-12-17, large uploads).
/// </summary>
public class EfCoreDocumentScanSweepTests
    : CaseEvaluationApplicationTestBase<CaseEvaluationEntityFrameworkCoreTestModule>
{
    private readonly IBackgroundJobManager _jobs = Substitute.For<IBackgroundJobManager>();

    private readonly IRepository<AppointmentDocumentScan, Guid> _scans;
    private readonly IRepository<AppointmentDocument, Guid> _documents;
    private readonly IUploadStagingStore _staging;
    private readonly ICurrentTenant _currentTenant;
    private readonly IClock _clock;

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton(_jobs));
    }

    public EfCoreDocumentScanSweepTests()
    {
        _scans = GetRequiredService<IRepository<AppointmentDocumentScan, Guid>>();
        _documents = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _staging = GetRequiredService<IUploadStagingStore>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _clock = GetRequiredService<IClock>();
    }

    [Fact]
    public async Task The_sweep_hands_a_waiting_check_to_a_worker_again_but_not_a_fresh_or_finished_one()
    {
        var waiting = await InsertScanAsync(createdAgo: TimeSpan.FromMinutes(5));
        var fresh = await InsertScanAsync(createdAgo: TimeSpan.Zero);
        var finished = await InsertScanAsync(createdAgo: TimeSpan.FromMinutes(5), finish: s => s.MarkClean(_clock.Now));
        _jobs.ClearReceivedCalls();

        await GetRequiredService<DocumentScanSweepJob>().ExecuteAsync();

        await _jobs.Received(1).EnqueueAsync(
            Arg.Is<ScanUploadedDocumentArgs>(a => a.ScanId == waiting && a.TenantId == TenantsTestData.TenantARef),
            Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await _jobs.DidNotReceive().EnqueueAsync(Arg.Is<ScanUploadedDocumentArgs>(a => a.ScanId == fresh), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
        await _jobs.DidNotReceive().EnqueueAsync(Arg.Is<ScanUploadedDocumentArgs>(a => a.ScanId == finished), Arg.Any<BackgroundJobPriority>(), Arg.Any<TimeSpan?>());
    }

    [Fact]
    public async Task An_upload_waiting_over_an_hour_is_alerted_once_not_every_minute()
    {
        var stuck = await InsertScanAsync(createdAgo: TimeSpan.FromHours(2));
        var sweep = GetRequiredService<DocumentScanSweepJob>();

        await sweep.ExecuteAsync();
        var firstStamp = (await InOfficeAsync(() => _scans.GetAsync(stuck))).StuckAlertedAt;
        await sweep.ExecuteAsync();

        firstStamp.ShouldNotBeNull("the technical list was told");
        (await InOfficeAsync(() => _scans.GetAsync(stuck))).StuckAlertedAt.ShouldBe(firstStamp, "not again a minute later");
    }

    [Fact]
    public async Task The_daily_tidy_up_removes_old_orphans_but_never_a_file_whose_check_is_waiting()
    {
        var waiting = await InsertScanAsync(createdAgo: TimeSpan.FromDays(5));
        var waitingFile = (await InOfficeAsync(() => _scans.GetAsync(waiting))).StagedFileId;
        var orphan = await _staging.WriteAsync(new MemoryStream(new byte[] { 1, 2, 3 }));
        var root = Path.GetDirectoryName(Path.GetDirectoryName(StagedPath(orphan)))!;
        File.SetLastWriteTimeUtc(StagedPath(orphan), DateTime.UtcNow.AddDays(-3));
        File.SetLastWriteTimeUtc(StagedPath(waitingFile), DateTime.UtcNow.AddDays(-3));

        await GetRequiredService<UploadStagingHousekeepingJob>().ExecuteAsync();

        _staging.OpenRead(orphan).ShouldBeNull("an old held file no check refers to is an orphan");
        using var stillThere = _staging.OpenRead(waitingFile);
        stillThere.ShouldNotBeNull("a file whose check is waiting is never removed, however old");
        root.ShouldNotBeNullOrWhiteSpace();
    }

    private string StagedPath(string id)
    {
        var options = GetRequiredService<Microsoft.Extensions.Options.IOptions<UploadStagingOptions>>().Value;
        return Path.Combine(Path.GetFullPath(options.RootPath), "staged", id + ".bin");
    }

    private async Task<Guid> InsertScanAsync(TimeSpan createdAgo, Action<AppointmentDocumentScan>? finish = null)
    {
        var heldFile = await _staging.WriteAsync(new MemoryStream(new byte[] { 0x25, 0x50, 0x44, 0x46 }));
        return await InOfficeAsync(async () =>
        {
            var document = new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, AppointmentsTestData.Appointment1Id, "TEST-swept", "TEST-swept.pdf",
                blobName: $"TEST-{Guid.NewGuid():N}", contentType: "application/pdf", fileSize: 4,
                uploadedByUserId: IdentityUsersTestData.ApplicantAttorney1UserId)
            {
                Status = DocumentStatus.Scanning,
            };
            await _documents.InsertAsync(document, autoSave: true);

            var scan = new AppointmentDocumentScan(
                Guid.NewGuid(), TenantsTestData.TenantARef, document.Id, document.AppointmentId, heldFile,
                document.BlobName, document.FileName, document.ContentType, document.FileSize,
                IdentityUsersTestData.ApplicantAttorney1UserId, DocumentStatus.Uploaded,
                isReplacement: false, isAdHoc: true, isJointDeclaration: false);
            finish?.Invoke(scan);
            await _scans.InsertAsync(scan, autoSave: true);

            // CreationTime is stamped by ABP on insert; age the row by hand for the sweep's time windows.
            typeof(AppointmentDocumentScan).GetProperty(nameof(AppointmentDocumentScan.CreationTime))!
                .SetValue(scan, _clock.Now - createdAgo);
            await _scans.UpdateAsync(scan, autoSave: true);
            return scan.Id;
        });
    }

    private async Task<T> InOfficeAsync<T>(Func<Task<T>> action) =>
        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                return await action();
            }
        });
}
