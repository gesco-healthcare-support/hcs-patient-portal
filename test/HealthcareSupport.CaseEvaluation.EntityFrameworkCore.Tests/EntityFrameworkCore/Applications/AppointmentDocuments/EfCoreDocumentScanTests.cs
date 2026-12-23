using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore.Notifications.Delivery;
using HealthcareSupport.CaseEvaluation.Logging;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.Notifications;
using HealthcareSupport.CaseEvaluation.NotificationTemplates;
using HealthcareSupport.CaseEvaluation.Patients;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.TestData;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The background virus check of uploads, end to end on a real database (2026-12-17, large uploads):
/// the upload request holds the file and queues the check; the check decides Clean, Quarantined or
/// UploadLost; nothing unchecked is ever stored, downloaded, accepted or sent.
/// </summary>
/// <remarks>
/// <para>The scanner is a switchable stand-in (<see cref="ScriptedScanner"/>) and storage is a recorder,
/// so "nothing was stored" is a fact about the one call that would store it. Every refusal has a clean
/// counterpart in this class proving the same call IS reached when it should be.</para>
/// <para>The harness allows every permission, so the uploader is staff and a clean file lands Accepted.</para>
/// </remarks>
public class EfCoreDocumentScanTests
    : CaseEvaluationApplicationTestBase<CaseEvaluationEntityFrameworkCoreTestModule>
{
    private static readonly byte[] PdfBytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 1 0 obj<<>>endobj trailer<<>> %%EOF");

    private readonly ScriptedScanner _scanner = new();
    private readonly SwitchableStaging _stagingSwitch = new(
        new FileSystemUploadStagingStore(Options.Create(new UploadStagingOptions())));
    private readonly NotificationRecorder _mail = new();
    private readonly IBlobContainer<AppointmentDocumentsContainer> _storage =
        Substitute.For<IBlobContainer<AppointmentDocumentsContainer>>();

    private readonly IAppointmentDocumentsAppService _documents;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scans;
    private readonly IRepository<AppointmentDocumentVersion, Guid> _versions;
    private readonly IAppointmentRepository _appointmentRepository;
    private readonly IRepository<Patient, Guid> _patientRepository;
    private readonly DocumentScanProcessor _processor;
    private readonly IUploadStagingStore _staging;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principal;

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<INotificationDispatcher>(_mail));
        services.Replace(ServiceDescriptor.Singleton(_storage));
        services.Replace(ServiceDescriptor.Singleton<IUploadScanner>(_scanner));
        services.Replace(ServiceDescriptor.Singleton<IUploadStagingStore>(_stagingSwitch));
    }

    public EfCoreDocumentScanTests()
    {
        _documents = GetRequiredService<IAppointmentDocumentsAppService>();
        _documentRepository = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _scans = GetRequiredService<IRepository<AppointmentDocumentScan, Guid>>();
        _versions = GetRequiredService<IRepository<AppointmentDocumentVersion, Guid>>();
        _appointmentRepository = GetRequiredService<IAppointmentRepository>();
        _patientRepository = GetRequiredService<IRepository<Patient, Guid>>();
        _processor = GetRequiredService<DocumentScanProcessor>();
        _staging = GetRequiredService<IUploadStagingStore>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _principal = GetRequiredService<ICurrentPrincipalAccessor>();
    }

    [Fact]
    public async Task An_upload_waits_unstored_and_unannounced_until_its_check_runs()
    {
        var appointmentId = await CreateAppointmentAsync();

        var dto = await UploadAsync(appointmentId, "TEST-waiting.pdf");

        dto.Status.ShouldBe(DocumentStatus.Scanning);
        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Scanning);
        (await QueuedScanAsync(dto.Id)).ShouldNotBeNull();
        await _storage.DidNotReceiveWithAnyArgs().SaveAsync(default!, default(Stream)!, default, default);
        _mail.Sent.ShouldBeEmpty("nobody is told about a file nobody can open yet");
    }

    [Fact]
    public async Task A_clean_check_stores_the_file_accepts_it_and_only_then_announces_it()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-clean.pdf");
        var scan = await QueuedScanAsync(dto.Id);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        var document = await DocumentAsync(dto.Id);
        document.Status.ShouldBe(DocumentStatus.Accepted, "a staff upload lands Accepted once clean, as before");
        document.BlobName.ShouldBe(scan.TargetBlobName);
        await _storage.Received(1).SaveAsync(scan.TargetBlobName, Arg.Any<Stream>(), true, Arg.Any<CancellationToken>());
        _staging.OpenRead(scan.StagedFileId).ShouldBeNull("the held copy is removed once stored");
        _mail.Sent.ShouldNotBeEmpty("the upload notice goes out once the file is clean");
        _mail.Sent.ShouldNotContain(m => m.TemplateCode == NotificationTemplateConsts.Codes.DocumentUploadProblem);
    }

    [Fact]
    public async Task A_virus_quarantines_the_file_stores_nothing_and_says_what_to_do()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-infected.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Quarantined);
        await _storage.DidNotReceiveWithAnyArgs().SaveAsync(default!, default(Stream)!, default, default);
        _staging.OpenRead(scan.StagedFileId).ShouldBeNull("the file moved to quarantine, out of the held area");
        var problem = _mail.Sent.ShouldHaveSingleItem();
        problem.TemplateCode.ShouldBe(NotificationTemplateConsts.Codes.DocumentUploadProblem);
        problem.Variables["UploadProblemDetail"]!.ToString()!.ShouldContain("virus");
        problem.Variables["UploadProblemNextStep"]!.ToString()!.ShouldContain("clean copy");
    }

    [Fact]
    public async Task A_line_break_in_the_signature_cannot_forge_a_second_log_entry()
    {
        // The signature comes from outside the process (clamd). The scanner refuses a reply with a
        // control character, but the "upload blocked" log line must not depend on that.
        var logs = new RecordingLoggerProvider();
        GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-forged.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature\r\nFORGED entry\u001b[2J");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        var blocked = logs.Entries.Single(e => e.Message.Contains("upload blocked", StringComparison.Ordinal));
        blocked.Message.ShouldNotContain("\r");
        blocked.Message.ShouldNotContain("\n");
        blocked.Message.ShouldNotContain("\u001b");
        blocked.Message.ShouldContain("Eicar-SignatureFORGED entry[2J");
    }

    [Fact]
    public async Task A_file_too_complex_to_check_is_quarantined_and_the_uploader_is_asked_to_split_it()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-huge.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => UploadScanResult.Found("Heuristics.Limits.Exceeded.MaxScanSize");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.TooComplex);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Quarantined);
        var problem = _mail.Sent.ShouldHaveSingleItem();
        problem.Variables["UploadProblemNextStep"]!.ToString()!.ShouldContain("split");
        problem.Variables["UploadProblemDetail"]!.ToString()!.ShouldNotContain("found a virus");
    }

    [Fact]
    public async Task A_scanner_that_is_down_leaves_the_upload_waiting_and_a_later_check_completes_it()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-later.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => throw new UploadScanUnavailableException("clamd restarting");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.ScannerUnavailable);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Scanning, "never stored unscanned, never thrown away");
        var waiting = await QueuedScanAsync(dto.Id);
        waiting.ShouldNotBeNull();
        waiting.Attempts.ShouldBe(1);
        await _storage.DidNotReceiveWithAnyArgs().SaveAsync(default!, default(Stream)!, default, default);
        _mail.Sent.ShouldBeEmpty();

        _scanner.Next = () => UploadScanResult.Clean;
        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.Clean);
        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Accepted);
    }

    [Fact]
    public async Task A_scan_that_runs_out_of_time_is_retried_with_a_growing_budget_then_quarantined_as_too_complex()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-slow.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => throw new UploadScanTimedOutException("TEST: clamd took the file but gave no verdict in time");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.ScanTimedOut);
        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Scanning);
        (await QueuedScanAsync(dto.Id))!.ScanTimeouts.ShouldBe(1);
        _mail.Sent.ShouldBeEmpty();

        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.ScanTimedOut);
        (await QueuedScanAsync(dto.Id))!.ScanTimeouts.ShouldBe(2);
        _mail.Sent.ShouldBeEmpty();

        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.TooComplex);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Quarantined);
        (await QueuedScanAsync(dto.Id)).ShouldBeNull("the check is finished, not left to loop");
        await _storage.DidNotReceiveWithAnyArgs().SaveAsync(default!, default(Stream)!, default, default);
        var problem = _mail.Sent.ShouldHaveSingleItem();
        problem.Variables["UploadProblemNextStep"]!.ToString()!.ShouldContain("split");
        problem.Variables["UploadProblemDetail"]!.ToString()!.ShouldNotContain("found a virus");

        // Each try had a longer budget than the one before: x1, x2, x3 of the base for this size.
        var expected = DocumentScanConsts.ScanTimeoutFor(PdfBytes.Length);
        _scanner.Budgets.ShouldBe(new[] { expected, expected * 2, expected * 3 });
    }

    [Fact]
    public async Task A_scanner_that_cannot_be_reached_never_counts_towards_quarantine_however_often_it_fails()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-down.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => throw new UploadScanUnavailableException("TEST: clamd down");

        for (var i = 0; i < DocumentScanConsts.MaxScanTimeouts + 2; i++)
        {
            (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.ScannerUnavailable);
        }

        var waiting = await QueuedScanAsync(dto.Id);
        waiting.ShouldNotBeNull("still queued, so the sweep keeps trying and the stuck alert can fire");
        waiting.ScanTimeouts.ShouldBe(0);
        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Scanning);
        _mail.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_held_file_lost_before_its_check_is_UploadLost_and_never_described_as_a_virus()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-lost.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _staging.Delete(scan!.StagedFileId);

        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.Lost);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.UploadLost);
        var problem = _mail.Sent.ShouldHaveSingleItem();
        problem.Variables["UploadProblemDetail"]!.ToString()!.ShouldNotContain("virus");
        problem.Variables["UploadProblemNextStep"]!.ToString()!.ShouldContain("upload the same file again");
    }

    /// <summary>
    /// The file name is the uploader's own text and the template engine does not escape, so the problem
    /// email carries it HTML-encoded: a markup name must never become a live element in an email to the
    /// office.
    /// </summary>
    [Fact]
    public async Task A_markup_file_name_reaches_the_problem_email_only_as_text()
    {
        const string markupName = "<img src=x onerror=alert(1)>.pdf";
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, markupName);
        var scan = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        var fileName = _mail.Sent.ShouldHaveSingleItem().Variables["FileName"]!.ToString()!;
        fileName.ShouldBe("&lt;img src=x onerror=alert(1)&gt;.pdf");
        fileName.ShouldNotContain("<");
    }

    /// <summary>
    /// The anonymous emailed-link upload has no account. Its problem email goes where the "document
    /// uploaded" email would: the patient (else the booker), with the office copied.
    /// </summary>
    [Fact]
    public async Task A_blocked_anonymous_code_upload_tells_the_patient()
    {
        var appointmentId = await CreateAppointmentAsync();
        var patientEmail = await InOfficeAsync(async () => (await _appointmentRepository.GetAsync(appointmentId)).PatientEmail!);
        var code = Guid.NewGuid();
        var documentId = await InOfficeAsync(async () =>
        {
            var row = new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Requested form", "TEST-placeholder",
                blobName: AppointmentDocumentConsts.PendingUploadPlaceholder, contentType: null, fileSize: 0,
                uploadedByUserId: IdentityUsersTestData.ApplicantAttorney1UserId)
            {
                Status = DocumentStatus.Pending,
                VerificationCode = code,
            };
            await _documentRepository.InsertAsync(row, autoSave: true);
            return row.Id;
        });
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var content = new MemoryStream(PdfBytes);
            await _documents.UploadByVerificationCodeAsync(documentId, code, "TEST-code.pdf", "application/pdf", PdfBytes.Length, content);
        }

        var scan = await QueuedScanAsync(documentId);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature");
        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        var problem = _mail.Sent.ShouldHaveSingleItem();
        problem.Recipients[0].ShouldBe(patientEmail, "the To is the patient, as for the uploaded email");
    }

    /// <summary>
    /// The held-files folder cannot be read (a volume detached or remounted): our problem, not a lost
    /// upload. Before this, every waiting upload would have become UploadLost with a "please upload again"
    /// email. Now the check keeps waiting and completes once the folder is back.
    /// </summary>
    [Fact]
    public async Task A_staging_folder_that_cannot_be_read_keeps_the_upload_waiting_and_never_says_lost()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-folder-down.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        _stagingSwitch.Down = true;

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.StagingUnavailable);

        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Scanning);
        (await QueuedScanAsync(dto.Id)).ShouldNotBeNull("the check keeps waiting");
        _mail.Sent.ShouldBeEmpty("a problem on our side never tells anyone to upload again");

        _stagingSwitch.Down = false;
        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.Clean);
        (await DocumentAsync(dto.Id)).Status.ShouldBe(DocumentStatus.Accepted);
    }

    [Theory]
    [InlineData(DocumentStatus.Scanning, CaseEvaluationDomainErrorCodes.DocumentStillBeingChecked)]
    [InlineData(DocumentStatus.Quarantined, CaseEvaluationDomainErrorCodes.DocumentBlockedByVirusCheck)]
    [InlineData(DocumentStatus.UploadLost, CaseEvaluationDomainErrorCodes.DocumentUploadLost)]
    public async Task A_file_not_cleared_by_its_check_cannot_be_downloaded_accepted_or_rejected(
        DocumentStatus status, string expectedCode)
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-gated.pdf");
        await InOfficeAsync(async () =>
        {
            var row = await _documentRepository.GetAsync(dto.Id);
            row.Status = status;
            await _documentRepository.UpdateAsync(row, autoSave: true);
        });

        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            (await Should.ThrowAsync<BusinessException>(() => _documents.DownloadAsync(dto.Id))).Code.ShouldBe(expectedCode);
            (await Should.ThrowAsync<BusinessException>(() => _documents.ApproveAsync(dto.Id))).Code.ShouldBe(expectedCode);
            (await Should.ThrowAsync<BusinessException>(() => _documents.RejectAsync(dto.Id, new RejectDocumentInput { Reason = "TEST" })))
                .Code.ShouldBe(expectedCode);
        }

        await _storage.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }

    [Fact]
    public async Task A_replacement_keeps_the_previous_file_until_its_check_is_clean()
    {
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InsertRejectedAsync(appointmentId);

        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var content = new MemoryStream(PdfBytes);
            await _documents.ReplaceRejectedDocumentAsync(rejectedId, "TEST-new.pdf", "application/pdf", PdfBytes.Length, content);
        }

        var waiting = await DocumentAsync(rejectedId);
        waiting.Status.ShouldBe(DocumentStatus.Scanning);
        waiting.FileName.ShouldBe("TEST-old.pdf", "the row still names its stored file while the new one is checked");
        var scan = await QueuedScanAsync(rejectedId);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        var replaced = await DocumentAsync(rejectedId);
        replaced.FileName.ShouldBe("TEST-new.pdf");
        replaced.BlobName.ShouldBe(scan.TargetBlobName);
        replaced.RejectionReason.ShouldBeNull();
        (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == rejectedId)))
            .ShouldHaveSingleItem().FileName.ShouldBe("TEST-old.pdf", "the previous file is recorded, never lost");
    }

    [Fact]
    public async Task A_blocked_replacement_leaves_the_previous_file_on_the_row_and_can_be_replaced_again()
    {
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InsertRejectedAsync(appointmentId);
        await ReplaceAsync(rejectedId, "TEST-bad.pdf");
        var scan = await QueuedScanAsync(rejectedId);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature");

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        var blocked = await DocumentAsync(rejectedId);
        blocked.Status.ShouldBe(DocumentStatus.Quarantined);
        blocked.FileName.ShouldBe("TEST-old.pdf", "a blocked file never becomes the row's file");
        (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == rejectedId))).ShouldBeEmpty();

        _scanner.Next = () => UploadScanResult.Clean;
        await ReplaceAsync(rejectedId, "TEST-good.pdf");
        var second = await QueuedScanAsync(rejectedId);
        (await ProcessAsync(second!.Id)).ShouldBe(DocumentScanOutcome.Clean);
        (await DocumentAsync(rejectedId)).FileName.ShouldBe("TEST-good.pdf");

        // The history records the file that was replaced AS IT WAS (rejected), not the check
        // status the row showed in between.
        var version = (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == rejectedId))).ShouldHaveSingleItem();
        version.FileName.ShouldBe("TEST-old.pdf");
        version.Status.ShouldBe(DocumentStatus.Rejected);
        version.RejectionReason.ShouldBe("TEST-unreadable");
    }

    [Fact]
    public async Task Replacing_a_blocked_first_upload_records_no_history_for_the_file_that_was_never_stored()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-first.pdf");
        var first = await QueuedScanAsync(dto.Id);
        _scanner.Next = () => UploadScanResult.Found("Eicar-Signature");
        (await ProcessAsync(first!.Id)).ShouldBe(DocumentScanOutcome.Infected);

        _scanner.Next = () => UploadScanResult.Clean;
        await ReplaceAsync(dto.Id, "TEST-second.pdf");
        var second = await QueuedScanAsync(dto.Id);
        (await ProcessAsync(second!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        (await DocumentAsync(dto.Id)).FileName.ShouldBe("TEST-second.pdf");
        (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == dto.Id)))
            .ShouldBeEmpty("the blocked first file was never stored, so there is no earlier file to find");
    }

    [Fact]
    public async Task A_second_upload_onto_a_waiting_document_supersedes_the_first_so_the_newer_file_wins()
    {
        // The required-document path accepts a second file while the first is being checked (the
        // replace-a-rejected path refuses a row that is not Rejected, Quarantined or UploadLost).
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InOfficeAsync(async () =>
        {
            var row = AppointmentDocument.CreateQueued(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Required form", Guid.NewGuid(), Guid.NewGuid());
            await _documentRepository.InsertAsync(row, autoSave: true);
            return row.Id;
        });
        await UploadPackageAsync(rejectedId, "TEST-first.pdf");
        var first = await QueuedScanAsync(rejectedId);
        await UploadPackageAsync(rejectedId, "TEST-second.pdf");

        (await ProcessAsync(first!.Id)).ShouldBe(DocumentScanOutcome.AlreadyFinished, "the older check was superseded");
        (await InOfficeAsync(() => _scans.GetAsync(first.Id))).State.ShouldBe(DocumentScanState.Superseded);
        _staging.OpenRead(first.StagedFileId).ShouldBeNull("its held file is removed");

        var second = await QueuedScanAsync(rejectedId);
        second!.FileName.ShouldBe("TEST-second.pdf");
        (await ProcessAsync(second.Id)).ShouldBe(DocumentScanOutcome.Clean);
        (await DocumentAsync(rejectedId)).FileName.ShouldBe("TEST-second.pdf");
    }

    [Fact]
    public async Task A_finished_check_run_again_changes_nothing()
    {
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-twice.pdf");
        var scan = await QueuedScanAsync(dto.Id);
        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);
        var mails = _mail.Sent.Count;

        (await ProcessAsync(scan.Id)).ShouldBe(DocumentScanOutcome.AlreadyFinished);

        await _storage.Received(1).SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
        _mail.Sent.Count.ShouldBe(mails, "a rerun (a crashed worker, a sweeper pickup) sends nothing twice");
    }

    // ------------------------------------------------------------------ content hash (2026-12-21)

    [Fact]
    public async Task A_clean_check_records_the_sha256_of_exactly_the_bytes_that_were_stored()
    {
        var stored = StorageReads();
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-hash.pdf");
        var scan = await QueuedScanAsync(dto.Id);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        var document = await DocumentAsync(dto.Id);
        stored.Single().ShouldBe(PdfBytes, "the storage client received the whole file");
        document.ContentSha256.ShouldBe(Sha256Of(stored.Single()));
        document.ContentSha256.ShouldBe(Sha256Of(PdfBytes), "and that is the hash of the source bytes");
        document.ContentSha256!.Length.ShouldBe(64);
    }

    [Fact]
    public async Task A_replacement_keeps_the_old_hash_on_its_version_row_and_the_document_takes_the_new_one()
    {
        var oldHash = new string('1', 64);
        var stored = StorageReads();
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InsertRejectedAsync(appointmentId);
        await InOfficeAsync(async () =>
        {
            var row = await _documentRepository.GetAsync(rejectedId);
            row.ContentSha256 = oldHash;
            await _documentRepository.UpdateAsync(row, autoSave: true);
        });
        await ReplaceAsync(rejectedId, "TEST-new.pdf");
        var scan = await QueuedScanAsync(rejectedId);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        (await DocumentAsync(rejectedId)).ContentSha256.ShouldBe(Sha256Of(stored.Single()));
        var version = (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == rejectedId))).ShouldHaveSingleItem();
        version.ContentSha256.ShouldBe(oldHash, "the superseded file keeps its own hash");
    }

    [Fact]
    public async Task A_replacement_whose_hash_cannot_be_vouched_for_leaves_the_document_null_not_the_old_hash()
    {
        var oldHash = new string('2', 64);
        StorageReads(sloppy: true);
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InsertRejectedAsync(appointmentId);
        await InOfficeAsync(async () =>
        {
            var row = await _documentRepository.GetAsync(rejectedId);
            row.ContentSha256 = oldHash;
            await _documentRepository.UpdateAsync(row, autoSave: true);
        });
        await ReplaceAsync(rejectedId, "TEST-new.pdf");
        var scan = await QueuedScanAsync(rejectedId);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        (await DocumentAsync(rejectedId)).ContentSha256.ShouldBeNull("the old file's hash must never describe the new file");
        (await InOfficeAsync(() => _versions.GetListAsync(v => v.AppointmentDocumentId == rejectedId)))
            .ShouldHaveSingleItem().ContentSha256.ShouldBe(oldHash);
    }

    [Fact]
    public async Task A_storage_read_that_seeks_back_to_the_start_still_records_the_right_hash()
    {
        // A retry inside the storage client re-reads from the top: the answer must still be one clean pass.
        var stored = StorageReads(rereadFromTop: true);
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-retry.pdf");
        var scan = await QueuedScanAsync(dto.Id);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean);

        stored.Single().ShouldBe(PdfBytes);
        (await DocumentAsync(dto.Id)).ContentSha256.ShouldBe(Sha256Of(PdfBytes));
    }

    [Fact]
    public async Task A_storage_read_that_skips_or_repeats_part_of_the_file_records_no_hash_and_warns()
    {
        var logs = new RecordingLoggerProvider();
        GetRequiredService<ILoggerFactory>().AddProvider(logs);
        StorageReads(sloppy: true);
        var appointmentId = await CreateAppointmentAsync();
        var dto = await UploadAsync(appointmentId, "TEST-sloppy.pdf");
        var scan = await QueuedScanAsync(dto.Id);

        (await ProcessAsync(scan!.Id)).ShouldBe(DocumentScanOutcome.Clean, "a missing hash never blocks the upload");

        var document = await DocumentAsync(dto.Id);
        document.Status.ShouldBe(DocumentStatus.Accepted);
        document.ContentSha256.ShouldBeNull("null, never a wrong hash");
        logs.Entries.ShouldContain(e => e.Message.Contains("no content hash recorded", StringComparison.Ordinal));
    }

    /// <summary>
    /// Makes the storage stand-in read the stream it is given, as the MinIO client does, and returns what it
    /// received. <paramref name="sloppy"/> reads a part twice and skips another, <paramref name="rereadFromTop"/>
    /// reads half, seeks back to 0 and reads it all.
    /// </summary>
    private List<byte[]> StorageReads(bool sloppy = false, bool rereadFromTop = false)
    {
        var received = new List<byte[]>();
        _storage.SaveAsync(Arg.Any<string>(), Arg.Any<Stream>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var stream = call.Arg<Stream>();
                var buffer = new byte[16];
                if (sloppy)
                {
                    await stream.ReadExactlyAsync(buffer);
                    stream.Position = 8;
                    await stream.ReadExactlyAsync(buffer);
                    received.Add(PdfBytes);
                    return;
                }

                if (rereadFromTop)
                {
                    await stream.ReadExactlyAsync(buffer);
                    stream.Position = 0;
                }

                using var all = new MemoryStream();
                await stream.CopyToAsync(all);
                received.Add(all.ToArray());
            });
        return received;
    }

    private static string Sha256Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // ------------------------------------------------------------------ helpers

    private async Task<AppointmentDocumentDto> UploadAsync(Guid appointmentId, string fileName)
    {
        // A signed-in uploader, so "the uploader is told" has someone to tell.
        using (WithCurrentUser.Run(_principal, IdentityUsersTestData.ApplicantAttorney1UserId, IdentityUsersTestData.ApplicantAttorneyRoleName))
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var content = new MemoryStream(PdfBytes);
            return await _documents.UploadStreamAsync(appointmentId, fileName, fileName, "application/pdf", PdfBytes.Length, content);
        }
    }

    private async Task ReplaceAsync(Guid documentId, string fileName)
    {
        using (WithCurrentUser.Run(_principal, IdentityUsersTestData.ApplicantAttorney1UserId, IdentityUsersTestData.ApplicantAttorneyRoleName))
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var content = new MemoryStream(PdfBytes);
            await _documents.ReplaceRejectedDocumentAsync(documentId, fileName, "application/pdf", PdfBytes.Length, content);
        }
    }

    private async Task UploadPackageAsync(Guid documentId, string fileName)
    {
        using (WithCurrentUser.Run(_principal, IdentityUsersTestData.ApplicantAttorney1UserId, IdentityUsersTestData.ApplicantAttorneyRoleName))
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var content = new MemoryStream(PdfBytes);
            await _documents.UploadPackageDocumentAsync(documentId, fileName, "application/pdf", PdfBytes.Length, content);
        }
    }

    private async Task<DocumentScanOutcome> ProcessAsync(Guid scanId)
    {
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            return await _processor.ProcessAsync(scanId);
        }
    }

    private Task<AppointmentDocument> DocumentAsync(Guid id) => InOfficeAsync(() => _documentRepository.GetAsync(id));

    private Task<AppointmentDocumentScan?> QueuedScanAsync(Guid documentId) =>
        InOfficeAsync(async () => (await _scans.GetListAsync(s => s.AppointmentDocumentId == documentId && s.State == DocumentScanState.Queued))
            .OrderByDescending(s => s.CreationTime).FirstOrDefault());

    private Task<Guid> InsertRejectedAsync(Guid appointmentId) =>
        InOfficeAsync(async () =>
        {
            var row = new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Rejected scan", "TEST-old.pdf",
                blobName: $"TEST-{appointmentId:N}-old", contentType: "application/pdf", fileSize: 20,
                uploadedByUserId: IdentityUsersTestData.ApplicantAttorney1UserId)
            {
                IsAdHoc = true,
                Status = DocumentStatus.Rejected,
                RejectionReason = "TEST-unreadable",
            };
            await _documentRepository.InsertAsync(row, autoSave: true);
            return row.Id;
        });

    private async Task<Guid> CreateAppointmentAsync()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var appointmentId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        var booker = IdentityUsersTestData.ApplicantAttorney1UserId;
        var email = $"pt-{token}@example.test";
        await InOfficeAsync(async () =>
        {
            await _patientRepository.InsertAsync(new Patient(
                id: patientId,
                stateId: null,
                appointmentLanguageId: null,
                identityUserId: null,
                tenantId: TenantsTestData.TenantARef,
                firstName: $"TEST-{token}",
                lastName: $"TEST-{token}",
                email: email,
                genderId: (Gender)PatientsTestData.PatientGenderIdValue,
                dateOfBirth: PatientsTestData.FixedDateOfBirth,
                phoneNumberTypeId: (PhoneNumberType)PatientsTestData.PatientPhoneNumberTypeIdValue), autoSave: true);

            var appointment = new Appointment(
                id: appointmentId,
                patientId: patientId,
                identityUserId: booker,
                appointmentTypeId: LocationsTestData.AppointmentType1Id,
                locationId: LocationsTestData.Location1Id,
                doctorAvailabilityId: DoctorAvailabilitiesTestData.Slot1Id,
                appointmentDate: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                requestConfirmationNumber: $"A9-SC-{token}",
                appointmentStatus: AppointmentStatusType.Approved)
            {
                TenantId = TenantsTestData.TenantARef,
                PatientEmail = email,
            };
            appointment.RecordBookedBy(booker);
            await _appointmentRepository.InsertAsync(appointment, autoSave: true);
        });
        return appointmentId;
    }

    private async Task InOfficeAsync(Func<Task> action) =>
        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                await action();
            }
        });

    private async Task<T> InOfficeAsync<T>(Func<Task<T>> action) =>
        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                return await action();
            }
        });

    /// <summary>The real staging store, with a switch that makes it report its folder unreadable.</summary>
    private sealed class SwitchableStaging : IUploadStagingStore
    {
        private readonly IUploadStagingStore _inner;

        public SwitchableStaging(IUploadStagingStore inner) => _inner = inner;

        public bool Down { get; set; }

        public Task<string> WriteAsync(Stream content, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(content, cancellationToken);

        public Task<string> CreateReservedAsync(CancellationToken cancellationToken = default) =>
            _inner.CreateReservedAsync(cancellationToken);

        public Task<long> WriteAtAsync(string stagedFileId, long offset, Stream content, long maxBytes, CancellationToken cancellationToken = default) =>
            _inner.WriteAtAsync(stagedFileId, offset, content, maxBytes, cancellationToken);

        public long? GetLength(string stagedFileId) => _inner.GetLength(stagedFileId);

        public Stream? OpenRead(string stagedFileId) =>
            Down ? throw new UploadStagingUnavailableException("TEST: folder unreadable") : _inner.OpenRead(stagedFileId);

        public void Delete(string stagedFileId) => _inner.Delete(stagedFileId);

        public void MoveToQuarantine(string stagedFileId) => _inner.MoveToQuarantine(stagedFileId);

        public int PurgeQuarantine(DateTime olderThanUtc) => _inner.PurgeQuarantine(olderThanUtc);

        public IReadOnlyList<StagedFileInfo> ListStaged() => _inner.ListStaged();
    }

    /// <summary>A scanner whose next verdict each test sets; it reads the whole stream, as clamd does.</summary>
    private sealed class ScriptedScanner : IUploadScanner
    {
        public Func<UploadScanResult> Next { get; set; } = () => UploadScanResult.Clean;

        public async Task<UploadScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default)
        {
            await content.CopyToAsync(Stream.Null, cancellationToken);
            return Next();
        }

        /// <summary>The budget each background scan was given, in order.</summary>
        public List<TimeSpan> Budgets { get; } = new();

        public Task<UploadScanResult> ScanAsync(Stream content, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Budgets.Add(timeout);
            return ScanAsync(content, cancellationToken);
        }
    }
}
