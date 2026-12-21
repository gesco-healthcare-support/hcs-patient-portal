namespace HealthcareSupport.CaseEvaluation;

public static class CaseEvaluationDomainErrorCodes
{
    /// <summary>
    /// Raised by <c>SystemParametersAppService.GetAsync / UpdateAsync</c>
    /// when the per-tenant singleton row is missing for the calling tenant
    /// scope. ABP's BusinessException maps this code to the localization
    /// key <c>CaseEvaluation:SystemParameter.NotSeeded</c>.
    /// </summary>
    public const string SystemParameterNotSeeded = "CaseEvaluation:SystemParameter.NotSeeded";

    /// <summary>
    /// Raised by <c>PackageDetailsAppService.CreateAsync / UpdateAsync</c>
    /// when an active <c>PackageDetail</c> already exists for the same
    /// <c>AppointmentTypeId</c>. Mirrors OLD's verbatim validation (see
    /// <c>P:\PatientPortalOld\PatientAppointment.Domain\DocumentManagementModule\PackageDetailDomain.cs</c>:48-53).
    /// Localization key: <c>CaseEvaluation:PackageDetail.OneActivePerAppointmentType</c>.
    /// </summary>
    public const string OneActivePackageDetailPerAppointmentType =
        "CaseEvaluation:PackageDetail.OneActivePerAppointmentType";

    /// <summary>
    /// Raised by <c>DocumentsAppService.DeleteAsync</c> when the catalog row
    /// is still referenced by a <c>DocumentPackage</c>. Forces IT Admin to
    /// unlink before deletion (matches OLD where deletion of a referenced
    /// row would orphan a package row).
    /// </summary>
    public const string DocumentInUse = "CaseEvaluation:Document.InUse";

    /// <summary>
    /// Raised by <c>CustomFieldsAppService.CreateAsync</c> when the IT Admin
    /// tries to create an 11th active row for the same <c>AppointmentTypeId</c>.
    /// Mirrors OLD spec line 543 ("Up to 10 fields per appointment type"),
    /// corrected from OLD's buggy global <c>== 10</c> check
    /// (CustomFieldDomain.cs:38-42) to a per-AppointmentTypeId
    /// <c>&gt;= 10</c> check. Localization key
    /// <c>CaseEvaluation:CustomField.Max10ActivePerAppointmentType</c>.
    /// </summary>
    public const string CustomFieldMax10ActivePerAppointmentType =
        "CaseEvaluation:CustomField.Max10ActivePerAppointmentType";

    /// <summary>
    /// Raised by <c>CustomFieldsAppService.CreateAsync / UpdateAsync</c> when
    /// another active row with the same (FieldLabel, FieldType) already
    /// exists. Mirrors OLD <c>CustomFieldDomain.cs:39 / 69</c>.
    /// </summary>
    public const string CustomFieldDuplicateLabelAndType =
        "CaseEvaluation:CustomField.DuplicateLabelAndType";

    /// <summary>
    /// Phase 7 (2026-05-03) -- raised by
    /// <c>DoctorAvailabilitiesAppService.UpdateAsync</c> when the slot
    /// being updated is currently <c>Reserved</c> or <c>Booked</c>.
    /// Mirrors OLD <c>DoctorsAvailabilityDomain.cs:126-130</c> -- protects
    /// in-flight appointments from having their underlying slot mutated.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotUpdateBookedOrReserved</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotUpdateBookedOrReserved =
        "CaseEvaluation:DoctorAvailability.CannotUpdateBookedOrReserved";

    /// <summary>
    /// Phase 7 (2026-05-03) -- raised by
    /// <c>DoctorAvailabilitiesAppService.DeleteByDateAsync</c> when ANY
    /// slot at the given date + location is <c>Reserved</c> or <c>Booked</c>.
    /// Mirrors OLD <c>DoctorsAvailabilityDomain.cs:143-150</c>. Bulk-delete
    /// must NOT silently drop slots that have appointments tied to them.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotBulkDeleteWithBookedSlots</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotBulkDeleteWithBookedSlots =
        "CaseEvaluation:DoctorAvailability.CannotBulkDeleteWithBookedSlots";

    /// <summary>
    /// Phase 7 (2026-05-03) -- raised by
    /// <c>DoctorAvailabilitiesAppService.DeleteAsync</c> when the slot is
    /// referenced by an existing <c>Appointment</c> or
    /// <c>AppointmentChangeRequest</c>. Mirrors OLD
    /// <c>DoctorsAvailabilityDomain.cs:151-154</c>. Prevents historic-data
    /// FK orphans even if the slot's <c>BookingStatus</c> was somehow
    /// reset to <c>Available</c> by a manual data fix.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotDeleteReferenced</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotDeleteReferenced =
        "CaseEvaluation:DoctorAvailability.CannotDeleteReferenced";

    /// <summary>
    /// Raised when an edit would cut a slot's capacity below the number of active appointments
    /// already booked against it, leaving a booked appointment that the slot no longer admits.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotReduceCapacityBelowBooked</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotReduceCapacityBelowBooked =
        "CaseEvaluation:DoctorAvailability.CannotReduceCapacityBelowBooked";

    /// <summary>
    /// 2026-10-30 -- raised by <c>DoctorAvailabilitiesAppService.SetCapacityAsync</c> when the new
    /// capacity is below the active appointments already on one of the chosen slots. Nothing is
    /// changed. Carries <c>capacity</c>, <c>slotDate</c>, <c>slotTime</c>, <c>activeCount</c> and
    /// <c>blockedCount</c> (how many of the chosen slots are affected) via <c>WithData</c>.
    /// Mapped to HTTP 400.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotSetCapacityBelowActive</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotSetCapacityBelowActive =
        "CaseEvaluation:DoctorAvailability.CannotSetCapacityBelowActive";

    /// <summary>
    /// 2026-10-30 -- raised by <c>DoctorAvailabilitiesAppService.SetCapacityAsync</c> when one of
    /// the chosen slots no longer exists, or is not at the location the change was made for.
    /// Nothing is changed. Carries <c>missingCount</c>. Mapped to HTTP 400.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.SetCapacitySlotsNotFound</c>.
    /// </summary>
    public const string DoctorAvailabilitySetCapacitySlotsNotFound =
        "CaseEvaluation:DoctorAvailability.SetCapacitySlotsNotFound";

    /// <summary>
    /// Raised when an edit would remove an accepted appointment type that an active appointment on
    /// the slot is using.
    /// Localization key <c>CaseEvaluation:DoctorAvailability.CannotRemoveTypeInUse</c>.
    /// </summary>
    public const string DoctorAvailabilityCannotRemoveTypeInUse =
        "CaseEvaluation:DoctorAvailability.CannotRemoveTypeInUse";

    /// <summary>
    /// 2026-09-11 -- raised by <c>DoctorAvailabilityManager.CreateAsync</c> when the slot being
    /// created overlaps an existing slot at the same location on the same day.
    ///
    /// <para>Before this, the single-create path had NO clash check at all: the AppService
    /// validated only that a location was supplied, and the manager checked only capacity, so two
    /// sequential identical requests both succeeded. The bulk-generate path flagged overlaps in
    /// its preview but preview and create are not atomic, so it could lose the race too.</para>
    ///
    /// <para>The predicate is the SAME half-open interval overlap the generation preview applies
    /// (<c>DoctorAvailabilitiesAppService.GeneratePreviewAsync</c>), scoped to LocationId. If the
    /// two ever diverge the UI will show a clash the server accepts, or refuse one it does not.</para>
    ///
    /// Localization key <c>CaseEvaluation:DoctorAvailability.SlotClash</c>.
    /// </summary>
    public const string DoctorAvailabilitySlotClash =
        "CaseEvaluation:DoctorAvailability.SlotClash";

    /// <summary>
    /// Phase 10 (2026-05-03) -- raised by
    /// <c>ExternalAccountAppService.SendPasswordResetCodeAsync</c> when
    /// the target user has not yet confirmed their email address. Mirrors
    /// OLD <c>UserAuthenticationDomain.cs:166-169</c>'s "verified-only
    /// password reset" rule (Adrian's Q1 lock 2026-05-01: strict OLD parity).
    /// Localization key <c>CaseEvaluation:Account.EmailNotConfirmedForPasswordReset</c>.
    /// </summary>
    public const string EmailNotConfirmedForPasswordReset =
        "CaseEvaluation:Account.EmailNotConfirmedForPasswordReset";

    /// <summary>
    /// Phase 10 (2026-05-03) -- raised by
    /// <c>ExternalAccountAppService.SendPasswordResetCodeAsync</c> when
    /// the target user is inactive (<c>IsActive == false</c>). Mirrors OLD
    /// <c>UserAuthenticationDomain.cs:170-173</c>. Localization key
    /// <c>CaseEvaluation:Account.UserInactiveForPasswordReset</c>.
    /// </summary>
    public const string UserInactiveForPasswordReset =
        "CaseEvaluation:Account.UserInactiveForPasswordReset";

    /// <summary>
    /// Phase 10 (2026-05-03) -- raised by
    /// <c>ExternalAccountAppService.ResetPasswordAsync</c> when the reset
    /// token is invalid or already-consumed (mirrors OLD's silent no-op
    /// at <c>UserAuthenticationDomain.cs:244-255</c>; NEW returns a
    /// generic error to avoid info leak). Localization key
    /// <c>CaseEvaluation:Account.ResetPasswordTokenInvalid</c>.
    /// </summary>
    public const string ResetPasswordTokenInvalid =
        "CaseEvaluation:Account.ResetPasswordTokenInvalid";

    /// <summary>
    /// 2026-10-23 -- an activate-your-account link that is used, expired, tampered with, or names a
    /// user this office does not have. One code for all four so the page reveals nothing about
    /// which accounts exist. Localization key <c>CaseEvaluation:Account.ActivationLinkInvalid</c>.
    /// </summary>
    public const string ActivationLinkInvalid =
        "CaseEvaluation:Account.ActivationLinkInvalid";

    /// <summary>
    /// 2026-10-23 -- staff asked to (re)send an activation email to an account that is switched
    /// off. Its link would be dead on arrival, so nothing is sent. Localization key
    /// <c>CaseEvaluation:Account.ActivationAccountInactive</c>.
    /// </summary>
    public const string ActivationAccountInactive =
        "CaseEvaluation:Account.ActivationAccountInactive";

    /// <summary>
    /// 2026-10-23 -- staff asked to resend an activation email to an account that is already
    /// active (its email is confirmed). A password reset is what that person needs. Localization
    /// key <c>CaseEvaluation:Account.ActivationAlreadyActive</c>.
    /// </summary>
    public const string ActivationAlreadyActive =
        "CaseEvaluation:Account.ActivationAlreadyActive";

    /// <summary>
    /// 2026-10-23 -- the account to activate has no email address to send the link to.
    /// Localization key <c>CaseEvaluation:Account.ActivationNoAddress</c>.
    /// </summary>
    public const string ActivationNoAddress =
        "CaseEvaluation:Account.ActivationNoAddress";

    /// <summary>
    /// 2026-10-23 -- "Resend activation email" on a practice whose office has no administrator
    /// account with an email address. Localization key
    /// <c>CaseEvaluation:Account.ActivationNoOfficeAdministrator</c>.
    /// </summary>
    public const string ActivationNoOfficeAdministrator =
        "CaseEvaluation:Account.ActivationNoOfficeAdministrator";

    /// <summary>
    /// 2026-10-23 -- the office administrator's activation email could not be queued. Logged with
    /// the cause; the staff member sees a plain "try again". Localization key
    /// <c>CaseEvaluation:Account.ActivationNotQueued</c>.
    /// </summary>
    public const string ActivationNotQueued =
        "CaseEvaluation:Account.ActivationNotQueued";

    /// <summary>
    /// 2026-10-23 -- a staff "Resend activation email" pressed again within a minute for the same
    /// account or office. Stops a double-click, or a script, from filling one inbox. Localization
    /// key <c>CaseEvaluation:Account.ActivationResendTooSoon</c>.
    /// </summary>
    public const string ActivationResendTooSoon =
        "CaseEvaluation:Account.ActivationResendTooSoon";

    /// <summary>
    /// Raised by <c>AppointmentManager.FireTransition</c> when the
    /// caller requests a status transition that is not legal from the
    /// appointment's current state (e.g. Approve from Approved, or
    /// Reject from Rejected). Carries WithData("from", currentStatus)
    /// + WithData("trigger", requestedTrigger) for the SPA to surface
    /// a contextual message. Mapped to HTTP 400 (BUG-024 follow-up,
    /// 2026-05-19) because it is a client-input validation failure,
    /// not an authorization failure -- the caller IS allowed to use
    /// the endpoint, but the state machine rejects the request.
    /// </summary>
    public const string AppointmentInvalidTransition =
        "CaseEvaluation:AppointmentInvalidTransition";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InvitationManager.ValidateAsync</c>
    /// when the supplied invite token does not hash to any persisted
    /// <c>Invitation.TokenHash</c>. Treated as the generic-failure
    /// terminal so a tampered URL does not leak whether the token shape
    /// is valid. Localization key
    /// <c>CaseEvaluation:Invitation.InviteInvalid</c>.
    /// </summary>
    public const string InviteInvalid = "CaseEvaluation:Invitation.InviteInvalid";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InvitationManager.ValidateAsync</c>
    /// when the invitation row exists but its <c>ExpiresAt</c> is in
    /// the past. Recipient is shown a friendly "request a new link"
    /// message. Localization key <c>CaseEvaluation:Invitation.InviteExpired</c>.
    /// </summary>
    public const string InviteExpired = "CaseEvaluation:Invitation.InviteExpired";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InvitationManager.ValidateAsync</c>
    /// when the invitation has already been accepted (one-time-use
    /// enforcement). The friendly UX prompts the recipient to sign in
    /// if it was them, otherwise to contact the clinic in case the
    /// link was intercepted. Localization key
    /// <c>CaseEvaluation:Invitation.InviteAlreadyAccepted</c>.
    /// </summary>
    public const string InviteAlreadyAccepted =
        "CaseEvaluation:Invitation.InviteAlreadyAccepted";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InternalUsersAppService.CreateAsync</c>
    /// when the IT Admin requests a role outside the
    /// <c>{Intake Staff, Staff Supervisor}</c> allow-list. Defense in depth:
    /// the SPA form's dropdown only lists the two creatable roles, but a
    /// tampered request body could try any role name; this gate forbids
    /// the request before any DB write. Localization key
    /// <c>Invitation</c>-style: <c>CaseEvaluation:InternalUser.InvalidRole</c>.
    /// </summary>
    public const string InternalUserInvalidRole =
        "CaseEvaluation:InternalUser.InvalidRole";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InternalUsersAppService.CreateAsync</c>
    /// when the requested role exists in the allow-list but has not been
    /// seeded into the tenant's <c>AbpRoles</c> table. Operationally a
    /// data-seed bug (the role seeder should have run for every tenant);
    /// surfaces as a 400 so the operator can re-seed instead of seeing a
    /// raw 500. Localization key <c>CaseEvaluation:InternalUser.RoleMissing</c>.
    /// </summary>
    public const string InternalUserRoleMissing =
        "CaseEvaluation:InternalUser.RoleMissing";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InternalUsersAppService.CreateAsync</c>
    /// when an <c>IdentityUser</c> with the same email already exists in
    /// the target tenant. Message is intentionally generic (no email
    /// echo) so the response does not leak which addresses are
    /// registered (HIPAA pattern, same as ExternalSignup). Localization
    /// key <c>CaseEvaluation:InternalUser.DuplicateEmail</c>.
    /// </summary>
    public const string InternalUserDuplicateEmail =
        "CaseEvaluation:InternalUser.DuplicateEmail";

    /// <summary>
    /// 2026-05-15 -- raised when <c>IdentityUserManager.CreateAsync</c>
    /// returns a failed <c>IdentityResult</c>. Most commonly a password-
    /// policy violation (the auto-generated password is built to satisfy
    /// the defaults, so this is exceptional). Joined error descriptions
    /// surface via <c>BusinessException.WithData("Errors", ...)</c>.
    /// Localization key <c>CaseEvaluation:InternalUser.CreateFailed</c>.
    /// </summary>
    public const string InternalUserCreateFailed =
        "CaseEvaluation:InternalUser.CreateFailed";

    /// <summary>
    /// 2026-05-15 -- raised when <c>IdentityUserManager.AddToRoleAsync</c>
    /// returns a failed <c>IdentityResult</c> AFTER the user row was
    /// created. The AppService deletes the newly-created user before
    /// throwing so we do not leave an orphan account with no role.
    /// Localization key <c>CaseEvaluation:InternalUser.RoleAssignFailed</c>.
    /// </summary>
    public const string InternalUserRoleAssignFailed =
        "CaseEvaluation:InternalUser.RoleAssignFailed";

    /// <summary>
    /// 2026-05-15 -- raised by <c>InternalUsersAppService.CreateAsync</c>
    /// when the input DTO's <c>TenantId</c> is empty. IT Admin is host-
    /// scoped (admin.localhost), so <c>CurrentTenant.Id</c> is null at
    /// call time; the form's tenant picker is the source of truth for
    /// which tenant the new user belongs to. Localization key
    /// <c>CaseEvaluation:InternalUser.TenantRequired</c>.
    /// </summary>
    public const string InternalUserTenantRequired =
        "CaseEvaluation:InternalUser.TenantRequired";

    /// <summary>
    /// 2026-05-19 -- raised by <c>InternalUsersAppService.CreateAsync</c>
    /// when a tenant-scoped caller (CurrentTenant.Id != null) passes a
    /// non-empty <c>input.TenantId</c> that does not match their own
    /// tenant. Prevents a tenant admin from creating users inside
    /// another tenant by hand-crafting an API call. Localization key
    /// <c>CaseEvaluation:InternalUser.TenantMismatch</c>.
    /// </summary>
    public const string InternalUserTenantMismatch =
        "CaseEvaluation:InternalUser.TenantMismatch";

    /// <summary>
    /// 2026-06-16 (Prompt 16, A-B3) -- raised by
    /// <c>InternalUsersAppService.SendPasswordResetEmailAsync</c> when no
    /// IdentityUser exists for the supplied id in the caller's tenant scope.
    /// Localization key <c>CaseEvaluation:InternalUser.NotFound</c>.
    /// </summary>
    public const string InternalUserNotFound =
        "CaseEvaluation:InternalUser.NotFound";

    /// <summary>
    /// Phase 11b (2026-05-04) -- raised by
    /// <c>AppointmentsAppService.CreateAsync</c> when the chosen slot's
    /// <c>AvailableDate</c> falls inside the per-tenant
    /// <c>SystemParameter.AppointmentLeadTime</c> window. Mirrors OLD
    /// <c>AppointmentDomain.cs</c> Add path's lead-time gate
    /// (<c>ValidationFailedCode.AppointmentBookingDateNotAvailable</c>).
    /// Localization key
    /// <c>CaseEvaluation:Appointment.BookingDateInsideLeadTime</c>.
    /// </summary>
    public const string AppointmentBookingDateInsideLeadTime =
        "CaseEvaluation:Appointment.BookingDateInsideLeadTime";

    /// <summary>
    /// Phase 11b (2026-05-04) -- raised by
    /// <c>AppointmentsAppService.CreateAsync</c> when the chosen slot's
    /// <c>AvailableDate</c> is past the per-AppointmentType max horizon
    /// (<c>SystemParameter.AppointmentMaxTimePQME / AppointmentMaxTimeAME /
    /// AppointmentMaxTimeOTHER</c>). Mirrors OLD <c>AppointmentDomain.cs</c>
    /// Add path's max-time gate.
    /// Localization key
    /// <c>CaseEvaluation:Appointment.BookingDatePastMaxHorizon</c>.
    /// </summary>
    public const string AppointmentBookingDatePastMaxHorizon =
        "CaseEvaluation:Appointment.BookingDatePastMaxHorizon";

    /// <summary>
    /// Phase 18 (2026-05-04) -- raised by
    /// <c>NotificationTemplateRenderer.RenderAsync</c> when the
    /// requested <c>TemplateCode</c> resolves to no row OR the row's
    /// <c>IsActive</c> is false. Treated as a seeding bug rather than
    /// a runtime fallback (per Phase 18 audit decision -- missing
    /// templates should surface loudly so the gap is fixed in seed,
    /// not papered over with hardcoded strings). Localization key
    /// <c>CaseEvaluation:NotificationTemplate.NotFound</c>.
    /// </summary>
    public const string NotificationTemplateNotFound =
        "CaseEvaluation:NotificationTemplate.NotFound";

    /// <summary>
    /// Phase 11e (2026-05-04) -- raised by the Re-Submit path when the
    /// source appointment is not in status <c>Rejected</c>. Mirrors OLD
    /// <c>AppointmentDomain.cs:181</c> ("You not allowed to re apply
    /// appointment"). Localization key
    /// <c>CaseEvaluation:Appointment.ReSubmitSourceNotRejected</c>.
    /// </summary>
    public const string AppointmentReSubmitSourceNotRejected =
        "CaseEvaluation:Appointment.ReSubmitSourceNotRejected";

    /// <summary>
    /// Phase 11e (2026-05-04) -- raised by the Reval path when the source
    /// appointment is not in status <c>Approved</c> AND the caller is NOT
    /// an IT Admin. Mirrors OLD <c>AppointmentDomain.cs:168</c>
    /// ("You can not Re-eval this appointment request because it's not
    /// yet approved. Once it gets approved, You will be able to Re-eval
    /// this appointment request.").
    /// Localization key <c>CaseEvaluation:Appointment.RevalSourceNotApproved</c>.
    /// </summary>
    public const string AppointmentRevalSourceNotApproved =
        "CaseEvaluation:Appointment.RevalSourceNotApproved";

    /// <summary>
    /// Phase 11e (2026-05-04) -- raised by the Reval path when the source
    /// appointment is not in status <c>Approved</c> AND the caller IS an
    /// IT Admin. Mirrors OLD <c>AppointmentDomain.cs:172</c>
    /// ("You can not Re-eval this appointment request because it's not
    /// yet approved. Please approve an appointment and try again."). The
    /// hint to "approve an appointment and try again" is verbatim OLD;
    /// admin-only because non-admin callers see the patient-facing
    /// variant.
    /// Localization key <c>CaseEvaluation:Appointment.RevalSourceNotApprovedAdminHint</c>.
    /// </summary>
    public const string AppointmentRevalSourceNotApprovedAdminHint =
        "CaseEvaluation:Appointment.RevalSourceNotApprovedAdminHint";

    /// <summary>
    /// Phase 5 (2026-08-07) -- raised by the Reval path when the source
    /// appointment is <c>NoShow</c> or <c>NotSeen</c> AND was itself a FIRST
    /// evaluation. Distinct from the two not-approved codes because the advice
    /// differs: those say "wait for approval" or "approve it and try again",
    /// both impossible here -- the source can never return to <c>Approved</c>,
    /// so the only way forward is a new appointment request. Applies to admin
    /// and non-admin callers alike.
    /// Localization key <c>CaseEvaluation:Appointment.RevalSourceIncompleteFirstEvaluation</c>.
    /// </summary>
    public const string AppointmentRevalSourceIncompleteFirstEvaluation =
        "CaseEvaluation:Appointment.RevalSourceIncompleteFirstEvaluation";

    /// <summary>
    /// Item 4 (2026-08-17) -- raised by the re-book path when the source appointment is not
    /// in a status that did NOT happen. Only cancelled, no-showed and not-seen appointments
    /// may be re-booked; an Approved one is still expected to take place, and a Rejected
    /// request never became an appointment (that is the ReSubmit flow).
    /// Localization key <c>CaseEvaluation:Appointment.ReBookSourceNotEligible</c>.
    /// </summary>
    public const string AppointmentReBookSourceNotEligible =
        "CaseEvaluation:Appointment.ReBookSourceNotEligible";

    /// <summary>
    /// Item 4 (2026-08-17) -- internal-staff variant of
    /// <see cref="AppointmentReBookSourceNotEligible"/>. Mirrors the
    /// <see cref="AppointmentRevalSourceNotApprovedAdminHint"/> precedent: staff see wording
    /// aimed at them, but the override is NOT a free pass -- both codes are refusals.
    /// Localization key <c>CaseEvaluation:Appointment.ReBookSourceNotEligibleStaffHint</c>.
    /// </summary>
    public const string AppointmentReBookSourceNotEligibleStaffHint =
        "CaseEvaluation:Appointment.ReBookSourceNotEligibleStaffHint";

    /// <summary>
    /// Item 4 (2026-08-17) -- raised when the source appointment has ALREADY been re-booked.
    ///
    /// <para>Not merely tidiness. The Case Tracker payload derives the forward half of the
    /// replacement chain by querying for appointments whose
    /// <c>RescheduledFromAppointmentId</c> points at this one, and takes the first match on
    /// the documented assumption that at most one can exist. A second re-book would make
    /// that choice arbitrary AND unstable between pushes, which would look to the receiver
    /// like the link moving on its own.</para>
    /// Localization key <c>CaseEvaluation:Appointment.ReBookSourceAlreadyReBooked</c>.
    /// </summary>
    public const string AppointmentReBookSourceAlreadyReBooked =
        "CaseEvaluation:Appointment.ReBookSourceAlreadyReBooked";

    /// <summary>
    /// Phase 12 (2026-05-04) -- raised by
    /// <c>AppointmentApprovalAppService.ApproveAppointmentAsync</c>
    /// when the appointment is not in status <c>Pending</c>. Mirrors
    /// OLD's idempotency string at
    /// <c>P:\PatientPortalOld\PatientAppointment.Domain\AppointmentRequestModule\AppointmentDomain.cs</c>:319-325
    /// -- "Appointment Already Approved" / "Appointment Already
    /// Rejected" surface verbatim through this code's localization
    /// value. Localization key <c>CaseEvaluation:Appointment.NotPendingForApproval</c>.
    /// </summary>
    public const string AppointmentNotPendingForApproval =
        "CaseEvaluation:Appointment.NotPendingForApproval";

    /// <summary>
    /// Phase 12 (2026-05-04) -- raised by
    /// <c>AppointmentApprovalAppService.RejectAppointmentAsync</c>
    /// when the appointment is not in status <c>Pending</c>.
    /// Localization key <c>CaseEvaluation:Appointment.NotPendingForRejection</c>.
    /// </summary>
    public const string AppointmentNotPendingForRejection =
        "CaseEvaluation:Appointment.NotPendingForRejection";

    /// <summary>
    /// Phase 12 (2026-05-04) -- raised by
    /// <c>AppointmentApprovalAppService.RejectAppointmentAsync</c>
    /// when <c>RejectAppointmentInput.Reason</c> is null or
    /// whitespace. OLD UI required the rejection-notes textarea before
    /// enabling the Reject button. Localization key
    /// <c>CaseEvaluation:Appointment.RejectionRequiresNotes</c>.
    /// </summary>
    public const string AppointmentRejectionRequiresNotes =
        "CaseEvaluation:Appointment.RejectionRequiresNotes";

    /// <summary>
    /// BUG-043 / T8 (2026-05-27) -- raised by
    /// <c>AppointmentManager.ApplyTransitionAsync</c> on the Approve
    /// trigger when the appointment has no Claim Information (injury
    /// detail) rows. Defense-in-depth behind the client-side guard added
    /// in T7: a direct API approve of an injury-less appointment is
    /// rejected here so the requirement cannot be bypassed. Gated only on
    /// the Pending->Approved transition (the create-as-Approved internal
    /// fast-path attaches injuries after creation and is out of scope).
    /// Localization key <c>CaseEvaluation:Appointment.ApprovalRequiresInjuryDetail</c>.
    /// </summary>
    public const string AppointmentApprovalRequiresInjuryDetail =
        "CaseEvaluation:Appointment.ApprovalRequiresInjuryDetail";

    /// <summary>
    /// CI1 (2026-06-05) -- raised by
    /// <c>AppointmentManager.ApplyTransitionAsync</c> on the Approve trigger
    /// when the appointment has no active Claim Examiner. CE became a required
    /// first-class party in CI1; this is the server backstop behind the
    /// client-side CE-section gate. Gated only on Pending->Approved (the
    /// create-as-Approved internal fast-path attaches parties after creation
    /// and is out of scope, same as the injury-detail guard). Localization key
    /// <c>CaseEvaluation:Appointment.ApprovalRequiresClaimExaminer</c>.
    /// </summary>
    public const string AppointmentApprovalRequiresClaimExaminer =
        "CaseEvaluation:Appointment.ApprovalRequiresClaimExaminer";

    /// <summary>
    /// Phase 11i (2026-05-04) -- raised by
    /// <c>AppointmentAccessorManager.CreateOrLinkAsync</c> when an
    /// existing IdentityUser is found by email but already holds a role
    /// different from the role the booking flow is trying to assign as
    /// accessor. Mirrors OLD <c>AppointmentDomain.cs:188-194</c>:
    /// "Your added accessor '&lt;email&gt;' is already registered in our
    /// system with different user type. Please select proper Accessor
    /// user's type and try again". Localization key
    /// <c>CaseEvaluation:Appointment.AccessorRoleMismatch</c> (with <c>{0}</c> replaced
    /// at render time by the offending email).
    /// </summary>
    public const string AppointmentAccessorRoleMismatch =
        "CaseEvaluation:Appointment.AccessorRoleMismatch";

    /// <summary>
    /// Raised by <c>AppointmentAccessorManager.CreateOrLinkAsync</c> when the
    /// requested accessor role is not one of the recognised external roles.
    /// Localization key <c>CaseEvaluation:Appointment.AccessorRoleNotAllowed</c>.
    /// </summary>
    public const string AppointmentAccessorRoleNotAllowed =
        "CaseEvaluation:Appointment.AccessorRoleNotAllowed";

    /// <summary>
    /// 2026-11-04 (office decision 2) -- "send all notifications to my paralegal" asked for by a
    /// booker who does not hold an attorney role, or who is not the attorney named on their side (that
    /// side's attorney email is not their verified login). Localization key
    /// <c>CaseEvaluation:Appointment.AttorneyMailRedirectAttorneyOnly</c>. 400.
    /// </summary>
    public const string AppointmentAttorneyMailRedirectAttorneyOnly =
        "CaseEvaluation:Appointment.AttorneyMailRedirectAttorneyOnly";

    /// <summary>
    /// 2026-11-04 (office decision 2) -- the redirect was asked for but the same submit carries no
    /// Authorized User with the booker's side paralegal role. Localization key
    /// <c>CaseEvaluation:Appointment.AttorneyMailRedirectNeedsParalegal</c>. 400.
    /// </summary>
    public const string AppointmentAttorneyMailRedirectNeedsParalegal =
        "CaseEvaluation:Appointment.AttorneyMailRedirectNeedsParalegal";

    /// <summary>
    /// 2026-11-04 (office decision 3) -- an EXTERNAL caller tried to add an Authorized User with a
    /// law-office role of the OTHER side (one side must not be able to answer consent for the other).
    /// Localization key <c>CaseEvaluation:Appointment.AccessorOtherSideNotAllowed</c>. 400.
    /// </summary>
    public const string AppointmentAccessorOtherSideNotAllowed =
        "CaseEvaluation:Appointment.AccessorOtherSideNotAllowed";

    /// <summary>
    /// 2026-11-05 -- staff tried to stop emails to an address that belongs to the portal itself: an internal
    /// staff or shadow user, the office notification inbox, or a technical alert list. Only external people
    /// can be stopped. Localization key <c>CaseEvaluation:EmailStop.InternalAddress</c>. 400.
    /// </summary>
    public const string EmailStopInternalAddress =
        "CaseEvaluation:EmailStop.InternalAddress";

    /// <summary>
    /// 2026-11-05 -- the address given to "Stop emails" is not a valid email address. Localization key
    /// <c>CaseEvaluation:EmailStop.InvalidEmail</c>. 400.
    /// </summary>
    public const string EmailStopInvalidEmail =
        "CaseEvaluation:EmailStop.InvalidEmail";

    /// <summary>
    /// Phase 13 (2026-05-04) -- raised by
    /// <c>AppointmentsAppService.GetAsync / GetWithNavigationPropertiesAsync /
    /// GetByConfirmationNumberAsync</c> when the caller is an external
    /// user who is neither the creator nor an accessor on the target
    /// appointment. Mirrors OLD's behavior of filtering out non-accessible
    /// rows in the stored proc <c>spm.spAppointmentRequestList</c>; per-
    /// appointment lookups land here as the equivalent gate. Internal
    /// users (admin / Intake Staff / etc.) bypass this check; ABP's
    /// IMultiTenant filter still scopes them to their own tenant.
    /// Localization key <c>CaseEvaluation:Appointment.AccessDenied</c>.
    /// </summary>
    public const string AppointmentAccessDenied =
        "CaseEvaluation:Appointment.AccessDenied";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate</c>
    /// when the appointment status is not Approved or
    /// RescheduleRequested. Mirrors OLD verbatim "Please upload
    /// documents after appointment is approved."
    /// (<c>P:\PatientPortalOld\PatientAppointment.Domain\AppointmentRequestModule\AppointmentDocumentDomain.cs</c>:104).
    /// Localization key <c>CaseEvaluation:Document.UploadAfterApproval</c>.
    /// </summary>
    public const string DocumentUploadAfterApproval =
        "CaseEvaluation:Document.UploadAfterApproval";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate</c>
    /// when the appointment is past its <c>DueDate</c>. Mirrors OLD
    /// verbatim "You can not upload document after specified due
    /// date." (<c>AppointmentDocumentDomain.cs</c>:99). Localization
    /// key <c>CaseEvaluation:Document.UploadAfterDueDate</c>.
    /// </summary>
    public const string DocumentUploadAfterDueDate =
        "CaseEvaluation:Document.UploadAfterDueDate";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureAme</c> when a JDF upload is
    /// attempted against a non-AME appointment. Mirrors OLD verbatim
    /// "Appointment type is not valid. Please upload appropriate
    /// document." Localization key
    /// <c>CaseEvaluation:Document.JdfRequiresAmeAppointment</c>.
    /// </summary>
    public const string JdfRequiresAmeAppointment =
        "CaseEvaluation:Document.JdfRequiresAmeAppointment";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureCreatorIsAttorney</c> when a JDF
    /// upload is attempted by anyone other than the booking attorney
    /// (or when that user is not in an Applicant/Defense Attorney or,
    /// since 2026-11-04, Applicant/Defense Paralegal role). Localization key
    /// <c>CaseEvaluation:Document.JdfUploaderMustBeBookingAttorney</c>.
    /// </summary>
    public const string JdfUploaderMustBeBookingAttorney =
        "CaseEvaluation:Document.JdfUploaderMustBeBookingAttorney";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureNotImmutable</c> when an external
    /// user attempts to mutate an Accepted document. Mirrors OLD's
    /// "approved docs are read-only for external users" rule.
    /// Localization key <c>CaseEvaluation:Document.ImmutableForExternalUser</c>.
    /// </summary>
    public const string DocumentImmutableForExternalUser =
        "CaseEvaluation:Document.ImmutableForExternalUser";

    /// <summary>
    /// 2026-10-14 -- raised by <c>DocumentUploadGate.EnsureRejected</c> when "Upload
    /// replacement" names a document that is not Rejected. Localization key
    /// <c>CaseEvaluation:Document.ReplaceRequiresRejected</c>.
    /// </summary>
    public const string DocumentReplaceRequiresRejected =
        "CaseEvaluation:Document.ReplaceRequiresRejected";

    /// <summary>
    /// 2026-10-14 -- raised by <c>DocumentUploadGate.EnsurePackageRow</c> when the package
    /// upload names an ad-hoc upload or a joint declaration. Localization key
    /// <c>CaseEvaluation:Document.NotAPackageRow</c>.
    /// </summary>
    public const string DocumentNotAPackageRow =
        "CaseEvaluation:Document.NotAPackageRow";

    /// <summary>
    /// 2026-10-14 -- a download of a requested document that has no file yet (a queued
    /// placeholder). Refused before anything is recorded in the PHI access log, which used to
    /// record a download that then failed. Localization key
    /// <c>CaseEvaluation:Document.NotUploadedYet</c>.
    /// </summary>
    public const string DocumentNotUploadedYet =
        "CaseEvaluation:Document.NotUploadedYet";

    /// <summary>
    /// 2026-12-17 (large uploads) -- the file is held for its background virus check, so it cannot be
    /// downloaded, accepted or rejected yet. Mapped to 409: try again in a few minutes. Localization key
    /// <c>CaseEvaluation:Document.StillBeingChecked</c>.
    /// </summary>
    public const string DocumentStillBeingChecked =
        "CaseEvaluation:Document.StillBeingChecked";

    /// <summary>
    /// 2026-12-17 -- the virus check blocked this file (a virus, or too complex to check fully). It
    /// never reached storage and can only be replaced. Mapped to 409. Localization key
    /// <c>CaseEvaluation:Document.BlockedByVirusCheck</c>.
    /// </summary>
    public const string DocumentBlockedByVirusCheck =
        "CaseEvaluation:Document.BlockedByVirusCheck";

    /// <summary>
    /// 2026-12-17 -- the held file was lost before its virus check (a disk fault on our side, never a
    /// virus). It can only be uploaded again. Mapped to 409. Localization key
    /// <c>CaseEvaluation:Document.UploadLost</c>.
    /// </summary>
    public const string DocumentUploadLost =
        "CaseEvaluation:Document.UploadLost";

    /// <summary>
    /// Phase 14 (2026-05-04) -- raised by
    /// <c>DocumentUploadGate.EnsureVerificationCodeMatches</c> when
    /// the supplied verification code does not match the document's
    /// stored code, OR the document is missing. Mirrors OLD verbatim
    /// "Un unauthorized user"
    /// (<c>AppointmentDocumentDomain.cs</c>:71). NEW preserves the
    /// OLD wording. Localization key
    /// <c>CaseEvaluation:Document.UnauthorizedVerificationCode</c>.
    /// </summary>
    public const string DocumentUnauthorizedVerificationCode =
        "CaseEvaluation:Document.UnauthorizedVerificationCode";

    /// <summary>
    /// Phase 15 (2026-05-04) -- raised by
    /// <c>AppointmentChangeRequestManager.SubmitCancellationAsync</c>
    /// (and Phase 16's <c>SubmitRescheduleAsync</c>) when the source
    /// appointment is not in status <c>Approved</c>. Mirrors OLD
    /// <c>AppointmentChangeRequestDomain.cs:73-75</c>'s
    /// <c>NoChangeAllowedinAppointment</c>. Localization key
    /// <c>CaseEvaluation:AppointmentChangeRequest.AppointmentNotApproved</c>.
    /// </summary>
    public const string ChangeRequestAppointmentNotApproved =
        "CaseEvaluation:AppointmentChangeRequest.AppointmentNotApproved";

    /// <summary>
    /// Phase 15 (2026-05-04) -- raised when the cancel request is
    /// submitted INSIDE the per-tenant <c>AppointmentCancelTime</c>
    /// window (slot date is closer than the threshold). Mirrors OLD
    /// <c>AppointmentChangeRequestDomain.cs:87-90</c>'s
    /// <c>CannotCancelOrRescheduleAppointment</c>. Localization key
    /// <c>CaseEvaluation:AppointmentChangeRequest.CancelTimeWindow</c>.
    /// </summary>
    public const string ChangeRequestCancelTimeWindow =
        "CaseEvaluation:AppointmentChangeRequest.CancelTimeWindow";

    /// <summary>
    /// Phase 15 (2026-05-04) -- raised when the caller is neither the
    /// appointment creator nor an Edit accessor. Mirrors OLD's intent
    /// per spec line 431; OLD's owner-only check is commented out at
    /// <c>AppointmentChangeRequestDomain.cs:78-81</c>. Localization
    /// key <c>CaseEvaluation:AppointmentChangeRequest.EditAccessRequired</c>.
    /// </summary>
    public const string ChangeRequestEditAccessRequired =
        "CaseEvaluation:AppointmentChangeRequest.EditAccessRequired";

    /// <summary>
    /// Phase 16 (2026-05-04) -- raised by
    /// <c>AppointmentChangeRequestManager.SubmitRescheduleAsync</c>
    /// when the user-picked new slot is not currently in status
    /// <see cref="HealthcareSupport.CaseEvaluation.Enums.BookingStatus.Available"/>.
    /// Mirrors OLD <c>AppointmentChangeRequestDomain.cs:107-110</c>
    /// (<c>AppointmentBookingDateNotAvailable</c>). Localization key
    /// <c>CaseEvaluation:AppointmentChangeRequest.NewSlotNotAvailable</c>.
    /// </summary>
    public const string ChangeRequestNewSlotNotAvailable =
        "CaseEvaluation:AppointmentChangeRequest.NewSlotNotAvailable";

    /// <summary>
    /// 2026-10-15 -- raised when a reschedule proposes the slot the appointment already holds,
    /// either at a staff-filed submit or at the staff "Set date" step. Found on the test server:
    /// "Set date" accepted the appointment's own slot, so both parties were asked to consent to
    /// moving it to where it already was, and agreeing would have closed the case as Rescheduled.
    /// Localization key <c>CaseEvaluation:AppointmentChangeRequest.NewSlotIsCurrentSlot</c>.
    /// </summary>
    public const string ChangeRequestNewSlotIsCurrentSlot =
        "CaseEvaluation:AppointmentChangeRequest.NewSlotIsCurrentSlot";

    /// <summary>
    /// Phase 16 (2026-05-04) -- raised when a reschedule request is
    /// submitted without a new slot id (NewDoctorAvailabilityId is
    /// empty). Mirrors OLD <c>AppointmentChangeRequestDomain.cs:103-106</c>
    /// (<c>ProvideNewAppointmentDateTime</c>). Localization key
    /// <c>CaseEvaluation:AppointmentChangeRequest.NewSlotRequired</c>.
    /// </summary>
    public const string ChangeRequestNewSlotRequired =
        "CaseEvaluation:AppointmentChangeRequest.NewSlotRequired";

    /// <summary>
    /// Phase 16 (2026-05-04) -- raised when a reschedule request is
    /// submitted without a reschedule reason. Mirrors OLD
    /// <c>AppointmentChangeRequestDomain.cs:99-102</c>
    /// (<c>ProvideRescheduleReason</c>). Localization key
    /// <c>CaseEvaluation:AppointmentChangeRequest.RescheduleReasonRequired</c>.
    /// </summary>
    public const string ChangeRequestRescheduleReasonRequired =
        "CaseEvaluation:AppointmentChangeRequest.RescheduleReasonRequired";

    /// <summary>
    /// Phase 17 (2026-05-04) -- raised by the change-request approval
    /// AppService when the request is no longer Pending OR when the
    /// optimistic-concurrency gate fires (two supervisors handling the
    /// same row simultaneously). OLD-verbatim wording: "This change
    /// request has already been processed". Localization key
    /// <c>CaseEvaluation:ChangeRequest.AlreadyHandled</c>.
    /// </summary>
    public const string ChangeRequestAlreadyHandled =
        "CaseEvaluation:ChangeRequest.AlreadyHandled";

    /// <summary>
    /// Phase 17 (2026-05-04) -- raised when the cancellation-approval
    /// outcome is not <c>CancelledNoBill</c> or <c>CancelledLate</c>.
    /// Localization key <c>CaseEvaluation:ChangeRequest.InvalidCancellationOutcome</c>.
    /// </summary>
    public const string ChangeRequestInvalidCancellationOutcome =
        "CaseEvaluation:ChangeRequest.InvalidCancellationOutcome";

    /// <summary>
    /// Phase 17 (2026-05-04) -- raised when the reschedule-approval
    /// outcome is not <c>RescheduledNoBill</c> or <c>RescheduledLate</c>.
    /// Localization key <c>CaseEvaluation:ChangeRequest.InvalidRescheduleOutcome</c>.
    /// </summary>
    public const string ChangeRequestInvalidRescheduleOutcome =
        "CaseEvaluation:ChangeRequest.InvalidRescheduleOutcome";

    /// <summary>
    /// Phase 17 (2026-05-04) -- raised when the supervisor overrides
    /// the user-picked slot during reschedule approval but does not
    /// supply <c>AdminReScheduleReason</c>. Mirrors OLD's UI gate.
    /// Localization key <c>CaseEvaluation:ChangeRequest.AdminReasonRequired</c>.
    /// </summary>
    public const string ChangeRequestAdminReasonRequired =
        "CaseEvaluation:ChangeRequest.AdminReasonRequired";

    /// <summary>
    /// Phase 17 (2026-05-04) -- raised when supervisor rejects a
    /// change request without rejection notes. Mirrors OLD's
    /// <c>CancellationRejectionReason</c> /
    /// <c>ReScheduleRejectionReason</c> required-field gates.
    /// Localization key <c>CaseEvaluation:ChangeRequest.RejectionRequiresNotes</c>.
    /// </summary>
    public const string ChangeRequestRejectionRequiresNotes =
        "CaseEvaluation:ChangeRequest.RejectionRequiresNotes";

    /// <summary>
    /// Phase 8 (2026-05-03) -- raised by
    /// <c>ExternalSignupAppService.RegisterAsync</c> when
    /// <c>ConfirmPassword</c> does not equal <c>Password</c>. Mirrors OLD
    /// <c>UserDomain.cs:88</c> (<c>ValidationFailedCode.ConfirmPasswordValidation</c>).
    /// Localization key <c>CaseEvaluation:Registration.ConfirmPasswordMismatch</c>.
    /// </summary>
    public const string RegistrationConfirmPasswordMismatch =
        "CaseEvaluation:Registration.ConfirmPasswordMismatch";

    /// <summary>
    /// Phase 8 (2026-05-03) -- raised by
    /// <c>ExternalSignupAppService.RegisterAsync</c> when
    /// <c>FirmName</c> is missing for an attorney role
    /// (<c>ApplicantAttorney</c> or <c>DefenseAttorney</c>). Mirrors OLD
    /// <c>UserDomain.cs:272</c> (<c>FirmNameValidation</c>) -- with the
    /// OLD-bug-fix that the check now covers BOTH attorney roles, not
    /// just <c>PatientAttorney</c> twice as in the OLD source.
    /// Localization key <c>CaseEvaluation:Registration.FirmNameRequiredForAttorney</c>.
    /// </summary>
    public const string RegistrationFirmNameRequired =
        "CaseEvaluation:Registration.FirmNameRequiredForAttorney";

    /// <summary>
    /// BUG-012 (2026-05-22) -- raised by
    /// <c>AppointmentsAppService.UpsertApplicantAttorneyForAppointmentAsync</c>
    /// and
    /// <c>AppointmentsAppService.UpsertDefenseAttorneyForAppointmentAsync</c>
    /// when the appointment-view/edit save submits an attorney section
    /// with an empty Firm Name. Companion to
    /// <see cref="RegistrationFirmNameRequired"/> but scoped to the
    /// booking flow rather than account registration -- attorneys on an
    /// appointment must carry the same OLD <c>UserDomain.cs:272</c>
    /// firm-name requirement. Mapped to HTTP 400 in
    /// <c>CaseEvaluationHttpApiHostModule</c> via
    /// <c>AbpExceptionHttpStatusCodeOptions</c>. Carries
    /// <c>WithData("AttorneyRole", "ApplicantAttorney" or "DefenseAttorney")</c>
    /// so the SPA can branch the field-highlight without parsing the
    /// message. Localization key
    /// <c>CaseEvaluation:Appointment.AttorneyFirmNameRequired</c>.
    /// </summary>
    public const string AppointmentAttorneyFirmNameRequired =
        "CaseEvaluation:Appointment.AttorneyFirmNameRequired";

    /// <summary>
    /// 2026-05-13 -- raised by <c>ExternalSignupAppService.RegisterAsync</c>
    /// when the submitted email already maps to an existing
    /// <c>IdentityUser</c>. Replaces the prior throw that echoed the
    /// literal input email back (user-enumeration leak in a
    /// HIPAA-sensitive context). The message resolves to a generic
    /// "if-this-is-new-you-will-get-an-email" string, regardless of
    /// whether the account exists. Mapped to HTTP 400 in
    /// <c>CaseEvaluationHttpApiHostModule</c> via
    /// <c>AbpExceptionHttpStatusCodeOptions</c> -- ABP's default 403 for
    /// <c>BusinessException</c> would be semantically wrong (validation
    /// failure, not authorization). Localization key
    /// <c>CaseEvaluation:Registration.DuplicateEmail</c>.
    /// </summary>
    public const string RegistrationDuplicateEmail =
        "CaseEvaluation:Registration.DuplicateEmail";

    /// <summary>
    /// 2026-07-23 -- raised by <c>ExternalSignupAppService.InviteExternalUserAsync</c>
    /// when the invited email already maps to an existing <c>IdentityUser</c> in the
    /// target office. Blocks issuing a dead-end invitation: the invitee could never
    /// complete registration (<c>RegisterAsync</c> rejects the duplicate at the same
    /// <c>FindByEmailAsync</c> gate), and a pending row would linger misleadingly on
    /// the People / pending-invites surface. Unlike the anonymous self-signup path,
    /// the inviter is an authenticated staff member who chose the email, so the
    /// message is explicit (no account-enumeration concern). Mapped to HTTP 400 via
    /// <c>CaseEvaluationExceptionStatusCodeMappings</c>. Localization key
    /// <c>CaseEvaluation:Invite.EmailAlreadyRegistered</c>.
    /// </summary>
    public const string InviteEmailAlreadyRegistered =
        "CaseEvaluation:Invite.EmailAlreadyRegistered";

    /// <summary>
    /// BUG-025 (2026-05-21) -- raised by
    /// <c>AppointmentDocumentsAppService.EnsureFileSizeWithinLimit</c>
    /// when an upload exceeds <c>MaxFileSizeBytes</c> (10 MB). Carries
    /// <c>WithData("MaxBytes", ...)</c> and
    /// <c>WithData("ActualBytes", ...)</c> so the SPA can render a
    /// friendly "file too large" message with both numbers. Mapped to
    /// HTTP 413 Payload Too Large in
    /// <c>CaseEvaluationHttpApiHostModule</c> via
    /// <c>AbpExceptionHttpStatusCodeOptions</c> -- 413 is the RFC 7231
    /// canonical status for size-exceeded; ABP's default 403 for
    /// <c>BusinessException</c> would be semantically wrong (size, not
    /// authorization, is the issue). Localization key
    /// <c>CaseEvaluation:AppointmentDocument.FileTooLarge</c>.
    /// </summary>
    public const string AppointmentDocumentFileTooLarge =
        "CaseEvaluation:AppointmentDocument.FileTooLarge";

    /// <summary>
    /// BUG-025 follow-up (2026-05-21) -- localized replacement for the
    /// previously-hardcoded <c>"File is empty."</c> string at three
    /// upload sites in <c>AppointmentDocumentsAppService</c>. Raised
    /// when the request supplies a zero-byte stream or
    /// <c>fileSize &lt;= 0</c>. Mapped to HTTP 400 Bad Request --
    /// distinct from <see cref="AppointmentDocumentFileTooLarge"/>
    /// (which is 413) so the SPA can branch the user-facing message
    /// without parsing the body. Localization key
    /// <c>CaseEvaluation:AppointmentDocument.FileEmpty</c>.
    /// </summary>
    public const string AppointmentDocumentFileEmpty =
        "CaseEvaluation:AppointmentDocument.FileEmpty";

    /// <summary>
    /// F-3 (2026-06-08) -- carried by the file-format rejections in
    /// <c>AppointmentDocumentsAppService.EnsureValidFileFormat</c>
    /// (disallowed extension, or a file whose bytes are not the type its
    /// extension claims -- see <c>UploadFileTypes</c> for what is accepted). Previously these threw an uncoded
    /// <c>UserFriendlyException</c>, which ABP maps to HTTP 403 by default;
    /// a wrong file type is a client-input validation failure, so it is
    /// mapped to HTTP 400 Bad Request in <c>CaseEvaluationHttpApiHostModule</c>
    /// via <c>MapAppointmentDocumentErrorCodes</c>. The user-facing message
    /// is preserved by keeping the throw a <c>UserFriendlyException</c> and
    /// attaching this code (ABP maps by code before falling back to type).
    /// </summary>
    public const string AppointmentDocumentInvalidFileFormat =
        "CaseEvaluation:AppointmentDocument.InvalidFileFormat";

    /// <summary>
    /// 2026-05-15 -- raised by <c>DoctorsAppService.CreateAsync</c>
    /// when a non-deleted <c>Doctor</c> row already exists for the
    /// caller's tenant. Codifies the one-doctor-per-tenant invariant
    /// (<c>docs/parity/wave-1-parity/_parity-flags.md</c>
    /// PARITY-FLAG-NEW-006). Operators should use the tenant
    /// provisioning flow (<c>DoctorTenantAppService.CreateAsync</c>)
    /// for net-new doctors; the standard CRUD CreateAsync is reserved
    /// for legacy data fixes that should never re-create a duplicate.
    /// Mapped to HTTP 400 Bad Request in
    /// <c>CaseEvaluationHttpApiHostModule</c> (ABP's default 403 for
    /// <c>BusinessException</c> would make the SPA treat it as a
    /// permission failure). Localization key
    /// <c>CaseEvaluation:Doctor.OnePerTenantViolated</c>.
    /// </summary>
    public const string DoctorOnePerTenantViolated =
        "CaseEvaluation:Doctor.OnePerTenantViolated";

    /// <summary>
    /// 2026-05-15 -- raised by <c>DoctorsAppService.DeleteAsync</c>
    /// when the tenant still has downstream rows that depend on the
    /// doctor (<c>DoctorAvailability</c>, <c>Appointment</c>, or an
    /// active <c>DoctorPreferredLocation</c>). Forces the operator to
    /// drain the schedule and reassign or cancel dependents before
    /// removing the Doctor profile. Carries <c>entity</c> + <c>count</c>
    /// via <c>WithData</c> so the SPA can render which bucket is
    /// non-empty. Mapped to HTTP 400 Bad Request. Localization key
    /// <c>CaseEvaluation:Doctor.CannotDeleteWithDependents</c>.
    /// </summary>
    public const string DoctorCannotDeleteWithDependents =
        "CaseEvaluation:Doctor.CannotDeleteWithDependents";

    /// <summary>
    /// 2026-05-15 -- raised by
    /// <c>AppointmentsAppService.ValidateDoctorAvailabilityForBooking</c>
    /// when the slot's active-appointment count has reached or exceeded
    /// its <c>Capacity</c>. Carries <c>capacity</c> + <c>activeCount</c>
    /// via <c>WithData</c>. Mapped to HTTP 400 Bad Request. Localization
    /// key <c>CaseEvaluation:Appointment.BookingSlotFull</c>.
    /// </summary>
    public const string AppointmentBookingSlotFull =
        "CaseEvaluation:Appointment.BookingSlotFull";

    /// <summary>
    /// 2026-05-15 -- raised by
    /// <c>AppointmentsAppService.ValidateDoctorAvailabilityForBooking</c>
    /// when the slot's <c>BookingStatusId</c> is <c>Reserved</c>
    /// (manually closed by the doctor's-admin -- never bookable
    /// regardless of capacity). Mapped to HTTP 400 Bad Request.
    /// 2026-10-30: also raised when staff have set the slot's capacity to 0
    /// (closed to new requests from the capacity editor).
    /// Localization key <c>CaseEvaluation:Appointment.BookingSlotClosed</c>.
    /// </summary>
    public const string AppointmentBookingSlotClosed =
        "CaseEvaluation:Appointment.BookingSlotClosed";

    /// <summary>
    /// 2026-05-15 -- raised by
    /// <c>AppointmentsAppService.ValidateDoctorAvailabilityForBooking</c>
    /// when the slot's <c>AppointmentTypes</c> set is non-empty and the
    /// requested <c>AppointmentTypeId</c> is not in it. Empty set means
    /// "any type accepted" and never raises this. Carries <c>requested</c>
    /// + <c>permitted</c> ids via <c>WithData</c>. Mapped to HTTP 400
    /// Bad Request. Localization key
    /// <c>CaseEvaluation:Appointment.BookingSlotTypeMismatch</c>.
    /// </summary>
    public const string AppointmentBookingSlotTypeMismatch =
        "CaseEvaluation:Appointment.BookingSlotTypeMismatch";

    /// <summary>
    /// G-03-01 (2026-06-03) -- raised by
    /// <c>AppointmentDocumentTypeManager.UpdateAsync / DeleteAsync</c> when
    /// the targeted row is a reserved <c>IsSystem</c> category (e.g. the
    /// seeded "Generated Packet" tag auto-applied to generated documents).
    /// System rows are not editable or deletable by admins; the picker hides
    /// them. Mapped to HTTP 400 Bad Request in
    /// <c>CaseEvaluationHttpApiHostModule</c> (ABP's default 403 for
    /// <c>BusinessException</c> would make the SPA treat it as a permission
    /// failure rather than the input-validation failure it is). Localization
    /// key <c>CaseEvaluation:AppointmentDocumentType.SystemReadOnly</c>.
    /// </summary>
    public const string AppointmentDocumentTypeSystemReadOnly =
        "CaseEvaluation:AppointmentDocumentType.SystemReadOnly";

    /// <summary>
    /// G-03-01 (2026-06-03) -- raised by
    /// <c>AppointmentDocumentTypeManager.CreateAsync / UpdateAsync</c> when
    /// another active row already uses the same name for the same
    /// <c>AppointmentTypeId</c> scope (case-insensitive). Restores the name
    /// uniqueness the legacy CRUD never enforced. Mapped to HTTP 400 Bad
    /// Request in <c>CaseEvaluationHttpApiHostModule</c>. Localization key
    /// <c>CaseEvaluation:AppointmentDocumentType.NameAlreadyExists</c>.
    /// </summary>
    public const string AppointmentDocumentTypeNameAlreadyExists =
        "CaseEvaluation:AppointmentDocumentType.NameAlreadyExists";

    /// <summary>
    /// G-03-03 (PR2, 2026-06-04) -- raised by
    /// <c>AppointmentDocumentTypeManager.DeleteAsync</c> when the targeted
    /// category is still referenced by at least one <c>AppointmentDocument</c>
    /// (via <c>AppointmentDocumentTypeId</c>). Forces staff to retire the
    /// category (set inactive) rather than delete it out from under existing
    /// documents, preserving the type label on historical rows. Mapped to
    /// HTTP 409 Conflict in <c>CaseEvaluationHttpApiHostModule</c> (the request
    /// is well-formed and authorized; it conflicts with current state).
    /// Localization key <c>CaseEvaluation:AppointmentDocumentType.InUse</c>.
    /// </summary>
    public const string AppointmentDocumentTypeInUse =
        "CaseEvaluation:AppointmentDocumentType.InUse";
    /// AF4 (2026-06-04) -- raised by <c>AppointmentManager.CreateAsync /
    /// UpdateAsync</c> when the appointment type is the seeded PQME type
    /// (<c>CaseEvaluationSeedIds.AppointmentTypes.PanelQme</c>) but no Panel
    /// Number was supplied. Only a PQME carries a state-issued panel number,
    /// so it is required for that type. The Angular booking + view/edit forms
    /// attach a conditional <c>Validators.required</c> for immediate feedback;
    /// this domain check is the authoritative guard. Mapped to HTTP 400 in
    /// <c>CaseEvaluationHttpApiHostModule</c>. Localization key
    /// <c>CaseEvaluation:Appointment.PanelNumberRequiredForPqme</c>.
    /// </summary>
    public const string AppointmentPanelNumberRequiredForPqme =
        "CaseEvaluation:Appointment.PanelNumberRequiredForPqme";

    /// <summary>
    /// AF3 (2026-06-04) -- raised by <c>AppointmentManager.CreateAsync /
    /// UpdateAsync</c> when a Panel Number is supplied for any non-PQME type
    /// (AME / IME). Only PQME appointments get a state-issued panel number, so
    /// a value on an AME/IME means the wrong type was chosen or the number was
    /// fabricated -- the submission is rejected rather than normalized. The
    /// Angular forms disable + clear the field for non-PQME so legitimate
    /// submissions never carry one; this is the defense-in-depth backstop for a
    /// tampered/bypassed client (closes the OBS-24 UI-only-enforcement gap for
    /// this field). Mapped to HTTP 400 in <c>CaseEvaluationHttpApiHostModule</c>.
    /// Localization key <c>CaseEvaluation:Appointment.PanelNumberNotAllowedForType</c>.
    /// </summary>
    public const string AppointmentPanelNumberNotAllowedForType =
        "CaseEvaluation:Appointment.PanelNumberNotAllowedForType";

    /// <summary>
    /// IP4 (2026-06-05) -- raised by <c>LocationManager.CreateAsync / UpdateAsync</c> when
    /// another (non-deleted) Location already carries the same Name (case-insensitive; the
    /// update path excludes the row being edited). <c>Location</c> IS <c>IMultiTenant</c>, so
    /// the uniqueness check is per office, not global -- two offices may each have a location
    /// of the same name. (This line previously said host-scoped and global.) Mapped to HTTP 400 in
    /// <c>CaseEvaluationHttpApiHostModule</c> (ABP's default 403 would read as a permission
    /// failure). Carries <c>WithData("name", name)</c>. Localization key
    /// <c>CaseEvaluation:Location.DuplicateName</c>.
    /// </summary>
    public const string LocationDuplicateName =
        "CaseEvaluation:Location.DuplicateName";

    /// <summary>
    /// #11 (task_59b8c23a) -- raised by <c>LocationManager.CreateAsync / UpdateAsync</c> when
    /// another Location in the office already carries the same (non-empty) Facility ID -- the
    /// clinic's external unique identifier (CalMed / Case Tracker). Mapped to HTTP 400. Carries
    /// <c>WithData("facilityId", facilityId)</c>. Localization key <c>CaseEvaluation:Location.DuplicateFacilityId</c>.
    /// </summary>
    public const string LocationDuplicateFacilityId =
        "CaseEvaluation:Location.DuplicateFacilityId";

    /// <summary>
    /// IP4 (2026-06-05) -- raised by <c>LocationManager.CreateAsync / UpdateAsync</c> when the
    /// supplied ParkingFee is negative. Defense-in-depth behind the DTO <c>[Range]</c> + the
    /// Angular <c>Validators.min(0)</c> mirror. Mapped to HTTP 400. Localization key
    /// <c>CaseEvaluation:Location.ParkingFeeNegative</c>.
    /// </summary>
    public const string LocationParkingFeeNegative =
        "CaseEvaluation:Location.ParkingFeeNegative";

    /// <summary>
    /// IP4 (2026-06-05) -- raised by <c>LocationManager.CreateAsync / UpdateAsync</c> when a
    /// non-blank ZipCode does not match US 5-digit or ZIP+4 format. Defense-in-depth behind the
    /// DTO <c>[RegularExpression]</c> + the Angular <c>Validators.pattern</c> mirror. Mapped to
    /// HTTP 400. Localization key <c>CaseEvaluation:Location.ZipCodeInvalid</c>.
    /// </summary>
    public const string LocationZipCodeInvalid =
        "CaseEvaluation:Location.ZipCodeInvalid";

    /// <summary>
    /// IP4 (2026-06-05) -- raised by <c>LocationManager.EnsureCanDeleteAsync</c> (invoked from
    /// every <c>LocationsAppService</c> delete path) when the Location is still referenced by an
    /// Appointment or DoctorAvailability slot. The reference count disables the IMultiTenant
    /// filter so a cross-tenant reference still blocks deletion of the host-scoped Location.
    /// Carries <c>WithData("entity", ...)</c> + <c>WithData("count", ...)</c> for a friendly
    /// message. Mapped to HTTP 400. Localization key <c>CaseEvaluation:Location.InUse</c>.
    /// </summary>
    public const string LocationInUse =
        "CaseEvaluation:Location.InUse";

    /// <summary>
    /// I15/I16 (2026-06-08) -- raised by <c>AppointmentManager.ApplyTransitionAsync</c>
    /// on the Approve trigger when a PQME appointment has no document tagged as the
    /// panel strike list (<c>IsPanelStrikeList</c>). A PQME can be booked without it
    /// (uploaded later) but cannot be approved until the strike list is on file.
    /// Mapped to HTTP 409 Conflict in <c>CaseEvaluationHttpApiHostModule</c>, like the
    /// injury-detail and claim-examiner approval gates. Localization key
    /// <c>CaseEvaluation:Appointment.ApprovalRequiresPanelStrikeList</c>.
    /// </summary>
    public const string AppointmentApprovalRequiresPanelStrikeList =
        "CaseEvaluation:Appointment.ApprovalRequiresPanelStrikeList";

    /// <summary>
    /// Group D (2026-06-09) -- raised by the change-request approval AppService
    /// gate when the opposing side has not granted consent (ConsentStatus is not
    /// Approved). Blocks the Staff Supervisor finalize until the other side
    /// agrees. Localization key <c>CaseEvaluation:ChangeRequest.ConsentNotGranted</c>.
    /// </summary>
    public const string ChangeRequestConsentNotGranted =
        "CaseEvaluation:ChangeRequest.ConsentNotGranted";

    /// <summary>
    /// Group D (2026-06-09) -- raised by <c>ChangeRequestConsentManager</c> when
    /// the supplied consent token does not hash to any change request. Generic
    /// terminal so a tampered link does not leak token validity. Localization
    /// key <c>CaseEvaluation:ChangeRequest.ConsentTokenInvalid</c>.
    /// </summary>
    public const string ChangeRequestConsentTokenInvalid =
        "CaseEvaluation:ChangeRequest.ConsentTokenInvalid";

    /// <summary>
    /// Group D (2026-06-09) -- raised when a consent decision is submitted for a
    /// request whose ConsentStatus is no longer Pending (double-click / replay).
    /// The public landing page renders the existing decision instead of erroring.
    /// Localization key <c>CaseEvaluation:ChangeRequest.ConsentAlreadyResponded</c>.
    /// </summary>
    public const string ChangeRequestConsentAlreadyResponded =
        "CaseEvaluation:ChangeRequest.ConsentAlreadyResponded";

    /// <summary>
    /// Group D (2026-06-09) -- raised when the consent token has passed its
    /// 7-day expiry. The request defaults to a No (Expired) and staff are
    /// notified. Localization key <c>CaseEvaluation:ChangeRequest.ConsentExpired</c>.
    /// </summary>
    public const string ChangeRequestConsentExpired =
        "CaseEvaluation:ChangeRequest.ConsentExpired";

    /// <summary>
    /// 2026-10-10 -- raised when a signed-in party answers a change request from inside the
    /// portal that is not (or no longer) waiting for THEIR answer: someone else's side, an
    /// appointment they cannot see, one already answered, or one already decided. One code for
    /// all of them so the response cannot tell a caller which requests exist.
    /// Localization key <c>CaseEvaluation:ChangeRequest.ConsentNotAvailable</c>.
    /// </summary>
    public const string ChangeRequestConsentNotAvailable =
        "CaseEvaluation:ChangeRequest.ConsentNotAvailable";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>AppointmentTypeManager.UpdateAsync / DeleteAsync</c> when the targeted
    /// row is a reserved <c>IsSystem</c> appointment type. System rows are not
    /// editable or deletable by admins; mirrors the AppointmentDocumentType
    /// system-lock pattern. Localization key
    /// <c>CaseEvaluation:AppointmentType.SystemReadOnly</c>.
    /// </summary>
    public const string AppointmentTypeSystemReadOnly =
        "CaseEvaluation:AppointmentType.SystemReadOnly";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>AppointmentTypeManager.DeleteAsync</c> when the type is still
    /// referenced by at least one <c>Appointment</c> (via
    /// <c>Appointment.AppointmentTypeId</c>). Retire it rather than delete it
    /// out from under existing appointments. Localization key
    /// <c>CaseEvaluation:AppointmentType.InUse</c>.
    /// </summary>
    public const string AppointmentTypeInUse =
        "CaseEvaluation:AppointmentType.InUse";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>AppointmentStatusManager.UpdateAsync / DeleteAsync</c> when the
    /// targeted row is a reserved <c>IsSystem</c> appointment status. The five
    /// canonical statuses are system rows and are not editable or deletable by
    /// admins. Localization key <c>CaseEvaluation:AppointmentStatus.SystemReadOnly</c>.
    /// </summary>
    public const string AppointmentStatusSystemReadOnly =
        "CaseEvaluation:AppointmentStatus.SystemReadOnly";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>AppointmentLanguageManager.UpdateAsync / DeleteAsync</c> when the
    /// targeted row is a reserved <c>IsSystem</c> language (e.g. seeded
    /// "English"). Localization key <c>CaseEvaluation:AppointmentLanguage.SystemReadOnly</c>.
    /// </summary>
    public const string AppointmentLanguageSystemReadOnly =
        "CaseEvaluation:AppointmentLanguage.SystemReadOnly";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>AppointmentLanguageManager.DeleteAsync</c> when the language is still
    /// referenced by at least one <c>Patient</c> (via
    /// <c>Patient.AppointmentLanguageId</c>). Localization key
    /// <c>CaseEvaluation:AppointmentLanguage.InUse</c>.
    /// </summary>
    public const string AppointmentLanguageInUse =
        "CaseEvaluation:AppointmentLanguage.InUse";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>StateManager.UpdateAsync / DeleteAsync</c> when the targeted row is a
    /// reserved <c>IsSystem</c> state (e.g. seeded "California"). Localization
    /// key <c>CaseEvaluation:State.SystemReadOnly</c>.
    /// </summary>
    public const string StateSystemReadOnly =
        "CaseEvaluation:State.SystemReadOnly";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>StateManager.DeleteAsync</c> when the state is still referenced by any
    /// of Location / WcabOffice / Patient / ApplicantAttorney / DefenseAttorney
    /// / ClaimExaminer (via their <c>StateId</c>). Localization key
    /// <c>CaseEvaluation:State.InUse</c>.
    /// </summary>
    public const string StateInUse =
        "CaseEvaluation:State.InUse";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>PatientsAppService.DeleteAsync</c> when the patient is still
    /// referenced by at least one <c>Appointment</c> (via
    /// <c>Appointment.PatientId</c>). Localization key <c>CaseEvaluation:Patient.InUse</c>.
    /// </summary>
    public const string PatientInUse =
        "CaseEvaluation:Patient.InUse";

    /// <summary>
    /// Raised by <c>PatientManager.CreateAsync</c> when no owning practice was supplied. A
    /// patient with no practice is invisible to every tenant-scoped read -- including the
    /// duplicate search -- so the row cannot be seen or repaired from the UI.
    /// </summary>
    public const string PatientTenantRequired =
        "CaseEvaluation:Patient.TenantRequired";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>ApplicantAttorneysAppService.DeleteAsync</c> when the applicant
    /// attorney is still referenced by at least one
    /// <c>AppointmentApplicantAttorney</c> (via
    /// <c>AppointmentApplicantAttorney.ApplicantAttorneyId</c>). Localization
    /// key <c>CaseEvaluation:ApplicantAttorney.InUse</c>.
    /// </summary>
    public const string ApplicantAttorneyInUse =
        "CaseEvaluation:ApplicantAttorney.InUse";

    /// <summary>
    /// Prompt 15 / item 32 (2026-06-15) -- raised by
    /// <c>DefenseAttorneysAppService.DeleteAsync</c> when the defense attorney
    /// is still referenced by at least one <c>AppointmentDefenseAttorney</c>
    /// (via <c>AppointmentDefenseAttorney.DefenseAttorneyId</c>). Localization
    /// key <c>CaseEvaluation:DefenseAttorney.InUse</c>.
    /// </summary>
    public const string DefenseAttorneyInUse =
        "CaseEvaluation:DefenseAttorney.InUse";

    /// <summary>
    /// Item B (2026-08-21) -- raised by <c>AppointmentsAppService.SubmitAsync</c> when the request
    /// carries neither <c>PatientId</c> nor <c>Patient</c>. The submit path resolves the patient
    /// itself, so one of the two is required and the caller cannot be defaulted safely: guessing a
    /// patient is how an appointment ends up attached to the wrong person.
    /// </summary>
    public const string AppointmentSubmitPatientRequired =
        "CaseEvaluation:AppointmentSubmit.PatientRequired";

    /// <summary>
    /// Item B (2026-08-21) -- raised by <c>AppointmentsAppService.SubmitAsync</c> when a write
    /// inside the submit transaction fails for a reason that carries no error code of its own. The
    /// transaction is rolled back, so nothing was saved; this code exists so the booker is told
    /// that plainly instead of seeing ABP's generic dialog. A failure that DOES carry its own code
    /// (a taken slot, a duplicate party email) propagates unwrapped, because the specific reason is
    /// more useful to both the booker and the client than a generic one.
    /// </summary>
    public const string AppointmentSubmitFailed =
        "CaseEvaluation:AppointmentSubmit.Failed";

    /// <summary>
    /// Item B PR2 (2026-08-22) -- raised when the <c>PatientUpdate</c> carried by a submit has a
    /// stale <c>ConcurrencyStamp</c>, meaning the patient record changed after the wizard loaded it.
    ///
    /// <para>Distinct from <see cref="AppointmentSubmitFailed"/> on purpose. "Nothing was saved, try
    /// again" is the right advice for a transient failure but the wrong advice here: retrying with
    /// the same stale stamp fails identically. The booker has to reload so they can see the other
    /// edit before deciding, which is the whole point of having a stamp rather than last-write-wins.
    /// </para>
    /// </summary>
    public const string AppointmentSubmitPatientUpdateConflict =
        "CaseEvaluation:AppointmentSubmit.PatientUpdateConflict";

    /// <summary>
    /// Item B PR2 (2026-08-22) -- raised when a submit names a booking mode other than
    /// <c>Create</c> but carries no source confirmation number.
    ///
    /// <para>Refused rather than silently downgraded to a plain booking. A reval, re-submit or
    /// re-book that quietly became a first evaluation would lose its link to the source appointment,
    /// and <c>EvaluationKind</c> is what the Case Tracker labels a case folder from -- so the damage
    /// would show up downstream, in their data, long after the booking looked fine here.</para>
    /// </summary>
    public const string AppointmentSubmitSourceRequired =
        "CaseEvaluation:AppointmentSubmit.SourceRequired";

    /// <summary>
    /// Item D (2026-08-22) -- too many password-reset requests for one email address.
    ///
    /// <para>Coded rather than silent, which departs from this flow's usual anti-enumeration silence,
    /// and deliberately so: the throttle partitions on the SUBMITTED address, so a requester learns
    /// only their own request rate and nothing about whether an account exists. With reset now the
    /// primary way back in from a lockout, silence there would strand a locked-out user staring at a
    /// success message while nothing arrived.</para>
    ///
    /// <para>Carries <c>retryAfterSeconds</c> so the page can say how long to wait, and is mapped to
    /// HTTP 429 for the API surface.</para>
    /// </summary>
    public const string PasswordResetThrottled =
        "CaseEvaluation:Account.PasswordResetThrottled";

    /// <summary>
    /// B12 -- an operator creating an office typed an admin password that is one this product
    /// publishes, so it is refused rather than accepted.
    ///
    /// <para>Coded rather than silently replaced with a generated one: the operator is about to hand
    /// that password to the office, so a silent substitution would leave them handing over a
    /// password the account does not have. They need to be told to choose another.</para>
    /// </summary>
    public const string AdminPasswordIsAKnownDefault =
        "CaseEvaluation:AdminPassword.IsAKnownDefault";

    /// <summary>
    /// An office's database is fixed when the office is created: its row stores only the database
    /// name, and the server and login come from configuration. So the SaaS screens' connection-string
    /// editor (and a create request that carries connection strings) is refused rather than accepted
    /// and ignored, and rather than pointing an office at some other database.
    /// </summary>
    public const string OfficeDatabaseSettingIsFixed =
        "CaseEvaluation:Office.DatabaseSettingIsFixed";

    /// <summary>
    /// Raised by <c>UserExtendedAppService</c> when a caller who is not IT Admin or admin tries to
    /// change a privileged account, change roles outside the staff roles, or change their own roles.
    /// </summary>
    public const string PrivilegedUserChangeNotAllowed =
        "CaseEvaluation:UserManagement.PrivilegedChangeNotAllowed";

    /// <summary>
    /// 2026-11-13 -- <c>ExternalLoginsAppService</c>: the target is not an outside user (it holds a staff or
    /// administrator role, holds no role, or is a host operator's shadow login). Localization key
    /// <c>CaseEvaluation:ExternalLogin.NotAnOutsideUser</c>. 400.
    /// </summary>
    public const string ExternalLoginNotAnOutsideUser =
        "CaseEvaluation:ExternalLogin.NotAnOutsideUser";

    /// <summary>The caller tried to switch off their own login. Localization key <c>CaseEvaluation:ExternalLogin.CannotChangeSelf</c>. 400.</summary>
    public const string ExternalLoginCannotChangeSelf =
        "CaseEvaluation:ExternalLogin.CannotChangeSelf";

    /// <summary>The call came from the staff site (no office). Localization key <c>CaseEvaluation:ExternalLogin.OfficeOnly</c>. 400.</summary>
    public const string ExternalLoginOfficeOnly =
        "CaseEvaluation:ExternalLogin.OfficeOnly";

    /// <summary>
    /// 2026-10-23 -- importing users from a file is switched off (the permission is disabled in
    /// <c>CaseEvaluationPermissionDefinitionProvider.DisableUserImport</c>). Raised by the import overrides in
    /// <c>UserExtendedAppService</c>, which a caller reaches only if that permission is ever enabled again.
    /// </summary>
    public const string UserImportDisabled =
        "CaseEvaluation:UserManagement.UserImportDisabled";

    /// <summary>
    /// 2026-10-26 (Levon) -- a person has exactly one role. Raised by <c>UserExtendedAppService</c> when a
    /// create, an edit or a role update names none or more than one, for every caller. Mapped to HTTP 400.
    /// </summary>
    public const string OneRolePerPerson =
        "CaseEvaluation:UserManagement.OneRolePerPerson";

    /// <summary>
    /// 2026-10-26 -- Staff Management's "Change role" switches a person between Intake Staff and Staff
    /// Supervisor only: never an IT Admin or administrator, never the caller's own account, and never to
    /// any other role. Mapped to HTTP 400. 2026-10-27: the System owner and IT Admins may also move
    /// someone to or from IT Admin there; for anyone else that is still refused with this code.
    /// </summary>
    public const string InternalUserRoleChangeNotAllowed =
        "CaseEvaluation:InternalUser.RoleChangeNotAllowed";

    /// <summary>
    /// 2026-10-27 -- on the staff site, a staff member's role is changed in ONE place: Staff Management's
    /// "Change role", which also takes the person off their old offices and locks their office logins. The
    /// identity Users screen's Edit, from host scope, refuses a role change (it would do neither). Resending
    /// the roles a person already holds, as the switch-off toggle does, is not a change. Inside an office,
    /// the office admin still changes office users' roles there. Mapped to HTTP 400.
    /// </summary>
    public const string StaffRoleChangeUseStaffManagement =
        "CaseEvaluation:UserManagement.UseChangeRole";

    /// <summary>
    /// 2026-10-27 -- Staff Assignments refuses to assign a switched-off Intake operator to an office: it would
    /// provision an active office login that receives that office's staff mail. Mapped to HTTP 400.
    /// </summary>
    public const string IntakeAssignmentOperatorInactive =
        "CaseEvaluation:IntakeAssignment.OperatorInactive";

    /// <summary>
    /// B11 -- the malware scan found a signature in an uploaded file, so it was refused and nothing
    /// was stored. Mapped to HTTP 422.
    ///
    /// <para>The message is neutral on purpose (decision D4): naming the detection would tell an
    /// uploader which signature fired. The signature goes to the log only.</para>
    /// </summary>
    public const string UploadRefused =
        "CaseEvaluation:Upload.Refused";

    /// <summary>
    /// B11 -- the malware scanner could not give a verdict (down, slow, or an unrecognised answer),
    /// so the upload was refused rather than stored unscanned. Mapped to HTTP 503: the file may be
    /// fine and the same upload can succeed once the scanner is back.
    /// </summary>
    public const string UploadScanUnavailable =
        "CaseEvaluation:Upload.ScanUnavailable";

    /// <summary>
    /// 2026-11-06 -- too many re-evaluation lookups by confirmation number and patient date of
    /// birth from one account or one address in the last hour. The lookup hands a non-party the
    /// whole earlier case, so the number of guesses is capped; mapped to HTTP 429.
    /// </summary>
    public const string ReEvaluationLookupThrottled =
        "CaseEvaluation:Appointment.ReEvaluationLookupThrottled";

    /// <summary>
    /// 2026-11-13 -- a party email typed into a booking, party edit, Authorized User add or invite is a
    /// placeholder (unknown@..., na@..., xxx@...). Localization key
    /// <c>CaseEvaluation:Appointment.PlaceholderEmail</c>. 400.
    /// </summary>
    public const string AppointmentPlaceholderEmail =
        "CaseEvaluation:Appointment.PlaceholderEmail";

    /// <summary>
    /// 2026-11-13 -- the claim examiner email was left blank, which is allowed only for a law-office booker
    /// who has also given the other side's attorney email. Localization key
    /// <c>CaseEvaluation:Appointment.ClaimExaminerEmailRequired</c>. 400.
    /// </summary>
    public const string AppointmentClaimExaminerEmailRequired =
        "CaseEvaluation:Appointment.ClaimExaminerEmailRequired";

    /// <summary>
    /// 2026-11-13 -- the patient already has an ACTIVE request for the same exam type at the same date and
    /// time. Localization key <c>CaseEvaluation:Appointment.DuplicateBooking</c> ({ConfirmationNumber} = the existing
    /// confirmation number). 400.
    /// </summary>
    public const string AppointmentDuplicateBooking =
        "CaseEvaluation:Appointment.DuplicateBooking";

    // ---- Chunked, resumable uploads (release 2 of the large-uploads work). The localization key of each
    // ---- carries the same name as the code; every message is plain English for the uploader.

    /// <summary>The practice has not turned large uploads on. A new upload session is refused; 400.</summary>
    public const string UploadsLargeFilesNotEnabled =
        "CaseEvaluation:Uploads.LargeFilesNotEnabled";

    /// <summary>The declared file size is over the 2 GB ceiling. 413.</summary>
    public const string UploadsFileTooLarge =
        "CaseEvaluation:Uploads.FileTooLarge";

    /// <summary>The file is over the largest size this practice accepts ({MaxMegabytes} MB). 400.</summary>
    public const string UploadsOfficeLimitExceeded =
        "CaseEvaluation:Uploads.OfficeLimitExceeded";

    /// <summary>The per-office size setting was given a value outside 11..2048. 400.</summary>
    public const string UploadsMaxMegabytesInvalid =
        "CaseEvaluation:Uploads.MaxMegabytesInvalid";

    /// <summary>No such upload session for this caller (unknown id, or someone else's). 404.</summary>
    public const string UploadsSessionNotFound =
        "CaseEvaluation:Uploads.SessionNotFound";

    /// <summary>The session is finished, cancelled or expired. 400.</summary>
    public const string UploadsSessionNotOpen =
        "CaseEvaluation:Uploads.SessionNotOpen";

    /// <summary>A chunk with a bad index or the wrong length. 400.</summary>
    public const string UploadsChunkInvalid =
        "CaseEvaluation:Uploads.ChunkInvalid";

    /// <summary>Complete was asked for before every chunk arrived. 400.</summary>
    public const string UploadsIncomplete =
        "CaseEvaluation:Uploads.Incomplete";

    /// <summary>The assembled file is not the size the session declared. 400.</summary>
    public const string UploadsSizeMismatch =
        "CaseEvaluation:Uploads.SizeMismatch";

    /// <summary>A chunk is still arriving, or the upload is already being finished. 409; retry in a moment.</summary>
    public const string UploadsChunkStillArriving =
        "CaseEvaluation:Uploads.ChunkStillArriving";

    // Back-pressure: all 429 with Retry-After, so the SPA waits and retries by itself.

    public const string UploadsTooManyOpenForUser =
        "CaseEvaluation:Uploads.TooManyOpenForUser";

    public const string UploadsTooManyOpenForOffice =
        "CaseEvaluation:Uploads.TooManyOpenForOffice";

    public const string UploadsTooManyOpenForLink =
        "CaseEvaluation:Uploads.TooManyOpenForLink";

    public const string UploadsTooManyOpenForAddress =
        "CaseEvaluation:Uploads.TooManyOpenForAddress";

    public const string UploadsStagingQuotaReached =
        "CaseEvaluation:Uploads.StagingQuotaReached";

    public const string UploadsDiskSpaceLow =
        "CaseEvaluation:Uploads.DiskSpaceLow";
}
