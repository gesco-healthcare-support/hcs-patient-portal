using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentClaimExaminers;
using HealthcareSupport.CaseEvaluation.AppointmentInjuryDetails;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.AppointmentTypes;
using HealthcareSupport.CaseEvaluation.Data;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.Patients;
using HealthcareSupport.CaseEvaluation.TestData;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.MultiTenancy;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The Panel QME approval gate and the background virus check (2026-12-17, large uploads).
/// </summary>
/// <remarks>
/// <para>A Panel QME cannot be approved until a panel strike list is on file. With uploads now held for
/// a virus check, "on file" needs a rule for each check state:</para>
/// <list type="bullet">
/// <item>still being checked (Scanning) COUNTS: staff booking a Panel QME upload the strike list and
/// auto-approve right after, as before; refusing here would break that booking.</item>
/// <item>blocked (Quarantined) or lost (UploadLost) does NOT count: there is no strike list anyone can
/// open, so approving would approve on a document that does not exist.</item>
/// <item>Rejected does NOT count either (since 2026-12-17; before, any flagged row counted): staff turned
/// it down. One rule with the joint-declaration checks (<see cref="DocumentOnFile"/>).</item>
/// </list>
/// <para>Each refusal has its approving counterpart in this class, so the gate is shown to be reached
/// and to pass. All names and identifiers are synthetic.</para>
/// </remarks>
public class EfCorePanelStrikeListScanGateTests
    : CaseEvaluationApplicationTestBase<CaseEvaluationEntityFrameworkCoreTestModule>
{
    private readonly AppointmentManager _manager;
    private readonly IAppointmentRepository _appointments;
    private readonly IRepository<AppointmentType, Guid> _types;
    private readonly IRepository<Patient, Guid> _patients;
    private readonly IAppointmentInjuryDetailRepository _injuries;
    private readonly IRepository<AppointmentClaimExaminer, Guid> _claimExaminers;
    private readonly IRepository<AppointmentDocument, Guid> _documents;
    private readonly ICurrentTenant _currentTenant;

    public EfCorePanelStrikeListScanGateTests()
    {
        _manager = GetRequiredService<AppointmentManager>();
        _appointments = GetRequiredService<IAppointmentRepository>();
        _types = GetRequiredService<IRepository<AppointmentType, Guid>>();
        _patients = GetRequiredService<IRepository<Patient, Guid>>();
        _injuries = GetRequiredService<IAppointmentInjuryDetailRepository>();
        _claimExaminers = GetRequiredService<IRepository<AppointmentClaimExaminer, Guid>>();
        _documents = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
    }

    [Theory]
    [InlineData(DocumentStatus.Quarantined)]
    [InlineData(DocumentStatus.UploadLost)]
    [InlineData(DocumentStatus.Rejected)]
    public async Task A_strike_list_rejected_blocked_or_lost_does_not_let_a_panel_qme_be_approved(DocumentStatus status)
    {
        var appointmentId = await CreatePendingPanelQmeAsync();
        await AddStrikeListAsync(appointmentId, status);

        var ex = await Should.ThrowAsync<BusinessException>(() => ApproveAsync(appointmentId));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentApprovalRequiresPanelStrikeList);
        (await StatusAsync(appointmentId)).ShouldBe(AppointmentStatusType.Pending);
    }

    [Theory]
    [InlineData(DocumentStatus.Scanning)]
    [InlineData(DocumentStatus.Uploaded)]
    [InlineData(DocumentStatus.Accepted)]
    public async Task A_strike_list_still_being_checked_or_cleared_lets_a_panel_qme_be_approved(DocumentStatus status)
    {
        var appointmentId = await CreatePendingPanelQmeAsync();
        await AddStrikeListAsync(appointmentId, status);

        await ApproveAsync(appointmentId);

        (await StatusAsync(appointmentId)).ShouldBe(AppointmentStatusType.Approved);
    }

    [Fact]
    public async Task A_blocked_strike_list_beside_a_good_one_does_not_block_approval()
    {
        var appointmentId = await CreatePendingPanelQmeAsync();
        await AddStrikeListAsync(appointmentId, DocumentStatus.Quarantined);
        await AddStrikeListAsync(appointmentId, DocumentStatus.Uploaded);

        await ApproveAsync(appointmentId);

        (await StatusAsync(appointmentId)).ShouldBe(AppointmentStatusType.Approved);
    }

    // ------------------------------------------------------------------ helpers

    private Task ApproveAsync(Guid appointmentId) =>
        InOfficeAsync(async () =>
        {
            await _manager.ApproveAsync(appointmentId, Guid.NewGuid());
            return true;
        });

    private Task<AppointmentStatusType> StatusAsync(Guid appointmentId) =>
        InOfficeAsync(async () => (await _appointments.GetAsync(appointmentId)).AppointmentStatus);

    private Task AddStrikeListAsync(Guid appointmentId, DocumentStatus status) =>
        InOfficeAsync(async () =>
        {
            await _documents.InsertAsync(new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, appointmentId, "TEST-Strike list", "TEST-strike.pdf",
                blobName: $"TEST-{Guid.NewGuid():N}", contentType: "application/pdf", fileSize: 20,
                uploadedByUserId: IdentityUsersTestData.ApplicantAttorney1UserId)
            {
                IsAdHoc = true,
                IsPanelStrikeList = true,
                Status = status,
            }, autoSave: true);
            return true;
        });

    /// <summary>
    /// A Pending Panel QME that passes the two earlier gates (an injury and an active claim examiner),
    /// so the strike-list gate is the one under test.
    /// </summary>
    private async Task<Guid> CreatePendingPanelQmeAsync()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var appointmentId = Guid.NewGuid();
        var patientId = Guid.NewGuid();
        await InOfficeAsync(async () =>
        {
            // The gate keys off the canonical Panel QME id; the per-office catalog in this rig may not have it.
            if (await _types.FindAsync(CaseEvaluationSeedIds.AppointmentTypes.PanelQme) is null)
            {
                await _types.InsertAsync(
                    new AppointmentType(CaseEvaluationSeedIds.AppointmentTypes.PanelQme, "TEST Panel Qualified Medical Examination (PQME)"),
                    autoSave: true);
            }

            await _patients.InsertAsync(new Patient(
                id: patientId,
                stateId: null,
                appointmentLanguageId: null,
                identityUserId: null,
                tenantId: TenantsTestData.TenantARef,
                firstName: $"TEST-{token}",
                lastName: $"TEST-{token}",
                email: $"pt-sl-{token}@example.test",
                genderId: (Gender)PatientsTestData.PatientGenderIdValue,
                dateOfBirth: PatientsTestData.FixedDateOfBirth,
                phoneNumberTypeId: (PhoneNumberType)PatientsTestData.PatientPhoneNumberTypeIdValue), autoSave: true);

            await _appointments.InsertAsync(new Appointment(
                id: appointmentId,
                patientId: patientId,
                identityUserId: IdentityUsersTestData.ApplicantAttorney1UserId,
                appointmentTypeId: CaseEvaluationSeedIds.AppointmentTypes.PanelQme,
                locationId: LocationsTestData.Location1Id,
                doctorAvailabilityId: DoctorAvailabilitiesTestData.Slot1Id,
                appointmentDate: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                requestConfirmationNumber: $"A9-SL-{token}",
                appointmentStatus: AppointmentStatusType.Pending)
            {
                TenantId = TenantsTestData.TenantARef,
                PanelNumber = $"PNL-{token}",
            }, autoSave: true);

            await _injuries.InsertAsync(new AppointmentInjuryDetail(
                Guid.NewGuid(),
                appointmentId,
                dateOfInjury: new DateTime(1990, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                claimNumber: $"CLM-SL-{token}",
                isCumulativeInjury: false,
                bodyPartsSummary: "TEST lower back",
                wcabAdj: "ADJ-SL"), autoSave: true);

            await _claimExaminers.InsertAsync(
                new AppointmentClaimExaminer(Guid.NewGuid(), appointmentId, isActive: true)
                {
                    Name = "TEST Examiner",
                    Email = $"ce-sl-{token}@example.test",
                },
                autoSave: true);
            return true;
        });
        return appointmentId;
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
