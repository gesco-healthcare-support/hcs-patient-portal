using System.Net;
using Volo.Abp.AspNetCore.ExceptionHandling;

namespace HealthcareSupport.CaseEvaluation.Exceptions;

/// <summary>
/// BUG-012 Sub-bug 2 (2026-05-22) -- the 10 error codes that must
/// produce HTTP 400 on BOTH the AuthServer host AND the HttpApi.Host
/// (per the BUG-003 convention -- the /api/public/external-signup/*
/// endpoints are loaded into both hosts; the status-code remap must
/// stay in sync). Previously inlined identically in both host modules,
/// flagged as a 65-line duplication block by Sonar.
///
/// <para>HttpApi.Host adds 4 appointment-state-machine codes + 1
/// InternalUserTenantMismatch code on top of this shared set; those
/// stay inline at the host-module level because they are host-specific
/// (controllers only loaded into HttpApi.Host).</para>
/// </summary>
public static class CaseEvaluationExceptionStatusCodeMappings
{
    /// <summary>
    /// Adds the 10 cross-host BadRequest mappings. Called from BOTH
    /// <c>CaseEvaluationAuthServerModule.ConfigureServices</c> and
    /// <c>CaseEvaluationHttpApiHostModule.ConfigureServices</c> inside
    /// the <c>Configure&lt;AbpExceptionHttpStatusCodeOptions&gt;</c>
    /// lambda. Idempotent -- <c>options.Map</c> overwrites duplicates,
    /// but the two hosts never invoke this twice each.
    /// </summary>
    public static void MapSharedRegistrationAndInternalUserCodes(
        AbpExceptionHttpStatusCodeOptions options)
    {
        // Registration flow (external-signup -- present in both hosts).
        options.Map(
            CaseEvaluationDomainErrorCodes.RegistrationDuplicateEmail,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.RegistrationConfirmPasswordMismatch,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.RegistrationFirmNameRequired,
            HttpStatusCode.BadRequest);

        // Invite guard (external-signup -- present in both hosts). Issuing an
        // invite to an already-registered email is rejected up front (2026-07-23).
        options.Map(
            CaseEvaluationDomainErrorCodes.InviteEmailAlreadyRegistered,
            HttpStatusCode.BadRequest);

        // Appointment-flow attorney FirmName guard. Appointment routes
        // are HttpApi.Host-only TODAY, but the AuthServer mirror is the
        // documented convention for any controller that ever moves.
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentAttorneyFirmNameRequired,
            HttpStatusCode.BadRequest);

        // 2026-11-04: the booker's mail choices and the same-side Authorized User rule.
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentAttorneyMailRedirectAttorneyOnly,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentAttorneyMailRedirectNeedsParalegal,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentAccessorOtherSideNotAllowed,
            HttpStatusCode.BadRequest);

        // 2026-11-13: placeholder party emails, and the claim examiner email rule.
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentPlaceholderEmail,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentClaimExaminerEmailRequired,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentDuplicateBooking,
            HttpStatusCode.BadRequest);

        // Internal-user (IT-Admin) creation flow.
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserInvalidRole,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserRoleMissing,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserDuplicateEmail,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserCreateFailed,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserRoleAssignFailed,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserTenantRequired,
            HttpStatusCode.BadRequest);

        // Account activation, sent by staff (2026-10-23): the identity Users screen, the Practices
        // screen and Staff Management's reset button. Unmapped, each would be ABP's default 403,
        // which the SPA reads as a permission failure and shows no message for. A refusal the
        // person can act on is 400; "too soon" is 429; a failed queue is 503 (try again).
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationAccountInactive,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationAlreadyActive,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationNoAddress,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationNoOfficeAdministrator,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationResendTooSoon,
            HttpStatusCode.TooManyRequests);
        options.Map(
            CaseEvaluationDomainErrorCodes.ActivationNotQueued,
            HttpStatusCode.ServiceUnavailable);

        // One role per person (2026-10-26), on the identity Users screen and Staff Management. Unmapped,
        // each would be ABP's default 403 and the screen would show no message.
        options.Map(
            CaseEvaluationDomainErrorCodes.OneRolePerPerson,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.InternalUserRoleChangeNotAllowed,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.StaffRoleChangeUseStaffManagement,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.IntakeAssignmentOperatorInactive,
            HttpStatusCode.BadRequest);

        // 2026-10-27: approving an appointment that is no longer Pending (a second staff member, or the
        // booking wizard's auto-approve retrying). Unmapped, it was ABP's default 403, which the SPA shows as
        // its full-screen error page instead of the message. (The "no Responsible User" code mapped here
        // until the responsible user was retired on 2026-11-02.)
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentNotPendingForApproval,
            HttpStatusCode.BadRequest);

        // 2026-10-30: slot capacity edits. Each refusal carries a message the staff member can act on (which
        // slot, how many active appointments); unmapped, ABP answers 403 and the dialog shows nothing useful.
        // The single-slot edit's below-booked refusal was unmapped until now for the same reason. Only
        // HttpApi.Host can raise them; kept here with the other staff-screen codes.
        options.Map(
            CaseEvaluationDomainErrorCodes.DoctorAvailabilityCannotReduceCapacityBelowBooked,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.DoctorAvailabilityCannotSetCapacityBelowActive,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.DoctorAvailabilitySetCapacitySlotsNotFound,
            HttpStatusCode.BadRequest);

        // 2026-11-13: switching an outside login off or on. Each refusal carries a message the supervisor can
        // act on; unmapped, ABP answers 403 and the screen shows a permission failure instead.
        options.Map(
            CaseEvaluationDomainErrorCodes.ExternalLoginNotAnOutsideUser,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ExternalLoginCannotChangeSelf,
            HttpStatusCode.BadRequest);
        options.Map(
            CaseEvaluationDomainErrorCodes.ExternalLoginOfficeOnly,
            HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// B11 -- the two refusals from the malware scan on upload. Without a mapping ABP answers an
    /// unmapped BusinessException with 403, which the SPA reads as a permission failure and shows
    /// no message for.
    /// <list type="bullet">
    /// <item><c>UploadRefused</c> is 422: the request was understood and this file is refused.</item>
    /// <item><c>UploadScanUnavailable</c> is 503: the file may be fine; retry once the scanner is back.</item>
    /// </list>
    /// HttpApi.Host only; the AuthServer stores no uploads.
    /// </summary>
    public static void MapUploadScanCodes(AbpExceptionHttpStatusCodeOptions options)
    {
        options.Map(
            CaseEvaluationDomainErrorCodes.UploadRefused,
            HttpStatusCode.UnprocessableEntity);
        options.Map(
            CaseEvaluationDomainErrorCodes.UploadScanUnavailable,
            HttpStatusCode.ServiceUnavailable);

        // 2026-12-17: a document held for, blocked by, or lost before its background virus check
        // cannot be downloaded, accepted or rejected. 409: the request is fine, the document's
        // state does not allow it yet (or ever, for a blocked file).
        options.Map(
            CaseEvaluationDomainErrorCodes.DocumentStillBeingChecked,
            HttpStatusCode.Conflict);
        options.Map(
            CaseEvaluationDomainErrorCodes.DocumentBlockedByVirusCheck,
            HttpStatusCode.Conflict);
        options.Map(
            CaseEvaluationDomainErrorCodes.DocumentUploadLost,
            HttpStatusCode.Conflict);

        MapLargeUploadCodes(options);
    }

    /// <summary>
    /// 2026-12-21 (release 2, large uploads) -- the answers of the chunked upload. Without a mapping ABP answers a
    /// BusinessException with 403, which the SPA reads as a permission failure and shows no message for.
    /// <list type="bullet">
    /// <item>400: the switch is off, a piece arrived wrong, pieces are missing, the size is wrong, or the upload is over.</item>
    /// <item>404: no such upload for this caller.</item>
    /// <item>409: a piece is still arriving, so complete must wait a moment.</item>
    /// <item>413: the file is over the 2 GB ceiling.</item>
    /// <item>429: back-pressure; the controller adds <c>Retry-After</c> and the SPA waits for a free slot.</item>
    /// </list>
    /// Called from <see cref="MapUploadScanCodes"/>, which the host already invokes, so the host module is untouched.
    /// </summary>
    public static void MapLargeUploadCodes(AbpExceptionHttpStatusCodeOptions options)
    {
        options.Map(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsFileTooLarge, HttpStatusCode.RequestEntityTooLarge);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsMaxMegabytesInvalid, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound, HttpStatusCode.NotFound);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsIncomplete, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsSizeMismatch, HttpStatusCode.BadRequest);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsChunkStillArriving, HttpStatusCode.Conflict);

        options.Map(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser, HttpStatusCode.TooManyRequests);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForOffice, HttpStatusCode.TooManyRequests);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForLink, HttpStatusCode.TooManyRequests);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForAddress, HttpStatusCode.TooManyRequests);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached, HttpStatusCode.TooManyRequests);
        options.Map(CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow, HttpStatusCode.TooManyRequests);
    }

    /// <summary>
    /// 2026-11-06 -- too many re-evaluation lookups by confirmation number and date of birth is a
    /// 429, like the other throttles, so the booking form can say "try again later" rather than show
    /// the nothing an unmapped 403 gets. HttpApi.Host only; the AuthServer has no booking routes.
    /// </summary>
    public static void MapReEvaluationLookupCodes(AbpExceptionHttpStatusCodeOptions options)
    {
        options.Map(
            CaseEvaluationDomainErrorCodes.ReEvaluationLookupThrottled,
            HttpStatusCode.TooManyRequests);
    }
}
