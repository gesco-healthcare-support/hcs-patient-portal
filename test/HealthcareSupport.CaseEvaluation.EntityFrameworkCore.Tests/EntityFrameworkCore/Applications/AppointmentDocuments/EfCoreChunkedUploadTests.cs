using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;
using HealthcareSupport.CaseEvaluation.Patients;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.Settings;
using HealthcareSupport.CaseEvaluation.TestData;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Volo.Abp.SettingManagement;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The chunked, resumable upload end to end on a real database and a real staging folder (release 2, large uploads).
/// </summary>
/// <remarks>
/// <para>Storage is a recorder, so "no MinIO write before the scan" is a fact about the one call that would store.
/// The read-access guard is a stand-in that admits everyone, so what refuses a stranger in these tests is the
/// session's OWN owner check, and a test can make the guard refuse to prove it is asked again on every call.
/// The harness allows every permission, so the uploader counts as staff.</para>
/// <para>Files are synthetic (a PDF header and zeros); sessions declare 16 MiB + 100 bytes, which is 3 chunks.</para>
/// </remarks>
public class EfCoreChunkedUploadTests
    : CaseEvaluationApplicationTestBase<CaseEvaluationEntityFrameworkCoreTestModule>
{
    private const int Chunk = UploadSessionConsts.ChunkSizeBytes;
    private const long ThreeChunks = 2L * Chunk + 100;

    private readonly UploadStagingOptions _options = new()
    {
        RootPath = Path.Combine(Path.GetTempPath(), "chunked-upload-tests-" + Guid.NewGuid().ToString("N")),
    };

    private readonly IBlobContainer<AppointmentDocumentsContainer> _storage = Substitute.For<IBlobContainer<AppointmentDocumentsContainer>>();
    private readonly IStagingDiskProbe _disk = Substitute.For<IStagingDiskProbe>();
    private readonly AppointmentReadAccessGuard _guard = Substitute.For<AppointmentReadAccessGuard>(null!, null!, null!, null!, null!);
    private double _freePercent = 80;

    private readonly IAppointmentDocumentsAppService _documents;
    private readonly IDocumentUploadSessionsAppService _sessions;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IRepository<AppointmentDocumentScan, Guid> _scans;
    private readonly IRepository<AppointmentDocumentUploadSession, Guid> _sessionRepository;
    private readonly IAppointmentRepository _appointmentRepository;
    private readonly IRepository<Patient, Guid> _patientRepository;
    private readonly IUploadStagingStore _staging;
    private readonly ISettingManager _settings;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principal;
    private readonly UploadSessionActivityGate _gate;

    private static readonly Guid UserA = IdentityUsersTestData.ApplicantAttorney1UserId;
    private static readonly Guid UserB = Guid.Parse("b0b0b0b0-0000-0000-0000-00000000000b");

    protected override void AfterAddApplication(IServiceCollection services)
    {
        _disk.FreeSpacePercent().Returns(_ => _freePercent);
        services.Replace(ServiceDescriptor.Singleton(_storage));
        services.Replace(ServiceDescriptor.Singleton(Options.Create(_options)));
        services.Replace(ServiceDescriptor.Singleton(_disk));
        services.Replace(ServiceDescriptor.Singleton(_guard));
    }

    public EfCoreChunkedUploadTests()
    {
        _documents = GetRequiredService<IAppointmentDocumentsAppService>();
        _sessions = GetRequiredService<IDocumentUploadSessionsAppService>();
        _documentRepository = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _scans = GetRequiredService<IRepository<AppointmentDocumentScan, Guid>>();
        _sessionRepository = GetRequiredService<IRepository<AppointmentDocumentUploadSession, Guid>>();
        _appointmentRepository = GetRequiredService<IAppointmentRepository>();
        _patientRepository = GetRequiredService<IRepository<Patient, Guid>>();
        _staging = GetRequiredService<IUploadStagingStore>();
        _settings = GetRequiredService<ISettingManager>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _principal = GetRequiredService<ICurrentPrincipalAccessor>();
        _gate = GetRequiredService<UploadSessionActivityGate>();
    }

    // ------------------------------------------------------------------ the switch

    [Fact]
    public async Task With_the_switch_off_a_session_is_refused_with_its_code_and_nothing_is_opened()
    {
        var appointmentId = await CreateAppointmentAsync();

        var ex = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled);
        (await SessionCountAsync()).ShouldBe(0);
        Directory.Exists(Path.Combine(_options.RootPath, "staged")).ShouldBeFalse("no held file was reserved");
    }

    [Fact]
    public async Task The_10_MB_single_request_route_is_unchanged_by_the_new_code_and_the_switch()
    {
        var appointmentId = await CreateAppointmentAsync();
        var tenMegabytes = 10L * 1024 * 1024;

        var accepted = await AsAsync(UserA, () => _documents.UploadStreamAsync(
            appointmentId, "TEST-ten", "TEST-ten.pdf", "application/pdf", tenMegabytes, new MemoryStream(Pdf((int)tenMegabytes))));
        accepted.Status.ShouldBe(DocumentStatus.Scanning);

        var tooBig = await CatchAsync(() => AsAsync(UserA, () => _documents.UploadStreamAsync(
            appointmentId, "TEST-big", "TEST-big.pdf", "application/pdf", tenMegabytes + 1, new MemoryStream(Pdf(100)))));
        tooBig.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileTooLarge);
    }

    [Fact]
    public async Task With_the_switch_on_a_session_opens_with_an_empty_held_file_and_a_zeroed_bitmap()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();

        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks);

        created.ChunkSize.ShouldBe(Chunk);
        created.TotalChunks.ShouldBe(3);
        var row = await SessionAsync(created.SessionId);
        row.Status.ShouldBe(UploadSessionStatus.Open);
        row.CreatedByUserId.ShouldBe(UserA);
        row.ReceivedChunks().ShouldBeEmpty();
        _staging.GetLength(row.StagedFileId).ShouldBe(0);
    }

    [Fact]
    public async Task A_session_opened_while_on_still_completes_after_the_switch_is_turned_off()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks);
        await SendAllAsync(UserA, appointmentId, created.SessionId, Pdf((int)ThreeChunks), order: new[] { 0 });

        await SetOfficeAsync(false);

        await SendAllAsync(UserA, appointmentId, created.SessionId, Pdf((int)ThreeChunks), order: new[] { 1, 2 });
        var dto = await CompleteAsync(UserA, appointmentId, created.SessionId);
        dto.Status.ShouldBe(DocumentStatus.Scanning);
        var refused = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-b.pdf", ThreeChunks));
        refused.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled, "new sessions are refused from then on");
    }

    // ------------------------------------------------------------------ chunks

    [Fact]
    public async Task Chunks_arrive_out_of_order_and_twice_then_complete_hands_the_same_held_file_to_the_virus_check()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks);
        var data = Pdf((int)ThreeChunks);

        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 2, 0, 1, 1 });

        var status = await StatusAsync(UserA, appointmentId, created.SessionId);
        status.ReceivedChunks.ShouldBe(new[] { 0, 1, 2 });
        status.MissingChunks.ShouldBeEmpty();

        var dto = await CompleteAsync(UserA, appointmentId, created.SessionId);

        dto.Status.ShouldBe(DocumentStatus.Scanning);
        var session = await SessionAsync(created.SessionId);
        session.Status.ShouldBe(UploadSessionStatus.Completed);
        session.CompletedDocumentId.ShouldBe(dto.Id);
        var scan = (await InOfficeAsync(() => _scans.GetListAsync(s => s.AppointmentDocumentId == dto.Id))).ShouldHaveSingleItem();
        scan.State.ShouldBe(DocumentScanState.Queued);
        scan.StagedFileId.ShouldBe(session.StagedFileId, "the file the chunks were written into IS the held file: nothing was copied");
        scan.FileSize.ShouldBe(ThreeChunks);
        _staging.GetLength(scan.StagedFileId).ShouldBe(ThreeChunks);
        await _storage.DidNotReceiveWithAnyArgs().SaveAsync(default!, default(Stream)!, default, default);
        (await DocumentAsync(dto.Id)).UploadedByUserId.ShouldBe(UserA, "the document carries its uploader, as a small upload's does");
        scan.UploadedByUserId.ShouldBe(UserA);
        await using var held = _staging.OpenRead(scan.StagedFileId);
        var back = new byte[data.Length];
        await held!.ReadExactlyAsync(back);
        back.ShouldBe(data);
    }

    [Fact]
    public async Task Resume_status_lists_exactly_the_missing_chunks()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks);
        await SendAllAsync(UserA, appointmentId, created.SessionId, Pdf((int)ThreeChunks), order: new[] { 0, 2 });

        var status = await StatusAsync(UserA, appointmentId, created.SessionId);

        status.ReceivedChunks.ShouldBe(new[] { 0, 2 });
        status.MissingChunks.ShouldBe(new[] { 1 });
        status.Status.ShouldBe(UploadSessionStatus.Open);
        status.TotalChunks.ShouldBe(3);
    }

    [Fact]
    public async Task A_short_chunk_that_is_not_the_last_is_refused_and_not_recorded()
    {
        var (appointmentId, created, data) = await OpenAsync();

        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, 1, data.AsMemory(Chunk, Chunk - 10).ToArray()));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        (await SessionAsync(created.SessionId)).IsChunkReceived(1).ShouldBeFalse();
    }

    [Fact]
    public async Task A_short_chunk_with_no_declared_length_is_refused_by_the_bytes_actually_written()
    {
        var (appointmentId, created, data) = await OpenAsync();
        var shortBody = data.AsMemory(Chunk, Chunk - 10).ToArray();

        // A chunked-transfer request carries no Content-Length, so only the bytes written can say it is short.
        var ex = await CatchAsync(() => AsAsync(UserA, async () =>
        {
            await _sessions.UploadChunkAsync(appointmentId, created.SessionId, 1, new MemoryStream(shortBody), contentLength: null);
            return 0;
        }));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        (await SessionAsync(created.SessionId)).IsChunkReceived(1).ShouldBeFalse();
    }

    [Fact]
    public async Task A_chunk_longer_than_it_may_be_is_refused_and_the_file_is_never_written_past_its_end()
    {
        var (appointmentId, created, data) = await OpenAsync();

        // The last chunk may be 100 bytes; send 5,000.
        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, 2, new byte[5_000]));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        (_staging.GetLength((await SessionAsync(created.SessionId)).StagedFileId) ?? 0).ShouldBeLessThanOrEqualTo(2L * Chunk + 100);
        (await SessionAsync(created.SessionId)).IsChunkReceived(2).ShouldBeFalse();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(100)]
    public async Task A_chunk_past_the_end_of_the_file_is_refused(int index)
    {
        var (appointmentId, created, _) = await OpenAsync();

        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, index, new byte[10]));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
    }

    [Fact]
    public async Task A_declared_content_length_that_is_not_the_chunk_length_is_refused_before_a_byte_is_read()
    {
        var (appointmentId, created, data) = await OpenAsync();
        var body = new TrackingStream(new MemoryStream(data, 0, Chunk));

        var ex = await CatchAsync(() => AsAsync(UserA, async () =>
        {
            await _sessions.UploadChunkAsync(appointmentId, created.SessionId, 0, body, contentLength: Chunk - 1);
            return 0;
        }));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        body.BytesRead.ShouldBe(0);
    }

    [Fact]
    public async Task A_chunk_for_an_expired_session_is_refused()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await BackdateAsync(created.SessionId, "LastActivityAt", DateTime.UtcNow.AddHours(-49));

        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, 0, data.AsMemory(0, Chunk).ToArray()));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen);
        (await StatusAsync(UserA, appointmentId, created.SessionId)).Status.ShouldBe(UploadSessionStatus.Expired);
    }

    [Fact]
    public async Task A_program_renamed_pdf_is_refused_with_its_first_chunk_and_the_session_and_file_are_gone()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-evil.pdf", ThreeChunks);
        var stagedId = (await SessionAsync(created.SessionId)).StagedFileId;
        var program = new byte[Chunk];
        program[0] = (byte)'M';
        program[1] = (byte)'Z';

        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, 0, program));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Aborted);
        _staging.GetLength(stagedId).ShouldBeNull("the held file was deleted");
    }

    // ------------------------------------------------------------------ ownership

    [Fact]
    public async Task Another_user_holding_a_known_session_id_gets_exactly_the_refusal_an_unknown_id_gets_on_every_call()
    {
        var (appointmentId, created, data) = await OpenAsync();
        var chunk0 = data.AsMemory(0, Chunk).ToArray();

        foreach (var call in new Func<Guid, Task>[]
        {
            id => SendChunkAsync(UserB, appointmentId, id, 0, chunk0),
            id => StatusAsync(UserB, appointmentId, id),
            id => AbortAsync(UserB, appointmentId, id),
            id => CompleteAsync(UserB, appointmentId, id),
        })
        {
            var known = await CatchAsync(() => call(created.SessionId));
            var unknown = await CatchAsync(() => call(Guid.NewGuid()));

            known.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
            known.Code.ShouldBe(unknown.Code);
            known.Message.ShouldBe(unknown.Message);
        }

        var row = await SessionAsync(created.SessionId);
        row.Status.ShouldBe(UploadSessionStatus.Open, "a stranger could not abort it");
        row.ReceivedChunks().ShouldBeEmpty("a stranger could not write into it");
    }

    [Fact]
    public async Task A_session_id_used_against_another_appointment_is_refused_like_an_unknown_one()
    {
        var (_, created, data) = await OpenAsync();
        var other = await CreateAppointmentAsync();

        var ex = await CatchAsync(() => SendChunkAsync(UserA, other, created.SessionId, 0, data.AsMemory(0, Chunk).ToArray()));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
    }

    [Fact]
    public async Task The_read_guard_is_asked_again_on_every_call_so_a_creator_who_lost_access_is_refused()
    {
        var (appointmentId, created, data) = await OpenAsync();
        _guard.EnsureCanReadAsync(appointmentId).Returns(_ => Task.FromException(new BusinessException("TEST:Refused")));

        foreach (var call in new Func<Task>[]
        {
            () => SendChunkAsync(UserA, appointmentId, created.SessionId, 0, data.AsMemory(0, Chunk).ToArray()),
            () => StatusAsync(UserA, appointmentId, created.SessionId),
            () => AbortAsync(UserA, appointmentId, created.SessionId),
            () => CompleteAsync(UserA, appointmentId, created.SessionId),
        })
        {
            (await CatchAsync(call)).Code.ShouldBe("TEST:Refused");
        }

        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Open);
    }

    // ------------------------------------------------------------------ complete

    [Fact]
    public async Task Complete_with_a_chunk_missing_is_refused_and_hands_nothing_over()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 2 });

        var ex = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsIncomplete);
        (await InOfficeAsync(() => _scans.GetListAsync())).ShouldBeEmpty();
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldBeEmpty();
        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Open, "the uploader can send the missing chunk and try again");
    }

    [Fact]
    public async Task Complete_when_the_held_file_is_not_the_declared_size_is_refused_before_any_check_or_hand_over()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 1, 2 });
        var path = StagedPath((await SessionAsync(created.SessionId)).StagedFileId);
        using (var truncate = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            truncate.SetLength(ThreeChunks - 1);
        }

        var ex = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSizeMismatch);
        (await InOfficeAsync(() => _scans.GetListAsync())).ShouldBeEmpty();
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldBeEmpty();
    }

    [Fact]
    public async Task Complete_on_a_file_that_is_not_the_type_its_name_says_is_refused_and_the_held_file_is_deleted()
    {
        // A .docx whose bytes start like a zip but are not an Office package: the first chunk's header check
        // passes, and the whole-file check at complete refuses it.
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-fake.docx", ThreeChunks);
        var data = new byte[ThreeChunks];
        data[0] = 0x50;
        data[1] = 0x4B;
        data[2] = 0x03;
        data[3] = 0x04;
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 1, 2 });
        var stagedId = (await SessionAsync(created.SessionId)).StagedFileId;

        var ex = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Aborted);
        _staging.GetLength(stagedId).ShouldBeNull();
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_second_complete_returns_the_same_document_and_makes_nothing_new()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 1, 2 });

        var first = await CompleteAsync(UserA, appointmentId, created.SessionId);
        var second = await CompleteAsync(UserA, appointmentId, created.SessionId);

        second.Id.ShouldBe(first.Id);
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldHaveSingleItem();
        (await InOfficeAsync(() => _scans.GetListAsync())).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_complete_that_overlaps_another_complete_is_told_to_wait_and_then_gets_the_same_document()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 1, 2 });

        _gate.TryBeginComplete(created.SessionId, DateTime.UtcNow).ShouldBeTrue("the first complete is under way");
        var overlapping = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));
        overlapping.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkStillArriving);
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldBeEmpty();

        _gate.AbandonComplete(created.SessionId);
        var first = await CompleteAsync(UserA, appointmentId, created.SessionId);
        var again = await CompleteAsync(UserA, appointmentId, created.SessionId);

        again.Id.ShouldBe(first.Id);
        (await InOfficeAsync(() => _documentRepository.GetListAsync())).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_chunk_arriving_while_complete_is_under_way_is_refused()
    {
        var (appointmentId, created, data) = await OpenAsync();
        _gate.TryBeginComplete(created.SessionId, DateTime.UtcNow).ShouldBeTrue();

        var ex = await CatchAsync(() => SendChunkAsync(UserA, appointmentId, created.SessionId, 0, data.AsMemory(0, Chunk).ToArray()));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen);
    }

    [Fact]
    public async Task Complete_while_a_chunk_is_still_being_written_is_told_to_wait()
    {
        var (appointmentId, created, data) = await OpenAsync();
        await SendAllAsync(UserA, appointmentId, created.SessionId, data, order: new[] { 0, 1, 2 });
        _gate.TryBeginChunk(created.SessionId, DateTime.UtcNow).ShouldBeTrue();

        var ex = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsChunkStillArriving);
        _gate.EndChunk(created.SessionId);
    }

    [Fact]
    public async Task Replacing_a_rejected_document_goes_through_the_same_core_and_keeps_the_document()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var rejectedId = await InsertRejectedAsync(appointmentId);
        var created = await AsAsync(UserA, () => _sessions.CreateUploadSessionAsync(appointmentId,
            new AppointmentDocumentUploadSessionCreateDto { FileName = "TEST-new.pdf", FileSize = ThreeChunks, ReplaceDocumentId = rejectedId }));
        await SendAllAsync(UserA, appointmentId, created.SessionId, Pdf((int)ThreeChunks), order: new[] { 0, 1, 2 });

        var dto = await CompleteAsync(UserA, appointmentId, created.SessionId);

        dto.Id.ShouldBe(rejectedId);
        dto.Status.ShouldBe(DocumentStatus.Scanning);
        (await InOfficeAsync(() => _scans.GetListAsync())).ShouldHaveSingleItem().IsReplacement.ShouldBeTrue();
    }

    [Fact]
    public async Task Replacing_a_document_that_is_not_rejected_is_refused_at_create()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var accepted = await AsAsync(UserA, () => _documents.UploadStreamAsync(
            appointmentId, "TEST-x", "TEST-x.pdf", "application/pdf", 200, new MemoryStream(Pdf(200))));

        var ex = await CatchAsync(() => AsAsync(UserA, () => _sessions.CreateUploadSessionAsync(appointmentId,
            new AppointmentDocumentUploadSessionCreateDto { FileName = "TEST-new.pdf", FileSize = ThreeChunks, ReplaceDocumentId = accepted.Id })));

        ex.ShouldNotBeNull();
        (await SessionCountAsync()).ShouldBe(0);
    }

    // ------------------------------------------------------------------ ceilings

    [Fact]
    public async Task A_declared_size_over_the_office_ceiling_is_refused_at_create_and_exactly_the_ceiling_is_accepted()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();

        // SetOfficeAsync(true) stores no megabytes, so the office resolves to the DEFAULT (not the maximum --
        // the real ISettingManager returns the defined default). That default now binds well before the 2 GB
        // code constant, so BOTH the refusal edge and the error CODE moved: it is OfficeLimitExceeded now,
        // not FileTooLarge. Previously default == maximum == 2048 MiB, which exceeded CeilingBytes, so the
        // code constant won and this test declared CeilingBytes.
        var officeCeiling = (long)UploadSessionConsts.DefaultOfficeMegabytes * 1024 * 1024;
        var over = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", officeCeiling + 1));
        over.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded);

        var edge = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", officeCeiling);
        edge.TotalChunks.ShouldBe((int)((officeCeiling + UploadSessionConsts.ChunkSizeBytes - 1) / UploadSessionConsts.ChunkSizeBytes));
        var empty = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-b.pdf", 0));
        empty.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
    }

    [Fact]
    public async Task A_250_MB_office_limit_refuses_one_byte_over_at_create_and_accepts_250_MB_exactly()
    {
        await SetOfficeAsync(true, megabytes: 250);
        var appointmentId = await CreateAppointmentAsync();
        const long limit = 250L * 1024 * 1024;

        var over = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", limit + 1));

        over.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded);
        over.Data["MaxMegabytes"].ShouldBe(250L);
        (await CreateSessionAsync(UserA, appointmentId, "TEST-b.pdf", limit)).TotalChunks.ShouldBe(32);
    }

    [Fact]
    public async Task An_office_limit_lowered_after_the_session_opened_is_enforced_at_complete_on_the_bytes_held()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        const long size = 12L * 1024 * 1024; // 2 chunks
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", size);
        await SendAllAsync(UserA, appointmentId, created.SessionId, Pdf((int)size), order: new[] { 0, 1 });

        await SetOfficeAsync(true, megabytes: 11);
        var ex = await CatchAsync(() => CompleteAsync(UserA, appointmentId, created.SessionId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded);
        (await InOfficeAsync(() => _scans.GetListAsync())).ShouldBeEmpty();

        await SetOfficeAsync(true, megabytes: 12);
        (await CompleteAsync(UserA, appointmentId, created.SessionId)).Status.ShouldBe(DocumentStatus.Scanning);
    }

    [Fact]
    public async Task The_size_limit_is_per_office_and_defaults_to_the_office_maximum()
    {
        // Nothing stored for the office, so it resolves to the DEFAULT. That is the number a caller actually
        // meets, and it now binds BEFORE the 2 GB code constant. Previously default == maximum == 2048 MiB,
        // which exceeded CeilingBytes, so the constant won and this test declared CeilingBytes.
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var officeCeiling = (long)UploadSessionConsts.DefaultOfficeMegabytes * 1024 * 1024;
        officeCeiling.ShouldBeLessThan(UploadSessionConsts.CeilingBytes, "the office default binds first");

        (await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", officeCeiling)).ShouldNotBeNull();
        (await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-b.pdf", officeCeiling + 1)))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded);
    }

    // ------------------------------------------------------------------ back-pressure

    [Fact]
    public async Task A_fourth_open_session_for_one_user_waits_with_a_429_code()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        for (var i = 0; i < 3; i++)
        {
            await CreateSessionAsync(UserA, appointmentId, $"TEST-{i}.pdf", ThreeChunks);
        }

        var ex = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-4.pdf", ThreeChunks));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser);
        UploadSessionConsts.IsBackPressureCode(ex.Code).ShouldBeTrue();
        (await CreateSessionAsync(UserB, appointmentId, "TEST-other.pdf", ThreeChunks)).ShouldNotBeNull("another user is not held up by the first");
    }

    [Fact]
    public async Task An_abandoned_session_that_is_past_its_time_does_not_count_against_its_user()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var first = await CreateSessionAsync(UserA, appointmentId, "TEST-0.pdf", ThreeChunks);
        await CreateSessionAsync(UserA, appointmentId, "TEST-1.pdf", ThreeChunks);
        await CreateSessionAsync(UserA, appointmentId, "TEST-2.pdf", ThreeChunks);
        await BackdateAsync(first.SessionId, "LastActivityAt", DateTime.UtcNow.AddHours(-49));

        (await CreateSessionAsync(UserA, appointmentId, "TEST-3.pdf", ThreeChunks)).ShouldNotBeNull();
    }

    [Fact]
    public async Task An_eleventh_open_session_in_one_office_waits_even_from_a_different_user()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        for (var i = 0; i < 10; i++)
        {
            await CreateSessionAsync(Guid.NewGuid(), appointmentId, $"TEST-{i}.pdf", ThreeChunks);
        }

        var ex = await CatchAsync(() => CreateSessionAsync(Guid.NewGuid(), appointmentId, "TEST-11.pdf", ThreeChunks));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForOffice);
    }

    [Fact]
    public async Task The_staged_bytes_quota_counts_declared_sizes_so_slow_sessions_cannot_overfill_it()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        _options.StagedQuotaBytes = 600L * 1000 * 1000;
        await CreateSessionAsync(UserA, appointmentId, "TEST-0.pdf", 200_000_000);
        await CreateSessionAsync(UserA, appointmentId, "TEST-1.pdf", 200_000_000);
        await CreateSessionAsync(UserA, appointmentId, "TEST-2.pdf", 200_000_000);

        // Nothing has been uploaded to any of them: the reservation is what counts.
        var ex = await CatchAsync(() => CreateSessionAsync(UserB, appointmentId, "TEST-3.pdf", 1_000));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached);
    }

    [Fact]
    public async Task An_aborted_or_expired_session_gives_its_reserved_bytes_back_to_the_quota()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        _options.StagedQuotaBytes = 400L * 1000 * 1000;
        var first = await CreateSessionAsync(UserA, appointmentId, "TEST-0.pdf", 200_000_000);
        var second = await CreateSessionAsync(UserA, appointmentId, "TEST-1.pdf", 200_000_000);
        (await CatchAsync(() => CreateSessionAsync(UserB, appointmentId, "TEST-2.pdf", 200_000_000)))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached);

        // Abort frees its reservation at once.
        await AbortAsync(UserA, appointmentId, first.SessionId);
        (await CreateSessionAsync(UserB, appointmentId, "TEST-2.pdf", 200_000_000)).ShouldNotBeNull();
        (await CatchAsync(() => CreateSessionAsync(UserB, appointmentId, "TEST-3.pdf", 200_000_000)))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached);

        // So does a session idle past its time, even before the housekeeping job has swept it.
        await BackdateAsync(second.SessionId, "LastActivityAt", DateTime.UtcNow.AddHours(-49));
        (await CreateSessionAsync(UserB, appointmentId, "TEST-3.pdf", 200_000_000)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_staging_drive_with_less_than_15_percent_free_refuses_new_sessions()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        _freePercent = 14.9;

        var ex = await CatchAsync(() => CreateSessionAsync(UserA, appointmentId, "TEST-0.pdf", ThreeChunks));
        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow);

        _freePercent = 15;
        (await CreateSessionAsync(UserA, appointmentId, "TEST-0.pdf", ThreeChunks)).ShouldNotBeNull();
    }

    // ------------------------------------------------------------------ housekeeping

    [Fact]
    public async Task Housekeeping_expires_an_idle_session_and_removes_its_file_and_keeps_an_active_one_even_if_its_file_is_old()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var idle = await CreateSessionAsync(UserA, appointmentId, "TEST-idle.pdf", ThreeChunks);
        var active = await CreateSessionAsync(UserA, appointmentId, "TEST-active.pdf", ThreeChunks);
        var idleFile = (await SessionAsync(idle.SessionId)).StagedFileId;
        var activeFile = (await SessionAsync(active.SessionId)).StagedFileId;
        await BackdateAsync(idle.SessionId, "LastActivityAt", DateTime.UtcNow.AddHours(-49));
        // The active session's file is older than the 2-day orphan age: it must still survive the orphan sweep.
        File.SetLastWriteTimeUtc(StagedPath(activeFile), DateTime.UtcNow.AddDays(-3));

        await WithUnitOfWorkAsync(() => GetRequiredService<UploadStagingHousekeepingJob>().ExecuteAsync());

        (await SessionAsync(idle.SessionId)).Status.ShouldBe(UploadSessionStatus.Expired);
        _staging.GetLength(idleFile).ShouldBeNull();
        (await SessionAsync(active.SessionId)).Status.ShouldBe(UploadSessionStatus.Open);
        _staging.GetLength(activeFile).ShouldBe(0);
    }

    // ------------------------------------------------------------------ the emailed link

    [Fact]
    public async Task The_emailed_link_page_follows_the_switch()
    {
        var appointmentId = await CreateAppointmentAsync();
        var (documentId, code) = await InsertPendingWithCodeAsync(appointmentId);

        var off = await CatchAsync(() => LinkCreateAsync(documentId, code, "203.0.113.1", ThreeChunks));
        off.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled);

        await SetOfficeAsync(true);
        (await LinkCreateAsync(documentId, code, "203.0.113.1", ThreeChunks)).TotalChunks.ShouldBe(3);
    }

    [Fact]
    public async Task The_emailed_link_uploads_and_completes_as_a_replacement_and_a_second_complete_is_the_same_document()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var (documentId, code) = await InsertPendingWithCodeAsync(appointmentId);
        var created = await LinkCreateAsync(documentId, code, "203.0.113.1", ThreeChunks);
        var data = Pdf((int)ThreeChunks);
        for (var i = 0; i < 3; i++)
        {
            var slice = data.AsMemory(i * Chunk, (int)Math.Min(Chunk, data.Length - (long)i * Chunk)).ToArray();
            await AnonAsync(() => _sessions.UploadChunkByVerificationCodeAsync(documentId, code, created.SessionId, i, new MemoryStream(slice), slice.Length));
        }

        var first = await AnonAsync(() => _sessions.CompleteUploadSessionByVerificationCodeAsync(documentId, code, created.SessionId));
        var second = await AnonAsync(() => _sessions.CompleteUploadSessionByVerificationCodeAsync(documentId, code, created.SessionId));

        first.Id.ShouldBe(documentId);
        second.Id.ShouldBe(documentId);
        first.Status.ShouldBe(DocumentStatus.Scanning);
        var scan = (await InOfficeAsync(() => _scans.GetListAsync())).ShouldHaveSingleItem();
        scan.UploadedByUserId.ShouldBeNull("the emailed link is anonymous");
        scan.StatusWhenClean.ShouldBe(DocumentStatus.Uploaded, "never staff-accepted");
    }

    [Fact]
    public async Task The_emailed_link_allows_one_open_session_per_code_and_two_per_address()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var (doc1, code1) = await InsertPendingWithCodeAsync(appointmentId);
        var (doc2, code2) = await InsertPendingWithCodeAsync(appointmentId);
        var (doc3, code3) = await InsertPendingWithCodeAsync(appointmentId);
        await LinkCreateAsync(doc1, code1, "203.0.113.7", ThreeChunks);

        (await CatchAsync(() => LinkCreateAsync(doc1, code1, "203.0.113.8", ThreeChunks)))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForLink);

        await LinkCreateAsync(doc2, code2, "203.0.113.7", ThreeChunks);
        (await CatchAsync(() => LinkCreateAsync(doc3, code3, "203.0.113.7", ThreeChunks)))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForAddress);
    }

    [Fact]
    public async Task Ten_emailed_link_sessions_from_different_codes_and_addresses_cannot_reserve_more_than_the_quota()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        _options.StagedQuotaBytes = 1000L * 1_000_000;
        var links = new List<(Guid Doc, Guid Code)>();
        for (var i = 0; i < 10; i++)
        {
            links.Add(await InsertPendingWithCodeAsync(appointmentId));
        }

        var accepted = 0;
        BusinessException? firstRefusal = null;
        for (var i = 0; i < 10; i++)
        {
            try
            {
                await LinkCreateAsync(links[i].Doc, links[i].Code, $"203.0.113.{10 + i / 2}", 200_000_000);
                accepted++;
            }
            catch (BusinessException ex)
            {
                firstRefusal ??= ex;
            }
        }

        accepted.ShouldBe(5, "5 x 200 MB reserves the 1 GB quota; no more");
        firstRefusal.ShouldNotBeNull().Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached);
    }

    [Fact]
    public async Task Another_code_holding_a_known_emailed_link_session_id_gets_the_refusal_an_unknown_id_gets()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var (doc1, code1) = await InsertPendingWithCodeAsync(appointmentId);
        var (doc2, code2) = await InsertPendingWithCodeAsync(appointmentId);
        var created = await LinkCreateAsync(doc1, code1, "203.0.113.20", ThreeChunks);
        var chunk = new byte[Chunk];

        foreach (var call in new Func<Guid, Task>[]
        {
            id => AnonAsync(() => _sessions.UploadChunkByVerificationCodeAsync(doc2, code2, id, 0, new MemoryStream(chunk), chunk.Length)),
            id => AnonAsync(() => _sessions.GetUploadSessionByVerificationCodeAsync(doc2, code2, id)),
            id => AnonAsync(() => _sessions.AbortUploadSessionByVerificationCodeAsync(doc2, code2, id)),
            id => AnonAsync(() => _sessions.CompleteUploadSessionByVerificationCodeAsync(doc2, code2, id)),
        })
        {
            var known = await CatchAsync(() => call(created.SessionId));
            var unknown = await CatchAsync(() => call(Guid.NewGuid()));
            known.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
            known.Code.ShouldBe(unknown.Code);
            known.Message.ShouldBe(unknown.Message);
        }

        // And the right document with the WRONG code is refused as the code is refused anywhere else.
        (await CatchAsync(() => AnonAsync(() => _sessions.GetUploadSessionByVerificationCodeAsync(doc1, Guid.NewGuid(), created.SessionId))))
            .Code.ShouldBe(CaseEvaluationDomainErrorCodes.DocumentUnauthorizedVerificationCode);
        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Open);
    }

    // ------------------------------------------------------------------ abort

    [Fact]
    public async Task Abort_cancels_the_session_and_removes_the_file_and_a_repeat_is_harmless()
    {
        var (appointmentId, created, _) = await OpenAsync();
        var stagedId = (await SessionAsync(created.SessionId)).StagedFileId;

        await AbortAsync(UserA, appointmentId, created.SessionId);
        await AbortAsync(UserA, appointmentId, created.SessionId);

        (await SessionAsync(created.SessionId)).Status.ShouldBe(UploadSessionStatus.Aborted);
        _staging.GetLength(stagedId).ShouldBeNull();
    }

    // ------------------------------------------------------------------ helpers

    private static byte[] Pdf(int size)
    {
        var bytes = new byte[size];
        var head = System.Text.Encoding.ASCII.GetBytes("%PDF-1.7\n");
        Array.Copy(head, bytes, Math.Min(head.Length, size));
        return bytes;
    }

    private string StagedPath(string stagedFileId) => Path.Combine(_options.RootPath, "staged", stagedFileId + ".bin");

    private async Task<(Guid AppointmentId, AppointmentDocumentUploadSessionDto Created, byte[] Data)> OpenAsync()
    {
        await SetOfficeAsync(true);
        var appointmentId = await CreateAppointmentAsync();
        var created = await CreateSessionAsync(UserA, appointmentId, "TEST-a.pdf", ThreeChunks);
        return (appointmentId, created, Pdf((int)ThreeChunks));
    }

    private Task<AppointmentDocumentUploadSessionDto> CreateSessionAsync(Guid user, Guid appointmentId, string fileName, long size) =>
        AsAsync(user, () => _sessions.CreateUploadSessionAsync(
            appointmentId, new AppointmentDocumentUploadSessionCreateDto { FileName = fileName, FileSize = size }));

    private Task<AppointmentDocumentUploadSessionDto> LinkCreateAsync(Guid documentId, Guid code, string ip, long size) =>
        AnonAsync(() => _sessions.CreateUploadSessionByVerificationCodeAsync(
            documentId, code, ip, new AppointmentDocumentUploadSessionCreateDto { FileName = "TEST-link.pdf", FileSize = size }));

    private Task SendChunkAsync(Guid user, Guid appointmentId, Guid sessionId, int index, byte[] bytes) =>
        AsAsync(user, async () =>
        {
            await _sessions.UploadChunkAsync(appointmentId, sessionId, index, new MemoryStream(bytes), bytes.Length);
            return 0;
        });

    private async Task SendAllAsync(Guid user, Guid appointmentId, Guid sessionId, byte[] data, int[] order)
    {
        foreach (var index in order)
        {
            var start = (long)index * Chunk;
            var slice = data.AsMemory((int)start, (int)Math.Min(Chunk, data.Length - start)).ToArray();
            await SendChunkAsync(user, appointmentId, sessionId, index, slice);
        }
    }

    private Task<AppointmentDocumentUploadSessionStatusDto> StatusAsync(Guid user, Guid appointmentId, Guid sessionId) =>
        AsAsync(user, () => _sessions.GetUploadSessionAsync(appointmentId, sessionId));

    private Task<AppointmentDocumentDto> CompleteAsync(Guid user, Guid appointmentId, Guid sessionId) =>
        AsAsync(user, () => _sessions.CompleteUploadSessionAsync(appointmentId, sessionId));

    private Task AbortAsync(Guid user, Guid appointmentId, Guid sessionId) =>
        AsAsync(user, async () =>
        {
            await _sessions.AbortUploadSessionAsync(appointmentId, sessionId);
            return 0;
        });

    /// <summary>One request: inside the office, as <paramref name="user"/>, in its own unit of work.</summary>
    private Task<T> AsAsync<T>(Guid user, Func<Task<T>> call) =>
        WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            using (WithCurrentUser.Run(_principal, user))
            {
                return await call();
            }
        });

    /// <summary>One anonymous request: inside the office (the host name decides it), with nobody signed in.</summary>
    private Task<T> AnonAsync<T>(Func<Task<T>> call) =>
        WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                return await call();
            }
        });

    private Task AnonAsync(Func<Task> call) =>
        AnonAsync(async () =>
        {
            await call();
            return 0;
        });

    private static async Task<BusinessException> CatchAsync(Func<Task> call)
    {
        var ex = await Should.ThrowAsync<Exception>(call);
        return ex as BusinessException ?? throw new ShouldAssertException($"Expected a BusinessException, got {ex.GetType().Name}: {ex.Message}");
    }

    private async Task SetOfficeAsync(bool on, int? megabytes = null)
    {
        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                await _settings.SetForCurrentTenantAsync(CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled, on ? "true" : "false");
                if (megabytes.HasValue)
                {
                    await _settings.SetForCurrentTenantAsync(
                        CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes, megabytes.Value.ToString());
                }
            }
        });
    }

    private Task<int> SessionCountAsync() => InOfficeAsync(async () => (await _sessionRepository.GetListAsync()).Count);

    private Task<AppointmentDocumentUploadSession> SessionAsync(Guid id) => InOfficeAsync(() => _sessionRepository.GetAsync(id));

    private Task<AppointmentDocument> DocumentAsync(Guid id) => InOfficeAsync(() => _documentRepository.GetAsync(id));

    private async Task BackdateAsync(Guid sessionId, string property, DateTime value)
    {
        await InOfficeAsync(async () =>
        {
            var row = await _sessionRepository.GetAsync(sessionId);
            typeof(AppointmentDocumentUploadSession).GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.SetValue(row, value);
            await _sessionRepository.UpdateAsync(row, autoSave: true);
        });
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

    private Task<Guid> InsertRejectedAsync(Guid appointmentId) =>
        InOfficeAsync(async () =>
        {
            var row = new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Rejected", "TEST-old.pdf",
                blobName: $"TEST-{appointmentId:N}-old", contentType: "application/pdf", fileSize: 20, uploadedByUserId: UserA)
            {
                IsAdHoc = true,
                Status = DocumentStatus.Rejected,
                RejectionReason = "TEST-unreadable",
            };
            await _documentRepository.InsertAsync(row, autoSave: true);
            return row.Id;
        });

    private Task<(Guid DocumentId, Guid Code)> InsertPendingWithCodeAsync(Guid appointmentId) =>
        InOfficeAsync(async () =>
        {
            var code = Guid.NewGuid();
            var row = AppointmentDocument.CreateQueued(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-queued", code, sourceDocumentId: null, appointmentDocumentTypeId: null);
            await _documentRepository.InsertAsync(row, autoSave: true);
            return (row.Id, code);
        });

    private async Task<Guid> CreateAppointmentAsync()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var appointmentId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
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
                identityUserId: UserA,
                appointmentTypeId: LocationsTestData.AppointmentType1Id,
                locationId: LocationsTestData.Location1Id,
                doctorAvailabilityId: DoctorAvailabilitiesTestData.Slot1Id,
                appointmentDate: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                requestConfirmationNumber: $"A9-CU-{token}",
                appointmentStatus: AppointmentStatusType.Approved)
            {
                TenantId = TenantsTestData.TenantARef,
                PatientEmail = email,
            };
            appointment.RecordBookedBy(UserA);
            await _appointmentRepository.InsertAsync(appointment, autoSave: true);
        });
        return appointmentId;
    }

    /// <summary>A body that counts what was read from it.</summary>
    private sealed class TrackingStream : Stream
    {
        private readonly Stream _inner;

        public TrackingStream(Stream inner) => _inner = inner;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = _inner.Read(buffer, offset, count);
            BytesRead += n;
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await _inner.ReadAsync(buffer, cancellationToken);
            BytesRead += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
