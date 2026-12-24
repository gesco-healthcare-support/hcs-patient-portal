namespace HealthcareSupport.CaseEvaluation.Permissions;

public static class CaseEvaluationPermissions
{
    public const string GroupName = "CaseEvaluation";

    public static class Dashboard
    {
        public const string DashboardGroup = GroupName + ".Dashboard";
        public const string Host = DashboardGroup + ".Host";
        public const string Tenant = DashboardGroup + ".Tenant";
    }

    public static class States
    {
        public const string Default = GroupName + ".States";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentTypes
    {
        public const string Default = GroupName + ".AppointmentTypes";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentStatuses
    {
        public const string Default = GroupName + ".AppointmentStatuses";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    /// <summary>
    /// G-03-01 (2026-06-03) -- tenant-scoped, per-appointment-type document
    /// category master. Granted to IT Admin + Staff Supervisor only (the two
    /// roles Adrian designated as list owners); Intake Staff and all external
    /// roles never receive it. Reserved IsSystem rows ("Generated Packet")
    /// stay read-only regardless of the grant -- enforced in the domain manager.
    /// </summary>
    public static class AppointmentDocumentTypes
    {
        public const string Default = GroupName + ".AppointmentDocumentTypes";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentLanguages
    {
        public const string Default = GroupName + ".AppointmentLanguages";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class Locations
    {
        public const string Default = GroupName + ".Locations";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class WcabOffices
    {
        public const string Default = GroupName + ".WcabOffices";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class Doctors
    {
        public const string Default = GroupName + ".Doctors";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class DoctorAvailabilities
    {
        public const string Default = GroupName + ".DoctorAvailabilities";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class Patients
    {
        public const string Default = GroupName + ".Patients";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";

        // F1 / Design B (2026-05-29) -- gates the dedicated SSN reveal endpoint
        // (GetFullSsnAsync). Standard payloads carry only the masked last-4;
        // this permission, plus the internal-or-owner check in SsnRevealAccess,
        // is required to retrieve the full value. Granted to the internal roles
        // and (for own-record reveal) the Patient role; never to AA/DA/CE.
        public const string RevealSsn = Default + ".RevealSsn";
    }

    public static class Appointments
    {
        public const string Default = GroupName + ".Appointments";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
        // Phase 2.5 (2026-05-01) -- per-action gates for intake-staff approval
        // and external-user change-request submission. The booking + view
        // flows live under Default / Create / Edit / Delete.
        public const string Approve = Default + ".Approve";
        public const string Reject = Default + ".Reject";
        public const string RequestCancellation = Default + ".RequestCancellation";
        public const string RequestReschedule = Default + ".RequestReschedule";

        /// <summary>
        /// 2026-07-27 -- manually (re-)push an approved appointment to the Case Tracker. A dedicated
        /// gate rather than reusing Approve: re-sending PHI to an external system is a distinct
        /// capability, and the action doubles as the recovery tool for a dead-lettered push, so it
        /// belongs with IT Admin / Staff Supervisor rather than every approver.
        /// </summary>
        public const string PushToCaseTracker = Default + ".PushToCaseTracker";

        /// <summary>
        /// Part 5 (2026-07-28) -- view and retry dead-lettered Case Tracker pushes on the admin screen.
        /// Kept alongside <see cref="PushToCaseTracker"/> because both are Case Tracker integration
        /// capabilities, and the retry action on that screen runs the same push code path. Separate from
        /// it because reading the failure list is a strictly narrower capability than re-sending PHI, so
        /// an operator can be given visibility without the ability to act.
        /// </summary>
        public const string ViewIntegrationDeadLetters = Default + ".ViewIntegrationDeadLetters";
    }

    public static class AppointmentDocuments
    {
        public const string Default = GroupName + ".AppointmentDocuments";
        public const string Create = Default + ".Create";
        public const string Edit = Default + ".Edit";       // W2-11: edit rejection reason / re-action a document.
        public const string Delete = Default + ".Delete";
        public const string Approve = Default + ".Approve"; // W2-11: approve / reject uploaded documents.
    }

    public static class AppointmentPackets
    {
        public const string Default = GroupName + ".AppointmentPackets";
        public const string Regenerate = Default + ".Regenerate";
    }

    public static class AppointmentEmployerDetails
    {
        public const string Default = GroupName + ".AppointmentEmployerDetails";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class ApplicantAttorneys
    {
        public const string Default = GroupName + ".ApplicantAttorneys";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    // UM3/UM4 (2026-06-05): standalone, reusable Claim Examiner master directory.
    public static class ClaimExaminers
    {
        public const string Default = GroupName + ".ClaimExaminers";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentApplicantAttorneys
    {
        public const string Default = GroupName + ".AppointmentApplicantAttorneys";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class DefenseAttorneys
    {
        public const string Default = GroupName + ".DefenseAttorneys";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentDefenseAttorneys
    {
        public const string Default = GroupName + ".AppointmentDefenseAttorneys";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentInjuryDetails
    {
        public const string Default = GroupName + ".AppointmentInjuryDetails";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentBodyParts
    {
        public const string Default = GroupName + ".AppointmentBodyParts";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentClaimExaminers
    {
        public const string Default = GroupName + ".AppointmentClaimExaminers";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    public static class AppointmentPrimaryInsurances
    {
        public const string Default = GroupName + ".AppointmentPrimaryInsurances";
        public const string Edit = Default + ".Edit";
        public const string Create = Default + ".Create";
        public const string Delete = Default + ".Delete";
    }

    /// <summary>
    /// W2-4: read-only access to per-appointment audit history. Audit rows
    /// themselves are immutable so no Create/Edit/Delete children apply.
    /// </summary>
    public static class AppointmentChangeLogs
    {
        public const string Default = GroupName + ".AppointmentChangeLogs";
    }

    /// <summary>
    /// G-08-01 (2026-06-06) -- the Appointment Request Report: a cross-appointment,
    /// PHI-masked operational worklist for internal staff (Intake Staff, Staff
    /// Supervisor, IT Admin). External roles never receive it. <c>Default</c> gates
    /// the read-only grid; <c>Export</c> (G-08-03, 2026-06-06) gates the PDF export
    /// of the same filtered set. Full SSN is never emitted here -- only the masked
    /// last-4; a full reveal still routes through <see cref="Patients.RevealSsn"/>.
    /// </summary>
    public static class Reports
    {
        public const string Default = GroupName + ".Reports";
        public const string Export = Default + ".Export";
    }

    /// <summary>
    /// W2-5: per-AppointmentType field-config admin (Hidden / ReadOnly / DefaultValue).
    /// Default visibility is read-only for non-admin callers (booker form needs Default
    /// to fetch the apply-on-change config); Create/Edit/Delete gate admin actions.
    /// </summary>
    public static class CustomFields
    {
        public const string Default = GroupName + ".CustomFields";
        public const string Create = Default + ".Create";
        public const string Edit = Default + ".Edit";
        public const string Delete = Default + ".Delete";
    }

    public static class SystemParameters
    {
        public const string Default = GroupName + ".SystemParameters";
        public const string Edit = Default + ".Edit";
    }

    /// <summary>
    /// Phase 2.5 (2026-05-01) -- internal approval surface for the
    /// user-submitted cancel / reschedule lifecycle. External roles never
    /// see this group. QA #15 item 4 (2026-07-06) reversed the original
    /// intake read-only tier: IT Admin, Staff Supervisor (as office admin),
    /// and Intake Staff all hold Approve / Reject now.
    /// </summary>
    public static class AppointmentChangeRequests
    {
        public const string Default = GroupName + ".AppointmentChangeRequests";
        public const string Approve = Default + ".Approve";
        public const string Reject = Default + ".Reject";
    }

    /// <summary>
    /// Phase 2.5 (2026-05-01) -- IT Admin manages tenant-scoped notification
    /// templates. Read access is gated to Default; the editor button gates on
    /// Edit. No Create / Delete -- templates are seeded.
    /// </summary>
    public static class NotificationTemplates
    {
        public const string Default = GroupName + ".NotificationTemplates";
        public const string Edit = Default + ".Edit";
    }

    /// <summary>
    /// Phase 5 (2026-05-03) -- IT Admin maintains the master template catalog.
    /// Each Document is a blank PDF/DOCX form that is later linked to one or
    /// more PackageDetails for use in appointment-specific document packets.
    /// Mirrors OLD's <c>spm.Documents</c> CRUD surface.
    /// </summary>
    public static class Documents
    {
        public const string Default = GroupName + ".Documents";
        public const string Create = Default + ".Create";
        public const string Edit = Default + ".Edit";
        public const string Delete = Default + ".Delete";
    }

    /// <summary>
    /// Phase 5 (2026-05-03) -- IT Admin manages per-AppointmentType package
    /// templates and the Documents linked into each. Mirrors OLD's
    /// <c>spm.PackageDetails</c> + <c>spm.DocumentPackages</c> CRUD. The
    /// "one active package per AppointmentType" rule lives in the AppService;
    /// see <c>P:\PatientPortalOld\PatientAppointment.Domain\DocumentManagementModule\PackageDetailDomain.cs</c>:48-53.
    /// <c>ManageDocuments</c> gates Link / Unlink endpoints because those are
    /// distinct user actions (separate from Create/Edit on the package itself).
    /// </summary>
    public static class PackageDetails
    {
        public const string Default = GroupName + ".PackageDetails";
        public const string Create = Default + ".Create";
        public const string Edit = Default + ".Edit";
        public const string Delete = Default + ".Delete";
        public const string ManageDocuments = Default + ".ManageDocuments";
    }

    /// <summary>
    /// Phase 7b (2026-05-03) -- IT Admin / Staff Supervisor toggles which
    /// Locations a Doctor accepts appointments at. Mirrors OLD
    /// <c>DoctorPreferredLocationDomain</c>. <c>Default</c> gates the read
    /// path (consumed by the booking-form Location dropdown);
    /// <c>Toggle</c> gates the upsert / on-off flip.
    /// </summary>
    public static class DoctorPreferredLocations
    {
        public const string Default = GroupName + ".DoctorPreferredLocations";
        public const string Toggle = Default + ".Toggle";
    }

    /// <summary>
    /// 2026-05-15 -- internal staff issue invitations for new external
    /// users to register on the tenant portal. Single nested perm
    /// (<c>InviteExternalUser</c>) under the <c>UserManagement</c>
    /// parent so future invite-management actions (revoke, resend,
    /// invitation-history view) can grow as siblings without
    /// renumbering. Granted to IT Admin, Staff Supervisor, and Clinic
    /// Staff per the role-seeder; external roles intentionally never
    /// receive this permission.
    /// </summary>
    public static class UserManagement
    {
        public const string Default = GroupName + ".UserManagement";
        public const string InviteExternalUser = Default + ".InviteExternalUser";

        /// <summary>
        /// 2026-11-13 -- switch an outside user's login (patient, attorney, paralegal, claim examiner) off and
        /// back on, inside an office. Office Staff Supervisor and admin; never Intake Staff or an external
        /// role. This is deliberately NOT <c>AbpIdentity.Users.Update</c>, which would also let the holder set
        /// any outside user's password.
        /// </summary>
        public const string SwitchOffExternalUser = Default + ".SwitchOffExternalUser";
    }

    /// <summary>
    /// Internal-user creation (Intake Staff, Staff Supervisor).
    /// Registered <c>MultiTenancySides.Both</c> (see
    /// CaseEvaluationPermissionDefinitionProvider) -- IT Admin holds it
    /// host-side, tenant roles hold it within their own tenant; the new
    /// user is placed inside the tenant carried on the input DTO.
    /// Holders (IR1, 2026-06-03): IT Admin (host) and Staff Supervisor
    /// (top tenant role) -- a Supervisor may create Intake Staff and
    /// Staff Supervisors in its tenant. Intake Staff does NOT receive it.
    /// External role creation (Patient / Applicant Attorney / Defense
    /// Attorney / Claim Examiner) is a different surface
    /// (<see cref="UserManagement.InviteExternalUser"/>); IT Admin
    /// self-creation is rejected (IT Admin accounts are seeded only).
    /// </summary>
    /// <summary>
    /// 2026-11-05 -- stop emails to an external person (one case, or all cases at every practice), and turn
    /// them back on. Office: Intake Staff, Staff Supervisor, admin. Host: Staff Supervisor, IT Admin, admin.
    /// Never an external role.
    /// </summary>
    public static class EmailStops
    {
        public const string Default = GroupName + ".EmailStops";
    }

    public static class InternalUsers
    {
        public const string Default = GroupName + ".InternalUsers";
        public const string Create = Default + ".Create";
        public const string Edit = Default + ".Edit";
    }

    /// <summary>
    /// Phase A (2026-05-05) -- per-user signature image upload, replicating
    /// OLD's <c>User.SignatureAWSFilePath</c> profile feature. Internal
    /// staff (Intake Staff / Staff Supervisor / IT Admin) only;
    /// external roles do not have signatures (OLD parity). Used by the
    /// packet-generation flow to stamp the responsible user's signature
    /// on the Patient Packet at <c>##Appointments.Signature##</c>.
    ///
    /// <para><c>ManageOwn</c> gates the upload / download / delete of the
    /// caller's OWN signature -- a permission a user can self-grant via
    /// role membership. There is no separate per-user-target gate because
    /// the AppService scopes every operation to <c>CurrentUser.Id</c>;
    /// internal-only <c>GetByUserIdAsync</c> is hidden via
    /// <c>[RemoteService(IsEnabled = false)]</c> and called by the packet
    /// resolver in-process, so no permission is wired to it.</para>
    /// </summary>
    public static class UserSignatures
    {
        public const string Default = GroupName + ".UserSignatures";
        public const string ManageOwn = Default + ".ManageOwn";
    }

    /// <summary>
    /// Phase D (2026-06-25) -- host-operator office-assignment management. A
    /// host-scoped surface (HOST side) where IT Admin and the host Staff
    /// Supervisor assign / unassign Intake operators to the offices they may
    /// enter. <c>Default</c> gates the read of the assignment list; <c>Manage</c>
    /// gates assign / unassign (which also provisions / revokes the per-office
    /// shadow Intake user). Registered MultiTenancySides.Host because operators
    /// and their assignments live in the host/management database.
    /// </summary>
    public static class IntakeAssignments
    {
        public const string Default = GroupName + ".IntakeAssignments";
        public const string Manage = Default + ".Manage";
    }

    /// <summary>
    /// Phase D (2026-06-25) -- the host Intake operator's switch capability. The
    /// thin host login holds this (and only this office power); it gates (a) the
    /// custom impersonation grant's intake branch -- letting the operator land as
    /// their LIMITED per-office shadow Intake user -- and (b) the read of "my
    /// assigned offices" that populates the office switcher. Registered
    /// MultiTenancySides.Host (the operator is a host user); the per-office
    /// assignment gate (deny-by-default) is the actual office-scope boundary,
    /// enforced server-side in the grant. NOT granted to Supervisor / IT Admin,
    /// who switch in as office admin via Saas.Tenants.Impersonation instead.
    /// </summary>
    public static class IntakeImpersonation
    {
        public const string Default = GroupName + ".IntakeImpersonation";
    }

    /// <summary>
    /// Phase E (2026-06-25) -- per-office branding (display name + logo).
    /// <c>Default</c> gates reading the host-side central per-office branding list;
    /// <c>Edit</c> gates set-name / upload-logo / remove-logo. Registered
    /// MultiTenancySides.Both: the host operators (IT Admin, host Staff Supervisor)
    /// edit any office centrally from the host surface, and the per-office <c>admin</c>
    /// role edits its own office while a host operator is impersonating it. The public
    /// GetBranding + logo-serve endpoints are AllowAnonymous (tenant resolved by
    /// subdomain, so the login page + SPA boot can read pre-auth) and are NOT gated by
    /// this permission.
    /// </summary>
    public static class Branding
    {
        public const string Default = GroupName + ".Branding";
        public const string Edit = Default + ".Edit";
    }

    /// <summary>
    /// 2026-09-24 -- manage Case Tracker delivery for every office from the host: retry a failed push
    /// and read or switch each office's push setting. Registered MultiTenancySides.Host, so ABP never
    /// grants it inside an office. It is separate from <see cref="Appointments.PushToCaseTracker"/>,
    /// which stays Both-sided because it also gates the in-office, per-appointment push button. Keeping
    /// the host-wide actions on their own Host-only permission means no office-side grant can open them.
    /// </summary>
    public static class CaseTrackerIntegration
    {
        public const string Default = GroupName + ".CaseTrackerIntegration";

        /// <summary>
        /// 2026-10-26 -- connect an office to the Case Tracker or disconnect it. Split from
        /// <see cref="Default"/> so the host Staff Supervisor keeps seeing the offices and the failures
        /// (and retrying them) without being able to start or stop an office's delivery: only the System
        /// owner (host admin) and IT Admin hold it. Host-only, like its parent.
        /// </summary>
        public const string ManageConnection = Default + ".ManageConnection";
    }

    /// <summary>
    /// 2026-12-21 -- large file uploads (release 2). <see cref="Default"/> lets host staff SEE which offices
    /// have the per-office switch on; <see cref="ManageLargeFiles"/> turns it on or off. Both are
    /// registered MultiTenancySides.Host, so ABP never grants them inside an office: whether an office is
    /// ready for large uploads depends on the server's disk and the Case Tracker, which an office cannot
    /// judge. Only the System owner (host admin) and IT Admin hold ManageLargeFiles, NOT the Staff Supervisor.
    /// </summary>
    public static class Uploads
    {
        public const string Default = GroupName + ".Uploads";

        public const string ManageLargeFiles = Default + ".ManageLargeFiles";
    }

    /// <summary>
    /// 2026-09-28 -- open the technical consoles: the background job dashboard (<c>/hangfire</c>) and
    /// the health UI (<c>/health-ui</c> and its <c>/health-api</c>). Both show and manage state for
    /// every office, so the permission is registered MultiTenancySides.Host and ABP never grants it
    /// inside an office. Granted to IT Admin; the host admin role receives it from ABP's permission
    /// seeding. Development keeps both consoles open for local work.
    /// </summary>
    public static class BackgroundJobsDashboard
    {
        public const string Default = GroupName + ".BackgroundJobsDashboard";
    }
}