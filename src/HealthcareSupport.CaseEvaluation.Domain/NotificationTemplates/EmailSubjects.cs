using System.Collections.Generic;

namespace HealthcareSupport.CaseEvaluation.NotificationTemplates;

/// <summary>
/// OLD-verbatim email subjects for the demo-critical lifecycle codes.
/// Subjects are short one-liners so a const-string map is the right
/// shape (versus the multi-line HTML bodies, which live as embedded
/// .html resources -- see <see cref="EmailBodyResources"/>).
///
/// <para>The bracketed patient-details prefix that OLD constructs at
/// <c>AppointmentDocumentDomain.cs</c>:921
/// (<c>"(" + patientName + injuryDetails + ")"</c>) is expressed via the
/// <c>##EmailSubjectIdentity##</c> token so the dispatcher can do the
/// same substitution as OLD without us encoding the bracket-and-dash
/// concatenation logic per-template.</para>
///
/// <para><b>Bug-fix from OLD:</b> the registration subject in OLD reads
/// <c>"Your have registered successfully"</c> (sic). Corrected here to
/// <c>"You have registered successfully"</c> per CLAUDE.md
/// "Clear bug -- fix it" rule.</para>
/// </summary>
internal static class EmailSubjects
{
    /// <summary>
    /// OLD <c>UserDomain.cs</c>:321. Typo "Your" -> "You" fixed.
    /// </summary>
    public const string UserRegistered =
        "Appointment Portal - Registration Successful";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:926.</summary>
    public const string PatientAppointmentPending =
        "Appointment Portal - ##EmailSubjectIdentity## - Your appointment request has been Pending.";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:940.</summary>
    public const string PatientAppointmentApproveReject =
        "Appointment Portal - ##EmailSubjectIdentity## - Approve or Reject New Appointment Request";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:957.</summary>
    public const string PatientAppointmentApprovedInternal =
        "Appointment Portal - ##EmailSubjectIdentity## - Your appointment request has been approved successfully.";

    /// <summary>
    /// OLD <c>AppointmentDomain.cs</c>:970. Same string as the Internal-side
    /// variant -- OLD uses identical subject for both branches.
    /// </summary>
    public const string PatientAppointmentApprovedExt =
        "Appointment Portal - ##EmailSubjectIdentity## - Your appointment request has been approved successfully.";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:985.</summary>
    public const string PatientAppointmentRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Your appointment request has been rejected by our clinic staff.";

    /// <summary>
    /// OLD <c>UserAuthenticationDomain.cs</c>:209.
    /// Phase 1.B (Category 1, 2026-05-08): wired through
    /// <c>CaseEvaluationAccountEmailer.SendPasswordResetLinkAsync</c>.
    /// </summary>
    public const string ResetPassword =
        "Appointment Portal - Reset Password";

    /// <summary>
    /// OLD <c>UserDomain.cs</c>:337 / <c>UserAuthenticationDomain.cs</c>:313.
    /// Phase 1.C (Category 1, 2026-05-08): security-receipt confirmation
    /// fired after a successful password change (in-app or post-reset).
    /// </summary>
    public const string PasswordChange =
        "Appointment portal - Password Successfully Changed";

    /// <summary>
    /// OLD <c>UserQueryDomain.cs</c>:88 -- "Patient Appointment Portal - "
    /// + bracketed patient identity + " - User query". NEW brand prefix
    /// shortened to "Appointment Portal" per the lifecycle-email convention.
    /// The identity is empty for general (no-confirmation-number) queries
    /// routed to the IT-Admin pool.
    /// </summary>
    public const string UserQuery =
        "Appointment Portal - User query##UserQuerySubjectIdentity##";

    // ----------------------------------------------------------------------
    // Phase 2.A (Category 2, 2026-05-08): per-recipient "Appointment Requested"
    // subjects. Replaces OLD's PatientAppointmentPending subject for the
    // stakeholder fan-out path. Adrian directive 2026-05-08 (rename Pending
    // -> Requested). NO bracketed identity prefix here -- the per-recipient
    // template handler builds a tighter subject using just the confirmation
    // number for cleaner inboxes.
    // ----------------------------------------------------------------------

    // ----------------------------------------------------------------------
    // Phase 2.C (Category 2, 2026-05-08): four deferred status-change
    // subjects. Match the simplified-HTML pattern (no bracketed identity
    // prefix; subject keys reference ##AppointmentRequestConfirmationNumber##).
    // ----------------------------------------------------------------------

    /// <summary>OLD <c>AppointmentDomain.cs</c>:993. Decision 4 fixes the OLD bug surfacing rejection notes on a check-in event.</summary>
    public const string PatientAppointmentCheckedIn =
        "Appointment Portal - Your appointment has been checked in - ##AppointmentRequestConfirmationNumber##";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:1005. Decision 4 same RejectionNotes-skip as CheckedIn.</summary>
    public const string PatientAppointmentCheckedOut =
        "Appointment Portal - Your appointment has been checked out - ##AppointmentRequestConfirmationNumber##";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:1017. Decision 5 internal staff only.</summary>
    public const string PatientAppointmentNoShow =
        "Appointment Portal - Appointment ##AppointmentRequestConfirmationNumber## marked No-Show";

    /// <summary>OLD <c>AppointmentDomain.cs</c>:1030.</summary>
    public const string PatientAppointmentCancelledNoBill =
        "Appointment Portal - Appointment Cancelled - ##AppointmentRequestConfirmationNumber##";

    /// <summary>Prompt 17 (2026-06-17) -- send-back / request-info notice to the requester.</summary>
    public const string PatientAppointmentInfoRequested =
        "Appointment Portal - More information needed - ##AppointmentRequestConfirmationNumber##";

    // ----------------------------------------------------------------------
    // Phase 6.C (Category 6, 2026-05-08): document-flow subjects.
    // OLD wording verified at AppointmentDocumentDomain.cs:258 / :275 / :291
    // (package + ad-hoc share the same subjects). JointAgreementLetter*
    // subjects taken from AppointmentChangeRequestDomain.cs:976 / :987 / :994
    // -- OLD's awkward "Uploaded Accepted" / "Uploaded Rejected" wording
    // is FIXED here per the "clear bug -- fix it" rule.
    // ----------------------------------------------------------------------

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:258.</summary>
    public const string PatientDocumentAccepted =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' accepted";

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:275.</summary>
    public const string PatientDocumentRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' rejected";

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:291.</summary>
    public const string PatientDocumentUploaded =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' uploaded";

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:340 -- ad-hoc-document accept variant. Same subject as the package variant; only the template body differs.</summary>
    public const string PatientNewDocumentAccepted =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' accepted";

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:362.</summary>
    public const string PatientNewDocumentRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' rejected";

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:378.</summary>
    public const string PatientNewDocumentUploaded =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' uploaded";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:976. OLD's "Joint Agreement Letter Uploaded Accepted" wording is fixed.</summary>
    public const string JointAgreementLetterAccepted =
        "Appointment Portal - ##EmailSubjectIdentity## - Joint Agreement Letter '##DocumentLabel##' accepted";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:987.</summary>
    public const string JointAgreementLetterUploaded =
        "Appointment Portal - ##EmailSubjectIdentity## - Joint Agreement Letter '##DocumentLabel##' uploaded";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:994. OLD's "Uploaded Rejected" wording is fixed.</summary>
    public const string JointAgreementLetterRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Joint Agreement Letter '##DocumentLabel##' rejected";

    /// <summary>Office mailbox subject when a new request lands.</summary>
    public const string AppointmentRequestedOffice =
        "New appointment request ##AppointmentRequestConfirmationNumber##";

    /// <summary>Registered party / patient subject -- "log in to view" body inside.</summary>
    public const string AppointmentRequestedRegistered =
        "Appointment Portal - Appointment Requested - ##AppointmentRequestConfirmationNumber##";

    // ----------------------------------------------------------------------
    // Phase 7 (Category 7, 2026-05-10): OLD SchedulerDomain reminder subjects.
    // Wording from OLD SchedulerDomain.cs SendSMTPMail call sites:
    //   #1 :84  -> "Pending Appointment Request"
    //   #2 :113 -> "Updated Appointment Request"
    //   #3 :146 -> "Please Upload Pending Documents"
    //   #4 :171 -> "Appointment Due Date Approaching"
    //   #5 :199 -> "Appointment Document Incomplete"
    // ----------------------------------------------------------------------

    /// <summary>OLD <c>SchedulerDomain.cs</c>:84.</summary>
    public const string PendingAppointmentDailyNotification =
        "Pending Appointment Request";

    /// <summary>OLD <c>SchedulerDomain.cs</c>:113.</summary>
    public const string AppointmentApproveRejectInternal =
        "Updated Appointment Request";

    /// <summary>
    /// Part 5 (2026-07-28). Deliberately states the consequence rather than the mechanism, because the
    /// reader is intake staff, not a developer: what matters is that a case has not arrived.
    /// </summary>
    public const string CaseTrackerPushFailed =
        "Action needed: appointment(s) did not reach the Case Tracker";

    /// <summary>
    /// #917 (2026-09-23). States the fact and that the portal is still acting on it, so it is not read
    /// as a request to do something -- the dead-letter subject is the one that asks for action.
    /// </summary>
    public const string CaseTrackerPushRetrying =
        "Retrying: appointment(s) have not yet reached the Case Tracker";

    /// <summary>
    /// #927 (2026-09-24). The headline names what happened -- "no requests", "position advancing again" -- so
    /// the start and the clearing email of one incident are told apart in an inbox.
    /// </summary>
    public const string CaseTrackerFeedAlert =
        "Case Tracker feed: ##FeedAlertTitle## (##OfficeName##)";

    /// <summary>
    /// #944 (2026-09-24). Weekly, and only when there is something in it, so the count is the headline.
    /// </summary>
    public const string CaseTrackerMissingIntakes =
        "Case Tracker: ##MissingIntakeCount## appointment(s) with no intake row";

    /// <summary>2026-12-17. Says the file needs sending again; the body says why and what to do.</summary>
    public const string DocumentUploadProblem =
        "Appointment Portal - ##AppointmentRequestConfirmationNumber## - An uploaded file needs to be sent again";

    /// <summary>2026-12-17. Technical: the count and the office are the headline.</summary>
    public const string DocumentScanStuck =
        "Virus check: ##WaitingCount## upload(s) waiting over an hour (##OfficeName##)";

    /// <summary>
    /// Group F (2026-06-09) -- the single consolidated reminder subject. The
    /// body carries the due-date nudge plus any outstanding documents, so the
    /// subject stays generic enough to fit both the docs and no-docs cases.
    /// Replaced the separate UploadPendingDocuments / AppointmentDocumentIncomplete
    /// / JointDeclarationUploadReminder subjects.
    /// </summary>
    public const string AppointmentDueDateReminder =
        "Appointment Reminder: Due Date Approaching";

    // ----------------------------------------------------------------------
    // Phase 4 (Category 4, 2026-05-10): per-recipient packet email subject.
    // OLD wording verified at AppointmentDocumentDomain.cs:513 / :670 / :806:
    //   "Appointment Request Approved " + patientDetailsEmailSubject
    // The bracketed-identity tail is preserved via ##EmailSubjectIdentity##
    // so the dispatcher does the same substitution as the lifecycle emails.
    // ----------------------------------------------------------------------

    /// <summary>OLD <c>AppointmentDocumentDomain.cs</c>:513 / :670 / :806.</summary>
    public const string AppointmentDocumentAddWithAttachment =
        "Appointment Portal - Appointment approved - ##PacketLabel##";

    // ----------------------------------------------------------------------
    // Phase 5 (Category 5, 2026-05-10): document Accepted/Rejected with
    // remaining-docs branch. OLD scaffolded these in
    // AppointmentJointDeclarationDomain.cs:235 / :257 -- subjects match the
    // active Accepted/Rejected emails verbatim (only the BODY differs).
    // ----------------------------------------------------------------------

    /// <summary>OLD <c>AppointmentJointDeclarationDomain.cs</c>:235. Same subject string as PatientDocumentAccepted; only the body differs.</summary>
    public const string PatientDocumentAcceptedRemainingDocs =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' accepted";

    /// <summary>OLD <c>AppointmentJointDeclarationDomain.cs</c>:257. Same subject string as PatientDocumentRejected; only the body differs.</summary>
    public const string PatientDocumentRejectedRemainingDocs =
        "Appointment Portal - ##EmailSubjectIdentity## - Document '##DocumentLabel##' rejected";

    // ----------------------------------------------------------------------
    // Phase 3 (Category 3, 2026-05-10): change-request flow subjects.
    // OLD wording verified from AppointmentChangeRequestDomain.cs:
    //   :658 ClinicalStaffCancellation - "Appointment request has been cancelled"
    //   :709 RescheduleReqAdmin        - "Reschedule request has been changed by our team"
    //   :723 RescheduleReqApproved     - "Your reschedule request has been approved"
    //   :735 RescheduleReqRejected     - "Your reschedule request has been rejected"
    //   :744 CancellationApproved      - "cancellation request has been accepted"
    //   :760 RescheduleReq             - "Your have successfully requested for reschedule" (typo fixed to "You have")
    //
    // Adrian Decision (2026-05-10): single template for approved (no admin-
    // override fork). Subject carries ##ApprovedSubjectQualifier## so the
    // handler can pick between "approved" and "changed by our team" wording.
    // ----------------------------------------------------------------------

    /// <summary>OLD has no explicit cancel-submit subject (NEW-only -- OLD did not email on cancel submit).</summary>
    public const string AppointmentCancelledRequest =
        "Appointment Portal - ##EmailSubjectIdentity## - Cancellation request received";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:744. Typo-fixed to capitalize first word.</summary>
    public const string AppointmentCancelledRequestApproved =
        "Appointment Portal - ##EmailSubjectIdentity## - Cancellation request has been accepted";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:752 (commented out). NEW-only.</summary>
    public const string AppointmentCancelledRequestRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Cancellation request has been rejected";

    /// <summary>
    /// OLD <c>AppointmentChangeRequestDomain.cs</c>:760. Reworded neutral 2026-11-03: the email now
    /// goes to every party, the office inbox and the Intake Staff, not only the requester.
    /// </summary>
    public const string AppointmentRescheduleRequest =
        "Appointment Portal - ##EmailSubjectIdentity## - Reschedule request received";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:709 or :723 selected by ##ApprovedSubjectQualifier## (Cat 3 Adrian Decision: single template, variable-driven copy).</summary>
    public const string AppointmentRescheduleRequestApproved =
        "Appointment Portal - ##EmailSubjectIdentity## - ##ApprovedSubjectQualifier##";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:735.</summary>
    public const string AppointmentRescheduleRequestRejected =
        "Appointment Portal - ##EmailSubjectIdentity## - Your reschedule request has been rejected";

    /// <summary>Group K (G-02-03): staff moved the appointment date. 2026-11-03: goes to the parties, the office inbox and the Intake Staff, so the subject no longer says "Your".</summary>
    public const string AppointmentRescheduleRequestByAdmin =
        "Appointment Portal - ##EmailSubjectIdentity## - The appointment date and time has been changed by our team";

    /// <summary>Group K (G-02-03): intake-form-changed notification (OLD AppointmentChangeLogs).</summary>
    public const string AppointmentChangeLogs =
        "Appointment Portal - ##EmailSubjectIdentity## - Intake details updated";

    /// <summary>OLD <c>AppointmentChangeRequestDomain.cs</c>:658.</summary>
    public const string ClinicalStaffCancellation =
        "Appointment Portal - ##EmailSubjectIdentity## - Appointment request has been cancelled";

    /// <summary>
    /// 2026-05-15 -- admin-issued invite email. ##TenantName## is who the invitation is from;
    /// the dispatcher substitutes it in both subject and body before send. 2026-11-09: it is the
    /// office's display name, doctor and practice ("Yuri Falkinstein, M.D. (West Coast Spine
    /// Institute)"), so the hard-coded "Dr. " went: it printed "Dr. falkinstein" from the slug.
    /// </summary>
    public const string InviteExternalUser =
        "You have been invited to register with ##TenantName##.";

    /// <summary>
    /// 2026-05-15 -- welcome email for a newly-created internal user.
    /// Fixes OLD's literal-string subject typo (<c>"Welcome to socal"</c>)
    /// by substituting the per-tenant clinic name. ##TenantName## is
    /// resolved by the dispatcher at render time.
    /// </summary>
    public const string InternalUserCreated =
        "Welcome to the Appointment Portal";

    /// <summary>
    /// 2026-10-23 -- the activate-your-account email. New, so there is no OLD subject to keep.
    /// </summary>
    public const string AccountActivation =
        "Activate your Appointment Portal account";

    /// <summary>
    /// 2026-10-27 -- to the previous address when an administrator changes a sign-in email. New, so
    /// there is no OLD subject to keep.
    /// </summary>
    public const string AccountEmailChanged =
        "Your Appointment Portal sign-in email was changed";

    /// <summary>2026-11-03. ##SummaryLabel## is "Morning" or "Afternoon", the run the summary belongs to.</summary>
    public const string OfficeDailySummary =
        "Appointment Portal - ##ClinicName## - ##SummaryLabel## summary";

    /// <summary>2026-11-03. The office inbox's copy of the attorney and patient packets (both attached).</summary>
    public const string OfficePacketCopy =
        "Appointment Portal - ##EmailSubjectIdentity## - Packet copies for the office";

    /// <summary>2026-11-03. Names the label like <see cref="OfficeDailySummary"/>; covers every office.</summary>
    public const string SupervisorDailySummary =
        "Appointment Portal - ##SummaryLabel## summary, all offices";

    /// <summary>
    /// Item F (2026-08-22) -- sent to someone staff tried to invite who already has an account.
    /// Deliberately not phrased as an invitation: there is nothing to accept and no account to
    /// create, so the subject says plainly that they already have one.
    /// </summary>
    public const string ExternalUserPortalLink =
        "Appointment Portal - You already have an account at ##TenantName##";

    /// <summary>2026-11-03 -- no-link notice to those not asked to agree to a reschedule.</summary>
    public const string ChangeRequestConsentInfo =
        "Appointment Portal - Appointment ##AppointmentRequestConfirmationNumber## - change waiting for agreement";

    /// <summary>2026-11-03 -- a side declined a change request (office inbox + Intake Staff).</summary>
    public const string ChangeRequestConsentDeclined =
        "Appointment Portal - Appointment ##AppointmentRequestConfirmationNumber## - a party declined the change";

    /// <summary>2026-11-03 -- appointment marked Not Seen (office inbox + Intake Staff).</summary>
    public const string PatientAppointmentNotSeen =
        "Appointment Portal - Appointment ##AppointmentRequestConfirmationNumber## marked Not Seen";

    /// <summary>2026-11-03 -- appointment reminder, 7 days and 1 day before.</summary>
    public const string AppointmentDayReminder =
        "Appointment Portal - Reminder: appointment ##AppointmentRequestConfirmationNumber## on ##AppointmentDate##";

    /// <summary>2026-11-06 (R3) -- the confirmation number a booker asked for.</summary>
    public const string ConfirmationNumberLookup =
        "Appointment Portal - The confirmation number you asked for";

    /// <summary>2026-11-06 (R3) -- office inbox: a confirmation number was emailed.</summary>
    public const string ConfirmationNumberLookupOffice =
        "Appointment Portal - Appointment ##AppointmentRequestConfirmationNumber## - confirmation number sent by email";

    /// <summary>Group D (2026-06-09) -- opposing-side consent request subject.</summary>
    public const string ChangeRequestConsentRequest =
        "Appointment Portal - Your agreement is needed on appointment ##AppointmentRequestConfirmationNumber##";

    /// <summary>
    /// QA item M (2026-06-29) -- wired accessor-invite email (a new authorized
    /// party added to an appointment). Was a stub; the body carries the
    /// single-use password-setup ##URL##.
    /// </summary>
    public const string AccessorAppointmentBooked =
        "Appointment Portal - You have access to appointment ##AppointmentRequestConfirmationNumber##";

    /// <summary>
    /// Issue #3 (2026-07-16) -- existing-account accessor "you were added" notice
    /// (no password-setup link; the recipient already has an account).
    /// </summary>
    public const string AccessorAppointmentAdded =
        "Appointment Portal - You have been added to appointment ##AppointmentRequestConfirmationNumber##";

    /// <summary>
    /// QA item M (2026-06-29) -- JDF due-date auto-cancel notice sent to all
    /// stakeholders. Was a stub before this.
    /// </summary>
    public const string AppointmentCancelledDueDate =
        "Appointment Portal - ##EmailSubjectIdentity## - Appointment cancelled (form not received by due date)";

    /// <summary>
    /// 2026-08-08. Internal-staff notice. Says ACTION NEEDED rather than naming an outcome,
    /// because nothing has happened to the appointment yet -- that is the point of the change.
    /// </summary>
    public const string AppointmentJointDeclarationOverdueInternal =
        "Appointment Portal - ##EmailSubjectIdentity## - Action needed: form not received by due date";

    /// <summary>
    /// Single source of truth for the per-code subject lookup. The seed
    /// contributor and any future migration walk this map; codes without
    /// an entry fall back to a stub subject.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ByCode =
        new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            [NotificationTemplateConsts.Codes.UserRegistered] = UserRegistered,
            [NotificationTemplateConsts.Codes.PatientAppointmentPending] = PatientAppointmentPending,
            [NotificationTemplateConsts.Codes.PatientAppointmentApproveReject] = PatientAppointmentApproveReject,
            [NotificationTemplateConsts.Codes.PatientAppointmentApprovedInternal] = PatientAppointmentApprovedInternal,
            [NotificationTemplateConsts.Codes.PatientAppointmentApprovedExt] = PatientAppointmentApprovedExt,
            [NotificationTemplateConsts.Codes.PatientAppointmentRejected] = PatientAppointmentRejected,
            [NotificationTemplateConsts.Codes.ResetPassword] = ResetPassword,
            [NotificationTemplateConsts.Codes.PasswordChange] = PasswordChange,
            [NotificationTemplateConsts.Codes.UserQuery] = UserQuery,
            [NotificationTemplateConsts.Codes.AppointmentRequestedOffice] = AppointmentRequestedOffice,
            [NotificationTemplateConsts.Codes.AppointmentRequestedRegistered] = AppointmentRequestedRegistered,
            [NotificationTemplateConsts.Codes.PatientAppointmentCheckedIn] = PatientAppointmentCheckedIn,
            [NotificationTemplateConsts.Codes.PatientAppointmentCheckedOut] = PatientAppointmentCheckedOut,
            [NotificationTemplateConsts.Codes.PatientAppointmentNoShow] = PatientAppointmentNoShow,
            [NotificationTemplateConsts.Codes.PatientAppointmentCancelledNoBill] = PatientAppointmentCancelledNoBill,
            [NotificationTemplateConsts.Codes.PatientAppointmentInfoRequested] = PatientAppointmentInfoRequested,
            // Issue #3 (2026-07-16) -- existing-account accessor "you were added" notice.
            [NotificationTemplateConsts.Codes.AccessorAppointmentAdded] = AccessorAppointmentAdded,
            [NotificationTemplateConsts.Codes.PatientDocumentAccepted] = PatientDocumentAccepted,
            [NotificationTemplateConsts.Codes.PatientDocumentRejected] = PatientDocumentRejected,
            [NotificationTemplateConsts.Codes.PatientDocumentUploaded] = PatientDocumentUploaded,
            [NotificationTemplateConsts.Codes.PatientNewDocumentAccepted] = PatientNewDocumentAccepted,
            [NotificationTemplateConsts.Codes.PatientNewDocumentRejected] = PatientNewDocumentRejected,
            [NotificationTemplateConsts.Codes.PatientNewDocumentUploaded] = PatientNewDocumentUploaded,
            [NotificationTemplateConsts.Codes.JointAgreementLetterAccepted] = JointAgreementLetterAccepted,
            [NotificationTemplateConsts.Codes.JointAgreementLetterUploaded] = JointAgreementLetterUploaded,
            [NotificationTemplateConsts.Codes.JointAgreementLetterRejected] = JointAgreementLetterRejected,

            // Phase 7 (Category 7, 2026-05-10): OLD SchedulerDomain reminder subjects.
            [NotificationTemplateConsts.Codes.PendingAppointmentDailyNotification] = PendingAppointmentDailyNotification,
            [NotificationTemplateConsts.Codes.AppointmentApproveRejectInternal] = AppointmentApproveRejectInternal,
            [NotificationTemplateConsts.Codes.CaseTrackerPushFailed] = CaseTrackerPushFailed,
            [NotificationTemplateConsts.Codes.CaseTrackerPushRetrying] = CaseTrackerPushRetrying,
            [NotificationTemplateConsts.Codes.CaseTrackerFeedAlert] = CaseTrackerFeedAlert,
            [NotificationTemplateConsts.Codes.DocumentUploadProblem] = DocumentUploadProblem,
            [NotificationTemplateConsts.Codes.DocumentScanStuck] = DocumentScanStuck,
            [NotificationTemplateConsts.Codes.CaseTrackerMissingIntakes] = CaseTrackerMissingIntakes,
            [NotificationTemplateConsts.Codes.AppointmentDueDateReminder] = AppointmentDueDateReminder,

            // Phase 4 (Category 4, 2026-05-10): packet email subject.
            [NotificationTemplateConsts.Codes.AppointmentDocumentAddWithAttachment] = AppointmentDocumentAddWithAttachment,

            // Phase 5 (Category 5, 2026-05-10): document remaining-docs variants.
            [NotificationTemplateConsts.Codes.PatientDocumentAcceptedRemainingDocs] = PatientDocumentAcceptedRemainingDocs,
            [NotificationTemplateConsts.Codes.PatientDocumentRejectedRemainingDocs] = PatientDocumentRejectedRemainingDocs,

            // Phase 3 (Category 3, 2026-05-10): change-request flow subjects.
            [NotificationTemplateConsts.Codes.AppointmentCancelledRequest] = AppointmentCancelledRequest,
            [NotificationTemplateConsts.Codes.AppointmentCancelledRequestApproved] = AppointmentCancelledRequestApproved,
            [NotificationTemplateConsts.Codes.AppointmentCancelledRequestRejected] = AppointmentCancelledRequestRejected,
            [NotificationTemplateConsts.Codes.AppointmentRescheduleRequest] = AppointmentRescheduleRequest,
            [NotificationTemplateConsts.Codes.AppointmentRescheduleRequestApproved] = AppointmentRescheduleRequestApproved,
            [NotificationTemplateConsts.Codes.AppointmentRescheduleRequestRejected] = AppointmentRescheduleRequestRejected,
            [NotificationTemplateConsts.Codes.AppointmentRescheduleRequestByAdmin] = AppointmentRescheduleRequestByAdmin,
            [NotificationTemplateConsts.Codes.AppointmentChangeLogs] = AppointmentChangeLogs,
            [NotificationTemplateConsts.Codes.ClinicalStaffCancellation] = ClinicalStaffCancellation,

            // 2026-05-15 -- admin-issued invitation.
            [NotificationTemplateConsts.Codes.InviteExternalUser] = InviteExternalUser,

            // 2026-05-15 -- IT Admin internal-user welcome email.
            [NotificationTemplateConsts.Codes.InternalUserCreated] = InternalUserCreated,
            [NotificationTemplateConsts.Codes.AccountActivation] = AccountActivation,
            [NotificationTemplateConsts.Codes.AccountEmailChanged] = AccountEmailChanged,
            [NotificationTemplateConsts.Codes.OfficeDailySummary] = OfficeDailySummary,
            [NotificationTemplateConsts.Codes.OfficePacketCopy] = OfficePacketCopy,
            [NotificationTemplateConsts.Codes.SupervisorDailySummary] = SupervisorDailySummary,
            [NotificationTemplateConsts.Codes.ChangeRequestConsentInfo] = ChangeRequestConsentInfo,
            [NotificationTemplateConsts.Codes.ChangeRequestConsentDeclined] = ChangeRequestConsentDeclined,
            [NotificationTemplateConsts.Codes.PatientAppointmentNotSeen] = PatientAppointmentNotSeen,
            [NotificationTemplateConsts.Codes.AppointmentDayReminder] = AppointmentDayReminder,
            [NotificationTemplateConsts.Codes.ConfirmationNumberLookup] = ConfirmationNumberLookup,
            [NotificationTemplateConsts.Codes.ConfirmationNumberLookupOffice] = ConfirmationNumberLookupOffice,
            [NotificationTemplateConsts.Codes.ChangeRequestConsentRequest] = ChangeRequestConsentRequest,

            // QA item M (2026-06-29): two wired codes that were shipping stub
            // subjects/bodies. AccessorAppointmentBooked's stub dropped the
            // password-setup link, so an invited party could not set a password.
            [NotificationTemplateConsts.Codes.AccessorAppointmentBooked] = AccessorAppointmentBooked,
            [NotificationTemplateConsts.Codes.AppointmentCancelledDueDate] = AppointmentCancelledDueDate,
            [NotificationTemplateConsts.Codes.AppointmentJointDeclarationOverdueInternal] = AppointmentJointDeclarationOverdueInternal,

            // Item F (2026-08-22): already-registered sign-in link.
            [NotificationTemplateConsts.Codes.ExternalUserPortalLink] = ExternalUserPortalLink,
        };
}
