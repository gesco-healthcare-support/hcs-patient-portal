using HealthcareSupport.CaseEvaluation.AppointmentApplicantAttorneys;
using HealthcareSupport.CaseEvaluation.ApplicantAttorneys;
using HealthcareSupport.CaseEvaluation.ClaimExaminers;
using HealthcareSupport.CaseEvaluation.AppointmentDefenseAttorneys;
using HealthcareSupport.CaseEvaluation.DefenseAttorneys;
using HealthcareSupport.CaseEvaluation.AppointmentInjuryDetails;
using HealthcareSupport.CaseEvaluation.AppointmentBodyParts;
using HealthcareSupport.CaseEvaluation.AppointmentClaimExaminers;
using HealthcareSupport.CaseEvaluation.AppointmentPrimaryInsurances;
using HealthcareSupport.CaseEvaluation.AppointmentAccessors;
using HealthcareSupport.CaseEvaluation.AppointmentEmployerDetails;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.AppointmentTypeFieldConfigs;
using HealthcareSupport.CaseEvaluation.SystemParameters;
using HealthcareSupport.CaseEvaluation.CustomFields;
using HealthcareSupport.CaseEvaluation.Documents;
using HealthcareSupport.CaseEvaluation.DoctorPreferredLocations;
using HealthcareSupport.CaseEvaluation.PackageDetails;
using HealthcareSupport.CaseEvaluation.NotificationTemplates;
using HealthcareSupport.CaseEvaluation.Invitations;
using HealthcareSupport.CaseEvaluation.UserQueries;
using HealthcareSupport.CaseEvaluation.AppointmentChangeRequests;
using HealthcareSupport.CaseEvaluation.AppointmentInfoRequests;
using HealthcareSupport.CaseEvaluation.Patients;
using HealthcareSupport.CaseEvaluation.DoctorAvailabilities;
using HealthcareSupport.CaseEvaluation.WcabOffices;
using HealthcareSupport.CaseEvaluation.Doctors;
using Volo.Abp.Identity;
using Volo.Saas.Tenants;
using HealthcareSupport.CaseEvaluation.Locations;
using HealthcareSupport.CaseEvaluation.AppointmentLanguages;
using HealthcareSupport.CaseEvaluation.AppointmentStatuses;
using HealthcareSupport.CaseEvaluation.AppointmentDocumentTypes;
using HealthcareSupport.CaseEvaluation.AppointmentDrafts;
using HealthcareSupport.CaseEvaluation.AppointmentTypes;
using HealthcareSupport.CaseEvaluation.States;
using HealthcareSupport.CaseEvaluation.HostOperators;
using HealthcareSupport.CaseEvaluation.Branding;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker;
using HealthcareSupport.CaseEvaluation.Notifications;
using HealthcareSupport.CaseEvaluation.Notifications.Outbox;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.MultiTenancy;

namespace HealthcareSupport.CaseEvaluation.EntityFrameworkCore;

/// <summary>
/// Entity configuration shared by <see cref="CaseEvaluationDbContext"/> (the host database)
/// and <see cref="CaseEvaluationTenantDbContext"/> (the per-office databases).
///
/// <para>ABP's database-per-tenant layout needs the same model declared for both contexts, and
/// before this file existed it was declared twice -- the two contexts were 80% and 85%
/// duplicates of each other. That is not merely repetition: it is how the host and office
/// schemas silently drift apart, which has bitten this project before. One definition, two
/// callers.</para>
///
/// <para>What deliberately does NOT live here: the <c>HasOne&lt;Tenant&gt;()</c> foreign keys on
/// Doctor and Patient, because the Saas <c>Tenant</c> table exists only in the host database;
/// Doctor's child collections, which only the tenant context declares; and the two host-only
/// entities. Each context adds its own after calling in here.</para>
/// </summary>
internal static class CaseEvaluationSharedModelConfiguration
{
    // S1192: the tenant discriminator column, named 25 times. Not nameof(
    // IMultiTenant.TenantId) because the EF column name is a SCHEMA fact -- if the
    // interface property were ever renamed, nameof would silently rename the column
    // and every existing database would stop matching. A constant keeps the two
    // independent, which is what a migration-bearing name needs.
    private const string TenantIdColumn = "TenantId";

    // The partial-index predicate shared by the tenant-scoped unique indexes.
    private const string TenantScopedSoftDeleteFilter =
        "[TenantId] IS NOT NULL AND [IsDeleted] = 0";

    /// <summary>
    /// Entities configured unconditionally in both the host and office databases.
    /// </summary>
    internal static void ConfigureCaseEvaluationShared(this ModelBuilder builder)
    {
        // Office-owned catalog (db-per-office): Location is IMultiTenant, so it
        // lives in BOTH the host and tenant DBs -- NOT wrapped in IsHostDatabase
        // (matching the AppointmentDocumentType precedent). Clinic locations are
        // specific to each office; no seeded defaults.
        builder.Entity<Location>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Locations", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(Location.Name)).IsRequired().HasMaxLength(LocationConsts.NameMaxLength);
            b.Property(x => x.Address).HasColumnName(nameof(Location.Address)).HasMaxLength(LocationConsts.AddressMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(Location.City)).HasMaxLength(LocationConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(Location.ZipCode)).HasMaxLength(LocationConsts.ZipCodeMaxLength);
            b.Property(x => x.ParkingFee).HasColumnName(nameof(Location.ParkingFee)).HasPrecision(18, 2);
            b.Property(x => x.IsActive).HasColumnName(nameof(Location.IsActive));
            // #11 (task_59b8c23a): Facility ID -- required external identifier, unique per office.
            // Default '' keeps existing rows + non-app construction valid; the filtered unique
            // index enforces uniqueness only over real (non-empty) values.
            b.Property(x => x.FacilityId).HasColumnName(nameof(Location.FacilityId)).IsRequired().HasMaxLength(LocationConsts.FacilityIdMaxLength).HasDefaultValue(string.Empty);
            b.HasIndex(x => x.FacilityId).IsUnique().HasFilter("[FacilityId] <> '' AND [IsDeleted] = 0");
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
        });

        // I3 (2026-06-08): Location <-> AppointmentType M2M (replaces the single
        // AppointmentTypeId FK). The join itself is not IMultiTenant; its rows
        // follow the parent Location's tenant via the required navigation.
        builder.Entity<LocationAppointmentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "LocationAppointmentType", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.LocationId, x.AppointmentTypeId });
            b.HasOne<Location>()
                .WithMany(x => x.AppointmentTypes)
                .HasForeignKey(x => x.LocationId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.AppointmentType)
                .WithMany()
                .HasForeignKey(x => x.AppointmentTypeId)
                .IsRequired()
                .OnDelete(DeleteBehavior.NoAction);
        });

        // Office-owned catalog (db-per-office): WcabOffice is IMultiTenant, so it
        // lives in BOTH DBs -- NOT wrapped in IsHostDatabase. Seeded with base
        // defaults per office; the office may add/edit/disable entries.
        builder.Entity<WcabOffice>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "WcabOffices", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(WcabOffice.Name)).IsRequired().HasMaxLength(WcabOfficeConsts.NameMaxLength);
            b.Property(x => x.Abbreviation).HasColumnName(nameof(WcabOffice.Abbreviation)).IsRequired().HasMaxLength(WcabOfficeConsts.AbbreviationMaxLength);
            b.Property(x => x.Address).HasColumnName(nameof(WcabOffice.Address)).HasMaxLength(WcabOfficeConsts.AddressMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(WcabOffice.City)).HasMaxLength(WcabOfficeConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(WcabOffice.ZipCode)).HasMaxLength(WcabOfficeConsts.ZipCodeMaxLength);
            b.Property(x => x.IsActive).HasColumnName(nameof(WcabOffice.IsActive));
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
        });

        // Reference list (db-per-office): AppointmentStatus is IMultiTenant, so it
        // lives in BOTH DBs -- NOT wrapped in IsHostDatabase. Seeded identically
        // per office; not office-editable.
        builder.Entity<AppointmentStatus>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentStatuses", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentStatus.Name)).IsRequired().HasMaxLength(AppointmentStatusConsts.NameMaxLength);
        });

        // G-03-01: tenant-scoped document-category master. IMultiTenant, so it
        // lives in BOTH the host and tenant DBs -- NOT wrapped in IsHostDatabase.
        // #4 (2026-06-19): the per-row AppointmentTypeId was replaced by a M2M
        // join (AppointmentDocumentTypeAppointmentType) + the AppliesToAll flag.
        builder.Entity<AppointmentDocumentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocumentTypes", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentDocumentType.Name)).IsRequired().HasMaxLength(AppointmentDocumentTypeConsts.NameMaxLength);
            b.Property(x => x.AppliesToAll).HasColumnName("AppliesToAll");
            b.Property(x => x.IsSystem).HasColumnName("IsSystem");
            b.Property(x => x.IsActive).HasColumnName("IsActive");
            b.HasIndex(x => new { x.TenantId, x.Name });
        });

        // #15 (2026-06-22): self-scoped booking-draft store. IMultiTenant, so it
        // lives in BOTH DBs -- NOT wrapped in IsHostDatabase. PayloadJson is an
        // unbounded PHI blob (nvarchar(max)); the (TenantId, CreatorId) index
        // serves the one-draft-per-user lookup and LastSavedTime the TTL purge.
        builder.Entity<AppointmentDraft>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDrafts", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.PayloadJson).HasColumnName("PayloadJson").IsRequired();
            b.Property(x => x.CurrentStep).HasColumnName("CurrentStep");
            b.Property(x => x.Label).HasColumnName("Label").HasMaxLength(AppointmentDraftConsts.LabelMaxLength);
            b.Property(x => x.LastSavedTime).HasColumnName("LastSavedTime");
            b.HasIndex(x => new { x.TenantId, x.CreatorId });
            b.HasIndex(x => x.LastSavedTime);
        });

        // QA item 7: per-office in-app notifications (verbatim mirror of the tenant
        // context block per the dual-DbContext convention). IMultiTenant; the
        // (TenantId, RecipientUserId, IsRead) index backs the unread-count + my-list.
        builder.Entity<AppNotification>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppNotifications", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.RecipientUserId).HasColumnName(nameof(AppNotification.RecipientUserId)).IsRequired();
            b.Property(x => x.NotificationType).HasColumnName(nameof(AppNotification.NotificationType)).IsRequired();
            b.Property(x => x.Title).HasColumnName(nameof(AppNotification.Title)).IsRequired().HasMaxLength(AppNotificationConsts.TitleMaxLength);
            b.Property(x => x.Body).HasColumnName(nameof(AppNotification.Body)).IsRequired().HasMaxLength(AppNotificationConsts.BodyMaxLength);
            b.Property(x => x.Url).HasColumnName(nameof(AppNotification.Url)).HasMaxLength(AppNotificationConsts.UrlMaxLength);
            b.Property(x => x.IsRead).HasColumnName(nameof(AppNotification.IsRead));
            b.Property(x => x.ReadTime).HasColumnName(nameof(AppNotification.ReadTime));
            b.HasIndex(x => new { x.TenantId, x.RecipientUserId, x.IsRead });
        });

        // Phase 2 (T9): durable per-recipient email outbox (delivery ledger).
        // Mirrors the tenant-context block verbatim per the dual-DbContext
        // convention so the shared AppNotificationOutboxItems table is
        // column-identical across host + office DBs.
        builder.Entity<NotificationOutboxItem>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "NotificationOutboxItems", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.To).HasColumnName(nameof(NotificationOutboxItem.To)).IsRequired().HasMaxLength(NotificationOutboxConsts.ToMaxLength);
            b.Property(x => x.Cc).HasColumnName(nameof(NotificationOutboxItem.Cc));
            b.Property(x => x.Subject).HasColumnName(nameof(NotificationOutboxItem.Subject)).IsRequired().HasMaxLength(NotificationOutboxConsts.SubjectMaxLength);
            b.Property(x => x.Body).HasColumnName(nameof(NotificationOutboxItem.Body)).IsRequired();
            b.Property(x => x.IsBodyHtml).HasColumnName(nameof(NotificationOutboxItem.IsBodyHtml));
            b.Property(x => x.Context).HasColumnName(nameof(NotificationOutboxItem.Context)).IsRequired().HasMaxLength(NotificationOutboxConsts.ContextMaxLength);
            b.Property(x => x.IdempotencyKey).HasColumnName(nameof(NotificationOutboxItem.IdempotencyKey)).IsRequired().HasMaxLength(NotificationOutboxConsts.IdempotencyKeyMaxLength);
            b.Property(x => x.PacketAppointmentId).HasColumnName(nameof(NotificationOutboxItem.PacketAppointmentId));
            b.Property(x => x.PacketId).HasColumnName(nameof(NotificationOutboxItem.PacketId));
            b.Property(x => x.PacketKind).HasColumnName(nameof(NotificationOutboxItem.PacketKind));
            b.Property(x => x.Status).HasColumnName(nameof(NotificationOutboxItem.Status));
            b.Property(x => x.AttemptCount).HasColumnName(nameof(NotificationOutboxItem.AttemptCount));
            b.Property(x => x.MaxAttempts).HasColumnName(nameof(NotificationOutboxItem.MaxAttempts));
            b.Property(x => x.NextAttemptAt).HasColumnName(nameof(NotificationOutboxItem.NextAttemptAt));
            b.Property(x => x.LockedUntil).HasColumnName(nameof(NotificationOutboxItem.LockedUntil));
            b.Property(x => x.SentAt).HasColumnName(nameof(NotificationOutboxItem.SentAt));
            b.Property(x => x.LastError).HasColumnName(nameof(NotificationOutboxItem.LastError)).HasMaxLength(NotificationOutboxConsts.LastErrorMaxLength);
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique().HasFilter("[IsDeleted] = 0 AND [TenantId] IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.Status, x.NextAttemptAt });
        });

        // Case Tracker outbound ledger. Configured identically here and in
        // CaseEvaluationTenantDbContext so the shared AppIntegrationOutboxItems table is
        // column-identical across host + office DBs.
        builder.Entity<IntegrationOutboxItem>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "IntegrationOutboxItems", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.MessageType).HasColumnName(nameof(IntegrationOutboxItem.MessageType));
            b.Property(x => x.TargetPath).HasColumnName(nameof(IntegrationOutboxItem.TargetPath)).IsRequired().HasMaxLength(IntegrationOutboxConsts.TargetPathMaxLength);
            b.Property(x => x.AppointmentId).HasColumnName(nameof(IntegrationOutboxItem.AppointmentId));
            b.Property(x => x.Payload).HasColumnName(nameof(IntegrationOutboxItem.Payload)).IsRequired();
            b.Property(x => x.IdempotencyKey).HasColumnName(nameof(IntegrationOutboxItem.IdempotencyKey)).IsRequired().HasMaxLength(IntegrationOutboxConsts.IdempotencyKeyMaxLength);
            b.Property(x => x.Status).HasColumnName(nameof(IntegrationOutboxItem.Status));
            b.Property(x => x.AttemptCount).HasColumnName(nameof(IntegrationOutboxItem.AttemptCount));
            b.Property(x => x.MaxAttempts).HasColumnName(nameof(IntegrationOutboxItem.MaxAttempts));
            b.Property(x => x.NextAttemptAt).HasColumnName(nameof(IntegrationOutboxItem.NextAttemptAt));
            b.Property(x => x.LockedUntil).HasColumnName(nameof(IntegrationOutboxItem.LockedUntil));
            b.Property(x => x.SentAt).HasColumnName(nameof(IntegrationOutboxItem.SentAt));
            b.Property(x => x.LastError).HasColumnName(nameof(IntegrationOutboxItem.LastError)).HasMaxLength(IntegrationOutboxConsts.LastErrorMaxLength);
            // Part 5: alert throttle + human-resolution audit. Nullable, so no default is needed.
            b.Property(x => x.AlertedAt).HasColumnName(nameof(IntegrationOutboxItem.AlertedAt));
            b.Property(x => x.ResolvedAt).HasColumnName(nameof(IntegrationOutboxItem.ResolvedAt));
            // #917: the 24-hour retry window is measured from the first failure, and the early-warning
            // email needs its own once-only stamp. Nullable, so existing rows need no backfill.
            b.Property(x => x.FirstFailedAt).HasColumnName(nameof(IntegrationOutboxItem.FirstFailedAt));
            b.Property(x => x.EarlyWarnedAt).HasColumnName(nameof(IntegrationOutboxItem.EarlyWarnedAt));
            // #927: the changes feed's cursor. A SHADOW property because only the feed's SQL reads it. Generated
            // by SQL Server on every insert and update, but NOT a concurrency token -- IsRowVersion() would make
            // every outbox save an optimistic-concurrency check. Nullable only because the SQLite test rig cannot
            // generate it; SQL Server fills it for every row, including rows that exist when it is added.
            b.Property<byte[]?>(CaseTrackerFeedConsts.ChangeVersionColumn)
                .HasColumnName(CaseTrackerFeedConsts.ChangeVersionColumn)
                .HasColumnType("rowversion")
                .ValueGeneratedOnAddOrUpdate();
            b.HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique().HasFilter("[IsDeleted] = 0 AND [TenantId] IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.Status, x.NextAttemptAt });
            // Staff search the dead-letter view by appointment.
            b.HasIndex(x => new { x.TenantId, x.AppointmentId });
            // #927: the feed reads one office's Pending rows in cursor order.
            b.HasIndex(nameof(IntegrationOutboxItem.TenantId), nameof(IntegrationOutboxItem.Status), CaseTrackerFeedConsts.ChangeVersionColumn);
        });

        // #927: one office's feed position, and the record that switches it from push to feed. Mapped in both
        // contexts like the outbox it describes, so it lives in each office's own database beside those rows.
        builder.Entity<CaseTrackerFeedState>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "CaseTrackerFeedStates", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.IsActive).HasColumnName(nameof(CaseTrackerFeedState.IsActive));
            b.Property(x => x.FloorPosition).HasColumnName(nameof(CaseTrackerFeedState.FloorPosition));
            b.Property(x => x.AcknowledgedPosition).HasColumnName(nameof(CaseTrackerFeedState.AcknowledgedPosition));
            b.Property(x => x.HighestIssuedPosition).HasColumnName(nameof(CaseTrackerFeedState.HighestIssuedPosition));
            b.Property(x => x.StartedAt).HasColumnName(nameof(CaseTrackerFeedState.StartedAt));
            b.Property(x => x.StoppedAt).HasColumnName(nameof(CaseTrackerFeedState.StoppedAt));
            b.Property(x => x.LastRequestAt).HasColumnName(nameof(CaseTrackerFeedState.LastRequestAt));
            b.Property(x => x.LastAdvancedAt).HasColumnName(nameof(CaseTrackerFeedState.LastAdvancedAt));
            b.Property(x => x.SilenceAlertedAt).HasColumnName(nameof(CaseTrackerFeedState.SilenceAlertedAt));
            b.Property(x => x.StallAlertedAt).HasColumnName(nameof(CaseTrackerFeedState.StallAlertedAt));
            b.Property(x => x.CursorAheadAlertedAt).HasColumnName(nameof(CaseTrackerFeedState.CursorAheadAlertedAt));
            b.HasIndex(x => x.TenantId).IsUnique().HasFilter("[TenantId] IS NOT NULL");
        });

        // #4 (2026-06-19): document-category <-> appointment-type M2M. Like the
        // parent it lives in BOTH DBs; AppointmentTypeId is a loose Guid (no FK)
        // because AppointmentType is host-only. The soft-delete filter mirrors
        // the principal so EF does not warn about a navigation inconsistency; the
        // parent's IMultiTenant filter follows through the required navigation.
        builder.Entity<AppointmentDocumentTypeAppointmentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocumentTypeAppointmentType", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.AppointmentDocumentTypeId, x.AppointmentTypeId });
            b.HasOne(x => x.AppointmentDocumentType)
                .WithMany(x => x.AppointmentTypes)
                .HasForeignKey(x => x.AppointmentDocumentTypeId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => x.AppointmentTypeId);
            b.HasQueryFilter(x => !x.AppointmentDocumentType.IsDeleted);
        });

        // Office-owned catalog (db-per-office): AppointmentType is IMultiTenant, so
        // it lives in BOTH DBs -- NOT wrapped in IsHostDatabase. Seeded with the
        // AME/IME/PQME defaults per office; the office may add or disable types.
        builder.Entity<AppointmentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentTypes", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentType.Name)).IsRequired().HasMaxLength(AppointmentTypeConsts.NameMaxLength);
            b.Property(x => x.Description).HasColumnName(nameof(AppointmentType.Description)).HasMaxLength(AppointmentTypeConsts.DescriptionMaxLength);
            b.Property(x => x.EvaluationType).HasColumnName(nameof(AppointmentType.EvaluationType));
            b.Property(x => x.MaxTimeCategory).HasColumnName(nameof(AppointmentType.MaxTimeCategory));
        });

        // Reference list (db-per-office): AppointmentLanguage is IMultiTenant, so it
        // lives in BOTH DBs -- NOT wrapped in IsHostDatabase. Seeded identically
        // per office; not office-editable.
        builder.Entity<AppointmentLanguage>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentLanguages", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentLanguage.Name)).IsRequired().HasMaxLength(AppointmentLanguageConsts.NameMaxLength);
        });

        builder.Entity<DoctorAvailability>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DoctorAvailabilities", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(DoctorAvailability.TenantId));
            b.Property(x => x.AvailableDate).HasColumnName(nameof(DoctorAvailability.AvailableDate));
            b.Property(x => x.FromTime).HasColumnName(nameof(DoctorAvailability.FromTime));
            b.Property(x => x.ToTime).HasColumnName(nameof(DoctorAvailability.ToTime));
            b.Property(x => x.BookingStatusId).HasColumnName(nameof(DoctorAvailability.BookingStatusId));
            // 2026-05-15 (locked 2026-05-27) -- new-slot default capacity = 3.
            // Internal staff may override per slot during generation. Plan 3's
            // bookable predicate enforces (Capacity - activeAppointmentCount) > 0.
            b.Property(x => x.Capacity)
                .HasColumnName(nameof(DoctorAvailability.Capacity))
                .IsRequired()
                .HasDefaultValue(3);
            b.HasOne<Location>().WithMany().IsRequired().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.NoAction);
            // AppointmentTypeId removed -- see DoctorAvailabilityAppointmentType join below.
            // 2026-09-11 -- slot identity. The BACKSTOP behind DoctorAvailabilityManager's clash
            // check: the guard closes the ordinary path, this closes the race where two concurrent
            // creates both find nothing and both insert.
            //
            // AppointmentTypeId is deliberately absent -- it was removed from the slot in the
            // 2026-05-15 rework, so slots are appointment-type-agnostic and the M2M carries type.
            // Capacity is absent too: it governs appointments-per-slot, not slot identity.
            //
            // The filter excludes soft-deleted rows for the same reason as
            // Fix_UniqueIndexesExcludeSoftDeleted (2026-08-21): a deleted row still occupying the
            // key made every later insert fail.
            //
            // Exact on AvailableDate only because the domain now stores the date component alone;
            // rows written before that change keep any stray time and this index cannot speak
            // for them.
            b.HasIndex(x => new { x.TenantId, x.LocationId, x.AvailableDate, x.FromTime, x.ToTime })
                .IsUnique()
                .HasFilter(TenantScopedSoftDeleteFilter)
                .HasDatabaseName("IX_AppDoctorAvailabilities_Slot_Identity");
        });

        // 2026-05-15 -- M2M join between DoctorAvailability and AppointmentType
        // (replaces the single AppointmentTypeId FK). Empty set means "any
        // type accepted". TenantId mirrors the parent slot.
        builder.Entity<DoctorAvailabilityAppointmentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DoctorAvailabilityAppointmentType", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(DoctorAvailabilityAppointmentType.TenantId));
            b.HasKey(x => new { x.DoctorAvailabilityId, x.AppointmentTypeId });
            b.HasOne(x => x.DoctorAvailability)
                .WithMany(x => x.AppointmentTypes)
                .HasForeignKey(x => x.DoctorAvailabilityId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.AppointmentType)
                .WithMany()
                .HasForeignKey(x => x.AppointmentTypeId)
                .IsRequired()
                .OnDelete(DeleteBehavior.NoAction);
            b.HasIndex(x => new { x.DoctorAvailabilityId, x.AppointmentTypeId });
            // Mirror parent's soft-delete filter -- slot is soft-deletable.
            b.HasQueryFilter(x => !x.DoctorAvailability.IsDeleted);
        });

        // Phase 7b (2026-05-03) -- Doctor-Location preference toggle.
        builder.Entity<DoctorPreferredLocation>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DoctorPreferredLocations", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.DoctorId, x.LocationId });
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.DoctorId).HasColumnName(nameof(DoctorPreferredLocation.DoctorId));
            b.Property(x => x.LocationId).HasColumnName(nameof(DoctorPreferredLocation.LocationId));
            b.Property(x => x.IsActive).HasColumnName(nameof(DoctorPreferredLocation.IsActive));
            b.HasIndex(x => new { x.DoctorId, x.IsActive });
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<Doctor>().WithMany().HasForeignKey(x => x.DoctorId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<Appointment>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Appointments", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(Appointment.TenantId));
            b.Property(x => x.PanelNumber).HasColumnName(nameof(Appointment.PanelNumber)).HasMaxLength(AppointmentConsts.PanelNumberMaxLength);
            b.Property(x => x.AppointmentDate).HasColumnName(nameof(Appointment.AppointmentDate));
            b.Property(x => x.IsPatientAlreadyExist).HasColumnName(nameof(Appointment.IsPatientAlreadyExist));
            b.Property(x => x.RequestConfirmationNumber).HasColumnName(nameof(Appointment.RequestConfirmationNumber)).IsRequired().HasMaxLength(AppointmentConsts.RequestConfirmationNumberMaxLength);
            b.Property(x => x.DueDate).HasColumnName(nameof(Appointment.DueDate));
            b.Property(x => x.InternalUserComments).HasColumnName(nameof(Appointment.InternalUserComments)).HasMaxLength(AppointmentConsts.InternalUserCommentsMaxLength);
            b.Property(x => x.AppointmentApproveDate).HasColumnName(nameof(Appointment.AppointmentApproveDate));
            b.Property(x => x.AppointmentStatus).HasColumnName(nameof(Appointment.AppointmentStatus));
            b.Property(x => x.PatientEmail).HasColumnName(nameof(Appointment.PatientEmail)).HasMaxLength(AppointmentConsts.PartyEmailMaxLength);
            // Patient snapshot (item 5, 2026-08-14) -- booked-time copy of the patient's
            // demographics, so editing the shared Patient row cannot rewrite what a prior
            // appointment reports. Nullable throughout: null means "booked before this
            // shipped", and AppointmentPatientSnapshotResolver falls back to the live row.
            b.Property(x => x.PatientFirstName).HasColumnName(nameof(Appointment.PatientFirstName)).HasMaxLength(PatientConsts.FirstNameMaxLength);
            b.Property(x => x.PatientMiddleName).HasColumnName(nameof(Appointment.PatientMiddleName)).HasMaxLength(PatientConsts.MiddleNameMaxLength);
            b.Property(x => x.PatientLastName).HasColumnName(nameof(Appointment.PatientLastName)).HasMaxLength(PatientConsts.LastNameMaxLength);
            b.Property(x => x.PatientDateOfBirth).HasColumnName(nameof(Appointment.PatientDateOfBirth));
            b.Property(x => x.PatientSocialSecurityNumber).HasColumnName(nameof(Appointment.PatientSocialSecurityNumber)).HasMaxLength(PatientConsts.SocialSecurityNumberMaxLength);
            b.Property(x => x.PatientPhoneNumber).HasColumnName(nameof(Appointment.PatientPhoneNumber)).HasMaxLength(PatientConsts.PhoneNumberMaxLength);
            b.Property(x => x.PatientCellPhoneNumber).HasColumnName(nameof(Appointment.PatientCellPhoneNumber)).HasMaxLength(PatientConsts.CellPhoneNumberMaxLength);
            b.Property(x => x.PatientPhoneNumberTypeId).HasColumnName(nameof(Appointment.PatientPhoneNumberTypeId));
            b.Property(x => x.PatientStreet).HasColumnName(nameof(Appointment.PatientStreet)).HasMaxLength(PatientConsts.StreetMaxLength);
            b.Property(x => x.PatientApptNumber).HasColumnName(nameof(Appointment.PatientApptNumber)).HasMaxLength(PatientConsts.ApptNumberMaxLength);
            b.Property(x => x.PatientCity).HasColumnName(nameof(Appointment.PatientCity)).HasMaxLength(PatientConsts.CityMaxLength);
            b.Property(x => x.PatientStateId).HasColumnName(nameof(Appointment.PatientStateId));
            b.Property(x => x.PatientZipCode).HasColumnName(nameof(Appointment.PatientZipCode)).HasMaxLength(PatientConsts.ZipCodeMaxLength);
            b.Property(x => x.PatientGenderId).HasColumnName(nameof(Appointment.PatientGenderId));
            b.Property(x => x.PatientInterpreterVendorName).HasColumnName(nameof(Appointment.PatientInterpreterVendorName)).HasMaxLength(PatientConsts.InterpreterVendorNameMaxLength);
            b.Property(x => x.ApplicantAttorneyEmail).HasColumnName(nameof(Appointment.ApplicantAttorneyEmail)).HasMaxLength(AppointmentConsts.PartyEmailMaxLength);
            b.Property(x => x.DefenseAttorneyEmail).HasColumnName(nameof(Appointment.DefenseAttorneyEmail)).HasMaxLength(AppointmentConsts.PartyEmailMaxLength);
            b.Property(x => x.ClaimExaminerEmail).HasColumnName(nameof(Appointment.ClaimExaminerEmail)).HasMaxLength(AppointmentConsts.PartyEmailMaxLength);
            // #9 attorney snapshot (2026-06-19): booking-time name/firm/contact copy.
            // Widths mirror the master consts so a snapshot never truncates the source.
            b.Property(x => x.ApplicantAttorneyFirstName).HasColumnName(nameof(Appointment.ApplicantAttorneyFirstName)).HasMaxLength(ApplicantAttorneyConsts.FirstNameMaxLength);
            b.Property(x => x.ApplicantAttorneyLastName).HasColumnName(nameof(Appointment.ApplicantAttorneyLastName)).HasMaxLength(ApplicantAttorneyConsts.LastNameMaxLength);
            b.Property(x => x.ApplicantAttorneyFirmName).HasColumnName(nameof(Appointment.ApplicantAttorneyFirmName)).HasMaxLength(ApplicantAttorneyConsts.FirmNameMaxLength);
            b.Property(x => x.ApplicantAttorneyWebAddress).HasColumnName(nameof(Appointment.ApplicantAttorneyWebAddress)).HasMaxLength(ApplicantAttorneyConsts.WebAddressMaxLength);
            b.Property(x => x.ApplicantAttorneyPhoneNumber).HasColumnName(nameof(Appointment.ApplicantAttorneyPhoneNumber)).HasMaxLength(ApplicantAttorneyConsts.PhoneNumberMaxLength);
            b.Property(x => x.ApplicantAttorneyFaxNumber).HasColumnName(nameof(Appointment.ApplicantAttorneyFaxNumber)).HasMaxLength(ApplicantAttorneyConsts.FaxNumberMaxLength);
            b.Property(x => x.ApplicantAttorneyStreet).HasColumnName(nameof(Appointment.ApplicantAttorneyStreet)).HasMaxLength(ApplicantAttorneyConsts.StreetMaxLength);
            b.Property(x => x.ApplicantAttorneyCity).HasColumnName(nameof(Appointment.ApplicantAttorneyCity)).HasMaxLength(ApplicantAttorneyConsts.CityMaxLength);
            b.Property(x => x.ApplicantAttorneyStateId).HasColumnName(nameof(Appointment.ApplicantAttorneyStateId));
            b.Property(x => x.ApplicantAttorneyZipCode).HasColumnName(nameof(Appointment.ApplicantAttorneyZipCode)).HasMaxLength(ApplicantAttorneyConsts.ZipCodeMaxLength);
            b.Property(x => x.DefenseAttorneyFirstName).HasColumnName(nameof(Appointment.DefenseAttorneyFirstName)).HasMaxLength(DefenseAttorneyConsts.FirstNameMaxLength);
            b.Property(x => x.DefenseAttorneyLastName).HasColumnName(nameof(Appointment.DefenseAttorneyLastName)).HasMaxLength(DefenseAttorneyConsts.LastNameMaxLength);
            b.Property(x => x.DefenseAttorneyFirmName).HasColumnName(nameof(Appointment.DefenseAttorneyFirmName)).HasMaxLength(DefenseAttorneyConsts.FirmNameMaxLength);
            b.Property(x => x.DefenseAttorneyWebAddress).HasColumnName(nameof(Appointment.DefenseAttorneyWebAddress)).HasMaxLength(DefenseAttorneyConsts.WebAddressMaxLength);
            b.Property(x => x.DefenseAttorneyPhoneNumber).HasColumnName(nameof(Appointment.DefenseAttorneyPhoneNumber)).HasMaxLength(DefenseAttorneyConsts.PhoneNumberMaxLength);
            b.Property(x => x.DefenseAttorneyFaxNumber).HasColumnName(nameof(Appointment.DefenseAttorneyFaxNumber)).HasMaxLength(DefenseAttorneyConsts.FaxNumberMaxLength);
            b.Property(x => x.DefenseAttorneyStreet).HasColumnName(nameof(Appointment.DefenseAttorneyStreet)).HasMaxLength(DefenseAttorneyConsts.StreetMaxLength);
            b.Property(x => x.DefenseAttorneyCity).HasColumnName(nameof(Appointment.DefenseAttorneyCity)).HasMaxLength(DefenseAttorneyConsts.CityMaxLength);
            b.Property(x => x.DefenseAttorneyStateId).HasColumnName(nameof(Appointment.DefenseAttorneyStateId));
            b.Property(x => x.DefenseAttorneyZipCode).HasColumnName(nameof(Appointment.DefenseAttorneyZipCode)).HasMaxLength(DefenseAttorneyConsts.ZipCodeMaxLength);
            b.Property(x => x.RefferedBy).HasColumnName(nameof(Appointment.RefferedBy)).HasMaxLength(AppointmentConsts.RefferedByMaxLength);
            b.Property(x => x.OriginalAppointmentId).HasColumnName(nameof(Appointment.OriginalAppointmentId));
            // Phase 4d (2026-08-05): the RESCHEDULE chain, kept separate from OriginalAppointmentId.
            // Indexed (non-unique) because the read side joins a new appointment back to the one it
            // replaced; nothing enforces one-replacement-per-source at the DB level.
            b.Property(x => x.RescheduledFromAppointmentId).HasColumnName(nameof(Appointment.RescheduledFromAppointmentId));
            b.HasIndex(x => x.RescheduledFromAppointmentId);
            b.Property(x => x.EvaluationKind).HasColumnName(nameof(Appointment.EvaluationKind));
            b.Property(x => x.JointDeclarationOverdueAt).HasColumnName(nameof(Appointment.JointDeclarationOverdueAt));
            b.Property(x => x.ReScheduleReason).HasColumnName(nameof(Appointment.ReScheduleReason)).HasMaxLength(AppointmentConsts.ReasonMaxLength);
            b.Property(x => x.ReScheduledById).HasColumnName(nameof(Appointment.ReScheduledById));
            b.Property(x => x.CancellationReason).HasColumnName(nameof(Appointment.CancellationReason)).HasMaxLength(AppointmentConsts.ReasonMaxLength);
            b.Property(x => x.CancelledById).HasColumnName(nameof(Appointment.CancelledById));
            b.Property(x => x.RejectionNotes).HasColumnName(nameof(Appointment.RejectionNotes)).HasMaxLength(AppointmentConsts.ReasonMaxLength);
            b.Property(x => x.RejectedById).HasColumnName(nameof(Appointment.RejectedById));
            b.Property(x => x.PrimaryResponsibleUserId).HasColumnName(nameof(Appointment.PrimaryResponsibleUserId));
            b.Property(x => x.IsBeyondLimit).HasColumnName(nameof(Appointment.IsBeyondLimit));
            b.HasOne<Patient>().WithMany().IsRequired().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.NoAction);
            // IP6 (2026-06-05): optional -- booking no longer mints a patient login.
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<AppointmentType>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentTypeId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<Location>().WithMany().IsRequired().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<DoctorAvailability>().WithMany().IsRequired().HasForeignKey(x => x.DoctorAvailabilityId).OnDelete(DeleteBehavior.NoAction);
            // Phase 11f (2026-05-04) -- per-tenant uniqueness on the
            // confirmation number. Backs the
            // ConfirmationNumberRetryPolicy retry loop in
            // AppointmentsAppService: two concurrent bookers can no
            // longer slip past the MAX(...) read because the unique
            // index forces SaveChangesAsync to fail on the loser, who
            // then re-reads MAX and retries.
            // The filter also excludes soft-deleted rows: the generator reads
            // MAX through ABP's soft-delete filter, so a deleted row that still
            // held the number made every later booking fail (2026-08-19).
            b.HasIndex(x => new { x.TenantId, x.RequestConfirmationNumber })
                .IsUnique()
                .HasFilter(TenantScopedSoftDeleteFilter)
                .HasDatabaseName("IX_AppEntity_Appointments_TenantId_RequestConfirmationNumber");
        });

        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocument>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocuments", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.DocumentName).HasColumnName("DocumentName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.DocumentNameMaxLength);
            b.Property(x => x.FileName).HasColumnName("FileName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.FileNameMaxLength);
            b.Property(x => x.BlobName).HasColumnName("BlobName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.BlobNameMaxLength);
            b.Property(x => x.ContentType).HasColumnName("ContentType").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentTypeMaxLength);
            b.Property(x => x.FileSize).HasColumnName("FileSize");
            b.Property(x => x.ContentSha256).HasColumnName("ContentSha256").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentSha256Length).IsFixedLength().IsUnicode(false);
            b.Property(x => x.UploadedByUserId).HasColumnName("UploadedByUserId");
            // W2-11: review-state columns. G6/H2.2: no DB default -- the entity
            // property initialiser sets Status = Uploaded; OLD has no DB default.
            b.Property(x => x.Status).HasColumnName("Status");
            b.Property(x => x.RejectionReason).HasColumnName("RejectionReason").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketConsts.RejectionReasonMaxLength);
            b.Property(x => x.ResponsibleUserId).HasColumnName("ResponsibleUserId");
            b.Property(x => x.RejectedByUserId).HasColumnName("RejectedByUserId");
            b.Property(x => x.IsAdHoc).HasColumnName("IsAdHoc");
            b.Property(x => x.IsJointDeclaration).HasColumnName("IsJointDeclaration");
            b.Property(x => x.IsPanelStrikeList).HasColumnName("IsPanelStrikeList");
            b.Property(x => x.VerificationCode).HasColumnName("VerificationCode");
            // G-03-03/05 (PR2): document-type linkage. AppointmentDocumentTypeId
            // is a loose Guid reference (no FK -- the type list is tenant-scoped
            // and retired independently); OtherDocumentTypeName holds the "Other"
            // free-text label; SourceDocumentId is internal bookkeeping for
            // queued package rows.
            b.Property(x => x.AppointmentDocumentTypeId).HasColumnName("AppointmentDocumentTypeId");
            b.Property(x => x.OtherDocumentTypeName).HasColumnName("OtherDocumentTypeName").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.OtherDocumentTypeNameMaxLength);
            b.Property(x => x.SourceDocumentId).HasColumnName("SourceDocumentId");
            b.HasIndex(x => x.AppointmentId);
            b.HasIndex(x => new { x.AppointmentId, x.Status });
            b.HasIndex(x => x.VerificationCode);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        // 2026-10-12: one row per file a document upload replaced. Append-only; the replaced object
        // stays in storage and this row is how it is found. Indexed by document (its history) and
        // by appointment (every file ever filed on a case).
        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentVersion>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocumentVersions", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentDocumentId).HasColumnName("AppointmentDocumentId").IsRequired();
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.BlobName).HasColumnName("BlobName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.BlobNameMaxLength);
            b.Property(x => x.FileName).HasColumnName("FileName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.FileNameMaxLength);
            b.Property(x => x.ContentType).HasColumnName("ContentType").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentTypeMaxLength);
            b.Property(x => x.FileSize).HasColumnName("FileSize");
            b.Property(x => x.ContentSha256).HasColumnName("ContentSha256").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentSha256Length).IsFixedLength().IsUnicode(false);
            b.Property(x => x.UploadedByUserId).HasColumnName("UploadedByUserId");
            b.Property(x => x.Status).HasColumnName("Status");
            b.Property(x => x.RejectionReason).HasColumnName("RejectionReason").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketConsts.RejectionReasonMaxLength);
            b.Property(x => x.ReplacedByUserId).HasColumnName("ReplacedByUserId");
            b.HasIndex(x => x.AppointmentDocumentId);
            b.HasIndex(x => x.AppointmentId);
            b.HasOne<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocument>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentDocumentId).OnDelete(DeleteBehavior.NoAction);
        });

        // 2026-12-17: one row per queued virus check of an uploaded file. The held file waits in the
        // staging store, not in MinIO; this row carries the new file's details until the check is clean.
        // Indexed for the sweeper (Queued rows by age) and for a document's history.
        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentScan>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocumentScans", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentDocumentId).HasColumnName("AppointmentDocumentId").IsRequired();
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.StagedFileId).HasColumnName("StagedFileId").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.DocumentScanConsts.StagedFileIdMaxLength);
            b.Property(x => x.TargetBlobName).HasColumnName("TargetBlobName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.BlobNameMaxLength);
            b.Property(x => x.FileName).HasColumnName("FileName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.FileNameMaxLength);
            b.Property(x => x.ContentType).HasColumnName("ContentType").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentTypeMaxLength);
            b.Property(x => x.FileSize).HasColumnName("FileSize");
            b.Property(x => x.UploadedByUserId).HasColumnName("UploadedByUserId");
            b.Property(x => x.StatusWhenClean).HasColumnName("StatusWhenClean");
            b.Property(x => x.IsReplacement).HasColumnName("IsReplacement");
            b.Property(x => x.ReplacedFileStatus).HasColumnName("ReplacedFileStatus");
            b.Property(x => x.IsAdHoc).HasColumnName("IsAdHoc");
            b.Property(x => x.IsJointDeclaration).HasColumnName("IsJointDeclaration");
            b.Property(x => x.State).HasColumnName("State");
            b.Property(x => x.Signature).HasColumnName("Signature").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.DocumentScanConsts.SignatureMaxLength);
            b.Property(x => x.Attempts).HasColumnName("Attempts");
            b.Property(x => x.LastAttemptAt).HasColumnName("LastAttemptAt");
            b.Property(x => x.ScanTimeouts).HasColumnName("ScanTimeouts");
            b.Property(x => x.CompletedAt).HasColumnName("CompletedAt");
            b.Property(x => x.StuckAlertedAt).HasColumnName("StuckAlertedAt");
            b.HasIndex(x => new { x.State, x.CreationTime });
            b.HasIndex(x => x.AppointmentDocumentId);
            b.HasOne<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocument>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentDocumentId).OnDelete(DeleteBehavior.NoAction);
        });

        // 2026-12-21 (release 2, large uploads): one row per chunked upload in progress. The held file is in the
        // staging store; the row carries the declared size, the received-chunk bitmap and what the upload will
        // become at complete. No foreign key to the appointment or the target document on purpose: a session is
        // short-lived scratch state, and housekeeping must be able to expire it whatever happened to them.
        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentUploadSession>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDocumentUploadSessions", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.CreatedByUserId).HasColumnName("CreatedByUserId");
            b.Property(x => x.IsAnonymous).HasColumnName("IsAnonymous");
            b.Property(x => x.ClientIp).HasColumnName("ClientIp").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadSessionConsts.ClientIpMaxLength);
            b.Property(x => x.TargetDocumentId).HasColumnName("TargetDocumentId");
            b.Property(x => x.FileName).HasColumnName("FileName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.FileNameMaxLength);
            b.Property(x => x.Extension).HasColumnName("Extension").IsRequired().HasMaxLength(16);
            b.Property(x => x.DeclaredSize).HasColumnName("DeclaredSize");
            b.Property(x => x.DocumentName).HasColumnName("DocumentName").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.DocumentNameMaxLength);
            b.Property(x => x.AppointmentDocumentTypeId).HasColumnName("AppointmentDocumentTypeId");
            b.Property(x => x.OtherDocumentTypeName).HasColumnName("OtherDocumentTypeName").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.OtherDocumentTypeNameMaxLength);
            b.Property(x => x.IsPanelStrikeList).HasColumnName("IsPanelStrikeList");
            b.Property(x => x.ChunkSize).HasColumnName("ChunkSize");
            b.Property(x => x.TotalChunks).HasColumnName("TotalChunks");
            b.Property(x => x.ReceivedChunkMap).HasColumnName("ReceivedChunkMap").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadSessionConsts.ReceivedMapMaxBytes);
            b.Property(x => x.StagedFileId).HasColumnName("StagedFileId").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.DocumentScanConsts.StagedFileIdMaxLength);
            b.Property(x => x.Status).HasColumnName("Status");
            b.Property(x => x.CompletedDocumentId).HasColumnName("CompletedDocumentId");
            b.Property(x => x.LastActivityAt).HasColumnName("LastActivityAt");
            b.Property(x => x.ExpiresAt).HasColumnName("ExpiresAt");
            b.HasIndex(x => new { x.Status, x.LastActivityAt });
            b.HasIndex(x => x.CreatedByUserId);
        });

        // 2026-10-13: the PHI access log. Ids only, append-only, never deleted. No foreign keys on
        // purpose: a log row must outlive anything it points at, and must never block a write
        // elsewhere. Indexed for the four questions it answers: who saw this patient, who saw this
        // appointment, what did this user see, and what happened in this period.
        builder.Entity<HealthcareSupport.CaseEvaluation.PhiAccess.PhiAccessLogEntry>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "PhiAccessLog", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.UserId).HasColumnName("UserId");
            b.Property(x => x.ImpersonatorUserId).HasColumnName("ImpersonatorUserId");
            b.Property(x => x.Action).HasColumnName("Action").IsRequired();
            b.Property(x => x.PatientId).HasColumnName("PatientId");
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId");
            b.Property(x => x.DocumentId).HasColumnName("DocumentId");
            b.Property(x => x.AccessedAt).HasColumnName("AccessedAt").IsRequired();
            b.HasIndex(x => new { x.PatientId, x.AccessedAt });
            b.HasIndex(x => new { x.AppointmentId, x.AccessedAt });
            b.HasIndex(x => new { x.UserId, x.AccessedAt });
            b.HasIndex(x => x.AccessedAt);
        });

        // Document master template catalog (IT Admin uploads blank PDF templates).
        builder.Entity<Document>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Documents", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(Document.Name)).IsRequired().HasMaxLength(DocumentConsts.NameMaxLength);
            b.Property(x => x.BlobName).HasColumnName(nameof(Document.BlobName)).IsRequired().HasMaxLength(DocumentConsts.BlobNameMaxLength);
            b.Property(x => x.ContentType).HasColumnName(nameof(Document.ContentType)).HasMaxLength(DocumentConsts.ContentTypeMaxLength);
            b.Property(x => x.IsActive).HasColumnName(nameof(Document.IsActive));
        });

        // PackageDetail -- per-AppointmentType template.
        builder.Entity<PackageDetail>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "PackageDetails", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.PackageName).HasColumnName(nameof(PackageDetail.PackageName)).IsRequired().HasMaxLength(PackageDetailConsts.PackageNameMaxLength);
            b.Property(x => x.AppointmentTypeId).HasColumnName(nameof(PackageDetail.AppointmentTypeId));
            b.Property(x => x.IsActive).HasColumnName(nameof(PackageDetail.IsActive));
            b.HasMany(x => x.DocumentPackages).WithOne().HasForeignKey(x => x.PackageDetailId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        });

        // DocumentPackage -- M:N link between PackageDetail and Document.
        builder.Entity<DocumentPackage>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DocumentPackages", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.PackageDetailId, x.DocumentId });
            b.Property(x => x.PackageDetailId).HasColumnName(nameof(DocumentPackage.PackageDetailId));
            b.Property(x => x.DocumentId).HasColumnName(nameof(DocumentPackage.DocumentId));
            b.Property(x => x.IsActive).HasColumnName(nameof(DocumentPackage.IsActive));
            b.HasOne<Document>().WithMany().HasForeignKey(x => x.DocumentId).IsRequired().OnDelete(DeleteBehavior.NoAction);
        });

        // CustomField (Phase 6) -- IT-Admin-defined intake field. Mirrors
        // OLD spm.CustomFields. Composite index on (TenantId, AppointmentTypeId,
        // IsActive) supports the per-tenant max-10-active query path used by
        // CustomFieldsAppService.EnsureUnderActiveCapAsync.
        builder.Entity<CustomField>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "CustomFields", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.FieldLabel).HasColumnName(nameof(CustomField.FieldLabel)).IsRequired().HasMaxLength(CustomFieldConsts.FieldLabelMaxLength);
            b.Property(x => x.DisplayOrder).HasColumnName(nameof(CustomField.DisplayOrder));
            b.Property(x => x.FieldType).HasColumnName(nameof(CustomField.FieldType)).HasConversion<int>();
            b.Property(x => x.FieldLength).HasColumnName(nameof(CustomField.FieldLength));
            b.Property(x => x.MultipleValues).HasColumnName(nameof(CustomField.MultipleValues)).HasMaxLength(CustomFieldConsts.MultipleValuesMaxLength);
            b.Property(x => x.DefaultValue).HasColumnName(nameof(CustomField.DefaultValue)).HasMaxLength(CustomFieldConsts.DefaultValueMaxLength);
            b.Property(x => x.IsMandatory).HasColumnName(nameof(CustomField.IsMandatory));
            b.Property(x => x.AppointmentTypeId).HasColumnName(nameof(CustomField.AppointmentTypeId));
            b.Property(x => x.IsActive).HasColumnName(nameof(CustomField.IsActive));
            b.HasIndex(x => new { x.TenantId, x.AppointmentTypeId, x.IsActive });
        });

        // CustomFieldValue (Phase 6) -- per-appointment captured value.
        builder.Entity<CustomFieldValue>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "CustomFieldValues", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.CustomFieldId).HasColumnName(nameof(CustomFieldValue.CustomFieldId));
            b.Property(x => x.AppointmentId).HasColumnName(nameof(CustomFieldValue.AppointmentId));
            b.Property(x => x.Value).HasColumnName(nameof(CustomFieldValue.Value)).IsRequired().HasMaxLength(CustomFieldConsts.ValueMaxLength);
            b.HasIndex(x => x.AppointmentId);
            b.HasIndex(x => x.CustomFieldId);
            b.HasOne<CustomField>().WithMany().HasForeignKey(x => x.CustomFieldId).IsRequired().OnDelete(DeleteBehavior.NoAction);
            b.HasOne<Appointment>().WithMany().HasForeignKey(x => x.AppointmentId).IsRequired().OnDelete(DeleteBehavior.NoAction);
        });

        // AppointmentChangeRequest -- user cancel / reschedule request lifecycle.
        builder.Entity<AppointmentChangeRequest>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentChangeRequests", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName(nameof(AppointmentChangeRequest.AppointmentId)).IsRequired();
            b.Property(x => x.ChangeRequestType).HasColumnName(nameof(AppointmentChangeRequest.ChangeRequestType));
            b.Property(x => x.CancellationReason).HasColumnName(nameof(AppointmentChangeRequest.CancellationReason)).HasMaxLength(AppointmentChangeRequestConsts.ReasonMaxLength);
            b.Property(x => x.ReScheduleReason).HasColumnName(nameof(AppointmentChangeRequest.ReScheduleReason)).HasMaxLength(AppointmentChangeRequestConsts.ReasonMaxLength);
            b.Property(x => x.NewDoctorAvailabilityId).HasColumnName(nameof(AppointmentChangeRequest.NewDoctorAvailabilityId));
            b.Property(x => x.RequestStatus).HasColumnName(nameof(AppointmentChangeRequest.RequestStatus));
            b.Property(x => x.RejectionNotes).HasColumnName(nameof(AppointmentChangeRequest.RejectionNotes)).HasMaxLength(AppointmentChangeRequestConsts.ReasonMaxLength);
            b.Property(x => x.RejectedById).HasColumnName(nameof(AppointmentChangeRequest.RejectedById));
            b.Property(x => x.ApprovedById).HasColumnName(nameof(AppointmentChangeRequest.ApprovedById));
            b.Property(x => x.AdminReScheduleReason).HasColumnName(nameof(AppointmentChangeRequest.AdminReScheduleReason)).HasMaxLength(AppointmentChangeRequestConsts.ReasonMaxLength);
            b.Property(x => x.AdminOverrideSlotId).HasColumnName(nameof(AppointmentChangeRequest.AdminOverrideSlotId));
            b.Property(x => x.IsBeyondLimit).HasColumnName(nameof(AppointmentChangeRequest.IsBeyondLimit));
            b.Property(x => x.CancellationOutcome).HasColumnName(nameof(AppointmentChangeRequest.CancellationOutcome));
            b.Property(x => x.ProposedOutcome).HasColumnName(nameof(AppointmentChangeRequest.ProposedOutcome));
            b.Property(x => x.DecidedAt).HasColumnName(nameof(AppointmentChangeRequest.DecidedAt));
            // Consent (2026-07-01 redesign): two symmetric side-consent slots.
            b.Property(x => x.RequestingSide).HasColumnName(nameof(AppointmentChangeRequest.RequestingSide));
            b.Property(x => x.SubmittedByUserId).HasColumnName(nameof(AppointmentChangeRequest.SubmittedByUserId));
            b.Property(x => x.SideAConsentStatus).HasColumnName(nameof(AppointmentChangeRequest.SideAConsentStatus));
            b.Property(x => x.SideAConsentTokenHash).HasColumnName(nameof(AppointmentChangeRequest.SideAConsentTokenHash)).HasMaxLength(AppointmentChangeRequestConsts.ConsentTokenHashLength);
            b.Property(x => x.SideAConsentExpiresAt).HasColumnName(nameof(AppointmentChangeRequest.SideAConsentExpiresAt));
            b.Property(x => x.SideAConsentRespondedAt).HasColumnName(nameof(AppointmentChangeRequest.SideAConsentRespondedAt));
            b.Property(x => x.SideAConsentRespondedByEmail).HasColumnName(nameof(AppointmentChangeRequest.SideAConsentRespondedByEmail)).HasMaxLength(AppointmentChangeRequestConsts.ConsentRespondedByEmailMaxLength);
            b.Property(x => x.SideBConsentStatus).HasColumnName(nameof(AppointmentChangeRequest.SideBConsentStatus));
            b.Property(x => x.SideBConsentTokenHash).HasColumnName(nameof(AppointmentChangeRequest.SideBConsentTokenHash)).HasMaxLength(AppointmentChangeRequestConsts.ConsentTokenHashLength);
            b.Property(x => x.SideBConsentExpiresAt).HasColumnName(nameof(AppointmentChangeRequest.SideBConsentExpiresAt));
            b.Property(x => x.SideBConsentRespondedAt).HasColumnName(nameof(AppointmentChangeRequest.SideBConsentRespondedAt));
            b.Property(x => x.SideBConsentRespondedByEmail).HasColumnName(nameof(AppointmentChangeRequest.SideBConsentRespondedByEmail)).HasMaxLength(AppointmentChangeRequestConsts.ConsentRespondedByEmailMaxLength);
            b.HasIndex(x => x.SideAConsentTokenHash);
            b.HasIndex(x => x.SideBConsentTokenHash);
            b.HasIndex(x => x.AppointmentId);
            b.HasIndex(x => new { x.AppointmentId, x.RequestStatus });
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        // ChangeRequestConsentRound (phase 4c, 2026-08-05) -- one row per staff-confirmed
        // reschedule date plus the consent both sides gave for it. Rounds are rows rather than
        // columns so "which dates were proposed and who declined them" stays queryable.
        builder.Entity<ChangeRequestConsentRound>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "ChangeRequestConsentRounds", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentChangeRequestId).HasColumnName(nameof(ChangeRequestConsentRound.AppointmentChangeRequestId)).IsRequired();
            b.Property(x => x.RoundNumber).HasColumnName(nameof(ChangeRequestConsentRound.RoundNumber));
            b.Property(x => x.ProposedDoctorAvailabilityId).HasColumnName(nameof(ChangeRequestConsentRound.ProposedDoctorAvailabilityId)).IsRequired();
            b.Property(x => x.ProposedByUserId).HasColumnName(nameof(ChangeRequestConsentRound.ProposedByUserId));
            b.Property(x => x.ProposedReason).HasColumnName(nameof(ChangeRequestConsentRound.ProposedReason)).HasMaxLength(AppointmentChangeRequestConsts.ReasonMaxLength);
            b.Property(x => x.SendAttempts).HasColumnName(nameof(ChangeRequestConsentRound.SendAttempts));
            b.Property(x => x.ProposedOutcome).HasColumnName(nameof(ChangeRequestConsentRound.ProposedOutcome));
            b.Property(x => x.SupersededAt).HasColumnName(nameof(ChangeRequestConsentRound.SupersededAt));
            b.Property(x => x.SideAConsentStatus).HasColumnName(nameof(ChangeRequestConsentRound.SideAConsentStatus));
            b.Property(x => x.SideAConsentTokenHash).HasColumnName(nameof(ChangeRequestConsentRound.SideAConsentTokenHash)).HasMaxLength(AppointmentChangeRequestConsts.ConsentTokenHashLength);
            b.Property(x => x.SideAConsentExpiresAt).HasColumnName(nameof(ChangeRequestConsentRound.SideAConsentExpiresAt));
            b.Property(x => x.SideAConsentRespondedAt).HasColumnName(nameof(ChangeRequestConsentRound.SideAConsentRespondedAt));
            b.Property(x => x.SideAConsentRespondedByEmail).HasColumnName(nameof(ChangeRequestConsentRound.SideAConsentRespondedByEmail)).HasMaxLength(AppointmentChangeRequestConsts.ConsentRespondedByEmailMaxLength);
            b.Property(x => x.SideBConsentStatus).HasColumnName(nameof(ChangeRequestConsentRound.SideBConsentStatus));
            b.Property(x => x.SideBConsentTokenHash).HasColumnName(nameof(ChangeRequestConsentRound.SideBConsentTokenHash)).HasMaxLength(AppointmentChangeRequestConsts.ConsentTokenHashLength);
            b.Property(x => x.SideBConsentExpiresAt).HasColumnName(nameof(ChangeRequestConsentRound.SideBConsentExpiresAt));
            b.Property(x => x.SideBConsentRespondedAt).HasColumnName(nameof(ChangeRequestConsentRound.SideBConsentRespondedAt));
            b.Property(x => x.SideBConsentRespondedByEmail).HasColumnName(nameof(ChangeRequestConsentRound.SideBConsentRespondedByEmail)).HasMaxLength(AppointmentChangeRequestConsts.ConsentRespondedByEmailMaxLength);
            // Token resolution seeks these two columns on every public consent click.
            b.HasIndex(x => x.SideAConsentTokenHash);
            b.HasIndex(x => x.SideBConsentTokenHash);
            b.HasIndex(x => x.AppointmentChangeRequestId);
            b.HasIndex(x => new { x.TenantId, x.AppointmentChangeRequestId, x.RoundNumber }).IsUnique().HasFilter("[IsDeleted] = 0");
            b.HasOne<AppointmentChangeRequest>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentChangeRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<AppointmentChangeRequestDocument>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentChangeRequestDocuments", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentChangeRequestId).HasColumnName(nameof(AppointmentChangeRequestDocument.AppointmentChangeRequestId)).IsRequired();
            b.Property(x => x.DocumentName).HasColumnName(nameof(AppointmentChangeRequestDocument.DocumentName)).IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.DocumentNameMaxLength);
            b.Property(x => x.FileName).HasColumnName(nameof(AppointmentChangeRequestDocument.FileName)).IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.FileNameMaxLength);
            b.Property(x => x.BlobName).HasColumnName(nameof(AppointmentChangeRequestDocument.BlobName)).IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.BlobNameMaxLength);
            b.Property(x => x.ContentType).HasColumnName(nameof(AppointmentChangeRequestDocument.ContentType)).HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentConsts.ContentTypeMaxLength);
            b.Property(x => x.FileSize).HasColumnName(nameof(AppointmentChangeRequestDocument.FileSize));
            b.Property(x => x.UploadedByUserId).HasColumnName(nameof(AppointmentChangeRequestDocument.UploadedByUserId));
            b.HasIndex(x => x.AppointmentChangeRequestId);
            b.HasOne<AppointmentChangeRequest>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentChangeRequestId).OnDelete(DeleteBehavior.Cascade);
        });

        // Send Back / Info Requested (2026-06-14): staff-flagged-fields request.
        builder.Entity<AppointmentInfoRequest>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentInfoRequests", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName(nameof(AppointmentInfoRequest.AppointmentId)).IsRequired();
            b.Property(x => x.Note).HasColumnName(nameof(AppointmentInfoRequest.Note)).IsRequired().HasMaxLength(AppointmentInfoRequestConsts.NoteMaxLength);
            b.Property(x => x.RequestedFields).HasColumnName(nameof(AppointmentInfoRequest.RequestedFields)).IsRequired().HasMaxLength(AppointmentInfoRequestConsts.RequestedFieldsMaxLength);
            b.Property(x => x.Status).HasColumnName(nameof(AppointmentInfoRequest.Status));
            b.Property(x => x.RequestedByUserId).HasColumnName(nameof(AppointmentInfoRequest.RequestedByUserId));
            b.Property(x => x.ResolvedAt).HasColumnName(nameof(AppointmentInfoRequest.ResolvedAt));
            b.Property(x => x.BeforeValues).HasColumnName(nameof(AppointmentInfoRequest.BeforeValues));
            b.Property(x => x.AfterValues).HasColumnName(nameof(AppointmentInfoRequest.AfterValues));
            b.HasIndex(x => x.AppointmentId);
            b.HasIndex(x => new { x.AppointmentId, x.Status });
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        // NotificationTemplate -- per-tenant code-keyed email + SMS template.
        builder.Entity<NotificationTemplate>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "NotificationTemplates", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.TemplateCode).HasColumnName(nameof(NotificationTemplate.TemplateCode)).IsRequired().HasMaxLength(NotificationTemplateConsts.TemplateCodeMaxLength);
            b.Property(x => x.TemplateTypeId).HasColumnName(nameof(NotificationTemplate.TemplateTypeId)).IsRequired();
            b.Property(x => x.Subject).HasColumnName(nameof(NotificationTemplate.Subject)).HasMaxLength(NotificationTemplateConsts.SubjectMaxLength);
            b.Property(x => x.BodyEmail).HasColumnName(nameof(NotificationTemplate.BodyEmail)).IsRequired();
            b.Property(x => x.BodySms).HasColumnName(nameof(NotificationTemplate.BodySms)).IsRequired();
            b.Property(x => x.Description).HasColumnName(nameof(NotificationTemplate.Description)).HasMaxLength(NotificationTemplateConsts.DescriptionMaxLength);
            b.Property(x => x.IsActive).HasColumnName(nameof(NotificationTemplate.IsActive));
            b.HasIndex(x => new { x.TenantId, x.TemplateCode }).IsUnique().HasFilter(TenantScopedSoftDeleteFilter);
            b.HasOne<NotificationTemplateType>().WithMany().HasForeignKey(x => x.TemplateTypeId).IsRequired().OnDelete(DeleteBehavior.NoAction);
        });

        // NotificationTemplateType -- per-office reference copy (Email / SMS). IMultiTenant
        // (B4) so each office database carries its own copy and NotificationTemplate's FK
        // resolves in-DB; mapped here (not behind IsHostDatabase) like the other catalogs.
        builder.Entity<NotificationTemplateType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "NotificationTemplateTypes", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(NotificationTemplateType.Name)).IsRequired().HasMaxLength(NotificationTemplateTypeConsts.NameMaxLength);
            b.Property(x => x.IsActive).HasColumnName(nameof(NotificationTemplateType.IsActive));
        });

        // Per-tenant SystemParameter singleton -- booking / cancel / reschedule / JDF gates.
        builder.Entity<SystemParameter>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "SystemParameters", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentLeadTime).HasColumnName(nameof(SystemParameter.AppointmentLeadTime));
            b.Property(x => x.AppointmentMaxTimePQME).HasColumnName(nameof(SystemParameter.AppointmentMaxTimePQME));
            b.Property(x => x.AppointmentMaxTimeAME).HasColumnName(nameof(SystemParameter.AppointmentMaxTimeAME));
            b.Property(x => x.AppointmentMaxTimeOTHER).HasColumnName(nameof(SystemParameter.AppointmentMaxTimeOTHER));
            b.Property(x => x.AppointmentMaxTimeInternal).HasColumnName(nameof(SystemParameter.AppointmentMaxTimeInternal));
            b.Property(x => x.AppointmentCancelTime).HasColumnName(nameof(SystemParameter.AppointmentCancelTime));
            b.Property(x => x.AppointmentDueDays).HasColumnName(nameof(SystemParameter.AppointmentDueDays));
            b.Property(x => x.AppointmentDurationTime).HasColumnName(nameof(SystemParameter.AppointmentDurationTime));
            b.Property(x => x.AutoCancelCutoffTime).HasColumnName(nameof(SystemParameter.AutoCancelCutoffTime));
            b.Property(x => x.JointDeclarationUploadCutoffDays).HasColumnName(nameof(SystemParameter.JointDeclarationUploadCutoffDays));
            b.Property(x => x.PendingAppointmentOverDueNotificationDays).HasColumnName(nameof(SystemParameter.PendingAppointmentOverDueNotificationDays));
            b.Property(x => x.ReminderCutoffTime).HasColumnName(nameof(SystemParameter.ReminderCutoffTime));
            b.Property(x => x.IsCustomField).HasColumnName(nameof(SystemParameter.IsCustomField));
            b.Property(x => x.CcEmailIds).HasColumnName(nameof(SystemParameter.CcEmailIds)).HasMaxLength(SystemParameterConsts.CcEmailIdsMaxLength);
            b.HasIndex(x => x.TenantId).IsUnique().HasFilter(TenantScopedSoftDeleteFilter);
        });

        // AppointmentPacket -- per-(appointment, kind) generated packet metadata row.
        // Phase 1A.1: Kind discriminator + composite uniqueness so a single
        // appointment can persist 3 distinct rows: Patient, Doctor, and
        // AttorneyClaimExaminer (one rendered DOCX shared across all
        // atty/CE recipients via per-recipient email fanout).
        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacket>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentPackets", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.Kind).HasColumnName("Kind").IsRequired();
            b.Property(x => x.BlobName).HasColumnName("BlobName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketConsts.BlobNameMaxLength);
            b.Property(x => x.Status).HasColumnName("Status");
            b.Property(x => x.GeneratedAt).HasColumnName("GeneratedAt");
            b.Property(x => x.RegeneratedAt).HasColumnName("RegeneratedAt");
            b.Property(x => x.LastAttemptAt).HasColumnName("LastAttemptAt");
            b.Property(x => x.ErrorMessage).HasColumnName("ErrorMessage").HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketConsts.ErrorMessageMaxLength);
            b.HasIndex(x => x.AppointmentId);
            // BUG-036: filter on IsDeleted = 0 so soft-deleted AttyCE rows do not block regenerate INSERTs.
            b.HasIndex(x => new { x.TenantId, x.AppointmentId, x.Kind }).IsUnique().HasFilter("[IsDeleted] = 0 AND [TenantId] IS NOT NULL");
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        // 2026-10-21: append-only record of each packet file a re-render replaced (staff changed the
        // parties on a live appointment). The replaced file stays in storage and this row is how it is
        // found. Indexed by packet (its history) and by appointment (every file produced for a case).
        builder.Entity<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketVersion>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentPacketVersions", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentPacketId).HasColumnName("AppointmentPacketId").IsRequired();
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.Kind).HasColumnName("Kind").IsRequired();
            b.Property(x => x.BlobName).HasColumnName("BlobName").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacketConsts.BlobNameMaxLength);
            b.Property(x => x.FileGeneratedAt).HasColumnName("FileGeneratedAt");
            b.Property(x => x.ReplacedByUserId).HasColumnName("ReplacedByUserId");
            b.HasIndex(x => x.AppointmentPacketId);
            b.HasIndex(x => x.AppointmentId);
            b.HasOne<HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentPacket>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentPacketId).OnDelete(DeleteBehavior.NoAction);
        });

        // 2026-11-05: a staff "stop emails for this case" (office DB). Its own table, not a column on the
        // appointment, so a stop never updates the appointment row and never re-sends the case to the Case
        // Tracker feed. Soft delete = "turned back on"; the lookup reads (AppointmentId, NormalizedEmail).
        builder.Entity<HealthcareSupport.CaseEvaluation.EmailStops.AppointmentEmailStop>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentEmailStops", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.AppointmentId).HasColumnName("AppointmentId").IsRequired();
            b.Property(x => x.Email).HasColumnName("Email").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.EmailStops.EmailStopConsts.EmailMaxLength);
            b.Property(x => x.NormalizedEmail).HasColumnName("NormalizedEmail").IsRequired().HasMaxLength(HealthcareSupport.CaseEvaluation.EmailStops.EmailStopConsts.EmailMaxLength);
            b.Property(x => x.StoppedByUserId).HasColumnName("StoppedByUserId");
            b.Property(x => x.StoppedByName).HasColumnName("StoppedByName").HasMaxLength(HealthcareSupport.CaseEvaluation.EmailStops.EmailStopConsts.NameMaxLength);
            b.Property(x => x.StoppedAt).HasColumnName("StoppedAt");
            b.Property(x => x.Note).HasColumnName("Note").HasMaxLength(HealthcareSupport.CaseEvaluation.EmailStops.EmailStopConsts.NoteMaxLength);
            b.HasIndex(x => new { x.AppointmentId, x.NormalizedEmail });
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        // W2-5: per-AppointmentType field-config table.
        builder.Entity<AppointmentTypeFieldConfig>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentTypeFieldConfigs", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentTypeFieldConfig.TenantId));
            b.Property(x => x.AppointmentTypeId).HasColumnName(nameof(AppointmentTypeFieldConfig.AppointmentTypeId)).IsRequired();
            b.Property(x => x.FieldName).HasColumnName(nameof(AppointmentTypeFieldConfig.FieldName)).IsRequired().HasMaxLength(AppointmentTypeFieldConfigConsts.FieldNameMaxLength);
            b.Property(x => x.Hidden).HasColumnName(nameof(AppointmentTypeFieldConfig.Hidden));
            b.Property(x => x.ReadOnly).HasColumnName(nameof(AppointmentTypeFieldConfig.ReadOnly));
            b.Property(x => x.DefaultValue).HasColumnName(nameof(AppointmentTypeFieldConfig.DefaultValue)).HasMaxLength(AppointmentTypeFieldConfigConsts.DefaultValueMaxLength);
            b.HasIndex(x => new { x.TenantId, x.AppointmentTypeId, x.FieldName }).IsUnique().HasFilter(TenantScopedSoftDeleteFilter);
            b.HasOne<AppointmentType>().WithMany().HasForeignKey(x => x.AppointmentTypeId).OnDelete(DeleteBehavior.Cascade);
        });

        // Reference list (db-per-office): State is IMultiTenant, so it lives in
        // BOTH DBs -- NOT wrapped in IsHostDatabase. The 50 US states are seeded
        // identically into every office DB (a separate DB cannot FK across to a
        // shared one); not office-editable.
        builder.Entity<State>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "States", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(TenantIdColumn);
            b.Property(x => x.Name).HasColumnName(nameof(State.Name)).IsRequired();
        });

        builder.Entity<AppointmentEmployerDetail>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentEmployerDetails", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentEmployerDetail.TenantId));
            b.Property(x => x.EmployerName).HasColumnName(nameof(AppointmentEmployerDetail.EmployerName)).IsRequired().HasMaxLength(AppointmentEmployerDetailConsts.EmployerNameMaxLength);
            b.Property(x => x.Occupation).HasColumnName(nameof(AppointmentEmployerDetail.Occupation)).IsRequired().HasMaxLength(AppointmentEmployerDetailConsts.OccupationMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(AppointmentEmployerDetail.PhoneNumber)).HasMaxLength(AppointmentEmployerDetailConsts.PhoneNumberMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(AppointmentEmployerDetail.Street)).HasMaxLength(AppointmentEmployerDetailConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(AppointmentEmployerDetail.City)).HasMaxLength(AppointmentEmployerDetailConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(AppointmentEmployerDetail.ZipCode)).HasMaxLength(AppointmentEmployerDetailConsts.ZipCodeMaxLength);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<AppointmentAccessor>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentAccessors", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentAccessor.TenantId));
            b.Property(x => x.AccessTypeId).HasColumnName(nameof(AppointmentAccessor.AccessTypeId));
            b.HasOne<IdentityUser>().WithMany().IsRequired().HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<ApplicantAttorney>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "ApplicantAttorneys", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(ApplicantAttorney.TenantId));
            b.Property(x => x.FirstName).HasColumnName(nameof(ApplicantAttorney.FirstName)).HasMaxLength(ApplicantAttorneyConsts.FirstNameMaxLength);
            b.Property(x => x.LastName).HasColumnName(nameof(ApplicantAttorney.LastName)).HasMaxLength(ApplicantAttorneyConsts.LastNameMaxLength);
            b.Property(x => x.FirmName).HasColumnName(nameof(ApplicantAttorney.FirmName)).HasMaxLength(ApplicantAttorneyConsts.FirmNameMaxLength);
            b.Property(x => x.FirmAddress).HasColumnName(nameof(ApplicantAttorney.FirmAddress)).HasMaxLength(ApplicantAttorneyConsts.FirmAddressMaxLength);
            b.Property(x => x.WebAddress).HasColumnName(nameof(ApplicantAttorney.WebAddress)).HasMaxLength(ApplicantAttorneyConsts.WebAddressMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(ApplicantAttorney.PhoneNumber)).HasMaxLength(ApplicantAttorneyConsts.PhoneNumberMaxLength);
            b.Property(x => x.FaxNumber).HasColumnName(nameof(ApplicantAttorney.FaxNumber)).HasMaxLength(ApplicantAttorneyConsts.FaxNumberMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(ApplicantAttorney.Street)).HasMaxLength(ApplicantAttorneyConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(ApplicantAttorney.City)).HasMaxLength(ApplicantAttorneyConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(ApplicantAttorney.ZipCode)).HasMaxLength(ApplicantAttorneyConsts.ZipCodeMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(ApplicantAttorney.Email)).HasMaxLength(ApplicantAttorneyConsts.EmailMaxLength);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
            // R2-2 (2026-06-22): one party master per (tenant, email); filtered so
            // null-email record-only masters are still allowed.
            b.HasIndex(x => new { x.TenantId, x.Email }).IsUnique().HasFilter("[Email] IS NOT NULL AND [IsDeleted] = 0");
        });

        builder.Entity<ClaimExaminer>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "ClaimExaminers", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(ClaimExaminer.TenantId));
            b.Property(x => x.FirstName).HasColumnName(nameof(ClaimExaminer.FirstName)).HasMaxLength(ClaimExaminerConsts.FirstNameMaxLength);
            b.Property(x => x.LastName).HasColumnName(nameof(ClaimExaminer.LastName)).HasMaxLength(ClaimExaminerConsts.LastNameMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(ClaimExaminer.Email)).HasMaxLength(ClaimExaminerConsts.EmailMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(ClaimExaminer.PhoneNumber)).HasMaxLength(ClaimExaminerConsts.PhoneNumberMaxLength);
            b.Property(x => x.FaxNumber).HasColumnName(nameof(ClaimExaminer.FaxNumber)).HasMaxLength(ClaimExaminerConsts.FaxNumberMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(ClaimExaminer.Street)).HasMaxLength(ClaimExaminerConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(ClaimExaminer.City)).HasMaxLength(ClaimExaminerConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(ClaimExaminer.ZipCode)).HasMaxLength(ClaimExaminerConsts.ZipCodeMaxLength);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
            // R2-2 (2026-06-22): one party master per (tenant, email); filtered so
            // null-email record-only masters are still allowed.
            b.HasIndex(x => new { x.TenantId, x.Email }).IsUnique().HasFilter("[Email] IS NOT NULL AND [IsDeleted] = 0");
        });

        builder.Entity<AppointmentApplicantAttorney>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentApplicantAttorneys", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentApplicantAttorney.TenantId));
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<ApplicantAttorney>().WithMany().IsRequired().HasForeignKey(x => x.ApplicantAttorneyId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<DefenseAttorney>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DefenseAttorneys", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(DefenseAttorney.TenantId));
            b.Property(x => x.FirstName).HasColumnName(nameof(DefenseAttorney.FirstName)).HasMaxLength(DefenseAttorneyConsts.FirstNameMaxLength);
            b.Property(x => x.LastName).HasColumnName(nameof(DefenseAttorney.LastName)).HasMaxLength(DefenseAttorneyConsts.LastNameMaxLength);
            b.Property(x => x.FirmName).HasColumnName(nameof(DefenseAttorney.FirmName)).HasMaxLength(DefenseAttorneyConsts.FirmNameMaxLength);
            b.Property(x => x.FirmAddress).HasColumnName(nameof(DefenseAttorney.FirmAddress)).HasMaxLength(DefenseAttorneyConsts.FirmAddressMaxLength);
            b.Property(x => x.WebAddress).HasColumnName(nameof(DefenseAttorney.WebAddress)).HasMaxLength(DefenseAttorneyConsts.WebAddressMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(DefenseAttorney.PhoneNumber)).HasMaxLength(DefenseAttorneyConsts.PhoneNumberMaxLength);
            b.Property(x => x.FaxNumber).HasColumnName(nameof(DefenseAttorney.FaxNumber)).HasMaxLength(DefenseAttorneyConsts.FaxNumberMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(DefenseAttorney.Street)).HasMaxLength(DefenseAttorneyConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(DefenseAttorney.City)).HasMaxLength(DefenseAttorneyConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(DefenseAttorney.ZipCode)).HasMaxLength(DefenseAttorneyConsts.ZipCodeMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(DefenseAttorney.Email)).HasMaxLength(DefenseAttorneyConsts.EmailMaxLength);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
            // R2-2 (2026-06-22): one party master per (tenant, email); filtered so
            // null-email record-only masters are still allowed.
            b.HasIndex(x => new { x.TenantId, x.Email }).IsUnique().HasFilter("[Email] IS NOT NULL AND [IsDeleted] = 0");
        });

        builder.Entity<AppointmentDefenseAttorney>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentDefenseAttorneys", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentDefenseAttorney.TenantId));
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<DefenseAttorney>().WithMany().IsRequired().HasForeignKey(x => x.DefenseAttorneyId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<AppointmentInjuryDetail>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentInjuryDetails", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentInjuryDetail.TenantId));
            b.Property(x => x.DateOfInjury).HasColumnType("date");
            b.Property(x => x.ToDateOfInjury).HasColumnType("date");
            b.Property(x => x.ClaimNumber).HasColumnName(nameof(AppointmentInjuryDetail.ClaimNumber)).IsRequired().HasMaxLength(AppointmentInjuryDetailConsts.ClaimNumberMaxLength);
            b.Property(x => x.WcabAdj).HasColumnName(nameof(AppointmentInjuryDetail.WcabAdj)).HasMaxLength(AppointmentInjuryDetailConsts.WcabAdjMaxLength);
            b.Property(x => x.BodyPartsSummary).HasColumnName(nameof(AppointmentInjuryDetail.BodyPartsSummary)).IsRequired().HasMaxLength(AppointmentInjuryDetailConsts.BodyPartsSummaryMaxLength);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<WcabOffice>().WithMany().HasForeignKey(x => x.WcabOfficeId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<AppointmentBodyPart>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentBodyParts", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentBodyPart.TenantId));
            b.Property(x => x.BodyPartDescription).HasColumnName(nameof(AppointmentBodyPart.BodyPartDescription)).IsRequired().HasMaxLength(AppointmentBodyPartConsts.BodyPartDescriptionMaxLength);
            b.HasOne<AppointmentInjuryDetail>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentInjuryDetailId).OnDelete(DeleteBehavior.NoAction);
        });

        builder.Entity<AppointmentClaimExaminer>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentClaimExaminers", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentClaimExaminer.TenantId));
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentClaimExaminer.Name)).HasMaxLength(AppointmentClaimExaminerConsts.NameMaxLength);
            b.Property(x => x.Suite).HasColumnName(nameof(AppointmentClaimExaminer.Suite)).HasMaxLength(AppointmentClaimExaminerConsts.SuiteMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(AppointmentClaimExaminer.Email)).HasMaxLength(AppointmentClaimExaminerConsts.EmailMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(AppointmentClaimExaminer.PhoneNumber)).HasMaxLength(AppointmentClaimExaminerConsts.PhoneNumberMaxLength);
            b.Property(x => x.Fax).HasColumnName(nameof(AppointmentClaimExaminer.Fax)).HasMaxLength(AppointmentClaimExaminerConsts.FaxMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(AppointmentClaimExaminer.Street)).HasMaxLength(AppointmentClaimExaminerConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(AppointmentClaimExaminer.City)).HasMaxLength(AppointmentClaimExaminerConsts.CityMaxLength);
            b.Property(x => x.Zip).HasColumnName(nameof(AppointmentClaimExaminer.Zip)).HasMaxLength(AppointmentClaimExaminerConsts.ZipMaxLength);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<AppointmentPrimaryInsurance>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "AppointmentPrimaryInsurances", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(AppointmentPrimaryInsurance.TenantId));
            b.Property(x => x.Name).HasColumnName(nameof(AppointmentPrimaryInsurance.Name)).HasMaxLength(AppointmentPrimaryInsuranceConsts.NameMaxLength);
            b.Property(x => x.Suite).HasColumnName(nameof(AppointmentPrimaryInsurance.Suite)).HasMaxLength(AppointmentPrimaryInsuranceConsts.SuiteMaxLength);
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(AppointmentPrimaryInsurance.PhoneNumber)).HasMaxLength(AppointmentPrimaryInsuranceConsts.PhoneNumberMaxLength);
            b.Property(x => x.FaxNumber).HasColumnName(nameof(AppointmentPrimaryInsurance.FaxNumber)).HasMaxLength(AppointmentPrimaryInsuranceConsts.FaxNumberMaxLength);
            b.Property(x => x.Street).HasColumnName(nameof(AppointmentPrimaryInsurance.Street)).HasMaxLength(AppointmentPrimaryInsuranceConsts.StreetMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(AppointmentPrimaryInsurance.City)).HasMaxLength(AppointmentPrimaryInsuranceConsts.CityMaxLength);
            b.Property(x => x.Zip).HasColumnName(nameof(AppointmentPrimaryInsurance.Zip)).HasMaxLength(AppointmentPrimaryInsuranceConsts.ZipMaxLength);
            b.HasOne<Appointment>().WithMany().IsRequired().HasForeignKey(x => x.AppointmentId).OnDelete(DeleteBehavior.NoAction);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
        });

        // 2026-05-15: per-tenant invitation rows. TokenHash is the
        // primary lookup key + uniquely indexed so two simultaneous
        // issuances cannot collide (256-bit token entropy makes a
        // natural collision astronomically unlikely, but the unique
        // index is cheap defense). Email and InvitedByUserId carry
        // audit information; AcceptedAt + AcceptedByUserId are nullable
        // until the recipient completes registration.
        // Submit-Query / Contact-Us storage. Single Message column (max 500),
        // submitter + tenant captured by ABP audit + the IMultiTenant filter.
        builder.Entity<UserQuery>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "UserQueries", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(UserQuery.TenantId));
            b.Property(x => x.Message).IsRequired().HasMaxLength(UserQueryConsts.MessageMaxLength);
        });

        builder.Entity<Invitation>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Invitations", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.TenantId).HasColumnName(nameof(Invitation.TenantId));
            b.Property(x => x.Email).IsRequired().HasMaxLength(InvitationConsts.EmailMaxLength);
            b.Property(x => x.FirstName).HasMaxLength(InvitationConsts.NameMaxLength);
            b.Property(x => x.LastName).HasMaxLength(InvitationConsts.NameMaxLength);
            b.Property(x => x.FirmName).HasMaxLength(InvitationConsts.FirmNameMaxLength);
            b.Property(x => x.UserType).IsRequired();
            b.Property(x => x.TokenHash).IsRequired().HasMaxLength(InvitationConsts.TokenHashLength);
            b.Property(x => x.ExpiresAt).IsRequired();
            b.Property(x => x.AcceptedAt);
            b.Property(x => x.AcceptedByUserId);
            b.Property(x => x.InvitedByUserId).IsRequired();
            b.HasIndex(x => x.TokenHash).IsUnique().HasFilter("[IsDeleted] = 0");
        });
    }

    /// <summary>
    /// Doctor itself. The host gates this behind IsHostDatabase(); the office context configures
    /// it unconditionally, so the call site -- not this method -- decides.
    ///
    /// <para>Split from <see cref="ConfigureDoctorJoinEntities"/> on purpose. The office context
    /// adds Doctor's child collections, and those must be declared BEFORE the join entities:
    /// <c>HasMany(...).WithOne()</c> names no inverse navigation, so if the join entities have
    /// already declared the relationship in full, EF reads it as a second relationship and
    /// invents a <c>DoctorId1</c> shadow column. Call order here is load-bearing.</para>
    /// </summary>
    internal static void ConfigureDoctor(this ModelBuilder builder)
    {
        builder.Entity<Doctor>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Doctors", CaseEvaluationConsts.DbSchema);
            b.Property(x => x.TenantId).HasColumnName(nameof(Doctor.TenantId));
            b.ConfigureByConvention();
            b.Property(x => x.FirstName).HasColumnName(nameof(Doctor.FirstName)).IsRequired().HasMaxLength(DoctorConsts.FirstNameMaxLength);
            b.Property(x => x.LastName).HasColumnName(nameof(Doctor.LastName)).IsRequired().HasMaxLength(DoctorConsts.LastNameMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(Doctor.Email)).IsRequired().HasMaxLength(DoctorConsts.EmailMaxLength);
            b.Property(x => x.Gender).HasColumnName(nameof(Doctor.Gender));
            // One-doctor-per-tenant invariant (PARITY-FLAG-NEW-006). Filtered
            // unique index so even a direct SQL insert cannot create a second
            // live Doctor in a tenant. Excludes host-scoped rows (TenantId
            // null) and soft-deleted rows so "delete then re-create" works.
            // Declared once here, so the host and office schemas cannot drift
            // (matching the Appointment Phase-11f / Packet soft-delete precedent).
            b.HasIndex(x => x.TenantId)
                .IsUnique()
                .HasFilter(TenantScopedSoftDeleteFilter)
                .HasDatabaseName("IX_AppEntity_Doctors_TenantId_Unique");
        });
    }

    /// <summary>
    /// Doctor's two join entities. Must be configured AFTER <see cref="ConfigureDoctor"/> and
    /// after any context-specific <c>HasMany</c> on Doctor -- see the remarks there.
    /// </summary>
    internal static void ConfigureDoctorJoinEntities(this ModelBuilder builder)
    {
        builder.Entity<DoctorAppointmentType>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DoctorAppointmentType", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.DoctorId, x.AppointmentTypeId });
            b.HasOne(x => x.Doctor).WithMany(x => x.AppointmentTypes).HasForeignKey(x => x.DoctorId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.AppointmentType).WithMany(x => x.DoctorAppointmentTypes).HasForeignKey(x => x.AppointmentTypeId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.DoctorId, x.AppointmentTypeId });
            // G6/H2.1: mirror principal soft-delete filters on the join so EF
            // does not warn about navigation-vs-dependent inconsistency.
            // Doctor's IMultiTenant filter follows through the join automatically.
            b.HasQueryFilter(x => !x.Doctor.IsDeleted && !x.AppointmentType.IsDeleted);
        });

        builder.Entity<DoctorLocation>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "DoctorLocation", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.HasKey(x => new { x.DoctorId, x.LocationId });
            b.HasOne(x => x.Doctor).WithMany(x => x.Locations).HasForeignKey(x => x.DoctorId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Location).WithMany(x => x.DoctorLocations).HasForeignKey(x => x.LocationId).IsRequired().OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.DoctorId, x.LocationId });
            b.HasQueryFilter(x => !x.Doctor.IsDeleted && !x.Location.IsDeleted);
        });
    }

    /// <summary>
    /// Patient. Gated behind IsHostDatabase() by the host context, unconditional in the office context.
    /// </summary>
    internal static void ConfigurePatient(this ModelBuilder builder)
    {
        builder.Entity<Patient>(b =>
        {
            b.ToTable(CaseEvaluationConsts.DbTablePrefix + "Patients", CaseEvaluationConsts.DbSchema);
            b.ConfigureByConvention();
            b.Property(x => x.FirstName).HasColumnName(nameof(Patient.FirstName)).IsRequired().HasMaxLength(PatientConsts.FirstNameMaxLength);
            b.Property(x => x.LastName).HasColumnName(nameof(Patient.LastName)).IsRequired().HasMaxLength(PatientConsts.LastNameMaxLength);
            b.Property(x => x.MiddleName).HasColumnName(nameof(Patient.MiddleName)).HasMaxLength(PatientConsts.MiddleNameMaxLength);
            b.Property(x => x.Email).HasColumnName(nameof(Patient.Email)).IsRequired().HasMaxLength(PatientConsts.EmailMaxLength);
            b.Property(x => x.GenderId).HasColumnName(nameof(Patient.GenderId));
            b.Property(x => x.DateOfBirth).HasColumnName(nameof(Patient.DateOfBirth));
            b.Property(x => x.PhoneNumber).HasColumnName(nameof(Patient.PhoneNumber)).HasMaxLength(PatientConsts.PhoneNumberMaxLength);
            b.Property(x => x.SocialSecurityNumber).HasColumnName(nameof(Patient.SocialSecurityNumber)).HasMaxLength(PatientConsts.SocialSecurityNumberMaxLength);
            b.Property(x => x.Address).HasColumnName(nameof(Patient.Address)).HasMaxLength(PatientConsts.AddressMaxLength);
            b.Property(x => x.City).HasColumnName(nameof(Patient.City)).HasMaxLength(PatientConsts.CityMaxLength);
            b.Property(x => x.ZipCode).HasColumnName(nameof(Patient.ZipCode)).HasMaxLength(PatientConsts.ZipCodeMaxLength);
            b.Property(x => x.CellPhoneNumber).HasColumnName(nameof(Patient.CellPhoneNumber)).HasMaxLength(PatientConsts.CellPhoneNumberMaxLength);
            b.Property(x => x.PhoneNumberTypeId).HasColumnName(nameof(Patient.PhoneNumberTypeId));
            b.Property(x => x.Street).HasColumnName(nameof(Patient.Street)).HasMaxLength(PatientConsts.StreetMaxLength);
            b.Property(x => x.InterpreterVendorName).HasColumnName(nameof(Patient.InterpreterVendorName)).HasMaxLength(PatientConsts.InterpreterVendorNameMaxLength);
            b.Property(x => x.ApptNumber).HasColumnName(nameof(Patient.ApptNumber)).HasMaxLength(PatientConsts.ApptNumberMaxLength);
            b.Property(x => x.OthersLanguageName).HasColumnName(nameof(Patient.OthersLanguageName)).HasMaxLength(PatientConsts.OthersLanguageNameMaxLength);
            b.HasOne<State>().WithMany().HasForeignKey(x => x.StateId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne<AppointmentLanguage>().WithMany().HasForeignKey(x => x.AppointmentLanguageId).OnDelete(DeleteBehavior.SetNull);
            // IP6 (2026-06-05): optional -- a record-only patient has no login until claimed.
            b.HasOne<IdentityUser>().WithMany().IsRequired(false).HasForeignKey(x => x.IdentityUserId).OnDelete(DeleteBehavior.NoAction);
        });
    }
}
