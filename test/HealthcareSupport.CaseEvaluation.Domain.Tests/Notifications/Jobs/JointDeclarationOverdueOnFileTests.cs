using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.Data;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using HealthcareSupport.CaseEvaluation.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Local;
using Volo.Abp.Settings;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Notifications.Jobs;

/// <summary>
/// 2026-12-17 (background virus check): which joint declaration counts as "on file" for the overdue
/// flag. A form the virus check blocked or lost is not a form anyone can use, so it must not hide the
/// flag. One still being checked has arrived, so it does. Same rule as the reminder and the Panel QME
/// strike list (<see cref="DocumentOnFile"/>). Pure NSubstitute, like <c>JointDeclarationOverdueJobTests</c>.
/// </summary>
public class JointDeclarationOverdueOnFileTests
{
    private static readonly Guid OfficeId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AppointmentId = new("22222222-2222-2222-2222-222222222222");
    private static readonly DateTime DueDate = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
    private const int CutoffDays = 5;

    [Theory]
    [InlineData(DocumentStatus.Quarantined)]
    [InlineData(DocumentStatus.UploadLost)]
    [InlineData(DocumentStatus.Rejected)]
    public async Task A_form_that_is_not_on_file_does_not_hide_the_overdue_flag(DocumentStatus status)
    {
        var appointment = OverdueAmeAppointment();
        var bus = await RunAsync(appointment, JointDeclaration(status));

        appointment.JointDeclarationOverdueAt.ShouldNotBeNull();
        await bus.Received(1).PublishAsync(Arg.Any<AppointmentJointDeclarationOverdueEto>());
    }

    [Theory]
    [InlineData(DocumentStatus.Scanning)]
    [InlineData(DocumentStatus.Uploaded)]
    [InlineData(DocumentStatus.Accepted)]
    public async Task A_form_on_file_including_one_still_being_checked_means_nothing_is_overdue(DocumentStatus status)
    {
        var appointment = OverdueAmeAppointment();
        var bus = await RunAsync(appointment, JointDeclaration(status));

        appointment.JointDeclarationOverdueAt.ShouldBeNull();
        await bus.DidNotReceive().PublishAsync(Arg.Any<AppointmentJointDeclarationOverdueEto>());
    }

    private static async Task<ILocalEventBus> RunAsync(Appointment appointment, AppointmentDocument document)
    {
        var appointments = Substitute.For<IRepository<Appointment, Guid>>();
        appointments.GetQueryableAsync().Returns(_ => new List<Appointment> { appointment }.AsQueryable());
        appointments.GetAsync(appointment.Id).Returns(appointment);

        var documents = Substitute.For<IRepository<AppointmentDocument, Guid>>();
        documents.GetQueryableAsync().Returns(_ => new List<AppointmentDocument> { document }.AsQueryable());

        var settings = Substitute.For<ISettingProvider>();
        settings.GetOrNullAsync(CaseEvaluationSettings.DocumentsPolicy.JointDeclarationUploadCutoffDays)
            .Returns(CutoffDays.ToString(CultureInfo.InvariantCulture));

        var tenantRunner = Substitute.For<ITenantWorkRunner>();
        tenantRunner.ForEachOfficeAsync(Arg.Any<Func<Guid, Task>>())
            .Returns(ci => ci.Arg<Func<Guid, Task>>()(OfficeId));

        var bus = Substitute.For<ILocalEventBus>();
        var job = new JointDeclarationOverdueJob(
            appointments, documents, settings, tenantRunner, bus, NullLogger<JointDeclarationOverdueJob>.Instance);

        await job.ExecuteAsync();
        return bus;
    }

    private static AppointmentDocument JointDeclaration(DocumentStatus status) =>
        new(Guid.NewGuid(), OfficeId, AppointmentId, "TEST-Joint Declaration Form", "TEST-jdf.pdf",
            blobName: "TEST-blob", contentType: "application/pdf", fileSize: 10, uploadedByUserId: Guid.NewGuid())
        {
            IsJointDeclaration = true,
            Status = status,
        };

    private static Appointment OverdueAmeAppointment() =>
        new(
            id: AppointmentId,
            patientId: Guid.NewGuid(),
            identityUserId: null,
            appointmentTypeId: CaseEvaluationSeedIds.AppointmentTypes.Ame,
            locationId: Guid.NewGuid(),
            doctorAvailabilityId: Guid.NewGuid(),
            appointmentDate: DueDate.AddDays(-30),
            requestConfirmationNumber: "TEST-JDF-0002",
            appointmentStatus: AppointmentStatusType.Approved,
            dueDate: DueDate)
        {
            TenantId = OfficeId,
        };
}
