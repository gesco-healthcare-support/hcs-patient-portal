using System.Net;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Exceptions;
using Shouldly;
using Volo.Abp.AspNetCore.ExceptionHandling;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Exceptions;

/// <summary>
/// BUG-012 Sub-bug 1 (2026-05-22) -- unit tests for
/// <see cref="CaseEvaluationExceptionStatusCodeMappings.MapSharedRegistrationAndInternalUserCodes"/>.
/// The helper centralizes 11 BadRequest mappings that BOTH the
/// AuthServer host and the HttpApi.Host need (per the BUG-003 mirror
/// convention). Each mapping is asserted individually so a future
/// removal / status-code change surfaces as a deliberate test edit
/// rather than a silent drift.
///
/// <para>Mirrors the <see cref="HealthcareSupport.CaseEvaluation.HttpApiHost.Tests.CaseEvaluationHttpApiHostModuleTests"/>
/// pattern from BUG-025: no DI / no module bootstrap; the helper is
/// pure data-config, exercised directly against a fresh
/// <see cref="AbpExceptionHttpStatusCodeOptions"/> instance.</para>
/// </summary>
public class CaseEvaluationExceptionStatusCodeMappingsTests
{
    [Fact]
    public void MapSharedRegistrationAndInternalUserCodes_RegistersAllSharedCodesAsBadRequest()
    {
        var options = new AbpExceptionHttpStatusCodeOptions();

        CaseEvaluationExceptionStatusCodeMappings
            .MapSharedRegistrationAndInternalUserCodes(options);

        // Registration / external-signup family (4 codes).
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.RegistrationDuplicateEmail
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.RegistrationConfirmPasswordMismatch
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.RegistrationFirmNameRequired
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InviteEmailAlreadyRegistered
        ].ShouldBe(HttpStatusCode.BadRequest);

        // Appointment-flow attorney FirmName guard (1 code).
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.AppointmentAttorneyFirmNameRequired
        ].ShouldBe(HttpStatusCode.BadRequest);

        // IT-Admin internal-user creation family (6 codes).
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserInvalidRole
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserRoleMissing
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserDuplicateEmail
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserCreateFailed
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserRoleAssignFailed
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserTenantRequired
        ].ShouldBe(HttpStatusCode.BadRequest);

        // Staff-sent account activation (6 codes): refusals the person can act on are 400,
        // "too soon" is 429, a failed queue is 503.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationAccountInactive
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationAlreadyActive
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationNoAddress
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationNoOfficeAdministrator
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationResendTooSoon
        ].ShouldBe(HttpStatusCode.TooManyRequests);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ActivationNotQueued
        ].ShouldBe(HttpStatusCode.ServiceUnavailable);

        // One role per person (2 codes): both are refusals the person can act on.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.OneRolePerPerson
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.InternalUserRoleChangeNotAllowed
        ].ShouldBe(HttpStatusCode.BadRequest);

        // 2026-10-27: a staff role changed on the identity Users screen from the staff site points to Change role.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.StaffRoleChangeUseStaffManagement
        ].ShouldBe(HttpStatusCode.BadRequest);

        // 2026-10-27: approving an appointment that is no longer Pending shows the message instead of the
        // full-screen 403 page. (The two Responsible User codes were retired with it on 2026-11-02.)
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.AppointmentNotPendingForApproval
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.IntakeAssignmentOperatorInactive
        ].ShouldBe(HttpStatusCode.BadRequest);

        // 2026-11-13: placeholder party emails and the claim examiner email rule show their message, not a 403.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.AppointmentPlaceholderEmail
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.AppointmentClaimExaminerEmailRequired
        ].ShouldBe(HttpStatusCode.BadRequest);
        // 2026-11-13: a duplicate booking shows its message too.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.AppointmentDuplicateBooking
        ].ShouldBe(HttpStatusCode.BadRequest);

        // Slot capacity edits (3 codes): the dialog shows the server's message, so none may be the default 403.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DoctorAvailabilityCannotReduceCapacityBelowBooked
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DoctorAvailabilityCannotSetCapacityBelowActive
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DoctorAvailabilitySetCapacitySlotsNotFound
        ].ShouldBe(HttpStatusCode.BadRequest);

        // 2026-11-13: switching an outside login off or on shows its message, not a 403.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ExternalLoginNotAnOutsideUser
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ExternalLoginCannotChangeSelf
        ].ShouldBe(HttpStatusCode.BadRequest);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ExternalLoginOfficeOnly
        ].ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void MapSharedRegistrationAndInternalUserCodes_IsIdempotent()
    {
        // The helper is invoked from BOTH host modules; invoking
        // twice on the same options dictionary must be a no-op
        // (options.Map overwrites duplicates with the same value).
        var options = new AbpExceptionHttpStatusCodeOptions();

        CaseEvaluationExceptionStatusCodeMappings.MapSharedRegistrationAndInternalUserCodes(options);
        CaseEvaluationExceptionStatusCodeMappings.MapSharedRegistrationAndInternalUserCodes(options);

        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.RegistrationFirmNameRequired
        ].ShouldBe(HttpStatusCode.BadRequest);
        // Exactly 34 mappings (33 until the duplicate-booking code was added; 30 until the three outside-login codes were added on 2026-11-13; 28 until the two placeholder-email / claim-examiner-email codes were added on
        // 2026-11-13; 27 until the two Responsible User codes were retired on 2026-11-02,
        // then 25; +3 on 2026-11-04 for the booker's mail choices and the same-side Authorized User
        // rule); no duplicate-key blow up.
        options.ErrorCodeToHttpStatusCodeMappings.Count.ShouldBe(34);
    }

    /// <summary>
    /// B11 -- a refused upload is 422 and an unavailable scanner is 503. Unmapped, both would be
    /// ABP's default 403, which the SPA treats as a permission failure and shows nothing for.
    /// </summary>
    [Fact]
    public void MapUploadScanCodes_RefusalIs422_AndScannerUnavailableIs503()
    {
        var options = new AbpExceptionHttpStatusCodeOptions();

        CaseEvaluationExceptionStatusCodeMappings.MapUploadScanCodes(options);

        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.UploadRefused
        ].ShouldBe(HttpStatusCode.UnprocessableEntity);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.UploadScanUnavailable
        ].ShouldBe(HttpStatusCode.ServiceUnavailable);
        // 2026-12-17: a document still in, blocked by, or lost before its background virus check is a 409:
        // the request is fine, the document's state does not allow it.
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DocumentStillBeingChecked
        ].ShouldBe(HttpStatusCode.Conflict);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DocumentBlockedByVirusCheck
        ].ShouldBe(HttpStatusCode.Conflict);
        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.DocumentUploadLost
        ].ShouldBe(HttpStatusCode.Conflict);
        // 5 above plus the 16 chunked-upload codes MapUploadScanCodes now adds (release 2), pinned below.
        options.ErrorCodeToHttpStatusCodeMappings.Count.ShouldBe(21);
    }

    /// <summary>
    /// Release 2, large uploads: every code the chunked upload throws has a status, or ABP answers 403 and the SPA
    /// shows nothing. The six wait codes are 429 (the controller adds Retry-After).
    /// </summary>
    [Fact]
    public void MapLargeUploadCodes_EveryCodeHasItsStatus()
    {
        var options = new AbpExceptionHttpStatusCodeOptions();

        CaseEvaluationExceptionStatusCodeMappings.MapLargeUploadCodes(options);

        var map = options.ErrorCodeToHttpStatusCodeMappings;
        map[CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsFileTooLarge].ShouldBe(HttpStatusCode.RequestEntityTooLarge);
        map[CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsMaxMegabytesInvalid].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsSessionNotFound].ShouldBe(HttpStatusCode.NotFound);
        map[CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsChunkInvalid].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsIncomplete].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsSizeMismatch].ShouldBe(HttpStatusCode.BadRequest);
        map[CaseEvaluationDomainErrorCodes.UploadsChunkStillArriving].ShouldBe(HttpStatusCode.Conflict);
        foreach (var wait in new[]
        {
            CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser,
            CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForOffice,
            CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForLink,
            CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForAddress,
            CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached,
            CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow,
        })
        {
            map[wait].ShouldBe(HttpStatusCode.TooManyRequests);
            UploadSessionConsts.IsBackPressureCode(wait).ShouldBeTrue();
        }

        map.Count.ShouldBe(16);
    }

    /// <summary>
    /// 2026-11-06 -- the re-evaluation lookup throttle answers 429, so the booking form can say to
    /// try later instead of showing nothing for an unmapped 403.
    /// </summary>
    [Fact]
    public void MapReEvaluationLookupCodes_ThrottleIs429()
    {
        var options = new AbpExceptionHttpStatusCodeOptions();

        CaseEvaluationExceptionStatusCodeMappings.MapReEvaluationLookupCodes(options);

        options.ErrorCodeToHttpStatusCodeMappings[
            CaseEvaluationDomainErrorCodes.ReEvaluationLookupThrottled
        ].ShouldBe(HttpStatusCode.TooManyRequests);
        options.ErrorCodeToHttpStatusCodeMappings.Count.ShouldBe(1);
    }
}
