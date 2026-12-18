using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.PhiAccess;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.TestData;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp.BlobStoring;
using Volo.Abp.Caching;
using Volo.Abp.DistributedLocking;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.Modularity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The one-time download ticket end to end (PR-3): issue as a signed-in caller, redeem anonymously.
/// </summary>
/// <remarks>
/// The ticket is a 60 second BEARER token, so none of these tests claim it is bound to the person who
/// asked for it. What they pin is what protects it: single use, expiry, the office stamped on it, the
/// issuing user still being active, the document still being downloadable, one PHI row at issue and none
/// at redeem, and no ticket in any log line. Storage is the rigs' <c>IBlobContainer</c> double. All
/// identifiers and bytes are synthetic.
/// </remarks>
public abstract class DownloadTicketFlowTests<TStartupModule>
    : CaseEvaluationApplicationTestBase<TStartupModule>
    where TStartupModule : IAbpModule
{
    private static readonly Guid OfficeA = TenantsTestData.TenantARef;
    private static readonly Guid OfficeB = TenantsTestData.TenantBRef;
    private static readonly Guid AppointmentA = AppointmentsTestData.Appointment1Id;
    private static readonly Guid AppointmentB = AppointmentsTestData.Appointment2Id;
    private static readonly Guid IssuerId = IdentityUsersTestData.TenantAdmin1UserId;
    private static readonly Guid StrangerId = new("7f4a2b10-0000-4000-9000-0000000000a2");
    private static readonly byte[] Bytes = Encoding.ASCII.GetBytes("%PDF-1.7 synthetic ticket document");

    private IBlobContainer<AppointmentDocumentsContainer> _blobs = null!;
    private readonly CapturingLoggerProvider _logs = new();

    private readonly IAppointmentDocumentsAppService _documents;
    private readonly IDocumentDownloadAppService _redeem;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IRepository<PhiAccessLogEntry, Guid> _phiLog;
    private readonly IDistributedCache<DownloadTicketCacheItem> _cache;
    private readonly IdentityUserManager _userManager;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principal;

    protected DownloadTicketFlowTests()
    {
        _documents = GetRequiredService<IAppointmentDocumentsAppService>();
        _redeem = GetRequiredService<IDocumentDownloadAppService>();
        _documentRepository = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _phiLog = GetRequiredService<IRepository<PhiAccessLogEntry, Guid>>();
        _cache = GetRequiredService<IDistributedCache<DownloadTicketCacheItem>>();
        _userManager = GetRequiredService<IdentityUserManager>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _principal = GetRequiredService<ICurrentPrincipalAccessor>();
    }

    protected override void AfterAddApplication(IServiceCollection services)
    {
        _blobs = Substitute.For<IBlobContainer<AppointmentDocumentsContainer>>();
        _blobs.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ => new MemoryStream(Bytes));
        services.Replace(ServiceDescriptor.Singleton<IBlobContainer<AppointmentDocumentsContainer>>(_blobs));
        services.AddLogging(builder => builder.AddProvider(_logs));
        // ABP's default in-process lock keeps its semaphores in the INSTANCE, and the rig hands each
        // resolution its own, so two services never exclude each other. One shared instance behaves like
        // the single Redis lock production uses, which is what the single-use tests need.
        services.Replace(ServiceDescriptor.Singleton<IAbpDistributedLock>(
            new LocalAbpDistributedLock(new DistributedLockKeyNormalizer(Options.Create(new AbpDistributedLockOptions())))));
    }

    // ------------------------------------------------------------------ harness

    private async Task<T> AsIssuer<T>(Func<Task<T>> call, Guid? userId = null, string role = "Staff Supervisor")
    {
        using (_currentTenant.Change(OfficeA))
        using (WithCurrentUser.Run(_principal, userId ?? IssuerId, role))
        {
            return await WithUnitOfWorkAsync(call);
        }
    }

    /// <summary>The anonymous redeem on a host that resolves to <paramref name="office"/>.</summary>
    private async Task<DownloadResult?> RedeemAnonymouslyAsync(string ticket, Guid? office = null)
    {
        using (_currentTenant.Change(office ?? OfficeA))
        {
            return await WithUnitOfWorkAsync(() => _redeem.RedeemAsync(ticket));
        }
    }

    private Task<AppointmentDocument> InsertDocumentAsync(Guid? office = null, Guid? appointment = null, Action<AppointmentDocument>? shape = null)
    {
        var tenant = office ?? OfficeA;
        using (_currentTenant.Change(tenant))
        {
            return WithUnitOfWorkAsync(async () =>
            {
                var document = new AppointmentDocument(
                    Guid.NewGuid(), tenant, appointment ?? AppointmentA,
                    "Synthetic intake", "synthetic-intake.pdf", "office/blob", "application/pdf", Bytes.Length, IssuerId);
                shape?.Invoke(document);
                return await _documentRepository.InsertAsync(document, autoSave: true);
            });
        }
    }

    private async Task<string> IssueAsync(Guid documentId)
    {
        var dto = await AsIssuer(() => _documents.IssueDownloadTicketAsync(documentId));
        dto.ExpiresInSeconds.ShouldBe(60);
        dto.Ticket.Length.ShouldBe(43);
        return dto.Ticket;
    }

    private async Task<int> DocumentDownloadedRowsAsync()
    {
        using (_currentTenant.Change(OfficeA))
        {
            var rows = await WithUnitOfWorkAsync(() => _phiLog.GetListAsync());
            return rows.Count(r => r.Action == PhiAccessAction.DocumentDownloaded);
        }
    }

    private async Task MutateDocumentAsync(Guid id, Action<AppointmentDocument> change)
    {
        using (_currentTenant.Change(OfficeA))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var document = await _documentRepository.GetAsync(id);
                change(document);
                await _documentRepository.UpdateAsync(document, autoSave: true);
            });
        }
    }

    // ------------------------------------------------------------------ the happy path

    [Fact]
    public async Task Issue_then_redeem_streams_the_right_document_with_its_size()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);

        var result = await RedeemAnonymouslyAsync(ticket);

        result.ShouldNotBeNull();
        result!.FileName.ShouldBe("synthetic-intake.pdf");
        result.ContentType.ShouldBe("application/pdf");
        result.ContentLength.ShouldBe(Bytes.Length);
        using var copy = new MemoryStream();
        await result.Content.CopyToAsync(copy);
        copy.ToArray().ShouldBe(Bytes);
    }

    [Fact]
    public async Task A_second_redeem_of_the_same_ticket_gets_nothing()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);

        (await RedeemAnonymouslyAsync(ticket)).ShouldNotBeNull();

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_redeem_that_meets_another_in_flight_gets_nothing_and_the_ticket_survives_for_the_winner()
    {
        // The ticket service alone, with the lock held by "another request" in the test. Deterministic on
        // purpose: this is the zero-wait lock that makes concurrent redeems single-use. The winner here is
        // modelled by the test holding the lock; the loser must not read the cache at all.
        var service = GetRequiredService<DownloadTicketService>();
        var locks = GetRequiredService<IAbpDistributedLock>();
        var ticket = await service.IssueAsync(IssuerId, OfficeA, Guid.NewGuid(), AppointmentA);

        await using (var winner = await locks.TryAcquireAsync("download-ticket:" + DownloadTicketService.KeyFor(ticket), TimeSpan.Zero))
        {
            winner.ShouldNotBeNull();
            (await service.RedeemAsync(ticket)).ShouldBeNull();
        }

        (await service.RedeemAsync(ticket)).ShouldNotBeNull();
        (await service.RedeemAsync(ticket)).ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-ticket")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task An_unknown_or_malformed_ticket_gets_nothing(string ticket)
    {
        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task An_expired_ticket_gets_nothing()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        var key = DownloadTicketService.KeyFor(ticket);
        var item = (await _cache.GetAsync(key))!;
        item.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1);
        await _cache.SetAsync(key, item, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1) });

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    // ------------------------------------------------------------------ what it is bound to

    [Fact]
    public async Task A_ticket_stamped_for_office_A_cannot_be_redeemed_on_office_Bs_host_even_when_the_rest_lines_up()
    {
        // A document and an active user that genuinely exist in office B, so only the office stamp can refuse.
        var documentInB = await InsertDocumentAsync(OfficeB, AppointmentB);
        var ticket = new string('A', 43);
        await _cache.SetAsync(DownloadTicketService.KeyFor(ticket), new DownloadTicketCacheItem
        {
            UserId = IdentityUsersTestData.Patient2UserId,
            TenantId = OfficeA,
            DocumentId = documentInB.Id,
            AppointmentId = AppointmentB,
            IssuedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(60),
        }, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1) });

        (await RedeemAnonymouslyAsync(ticket, OfficeB)).ShouldBeNull();
    }

    [Fact]
    public async Task The_same_ticket_stamped_for_office_B_does_redeem_on_office_B_so_the_refusal_above_is_about_the_stamp()
    {
        var documentInB = await InsertDocumentAsync(OfficeB, AppointmentB);
        var ticket = new string('B', 43);
        await _cache.SetAsync(DownloadTicketService.KeyFor(ticket), new DownloadTicketCacheItem
        {
            UserId = IdentityUsersTestData.Patient2UserId,
            TenantId = OfficeB,
            DocumentId = documentInB.Id,
            AppointmentId = AppointmentB,
            IssuedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(60),
        }, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1) });

        (await RedeemAnonymouslyAsync(ticket, OfficeB)).ShouldNotBeNull();
    }

    [Fact]
    public async Task A_user_switched_off_during_the_60_seconds_stops_their_ticket()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        await WithUserAsync(user => user.SetIsActive(false));

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_user_deleted_during_the_60_seconds_stops_their_ticket()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        using (_currentTenant.Change(OfficeA))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var user = await _userManager.GetByIdAsync(IssuerId);
                (await _userManager.DeleteAsync(user)).Succeeded.ShouldBeTrue();
            });
        }

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_user_locked_out_during_the_60_seconds_stops_their_ticket()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        using (_currentTenant.Change(OfficeA))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var user = await _userManager.GetByIdAsync(IssuerId);
                (await _userManager.SetLockoutEnabledAsync(user, true)).Succeeded.ShouldBeTrue();
                (await _userManager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(10))).Succeeded.ShouldBeTrue();
            });
        }

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    private async Task WithUserAsync(Action<IdentityUser> change)
    {
        using (_currentTenant.Change(OfficeA))
        {
            await WithUnitOfWorkAsync(async () =>
            {
                var user = await _userManager.GetByIdAsync(IssuerId);
                change(user);
                (await _userManager.UpdateAsync(user)).Succeeded.ShouldBeTrue();
            });
        }
    }

    // ------------------------------------------------------------------ the document is re-checked at redeem

    [Theory]
    [InlineData(DocumentStatus.Scanning)]
    [InlineData(DocumentStatus.Quarantined)]
    [InlineData(DocumentStatus.UploadLost)]
    public async Task A_document_that_stops_being_cleared_between_issue_and_redeem_gets_nothing(DocumentStatus status)
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        await MutateDocumentAsync(document.Id, d => d.Status = status);

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_document_deleted_between_issue_and_redeem_gets_nothing()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        using (_currentTenant.Change(OfficeA))
        {
            await WithUnitOfWorkAsync(() => _documentRepository.DeleteAsync(document.Id, autoSave: true));
        }

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_document_moved_to_another_appointment_between_issue_and_redeem_gets_nothing()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        await MutateDocumentAsync(document.Id, d => d.AppointmentId = AppointmentB);

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    [Fact]
    public async Task A_document_whose_file_is_gone_from_storage_gets_nothing()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        _blobs.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((Stream)null!);

        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
    }

    // ------------------------------------------------------------------ issue runs the same checks as the GET

    [Fact]
    public async Task Issue_is_refused_for_a_caller_who_is_not_a_party()
    {
        var document = await InsertDocumentAsync();

        var refusal = await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
            AsIssuer(() => _documents.IssueDownloadTicketAsync(document.Id), StrangerId, "Applicant Attorney"));

        refusal.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentAccessDenied);
        (await DocumentDownloadedRowsAsync()).ShouldBe(0);
    }

    [Theory]
    [InlineData(DocumentStatus.Scanning)]
    [InlineData(DocumentStatus.Quarantined)]
    [InlineData(DocumentStatus.UploadLost)]
    public async Task Issue_is_refused_for_a_document_that_is_not_cleared(DocumentStatus status)
    {
        var document = await InsertDocumentAsync(shape: d => d.Status = status);

        await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
            AsIssuer(() => _documents.IssueDownloadTicketAsync(document.Id)));
    }

    [Fact]
    public async Task Issue_is_refused_for_a_queued_placeholder()
    {
        var document = await InsertDocumentAsync(shape: d => d.BlobName = AppointmentDocumentConsts.PendingUploadPlaceholder);

        await Should.ThrowAsync<Volo.Abp.BusinessException>(() =>
            AsIssuer(() => _documents.IssueDownloadTicketAsync(document.Id)));
        (await DocumentDownloadedRowsAsync()).ShouldBe(0);
    }

    // ------------------------------------------------------------------ the access log and the logs

    [Fact]
    public async Task One_PHI_row_per_ticket_at_issue_and_none_at_redeem()
    {
        var document = await InsertDocumentAsync();

        var ticket = await IssueAsync(document.Id);
        (await DocumentDownloadedRowsAsync()).ShouldBe(1);

        (await RedeemAnonymouslyAsync(ticket)).ShouldNotBeNull();
        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();
        (await DocumentDownloadedRowsAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task The_PHI_row_holds_ids_only_and_the_issuing_user()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);

        using (_currentTenant.Change(OfficeA))
        {
            var rows = await WithUnitOfWorkAsync(() => _phiLog.GetListAsync());
            var row = rows.Single(r => r.Action == PhiAccessAction.DocumentDownloaded);
            row.UserId.ShouldBe(IssuerId);
            row.AppointmentId.ShouldBe(document.AppointmentId);
            row.DocumentId.ShouldBe(document.Id);
            JsonLike(row).ShouldNotContain(ticket);
        }
    }

    private static string JsonLike(PhiAccessLogEntry row) =>
        string.Join("|", row.GetType().GetProperties().Select(p => p.GetValue(row)?.ToString()));

    [Fact]
    public async Task The_ticket_is_in_no_log_event_through_issue_and_redeem()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);
        (await RedeemAnonymouslyAsync(ticket)).ShouldNotBeNull();
        (await RedeemAnonymouslyAsync(ticket)).ShouldBeNull();

        _logs.Messages.ShouldNotBeEmpty("the redeem logs an Info line; an empty capture would prove nothing");
        _logs.Messages.ShouldAllBe(m => !m.Contains(ticket));
        _logs.Messages.ShouldContain(m => m.Contains(document.Id.ToString()) && m.Contains(IssuerId.ToString()));
    }

    [Fact]
    public async Task The_ticket_is_never_a_cache_key()
    {
        var document = await InsertDocumentAsync();
        var ticket = await IssueAsync(document.Id);

        (await _cache.GetAsync(ticket)).ShouldBeNull();
        (await _cache.GetAsync(DownloadTicketService.KeyFor(ticket))).ShouldNotBeNull();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

        public string[] Messages => _messages.ToArray();

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<string> _sink;

            public CapturingLogger(System.Collections.Concurrent.ConcurrentQueue<string> sink) => _sink = sink;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                _sink.Enqueue(formatter(state, exception) + (exception?.ToString() ?? string.Empty));
            }
        }
    }
}
