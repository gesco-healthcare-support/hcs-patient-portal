using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore.Notifications.Delivery;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker;
using HealthcareSupport.CaseEvaluation.Notifications;
using HealthcareSupport.CaseEvaluation.Patients;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.TestData;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using Volo.Abp.Authorization;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Appointments;

/// <summary>
/// A STAFF upload on an approved, settled appointment must reach the Case Tracker (2026-11-15).
///
/// <para>A staff upload lands Accepted and raises no document-accepted event, so the Case Tracker
/// intake (whose payload carries the document list) is queued by the appointment-changed handler.
/// That handler used to be reached only through ABP's navigation event for the new document row;
/// the upload method no longer tracks the appointment (to avoid the concurrency conflict between
/// parallel uploads), so the service re-pushes explicitly. This test pins the outcome.</para>
///
/// <para>The same holds for the two staff paths that write a file onto an EXISTING row: filling a
/// required-document placeholder and replacing a rejected file (2026-12-06). A party's file on either
/// path waits for review, so it queues nothing; its acceptance sends it.</para>
///
/// <para>The harness allows every permission, which makes every caller staff. The party tests turn
/// off only <c>AppointmentDocuments.Approve</c>, the permission that decides who is staff on upload.</para>
/// </summary>
public class EfCoreAppointmentDocumentUploadCaseTrackerTests
    : CaseEvaluationApplicationTestBase<CaseEvaluationEntityFrameworkCoreTestModule>
{
    // Initialised before the base constructor runs, so AfterAddApplication can register it.
    private readonly ApprovePermissionSwitch _approvePermission = new();

    private readonly IAppointmentDocumentsAppService _documents;
    private readonly IAppointmentRepository _appointmentRepository;
    private readonly IRepository<Patient, Guid> _patientRepository;
    private readonly IRepository<AppointmentPacket, Guid> _packets;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IIntegrationOutboxRepository _outbox;
    private readonly ICaseTrackerIntakeQueue _intakeQueue;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principal;

    protected override void AfterAddApplication(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<INotificationDispatcher>(new NotificationRecorder()));
        services.Replace(ServiceDescriptor.Singleton(Substitute.For<IBlobContainer<AppointmentDocumentsContainer>>()));
        // 2026-12-17: uploads are virus-checked in the background, and the Case Tracker hears of a staff
        // file only once its check is clean. These tests run the queued check with a scanner that says
        // clean (RunQueuedScansAsync), so what they pin is unchanged: the outcome after the check.
        services.Replace(ServiceDescriptor.Singleton<IUploadScanner>(new CleanScanner()));
        services.Replace(ServiceDescriptor.Singleton<IAuthorizationService>(sp => _approvePermission.Attach(sp)));
        services.Replace(ServiceDescriptor.Singleton<IAbpAuthorizationService>(sp => _approvePermission.Attach(sp)));
    }

    public EfCoreAppointmentDocumentUploadCaseTrackerTests()
    {
        _documents = GetRequiredService<IAppointmentDocumentsAppService>();
        _appointmentRepository = GetRequiredService<IAppointmentRepository>();
        _patientRepository = GetRequiredService<IRepository<Patient, Guid>>();
        _packets = GetRequiredService<IRepository<AppointmentPacket, Guid>>();
        _documentRepository = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _outbox = GetRequiredService<IIntegrationOutboxRepository>();
        _intakeQueue = GetRequiredService<ICaseTrackerIntakeQueue>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _principal = GetRequiredService<ICurrentPrincipalAccessor>();
    }

    /// <summary>
    /// Allows everything, like the harness, except that <c>AppointmentDocuments.Approve</c> can be
    /// switched off to make the caller a party.
    /// </summary>
    private sealed class ApprovePermissionSwitch : IAbpAuthorizationService
    {
        private IServiceProvider? _serviceProvider;

        public bool Granted { get; set; } = true;

        public IServiceProvider ServiceProvider =>
            _serviceProvider ?? throw new InvalidOperationException("Not attached to a container yet.");

        public ClaimsPrincipal CurrentPrincipal =>
            ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>().Principal;

        public ApprovePermissionSwitch Attach(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
            return this;
        }

        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Success());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(!Granted && policyName == CaseEvaluationPermissions.AppointmentDocuments.Approve
                ? AuthorizationResult.Failed()
                : AuthorizationResult.Success());
    }

    [Fact]
    public async Task A_staff_upload_on_an_approved_settled_appointment_queues_an_intake_listing_the_document()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var id = await CreateAppointmentAsync(token);
        await SeedSettledPacketsAsync(id);
        var fileName = $"TEST-doc-{token}.pdf";

        var bytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 1 0 obj<<>>endobj trailer<<>> %%EOF");
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var stream = new System.IO.MemoryStream(bytes);
            await _documents.UploadStreamAsync(id, fileName, fileName, "application/pdf", bytes.Length, stream);
        }
        await RunQueuedScansAsync();

        var intakes = await InOfficeAsync(async () =>
            (await _outbox.GetListAsync()).Where(r => r.AppointmentId == id && r.MessageType == IntegrationMessageType.Intake).ToList());
        intakes.ShouldNotBeEmpty("the upload must reach the Case Tracker");
        intakes.ShouldContain(r => r.Payload.Contains(fileName, StringComparison.Ordinal),
            "the queued intake lists the new document");
    }

    /// <summary>
    /// Staff fill a required-document placeholder (UploadPackageDocumentAsync) or replace a rejected
    /// file (ReplaceRejectedDocumentAsync). Both land Accepted and raise no accept event, so an intake
    /// re-push is the only way the Case Tracker hears of the file -- for a replacement, the only way a
    /// document it was told to remove comes back.
    ///
    /// <para>Measured 2026-12-06 on main: both paths reached the Case Tracker ONLY through ABP's
    /// navigation event for the changed document row (<c>PublishEntityUpdatedEventWhenNavigationChanges</c>,
    /// on by default). The <c>false</c> rows turn that option off, so they prove the service's own
    /// re-push, as the parties tests do.</para>
    /// </summary>
    [Theory]
    [InlineData(StaffPath.FillPlaceholder, true)]
    [InlineData(StaffPath.FillPlaceholder, false)]
    [InlineData(StaffPath.ReplaceRejected, true)]
    [InlineData(StaffPath.ReplaceRejected, false)]
    public async Task A_staff_file_on_an_existing_row_queues_an_intake_listing_it_as_accepted(
        StaffPath path, bool frameworkNavigationEvent)
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var id = await CreateAppointmentAsync(token);
        await SeedSettledPacketsAsync(id);
        var documentId = await InsertExistingRowAsync(id, path);

        var options = GetRequiredService<IOptions<AbpEntityChangeOptions>>().Value;
        options.PublishEntityUpdatedEventWhenNavigationChanges = frameworkNavigationEvent;
        try
        {
            await UploadOntoExistingRowAsync(path, documentId, $"TEST-staff-{token}.pdf");
        }
        finally
        {
            options.PublishEntityUpdatedEventWhenNavigationChanges = true;
        }

        var intakes = await IntakesForAsync(id);
        intakes.ShouldNotBeEmpty("a staff file must reach the Case Tracker");
        intakes.ShouldContain(r => ListsAsAccepted(r.Payload, documentId),
            "the queued intake lists the document as Accepted");
    }

    /// <summary>
    /// A party's file on either path waits for staff review, so it is not sent: no intake lists it.
    /// The appointment is published and already has its intake, as a live one does.
    ///
    /// <para>The service's own re-push is for staff files only, so with the framework's navigation
    /// event off nothing new is queued. With it on (the production default) the document row's change
    /// also bumps the appointment's modification time, so the framework's rebuild differs from the
    /// existing intake in <c>data.updatedAt</c> ALONE and is queued as a new row (measured 2026-12-06,
    /// and true before this change too). That row still does not list the document.</para>
    /// </summary>
    [Theory]
    [InlineData(StaffPath.FillPlaceholder, true)]
    [InlineData(StaffPath.FillPlaceholder, false)]
    [InlineData(StaffPath.ReplaceRejected, true)]
    [InlineData(StaffPath.ReplaceRejected, false)]
    public async Task A_party_file_on_an_existing_row_waits_for_review_and_is_not_sent(
        StaffPath path, bool frameworkNavigationEvent)
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var id = await CreateAppointmentAsync(token);
        await SeedSettledPacketsAsync(id);
        var documentId = await InsertExistingRowAsync(id, path);
        await InOfficeAsync(() => _intakeQueue.EnqueueIntakeAsync(id, TenantsTestData.TenantARef));
        var before = (await IntakesForAsync(id)).ShouldHaveSingleItem("the appointment already has its intake");

        _approvePermission.Granted = false;
        var options = GetRequiredService<IOptions<AbpEntityChangeOptions>>().Value;
        options.PublishEntityUpdatedEventWhenNavigationChanges = frameworkNavigationEvent;
        try
        {
            using (WithCurrentUser.Run(_principal, IdentityUsersTestData.ApplicantAttorney1UserId,
                       IdentityUsersTestData.ApplicantAttorneyRoleName))
            {
                await UploadOntoExistingRowAsync(path, documentId, $"TEST-party-{token}.pdf");
            }
        }
        finally
        {
            options.PublishEntityUpdatedEventWhenNavigationChanges = true;
        }

        // Positive control for the fixture: the party really is an uploader under review.
        (await InOfficeAsync(() => _documentRepository.GetAsync(documentId))).Status.ShouldBe(DocumentStatus.Uploaded);

        var after = await IntakesForAsync(id);
        after.ShouldNotContain(r => ListsDocument(r.Payload, documentId),
            "an upload waiting for review is not sent; its acceptance is");
        if (!frameworkNavigationEvent)
        {
            after.Select(r => r.Id).ShouldBe(new[] { before.Id }, "the service re-pushes staff files only");
        }
        else
        {
            after.ShouldAllBe(r => DataWithoutUpdatedAt(r.Payload) == DataWithoutUpdatedAt(before.Payload),
                "any new row differs from the existing intake only in data.updatedAt");
        }
    }

    /// <summary>Says clean to everything; a substitute cannot stand in for the interface's default member.</summary>
    private sealed class CleanScanner : IUploadScanner
    {
        public Task<UploadScanResult> ScanAsync(System.IO.Stream content, System.Threading.CancellationToken cancellationToken = default) =>
            Task.FromResult(UploadScanResult.Clean);
    }

    public enum StaffPath
    {
        FillPlaceholder,
        ReplaceRejected,
    }

    private async Task UploadOntoExistingRowAsync(StaffPath path, Guid documentId, string fileName)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 1 0 obj<<>>endobj trailer<<>> %%EOF");
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            using var stream = new System.IO.MemoryStream(bytes);
            if (path == StaffPath.FillPlaceholder)
            {
                await _documents.UploadPackageDocumentAsync(documentId, fileName, "application/pdf", bytes.Length, stream);
            }
            else
            {
                await _documents.ReplaceRejectedDocumentAsync(documentId, fileName, "application/pdf", bytes.Length, stream);
            }
        }

        await RunQueuedScansAsync();
    }

    /// <summary>
    /// Runs every waiting virus check the way the background job does, in the office, and requires each
    /// to come back clean (the scanner here always says clean).
    /// </summary>
    private async Task RunQueuedScansAsync()
    {
        var processor = GetRequiredService<DocumentScanProcessor>();
        var scans = GetRequiredService<IRepository<AppointmentDocumentScan, Guid>>();
        var waiting = await InOfficeAsync(async () =>
            (await scans.GetListAsync(s => s.State == DocumentScanState.Queued)).Select(s => s.Id).ToList());
        waiting.ShouldNotBeEmpty("the upload queued its virus check");
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            foreach (var scanId in waiting)
            {
                (await processor.ProcessAsync(scanId)).ShouldBe(DocumentScanOutcome.Clean);
            }
        }
    }

    /// <summary>A required-document placeholder, or a party's ad-hoc upload staff have rejected.</summary>
    private Task<Guid> InsertExistingRowAsync(Guid appointmentId, StaffPath path) =>
        InOfficeAsync(async () =>
        {
            var row = path == StaffPath.FillPlaceholder
                ? AppointmentDocument.CreateQueued(
                    Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Required form", Guid.NewGuid())
                : new AppointmentDocument(
                    Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Rejected scan", "TEST-old.pdf",
                    blobName: $"TEST-{appointmentId:N}-old.pdf", contentType: "application/pdf", fileSize: 20,
                    uploadedByUserId: IdentityUsersTestData.ApplicantAttorney1UserId)
                {
                    IsAdHoc = true,
                    Status = DocumentStatus.Rejected,
                    RejectionReason = "TEST-unreadable",
                };
            await _documentRepository.InsertAsync(row, autoSave: true);
            return row.Id;
        });

    private Task<System.Collections.Generic.List<IntegrationOutboxItem>> IntakesForAsync(Guid appointmentId) =>
        InOfficeAsync(async () =>
            (await _outbox.GetListAsync())
                .Where(r => r.AppointmentId == appointmentId && r.MessageType == IntegrationMessageType.Intake)
                .ToList());

    private static bool ListsAsAccepted(string payload, Guid documentId)
    {
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        return json.RootElement.GetProperty("data").GetProperty("documents").EnumerateArray().Any(d =>
            d.GetProperty("id").GetGuid() == documentId
            && d.GetProperty("status").GetString() == nameof(DocumentStatus.Accepted));
    }

    private static bool ListsDocument(string payload, Guid documentId)
    {
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        return json.RootElement.GetProperty("data").GetProperty("documents").EnumerateArray()
            .Any(d => d.GetProperty("id").GetGuid() == documentId);
    }

    /// <summary>The intake's <c>data</c> section with its top-level <c>updatedAt</c> removed.</summary>
    private static string DataWithoutUpdatedAt(string payload)
    {
        var data = System.Text.Json.Nodes.JsonNode.Parse(payload)!["data"]!.AsObject();
        data.Remove("updatedAt").ShouldBeTrue("the intake data carries the appointment's updatedAt");
        return data.ToJsonString();
    }

    private async Task InOfficeAsync(Func<Task> action)
    {
        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                await action();
            }
        });
    }

    private async Task<T> InOfficeAsync<T>(Func<Task<T>> action)
    {
        return await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(TenantsTestData.TenantARef))
            {
                return await action();
            }
        });
    }

    private Task<System.Collections.Generic.Dictionary<PacketKind, Guid>> SeedSettledPacketsAsync(
        Guid id, PacketGenerationStatus status = PacketGenerationStatus.Generated) =>
        InOfficeAsync(async () =>
        {
            var ids = new System.Collections.Generic.Dictionary<PacketKind, Guid>();
            foreach (var kind in new[] { PacketKind.Patient, PacketKind.Doctor, PacketKind.AttorneyClaimExaminer })
            {
                var packet = await _packets.InsertAsync(new AppointmentPacket(
                    Guid.NewGuid(), TenantsTestData.TenantARef, id, kind, $"TEST-{id:N}-{kind}.pdf", status), autoSave: true);
                ids[kind] = packet.Id;
            }
            return ids;
        });

    private async Task<Guid> CreateAppointmentAsync(
        string token)
    {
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
                requestConfirmationNumber: $"A9-PT-{token}",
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
}
