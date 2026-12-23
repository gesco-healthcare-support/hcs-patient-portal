using System.Globalization;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Localization;
using Microsoft.Extensions.Configuration;
using Volo.Abp.Identity.Settings;
using Volo.Abp.Localization;
using Volo.Abp.Settings;

namespace HealthcareSupport.CaseEvaluation.Settings;

/// <summary>
/// Registers 12 CaseEvaluation policy settings with ABP's SettingDefinitionManager.
/// Tied to OLD's `SystemParameter` columns per Q8 lock 2026-04-24. All settings
/// are visible to clients and inheritable so per-tenant overrides resolve through
/// `ISettingProvider`.
/// </summary>
public class CaseEvaluationSettingDefinitionProvider : SettingDefinitionProvider
{
    private readonly IConfiguration _configuration;

    // BUG-014 (Task A, 2026-05-20) -- IConfiguration injected so the
    // PortalBaseUrl + AuthServerBaseUrl defaults can be sourced from
    // App:AngularUrl + AuthServer:Authority. Both are already env-var-driven
    // in docker-compose.yml (App__AngularUrl, AuthServer__Authority). The
    // Settings:* config-prefix mechanism was tried first but blocked because
    // Docker silently drops env-var names with literal dots, and ABP's
    // flat-key lookup (`Configuration[$"Settings:{settingName}"]`) requires
    // those dots in the env-var name to express the setting key.
    public CaseEvaluationSettingDefinitionProvider(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public override void Define(ISettingDefinitionContext context)
    {
        // Booking policy
        Define(context, CaseEvaluationSettings.BookingPolicy.LeadTimeMinutes, defaultValue: "1440");
        Define(context, CaseEvaluationSettings.BookingPolicy.MaxHorizonQmeMinutes, defaultValue: "129600");
        Define(context, CaseEvaluationSettings.BookingPolicy.MaxHorizonAmeMinutes, defaultValue: "129600");
        Define(context, CaseEvaluationSettings.BookingPolicy.MaxHorizonOtherMinutes, defaultValue: "129600");
        Define(context, CaseEvaluationSettings.BookingPolicy.AppointmentDurationMinutes, defaultValue: "60");
        Define(context, CaseEvaluationSettings.BookingPolicy.AppointmentDueDays, defaultValue: "7");

        // Scheduling policy (CCR Title 8 Sections 31.5 / 33 / 34 -- legal staff sign-off pending).
        Define(context, CaseEvaluationSettings.SchedulingPolicy.CancelWindowMinutes, defaultValue: "2880");
        Define(context, CaseEvaluationSettings.SchedulingPolicy.AutoCancelCutoffMinutes, defaultValue: "1440");
        Define(context, CaseEvaluationSettings.SchedulingPolicy.ReminderCutoffMinutes, defaultValue: "1440");
        Define(context, CaseEvaluationSettings.SchedulingPolicy.PendingAppointmentOverdueNotificationDays, defaultValue: "3");

        // Documents policy
        Define(context, CaseEvaluationSettings.DocumentsPolicy.JointDeclarationUploadCutoffDays, defaultValue: "7");
        Define(context, CaseEvaluationSettings.DocumentsPolicy.PackageDocumentReminderDays, defaultValue: "7");

        // Notifications policy
        Define(context, CaseEvaluationSettings.NotificationsPolicy.CcEmailAddresses, defaultValue: "");
        Define(context, CaseEvaluationSettings.NotificationsPolicy.OfficeEmail, defaultValue: "");
        // BUG-014 (Task A, 2026-05-20) -- default sourced from App:AngularUrl
        // so docker-compose can override via App__AngularUrl env var.
        // Tenant-less here; IAccountUrlBuilder at the email-rendering site
        // prepends `<tenant>.` from the explicit tenantId argument.
        // Hardcoded "http://falkinstein.localhost:..." fallback removed: if
        // neither the DB setting nor the env var is set, the builder throws
        // a clear "set the App__... env var" error at first send instead of
        // silently emitting Falkinstein URLs from a non-Falkinstein stack.
        var portalDefault = _configuration["App:AngularUrl"]?.TrimEnd('/');
        Define(context, CaseEvaluationSettings.NotificationsPolicy.PortalBaseUrl, defaultValue: portalDefault);
        // S-6.1: AuthServer base URL for tenant-pre-filled register links in
        // "register as [role]" emails sent to non-registered parties.
        // BUG-014 (Task A, 2026-05-20) -- default sourced from
        // AuthServer:Authority (already env-var-driven via AuthServer__Authority
        // in docker-compose.yml). See PortalBaseUrl above for the rationale.
        // Hardcoded fallback removed (see above).
        var authServerDefault = _configuration["AuthServer:Authority"]?.TrimEnd('/');
        Define(context, CaseEvaluationSettings.NotificationsPolicy.AuthServerBaseUrl, defaultValue: authServerDefault);

        // Issue #4a (2026-07-16): master email switch, default ON. Enforced at the outbox
        // drain (the single send boundary); per-tenant overridable over the host default.
        Define(context, CaseEvaluationSettings.NotificationsPolicy.EmailEnabled, defaultValue: "true");

        // Case Tracker integration (2026-07-27), default OFF. The receiving endpoints are not
        // deployed yet and the payload is ePHI, so the push must be switched on deliberately per
        // office rather than starting live on merge.
        Define(context, CaseEvaluationSettings.IntegrationPolicy.CaseTrackerPushEnabled, defaultValue: "false");

        // Release 2 of large uploads (2026-12-21), default OFF: files over 10 MB are accepted only for an
        // office where the System owner or IT Admin turned this on. Visible to clients so the SPA reads
        // it from application-configuration, inherited so an office with no row reads the host default.
        Define(context, CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled, defaultValue: "false");
        Define(context, CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes,
            defaultValue: UploadSessionConsts.DefaultOfficeMegabytes.ToString(CultureInfo.InvariantCulture));

        // W2-10 + Group L: reminder-policy settings (CCR Sec. 31.5 + Sec. 34(e)
        // + appointment-day + the two document-reminder jobs). The *Anchors
        // values are comma-separated day lists parsed by ReminderCadence at run
        // time; each default equals the value the job previously hardcoded.
        Define(context, CaseEvaluationSettings.RemindersPolicy.Sec31_5ElapsedDayAnchors, defaultValue: "30,60,75,85,90");
        Define(context, CaseEvaluationSettings.RemindersPolicy.Sec34eElapsedDayAnchors, defaultValue: "45,55");
        Define(context, CaseEvaluationSettings.RemindersPolicy.AppointmentDayTMinusAnchors, defaultValue: "7,1");
        Define(context, CaseEvaluationSettings.RemindersPolicy.DueDateApproachingAnchors, defaultValue: "14,7,3");
        Define(context, CaseEvaluationSettings.RemindersPolicy.DueDateDocumentIncompleteAnchors, defaultValue: "7");
        Define(context, CaseEvaluationSettings.RemindersPolicy.Sec31_5Cron, defaultValue: "0 8 * * *");
        Define(context, CaseEvaluationSettings.RemindersPolicy.Sec34eCron, defaultValue: "0 8 * * *");
        Define(context, CaseEvaluationSettings.RemindersPolicy.AppointmentDayCron, defaultValue: "0 7 * * *");
        Define(context, CaseEvaluationSettings.RemindersPolicy.ReminderTimezoneId, defaultValue: "America/Los_Angeles");
        // Group L (2026-06-05): default OFF. The six date-driven reminder jobs
        // now honor this gate, so they stay registered but enqueue nothing until
        // Adrian flips this in /setting-management (matches the Phase-1
        // email-minimization stance). Per-tenant overridable.
        Define(context, CaseEvaluationSettings.RemindersPolicy.RemindersEnabled, defaultValue: "false");
        // 2026-11-03: the appointment-day reminder is the one reminder the office wants ON, so it has its
        // own switch (default on) and the three jobs above keep honoring only RemindersEnabled (off).
        Define(context, CaseEvaluationSettings.RemindersPolicy.AppointmentDayReminderEnabled, defaultValue: "true");
        Define(context, CaseEvaluationSettings.RemindersPolicy.ReminderCcEmail, defaultValue: "");
        Define(context, CaseEvaluationSettings.RemindersPolicy.ReminderSignoff, defaultValue: "");

        // G4 / F8 (Phase 9, 2026-05-04): forces email-verification before
        // login, matching OLD's IsVerified gate at
        // P:\PatientPortalOld\PatientAppointment.Domain\Core\UserAuthenticationDomain.cs:143.
        //
        // 2026-05-06 (Adrian directive): re-enabled. Previous Phase 1A
        // flip to "false" (2026-05-05) was a demo convenience because the
        // local SMTP rejects RFC-2606 *.test addresses; we now want OLD
        // parity. Users who registered with a *.test address before this
        // flip must either click a real verification link OR have
        // EmailConfirmed=1 set manually in AbpUsers. New registrations
        // need a working mailbox to actually receive the link.
        //
        // ABP setting key: "Abp.Identity.SignIn.RequireConfirmedEmail".
        var emailConfirmRequired = context.GetOrNull(
            IdentitySettingNames.SignIn.RequireConfirmedEmail);
        if (emailConfirmRequired != null)
        {
            emailConfirmRequired.DefaultValue = "true";
        }

        // Lockout policy (Adrian decision 2026-05-18, proposed-copy.md
        // section 2.9): bump ABP defaults from 5 attempts / 5 minutes
        // to 10 attempts / 1 hour.
        //
        // Item D (2026-08-22) removed the sync obligation this comment
        // used to carry. LockoutDuration is no longer a flat duration
        // the page repeats back: it is the CEILING of a progressive
        // ladder (1 -> 5 -> 15 minutes -> this value), read at runtime
        // by LockoutBackoff, and the LockedOut page renders whatever
        // remainder LoginModel computed. Change this value freely; no
        // copy needs editing to match.
        //
        // ABP setting keys:
        //   "Abp.Identity.Lockout.MaxFailedAccessAttempts" (integer count)
        //   "Abp.Identity.Lockout.LockoutDuration" (seconds)
        var maxFailedAttempts = context.GetOrNull(
            IdentitySettingNames.Lockout.MaxFailedAccessAttempts);
        if (maxFailedAttempts != null)
        {
            maxFailedAttempts.DefaultValue = "10";
        }

        var lockoutDuration = context.GetOrNull(
            IdentitySettingNames.Lockout.LockoutDuration);
        if (lockoutDuration != null)
        {
            lockoutDuration.DefaultValue = "3600";
        }

        // BUG-020 (2026-05-19) -- ABP's Volo.Abp.Emailing module declares
        // "Abp.Mailing.Smtp.Password" with IsEncrypted=true by default.
        // Every read through ISettingProvider calls
        // SettingEncryptionService.Decrypt, which Convert.FromBase64String's
        // the raw value. The Docker dev stack passes a plaintext password
        // via docker/appsettings.secrets.json (Settings:Abp.Mailing.Smtp.Password),
        // so the Base64 decode throws FormatException on every send. ABP's
        // catch block falls back to the raw plaintext (delivery still
        // succeeds), but the warning + stack trace pollute logs on every
        // SendAppointmentEmailJob invocation. Flipping IsEncrypted=false
        // here makes the setting honor the plaintext shape we already use
        // for the dev SMTP relay and silences OBS-11 base-64 warnings.
        //
        // Production deployments that genuinely want the password encrypted
        // at rest should pre-encrypt the value via
        // IStringEncryptionService.Encrypt and either flip this back to
        // IsEncrypted=true via a host-only override or move the secret to
        // a managed secret store (key vault / docker secret). Single-source
        // is better than mixed; the demo stack standardizes on plaintext.
        var smtpPassword = context.GetOrNull("Abp.Mailing.Smtp.Password");
        if (smtpPassword != null)
        {
            smtpPassword.IsEncrypted = false;
        }
    }

    private static void Define(ISettingDefinitionContext context, string name, string? defaultValue)
    {
        // Localization keys live in `Domain.Shared/Localization/CaseEvaluation/en.json`.
        // Naming convention: `Setting:<setting-name>` for DisplayName and
        // `Setting:<setting-name>:Description` for Description.
        context.Add(new SettingDefinition(
            name: name,
            defaultValue: defaultValue,
            displayName: L($"Setting:{name}"),
            description: L($"Setting:{name}:Description"),
            isVisibleToClients: true,
            isInherited: true,
            isEncrypted: false));
    }

    private static LocalizableString L(string name)
    {
        return LocalizableString.Create<CaseEvaluationResource>(name);
    }
}
