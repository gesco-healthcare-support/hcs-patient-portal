namespace HealthcareSupport.CaseEvaluation.Settings;

/// <summary>
/// Setting name constants for the CaseEvaluation policy surface. Replaces OLD's
/// `SystemParameter` entity (per Q8 lock 2026-04-24); each setting maps to a row in
/// `AbpSettings` resolved per-user / per-tenant / per-host via ABP's
/// <c>ISettingProvider</c> chain.
///
/// Reference values come from OLD's `spm.SystemParameters` PROD row when supplied;
/// placeholder defaults are documented inline. Legal-staff sign-off on the legally-
/// driven values (CCR Title 8 Sections 31.5/33/34) is queued and may adjust the
/// defaults later.
/// </summary>
public static class CaseEvaluationSettings
{
    private const string Prefix = "CaseEvaluation";
    private const string Booking = Prefix + ".Booking";
    private const string Scheduling = Prefix + ".Scheduling";
    private const string Documents = Prefix + ".Documents";
    private const string Notifications = Prefix + ".Notifications";
    private const string Integration = Prefix + ".Integration";
    private const string UploadsPrefix = Prefix + ".Uploads";

    /// <summary>
    /// Outbound-integration switches (2026-07-27, Case Tracker Part 1). A setting rather than
    /// config so it is per-office overridable and can be flipped without a redeploy; the URL and
    /// token stay in config/secrets because a token must never live in the settings table.
    /// </summary>
    public static class IntegrationPolicy
    {
        /// <summary>
        /// Master switch for pushing approved appointments to the Case Tracker. Defaults to FALSE:
        /// their endpoints are not deployed yet, and the payload is ePHI, so nothing may leave the
        /// portal until an office is deliberately switched on. Enforced at the outbox drain (the
        /// single send boundary) -- when off, due rows stay Pending with no failed-attempt cost and
        /// resume automatically once enabled.
        /// </summary>
        public const string CaseTrackerPushEnabled = Integration + ".CaseTrackerPushEnabled";
    }

    /// <summary>
    /// Upload switches (release 2 of the large-uploads work).
    /// </summary>
    public static class UploadsPolicy
    {
        /// <summary>
        /// Per-office switch for chunked uploads of files over 10 MB (up to 2 GB). Defaults to FALSE
        /// and is written ONLY for one office at a time (<c>ProviderName T</c>, key = the office id, in the
        /// host settings table), never as a global value, so there is no "on for everyone" by accident.
        /// Checked when an upload session is CREATED: a session already open when the switch goes off may
        /// still finish, so a flip never breaks an upload in progress. The 10 MB single-request route does
        /// not read it.
        /// </summary>
        public const string LargeFilesEnabled = UploadsPrefix + ".LargeFilesEnabled";

        /// <summary>
        /// Per-office largest file for chunked uploads, in megabytes: 11 to 512, default 256. Written and read
        /// exactly like <see cref="LargeFilesEnabled"/>. The office's ceiling is this value, never above the 2 GB
        /// code constant, so an office can start low and be raised by a settings save, not a deploy. A stored value
        /// that is missing, unparsable or out of range reads as 512 (the maximum).
        /// </summary>
        public const string LargeFilesMaxMegabytes = UploadsPrefix + ".LargeFilesMaxMegabytes";
    }

    public static class BookingPolicy
    {
        // Minimum minutes between request-submit and proposed appointment time.
        // Default 1440 minutes (1 day).
        public const string LeadTimeMinutes = Booking + ".LeadTimeMinutes";

        // Maximum minutes from now an appointment of a given type may be scheduled.
        // Defaults: 90 days (129,600 minutes) for QME / AME / Other.
        public const string MaxHorizonQmeMinutes = Booking + ".MaxHorizonQmeMinutes";
        public const string MaxHorizonAmeMinutes = Booking + ".MaxHorizonAmeMinutes";
        public const string MaxHorizonOtherMinutes = Booking + ".MaxHorizonOtherMinutes";

        // Default appointment duration. Default 60 minutes.
        public const string AppointmentDurationMinutes = Booking + ".AppointmentDurationMinutes";

        // Days a Pending request may sit before the office is nudged. Default 7 days.
        public const string AppointmentDueDays = Booking + ".AppointmentDueDays";
    }

    public static class SchedulingPolicy
    {
        // Minutes before a slot during which a party-initiated cancel still counts as
        // "on time" (vs late). Default 2880 minutes (2 days).
        public const string CancelWindowMinutes = Scheduling + ".CancelWindowMinutes";

        // Auto-cancel cutoff: minutes past which a Pending request auto-rejects.
        // Default 1440 minutes (1 day).
        public const string AutoCancelCutoffMinutes = Scheduling + ".AutoCancelCutoffMinutes";

        // Cutoff for the day-before reminder job. Default 1440 minutes (1 day).
        public const string ReminderCutoffMinutes = Scheduling + ".ReminderCutoffMinutes";

        // Days a Pending request triggers an "overdue" notification. Default 3 days.
        public const string PendingAppointmentOverdueNotificationDays = Scheduling + ".PendingAppointmentOverdueNotificationDays";
    }

    public static class DocumentsPolicy
    {
        // Days before the appointment by which joint declarations must be uploaded.
        // Default 7 days.
        public const string JointDeclarationUploadCutoffDays = Documents + ".JointDeclarationUploadCutoffDays";

        // Phase 14b (2026-05-04) -- days before the appointment due-date at
        // which the PackageDocumentReminderJob fires for any document still
        // in (Pending, Rejected) status. Default 7 days.
        public const string PackageDocumentReminderDays = Documents + ".PackageDocumentReminderDays";
    }

    public static class NotificationsPolicy
    {
        // CSV string of email addresses CC'd on every all-parties notification email.
        // Default empty (no CC); admins set per-tenant.
        public const string CcEmailAddresses = Notifications + ".CcEmailAddresses";

        // Single email address that receives "new appointment request" notifications
        // for the tenant. Used by W1-1f-A-cleanup SubmissionEmailHandler. Default empty
        // (no email sent if unset). Tenant-scoped -- each practice sets their own
        // reception inbox in /setting-management.
        public const string OfficeEmail = Notifications + ".OfficeEmail";

        // Public base URL of the Angular portal, used to build deep-links in
        // outgoing emails (e.g. SendBack notifications referencing
        // /appointments/view/:id). Default http://localhost:4200 for dev; admins
        // override per-tenant in /setting-management for prod / staging URLs.
        public const string PortalBaseUrl = Notifications + ".PortalBaseUrl";

        // S-6.1: public base URL of the AuthServer, used to build pre-filled
        // /Account/Register?__tenant=&lt;TenantName&gt;&email=&lt;email&gt; links in
        // the "register as [role]" emails sent to non-registered parties whose
        // emails were captured at booking time on the appointment row (S-5.1).
        // Default http://falkinstein.localhost:44368 for Phase 1A dev (matches
        // the Docker-exposed AuthServer plain-HTTP port + tenant subdomain);
        // admins override per-tenant once HTTPS dev wiring ships.
        public const string AuthServerBaseUrl = Notifications + ".AuthServerBaseUrl";

        // Issue #4a (2026-07-16): master email on/off switch. When false, the outbox
        // drain holds all due rows Pending (no send) until re-enabled -- covers every
        // email type because all email flows through the outbox. Default true; a per-tenant
        // override beats the host default.
        public const string EmailEnabled = Notifications + ".EmailEnabled";
    }

    /// <summary>
    /// W2-10 -- CCR Title 8 Sec. 31.5 / 34(e) reminder windows + appointment-day
    /// reminder T-N day windows. Defaults match CCR text; tenant admins can
    /// shorten / lengthen via /setting-management. Comma-separated integers
    /// stored as a single setting value (parsed by the recurring job at run-time).
    /// </summary>
    public static class RemindersPolicy
    {
        public const string Sec31_5ElapsedDayAnchors = Notifications + ".Reminders.Sec31_5ElapsedDayAnchors";
        public const string Sec34eElapsedDayAnchors = Notifications + ".Reminders.Sec34eElapsedDayAnchors";
        public const string AppointmentDayTMinusAnchors = Notifications + ".Reminders.AppointmentDayTMinusAnchors";

        // Group L (2026-06-05) -- T-minus day anchors for the two document
        // reminder jobs that previously hardcoded their windows. Defaults match
        // the prior hardcoded values, so the cadence does not change until an
        // admin edits them.
        public const string DueDateApproachingAnchors = Notifications + ".Reminders.DueDateApproachingAnchors";
        public const string DueDateDocumentIncompleteAnchors = Notifications + ".Reminders.DueDateDocumentIncompleteAnchors";
        public const string Sec31_5Cron = Notifications + ".Reminders.Sec31_5Cron";
        public const string Sec34eCron = Notifications + ".Reminders.Sec34eCron";
        public const string AppointmentDayCron = Notifications + ".Reminders.AppointmentDayCron";
        public const string ReminderTimezoneId = Notifications + ".Reminders.TimezoneId";
        public const string RemindersEnabled = Notifications + ".Reminders.Enabled";

        /// <summary>
        /// 2026-11-03 -- its own switch for the appointment-day reminder (7 and 1 days before). The global
        /// <see cref="RemindersEnabled"/> stays off for the due-date, scheduling and cancellation/reschedule
        /// follow-up reminders; this one is on by default.
        /// </summary>
        public const string AppointmentDayReminderEnabled = Notifications + ".Reminders.AppointmentDayEnabled";
        public const string ReminderCcEmail = Notifications + ".Reminders.CcEmail";
        public const string ReminderSignoff = Notifications + ".Reminders.Signoff";
    }
}
