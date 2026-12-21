using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Medallion.Threading;
using Medallion.Threading.Redis;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.MicrosoftAccount;
using Microsoft.AspNetCore.Authentication.Twitter;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using HealthcareSupport.CaseEvaluation.DataProtection;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Volo.Abp.PermissionManagement;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthcareSupport.CaseEvaluation.ApiDocumentation;
using HealthcareSupport.CaseEvaluation.Hosting;
using HealthcareSupport.CaseEvaluation.EntityFrameworkCore;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.RateLimiting;
using StackExchange.Redis;
using Microsoft.OpenApi.Models;
using HealthcareSupport.CaseEvaluation.HealthChecks;
using Hangfire;
using Hangfire.SqlServer;
using HealthcareSupport.CaseEvaluation.BackgroundJobs;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.Timing;
using Volo.Abp.BackgroundJobs.Hangfire;
using Volo.Abp.Hangfire;
using Volo.Abp.Caching.StackExchangeRedis;
using Volo.Abp.DistributedLocking;
using Volo.Abp.TextTemplateManagement;
using Volo.Abp;
using Volo.Abp.Studio;
using Volo.Abp.Account;
using Volo.Abp.AspNetCore.Mvc;
using Volo.Abp.AspNetCore.Mvc.UI.MultiTenancy;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Auditing;
using Volo.Abp.AspNetCore.Mvc.UI.Theme.Shared;
using Volo.Abp.AspNetCore.Security;
using Volo.Abp.AspNetCore.Auditing;
using Volo.Abp.AspNetCore.Serilog;
using Volo.Abp.Autofac;
using Volo.Abp.Caching;
using Volo.Abp.Identity.AspNetCore;
using Volo.Abp.Modularity;
using Volo.Abp.Security.Claims;
using Volo.Abp.Swashbuckle;
using Volo.Abp.UI.Navigation.Urls;
using Volo.Abp.VirtualFileSystem;
using Volo.Abp.Studio.Client.AspNetCore;
using Volo.Abp.AspNetCore.Authentication.JwtBearer;
using Localization.Resources.AbpUi;
using Volo.Abp.Account.Localization;
using Volo.Abp.Localization;
using Serilog;

namespace HealthcareSupport.CaseEvaluation;

[DependsOn(
    typeof(CaseEvaluationHttpApiModule),
    typeof(AbpAutofacModule),
    typeof(AbpStudioClientAspNetCoreModule),
    typeof(AbpCachingStackExchangeRedisModule),
    typeof(AbpDistributedLockingModule),
    typeof(AbpAspNetCoreMvcUiMultiTenancyModule),
    typeof(AbpIdentityAspNetCoreModule),
    typeof(CaseEvaluationApplicationModule),
    typeof(CaseEvaluationEntityFrameworkCoreModule),
    typeof(AbpSwashbuckleModule),
    typeof(AbpBackgroundJobsHangfireModule),
    typeof(AbpAspNetCoreSerilogModule)
    )]
public class CaseEvaluationHttpApiHostModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        var configuration = context.Services.GetConfiguration();
        var hostingEnvironment = context.Services.GetHostingEnvironment();

        // T12 (2026-07-09): fail fast if required prod secrets/config are missing or placeholders.
        Hosting.HostingConfigValidator.ValidateOrThrow(
            configuration, hostingEnvironment.IsDevelopment(), requireSigningCertificate: false,
            requireUploadScanner: true, requireUploadStaging: true);

        // B12: the admin-password store, and the startup gate that refuses a host configuring
        // neither or both. Registered in both this process and the other one that can create a
        // database, so neither can seed a published default.
        EntityFrameworkCore.AdminPasswords.AdminPasswordStoreRegistrar.Register(
            context.Services, configuration, hostingEnvironment.IsDevelopment());

        // Development only, decided in code: see IdentityModelPiiLogging for why a setting is not enough.
        Hosting.IdentityModelPiiLogging.Apply(hostingEnvironment, configuration);

        ConfigureStudio(hostingEnvironment);
        ConfigureUrls(configuration);
        ConfigureConventionalControllers();
        ConfigureAuthentication(context, configuration);
        ConfigureSwagger(context, configuration);
        ConfigureCache();
        ConfigureVirtualFileSystem(context);
        if (!AbpStudioAnalyzeHelper.IsInAnalyzeMode)
        {
            ConfigureDataProtection(context, configuration);
        }
        ConfigureDistributedLocking(context, configuration);
        ConfigureCors(context, configuration);
        ConfigureExternalProviders(context);
        ConfigureHealthChecks(context);
        ConfigureHangfire(context, configuration);
        ConfigurePasswordResetRateLimiter(context);
        ConfigureUploadLimits(context);
        ConfigureForwardedHeaders(context, configuration);
        ConfigureMultiTenancy(context, configuration);

        // OLD-parity label overrides: inject extra JSON into AbpUi +
        // AbpAccount resources so the SPA's /api/abp/application-localization
        // endpoint serves "Sign Up" / "Sign In" / "Already have an account?"
        // (the same overrides registered in AuthServerModule for Razor pages).
        Configure<AbpLocalizationOptions>(options =>
        {
            options.Resources
                .Get<AbpUiResource>()
                .AddVirtualJson("/Localization/AbpUiOverride");

            options.Resources
                .Get<AccountResource>()
                .AddVirtualJson("/Localization/AccountOverride");
        });

        Configure<PermissionManagementOptions>(options =>
        {
            options.IsDynamicPermissionStoreEnabled = true;
        });

        // 2026-06-09: do not re-save static text-template definitions to the
        // DB from this runtime host. The DbMigrator (runs to completion before
        // api/authserver start) already seeds AbpTextTemplateDefinitionRecords.
        // Unlike the permission/setting/feature savers, the text-template saver
        // is NOT guarded by the distributed lock, so api + authserver booting
        // together both INSERT and collide on the unique name index -- a
        // duplicate-key SqlException at startup (Abp.Account.EmailConfirmationCode).
        // Templates still resolve from the in-memory definition providers at
        // runtime, so disabling the host-side save is safe.
        Configure<TextTemplateManagementOptions>(options =>
        {
            options.SaveStaticTemplatesToDatabase = false;
        });

        // W2-4: stamp the audit-row ApplicationName so /audit-logs distinguishes
        // API-side activity from AuthServer activity. Without this, HttpApi.Host
        // entity-change rows ship with an empty ApplicationName, making the
        // audit grid harder to filter. Cosmetic but improves the audit UX.
        Configure<AbpAuditingOptions>(options =>
        {
            options.ApplicationName = "API";
        });

        // PR-3: the one-time download link carries its ticket in the URL path, and ABP audit rows store
        // the URL. See DownloadTicketHosting for every place the ticket is kept out of.
        Configure<AbpAspNetCoreAuditingOptions>(DownloadTicketHosting.ExcludeFromAuditing);

        Configure<AbpSecurityHeadersOptions>(options =>
        {
            options.Headers["X-Frame-Options"] = "DENY";
        });

        // 2026-05-13 -- map domain error codes that ABP would otherwise
        // route to its default HTTP status (403 for BusinessException) to
        // the semantically-correct 4xx client-error status.
        //
        // 2026-05-15 -- also map the six InternalUser:* error codes from
        // the IT-Admin internal-user-creation flow. Without these, the
        // BusinessException default of 403 surfaces as "Forbidden" on
        // every duplicate-email or invalid-role response, which is
        // semantically wrong (the caller IS authorized to use the
        // endpoint; the input is invalid). Same pattern that closes
        // BUG-003 for RegistrationDuplicateEmail.
        //
        // 2026-05-19 -- closes BUG-023 (Registration confirm-password +
        // firm-name validators were returning 403) and adds the new
        // InternalUserTenantMismatch code from the tenant-admin
        // internal-user creation flow to the same 400 mapping list.
        Configure<Volo.Abp.AspNetCore.ExceptionHandling.AbpExceptionHttpStatusCodeOptions>(options =>
        {
            // BUG-012 Sub-bug 2 (2026-05-22): the 10 shared mappings
            // moved into HealthcareSupport.CaseEvaluation.Exceptions.
            // CaseEvaluationExceptionStatusCodeMappings; same set is
            // invoked from CaseEvaluationAuthServerModule.
            HealthcareSupport.CaseEvaluation.Exceptions.CaseEvaluationExceptionStatusCodeMappings
                .MapSharedRegistrationAndInternalUserCodes(options);

            // B11: the malware scan's refusals. Only this process stores uploads.
            HealthcareSupport.CaseEvaluation.Exceptions.CaseEvaluationExceptionStatusCodeMappings
                .MapUploadScanCodes(options);
            HealthcareSupport.CaseEvaluation.Exceptions.CaseEvaluationExceptionStatusCodeMappings
                .MapReEvaluationLookupCodes(options);

            // Host-specific: InternalUserTenantMismatch + the 4
            // appointment state-machine codes below are HttpApi.Host
            // only -- their controllers don't load into AuthServer.
            options.Map(
                CaseEvaluationDomainErrorCodes.InternalUserTenantMismatch,
                System.Net.HttpStatusCode.BadRequest);

            // BUG-024 follow-up (2026-05-19) -- the appointment state-machine
            // throws this on every illegal transition (Approve from Approved,
            // Reject from Rejected, etc). Same family as BUG-003 / BUG-023:
            // input violates a precondition; HTTP 400 fits the semantic, not
            // 403.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentInvalidTransition,
                System.Net.HttpStatusCode.BadRequest);

            // Item D (2026-08-22) -- the in-AppService password-reset throttle. 429 rather than the
            // default: an unmapped BusinessException becomes 403, which the SPA reads as a
            // permissions failure and shows no message at all. "Too many requests" is both the
            // accurate status and the one a client can act on.
            options.Map(
                CaseEvaluationDomainErrorCodes.PasswordResetThrottled,
                System.Net.HttpStatusCode.TooManyRequests);

            // F-3 (2026-06-08) -- the two Pending->Approved gates in
            // AppointmentManager.ApplyTransitionAsync (requires >=1 injury;
            // requires >=1 active Claim Examiner). The request is well-formed
            // and the caller IS authorized; it conflicts with the appointment's
            // current state (missing a required related entity), so HTTP 409
            // Conflict -- not ABP's default 403 (which the SPA treats as a
            // permission failure and shows no message) and not 400 (the input
            // itself is valid). Mirrors the AppointmentDocumentTypeInUse 409 below.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentApprovalRequiresInjuryDetail,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentApprovalRequiresClaimExaminer,
                System.Net.HttpStatusCode.Conflict);
            // 2026-06-09 -- PQME panel-strike-list approval gate. Was missing
            // from this map (the I15/I16 gate added the throw + en.json text +
            // translator entry but never the status map), so it surfaced as the
            // default 403 + generic message. 409 Conflict like the sibling gates
            // so the SPA shows the localized "panel strike list required" text.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentApprovalRequiresPanelStrikeList,
                System.Net.HttpStatusCode.Conflict);
            // 2026-06-29 -- opposing-consent approval gate (OpposingConsentValidator).
            // Same class as the gates above: it was missing from this map, so a
            // consent block surfaced as the default 403 + the generic "internal
            // error" dialog (a dead-end). 409 Conflict so the SPA shows the
            // localized "consent still pending -- reject instead" message.
            options.Map(
                CaseEvaluationDomainErrorCodes.ChangeRequestConsentNotGranted,
                System.Net.HttpStatusCode.Conflict);

            // 2026-05-15 -- one-doctor-per-tenant invariant guards in
            // DoctorsAppService. Both are client-input / precondition
            // violations; HTTP 400 fits, not ABP's default 403 (which the
            // SPA would treat as a permission failure and retry).
            options.Map(
                CaseEvaluationDomainErrorCodes.DoctorOnePerTenantViolated,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.DoctorCannotDeleteWithDependents,
                System.Net.HttpStatusCode.BadRequest);

            // IP4 (2026-06-05) -- Location master-data integrity guards in
            // LocationManager. All four are client-input / precondition
            // violations (duplicate name, negative fee, bad zip, in-use delete);
            // HTTP 400 fits, not ABP's default 403 (which the SPA would treat as
            // a permission failure).
            options.Map(
                CaseEvaluationDomainErrorCodes.LocationDuplicateName,
                System.Net.HttpStatusCode.BadRequest);
            // #11 (task_59b8c23a): duplicate Facility ID is a client-input violation too.
            options.Map(
                CaseEvaluationDomainErrorCodes.LocationDuplicateFacilityId,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.LocationParkingFeeNegative,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.LocationZipCodeInvalid,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.LocationInUse,
                System.Net.HttpStatusCode.BadRequest);

            // 2026-05-15 -- capacity-aware booking gate
            // (AppointmentsAppService.ValidateDoctorAvailabilityForBooking).
            // All three are client-input precondition violations; HTTP 400 fits.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentBookingSlotFull,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentBookingSlotClosed,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentBookingSlotTypeMismatch,
                System.Net.HttpStatusCode.BadRequest);

            // AF3 + AF4 (2026-06-04) -- Panel Number / appointment-type
            // coupling enforced in AppointmentManager. Both are client-input
            // validation failures (required for PQME / not allowed for AME-IME);
            // HTTP 400 fits, not ABP's default 403.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentPanelNumberRequiredForPqme,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentPanelNumberNotAllowedForType,
                System.Net.HttpStatusCode.BadRequest);

            // BUG-025 (2026-05-21) -- AppointmentDocuments upload size
            // rejections. Extracted to a named static helper so unit
            // tests can verify the mappings without booting the full
            // host (see CaseEvaluationHttpApiHostModuleTests).
            MapAppointmentDocumentErrorCodes(options);

            // G-03-01 (2026-06-03) -- document-category master guards
            // (AppointmentDocumentTypeManager). Both are client-input /
            // precondition violations: a duplicate name per appointment type,
            // or an attempt to edit/delete a reserved system row. HTTP 400 so
            // the SPA shows the localized message instead of ABP's default 403
            // (which it would treat as a permission failure with no message).
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentDocumentTypeNameAlreadyExists,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentDocumentTypeSystemReadOnly,
                System.Net.HttpStatusCode.BadRequest);

            // G-03-03 (PR2) -- deleting a document category still referenced by
            // a document. The request is well-formed and authorized; it
            // conflicts with current state, so HTTP 409 Conflict (not 400).
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentDocumentTypeInUse,
                System.Net.HttpStatusCode.Conflict);

            // Prompt 15 (2026-06-15) -- config-lookup + people delete guards.
            // System rows are read-only (400, like AppointmentDocumentType
            // above); in-use rows conflict with current state (409). Without
            // these the SPA gets ABP's default 403 and shows no message.
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentTypeSystemReadOnly,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentTypeInUse,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentStatusSystemReadOnly,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentLanguageSystemReadOnly,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.AppointmentLanguageInUse,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.StateSystemReadOnly,
                System.Net.HttpStatusCode.BadRequest);
            options.Map(
                CaseEvaluationDomainErrorCodes.StateInUse,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.PatientInUse,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.ApplicantAttorneyInUse,
                System.Net.HttpStatusCode.Conflict);
            options.Map(
                CaseEvaluationDomainErrorCodes.DefenseAttorneyInUse,
                System.Net.HttpStatusCode.Conflict);
        });
    }

    /// <summary>
    /// BUG-025 (2026-05-21) -- HTTP-status mappings for the
    /// AppointmentDocuments upload path. <c>FileTooLarge</c> -> 413
    /// (RFC 7231 canonical "request entity too large"; distinct from
    /// 400 so the SPA can branch the user-facing message without
    /// parsing the body). <c>FileEmpty</c> -> 400 (client-input
    /// validation failure, same shape as the other input-validator
    /// codes mapped above).
    /// </summary>
    internal static void MapAppointmentDocumentErrorCodes(Volo.Abp.AspNetCore.ExceptionHandling.AbpExceptionHttpStatusCodeOptions options)
    {
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentDocumentFileTooLarge,
            System.Net.HttpStatusCode.RequestEntityTooLarge);
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty,
            System.Net.HttpStatusCode.BadRequest);
        // F-3 (2026-06-08) -- disallowed file type / magic-byte mismatch
        // (EnsureValidFileFormat). Client-input validation failure: HTTP 400,
        // not ABP's default 403. The throws stay UserFriendlyException (so the
        // "Only PDF and image formats..." message reaches the SPA) but now
        // carry this code so the mapping applies.
        options.Map(
            CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat,
            System.Net.HttpStatusCode.BadRequest);
    }

    /// <summary>
    /// ADR-006 (2026-05-05) -- subdomain tenant routing.
    /// ADR-007 (2026-05-11) -- replaced stock DomainTenantResolveContributor
    /// with HostAwareDomainTenantResolveContributor so the reserved subdomain
    /// "admin" maps to Host context instead of 404. See ADR-007 for the
    /// empirical evidence that the stock contributor 404s on unknown slugs
    /// rather than falling through to host.
    ///
    /// Mirrors AuthServer's resolver config so API requests resolve tenant from
    /// the Host header (e.g. falkinstein.localhost:44327 -> Falkinstein tenant).
    /// QueryString, Cookie, Route, and Header resolvers are dropped so
    /// ?__tenant=GUID cannot override the URL.
    /// </summary>
    /// <remarks>
    /// <c>internal static</c> for the same reason as <see cref="ConfigureUploadLimits"/>:
    /// so the assembled options can be asserted from Application.Tests through this
    /// assembly's <c>InternalsVisibleTo</c>, without booting the ABP host. Phase 3
    /// item APP-OWN-01 (2026-09-04) -- until then NOTHING asserted this chain, and the
    /// claim that `?__tenant=` cannot override the hostname rested entirely on reading
    /// these lines. See TenantResolverChainTests.
    /// </remarks>
    internal static void ConfigureMultiTenancy(
        ServiceConfigurationContext context,
        IConfiguration configuration)
    {
        context.Services.Configure<AbpTenantResolveOptions>(options =>
        {
            options.TenantResolvers.Clear();
            options.TenantResolvers.Add(new CurrentUserTenantResolveContributor());
            // In-house hosting (2026-07-09): host template is config-driven
            // (App:TenantDomainFormat) -- production serves "{0}.api.portal.example.com";
            // local dev falls back to "{0}.localhost". Mirrors the AuthServer resolver.
            options.TenantResolvers.Add(
                HostAwareDomainTenantResolveContributor.FromConfiguration(configuration));
        });
    }

    private void ConfigureStudio(IHostEnvironment hostingEnvironment)
    {
        if (hostingEnvironment.IsProduction())
        {
            Configure<AbpStudioClientOptions>(options =>
            {
                options.IsLinkEnabled = false;
            });
        }
    }

    private static void ConfigureHealthChecks(ServiceConfigurationContext context)
    {
        context.Services.AddCaseEvaluationHealthChecks();
    }

    /// <summary>
    /// BUG-025 (2026-05-21) -- defense-in-depth size caps on
    /// multipart/form-data uploads.
    ///
    /// <para>The AppointmentDocuments AppService enforces
    /// <see cref="HealthcareSupport.CaseEvaluation.AppointmentDocuments.AppointmentDocumentsAppService.MaxFileSizeBytes"/>
    /// (10 MB) at the application layer. That check fires only after
    /// the request body is buffered, so this method configures the
    /// framework-layer caps (Kestrel + FormOptions) at 12 MB -- a 2 MB
    /// buffer above the 10 MB AppService cap so multipart boundary
    /// headers plus small request overhead don't trip the framework's
    /// raw 413 before the AppService's localized
    /// <c>BusinessException</c> + <c>data.MaxBytes</c> /
    /// <c>data.ActualBytes</c> can fire. Uploads above 12 MB get a
    /// framework 413 with no localized message; uploads between 10 MB
    /// and 12 MB get the friendly localized 413 with data so the SPA
    /// can render "max 10 MB" + the actual size.</para>
    /// </summary>
    internal static void ConfigureUploadLimits(ServiceConfigurationContext context)
    {
        const long FrameworkCapBytes = 12L * 1024 * 1024;

        context.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
        {
            options.Limits.MaxRequestBodySize = FrameworkCapBytes;
        });

        context.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = FrameworkCapBytes;
        });
    }

    /// <summary>
    /// In-house hosting (2026-07-09, G7): honor nginx's X-Forwarded-Proto so the API
    /// sees the original https scheme behind TLS termination (correct absolute URLs +
    /// secure cookies). .NET 8+ ignores forwarded headers from proxies not in the
    /// allowlist; the LAN box's only ingress is our own nginx, so both allowlists are
    /// cleared to trust the in-network proxy. Applied unconditionally (unlike the
    /// AuthServer's old dev-only gate) so production works. Internal + static so it is
    /// unit-testable via the module's InternalsVisibleTo.
    ///
    /// <para>2026-07-29 -- X-Forwarded-For added. Without it
    /// <c>Connection.RemoteIpAddress</c> was the nginx CONTAINER address for every
    /// request (the api service publishes no ports, so nginx is its sole ingress).
    /// That silently collapsed every "per-IP" rate-limit partition into ONE global
    /// bucket in production: external-signup register became 15/hour for the whole
    /// deployment rather than per client, and the password-reset secondary limiter
    /// became 50/hour for the whole deployment. The buckets read as per-IP controls
    /// in code while behaving as a shared quota in the deployed stack.</para>
    ///
    /// <para>Trusting a client-supplied header would normally be a spoofing vector.
    /// It is not one here: nginx sets the header from
    /// <c>$proxy_add_x_forwarded_for</c>, which APPENDS the real <c>$remote_addr</c>
    /// to the end of whatever the client sent, and this middleware reads
    /// right-to-left consuming <c>ForwardLimit</c> entries (default 1). A forged
    /// <c>X-Forwarded-For: 1.2.3.4</c> therefore arrives as <c>1.2.3.4, &lt;real&gt;</c>
    /// and the real address is the one used. <b>Do not raise ForwardLimit</b> -- that
    /// is what would start trusting client-supplied hops. Ref:
    /// https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer
    /// </para>
    /// </summary>
    internal static void ConfigureForwardedHeaders(
        ServiceConfigurationContext context,
        IConfiguration configuration)
    {
        context.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // #928: the allowlist decides which PEER may send forwarded headers, and our peer is
            // always our own nginx. Blank configuration keeps the historical "trust any peer",
            // which is correct while nginx is the only ingress. ForwardLimit is untouched -- see
            // the remarks above for why raising it is what would make the partitions spoofable.
            TrustedProxyNetworks.Apply(options, configuration);
        });
    }

    private void ConfigureUrls(IConfiguration configuration)
    {
        Configure<AppUrlOptions>(options =>
        {
            options.Applications["Angular"].RootUrl = configuration["App:AngularUrl"];
            // 2026-05-18 -- confirmation + reset URLs are hosted by the
            // AuthServer Razor pages (custom overrides under Pages/Account/),
            // not the SPA. Repointed from the deleted SPA routes. Mirrors
            // the same config in CaseEvaluationAuthServerModule. See
            // docs/plans/2026-05-18-fix-verification-email-url.md.
            options.Applications["MVC"].Urls[AccountUrlNames.PasswordReset] = "Account/ResetPassword";
            options.Applications["MVC"].Urls[AccountUrlNames.EmailConfirmation] = "Account/EmailConfirmation";
        });
    }

    private void ConfigureCache()
    {
        Configure<AbpDistributedCacheOptions>(options =>
        {
            options.KeyPrefix = "CaseEvaluation:";
        });
    }

    private void ConfigureVirtualFileSystem(ServiceConfigurationContext context)
    {
        var hostingEnvironment = context.Services.GetHostingEnvironment();

        if (hostingEnvironment.IsDevelopment())
        {
            // See AuthServer module for the rationale: Directory.Exists guard
            // protects the embedded fileset in Docker (where the host source
            // tree isn't mounted). Without the guard, all CaseEvaluation
            // localization JSON gets replaced by an empty directory and
            // every L("Menu:Home"), L("Enum:..."), L("Appointment:Action:...")
            // call returns the literal key.
            var basePath = hostingEnvironment.ContentRootPath;
            string Resolve(string projectName) => Path.Combine(
                basePath,
                string.Format("..{0}..{0}src{0}{1}", Path.DirectorySeparatorChar, projectName));

            var sharedPath = Resolve("HealthcareSupport.CaseEvaluation.Domain.Shared");
            var domainPath = Resolve("HealthcareSupport.CaseEvaluation.Domain");
            var appContractsPath = Resolve("HealthcareSupport.CaseEvaluation.Application.Contracts");
            var appPath = Resolve("HealthcareSupport.CaseEvaluation.Application");
            var httpApiPath = Resolve("HealthcareSupport.CaseEvaluation.HttpApi");

            Configure<AbpVirtualFileSystemOptions>(options =>
            {
                if (Directory.Exists(sharedPath))
                {
                    options.FileSets.ReplaceEmbeddedByPhysical<CaseEvaluationDomainSharedModule>(sharedPath);
                }
                if (Directory.Exists(domainPath))
                {
                    options.FileSets.ReplaceEmbeddedByPhysical<CaseEvaluationDomainModule>(domainPath);
                }
                if (Directory.Exists(appContractsPath))
                {
                    options.FileSets.ReplaceEmbeddedByPhysical<CaseEvaluationApplicationContractsModule>(appContractsPath);
                }
                if (Directory.Exists(appPath))
                {
                    options.FileSets.ReplaceEmbeddedByPhysical<CaseEvaluationApplicationModule>(appPath);
                }
                if (Directory.Exists(httpApiPath))
                {
                    options.FileSets.ReplaceEmbeddedByPhysical<CaseEvaluationHttpApiModule>(httpApiPath);
                }
            });
        }
    }

    private void ConfigureConventionalControllers()
    {
        Configure<AbpAspNetCoreMvcOptions>(options =>
        {
            options.ConventionalControllers.Create(typeof(CaseEvaluationApplicationModule).Assembly);
        });
    }

    /// <summary>
    /// Phase 10 (2026-05-03) + BUG-035 fix (2026-05-22) -- ASP.NET Core
    /// rate limiter scoped to anonymous endpoints under
    /// <c>/api/public/external-account</c> +
    /// <c>/api/public/appointment-documents</c> +
    /// <c>/api/public/external-signup/register</c>.
    ///
    /// <para><b>Password-reset (dual-partition):</b> two chained
    /// FixedWindow limiters per OWASP Forgot Password Cheat Sheet:
    /// <list type="bullet">
    /// <item><description>Primary: per-account 5/hour partitioned by the
    /// <c>email</c> field of the JSON body (read by
    /// <see cref="RateLimiting.PasswordResetEmailPeekMiddleware"/> and
    /// stashed in <c>HttpContext.Items</c>). Fallback chain when the
    /// stash is empty: <c>?email=</c> query -> JWT sub -> client IP.
    /// </description></item>
    /// <item><description>Secondary: per-IP 50/hour. Catches truly
    /// abusive IPs without punishing NAT/CGNAT-shared users for one
    /// neighbor's behavior (the BUG-035 footgun).</description></item>
    /// </list>
    /// Requests must pass BOTH partitions; either alone returns 429.
    /// </para>
    ///
    /// <para><b>Other prefixes</b> (document-upload-by-code,
    /// external-signup register) keep their existing single-layer
    /// IP-based 5/hour buckets. Those weren't part of BUG-035.</para>
    ///
    /// <para>The middleware reads the body up to a 4 KB cap and
    /// rewinds the stream so MVC's model binding still sees the
    /// body. The original Phase 10 doc-comment claimed body
    /// partitioning was "not worth the per-request cost" -- BUG-035
    /// showed that calculation missed the shared-IP DoS vector. The
    /// 4 KB read is negligible cost compared to the security gap it
    /// closes.</para>
    ///
    /// <para>OnRejected emits <c>Retry-After</c> (OWASP API4
    /// recommendation) so callers can compute wait time without
    /// out-of-band knowledge of the window.</para>
    ///
    /// <para>Refs:
    /// https://cheatsheetseries.owasp.org/cheatsheets/Forgot_Password_Cheat_Sheet.html ,
    /// https://learn.microsoft.com/en-us/aspnet/core/performance/rate-limit
    /// </para>
    /// </summary>
    // 2026-09-08 (#702): private -> internal, matching ConfigureUploadLimits and the path
    // predicates. Testing the PREDICATES alone proved nothing about the limiter: deleting a
    // branch from the partitioner left every predicate test green while the endpoint went
    // back to unthrottled. The wiring is the thing worth guarding, so it has to be reachable.
    internal static void ConfigurePasswordResetRateLimiter(ServiceConfigurationContext context)
    {
        context.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = (int)System.Net.HttpStatusCode.TooManyRequests;

            options.OnRejected = (rejectionContext, _) =>
            {
                // Emit Retry-After when the rejecting lease exposes it.
                // FixedWindowRateLimiter does, so callers can wait the
                // window without polling.
                if (rejectionContext.Lease.TryGetMetadata(
                        System.Threading.RateLimiting.MetadataName.RetryAfter,
                        out var retryAfter))
                {
                    rejectionContext.HttpContext.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                // #927: the changes feed answers every refusal with 403 and the Gesco envelope. Its consumer
                // treats 403 as safe; a 429 would pause both of its features for minutes.
                if (IsFeedPath(rejectionContext.HttpContext))
                {
                    return WriteFeedRejectionAsync(rejectionContext.HttpContext);
                }

                return System.Threading.Tasks.ValueTask.CompletedTask;
            };

            // BUG-035: per-account (per-email) primary limiter.
            // 5/hour bucket per unique email keeps brute-force /
            // mailbox-flooding capped at the OWASP-recommended level
            // for password reset.
            var perEmailLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<Microsoft.AspNetCore.Http.HttpContext, string>(
                httpContext =>
                {
                    if (IsPasswordResetPath(httpContext))
                    {
                        var key = ResolvePasswordResetEmailPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"pwd-reset-email:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                // Item D (2026-08-22): raised 5 -> 10 to match the AppService throttle
                                // that now guards BOTH entry paths. This middleware only ever saw the
                                // API path (the AuthServer page calls the service in-process, so no
                                // middleware runs), and a stricter limit here than in the shared choke
                                // point would refuse API callers the page would have allowed.
                                PermitLimit = 10,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsDocumentUploadByCodePath(httpContext))
                    {
                        // Phase 14b (2026-05-04) -- per-verification-code
                        // rate limit on the anonymous document-upload
                        // endpoint at /api/public/appointment-documents/{id}/upload-by-code/{code}.
                        //
                        // CORRECTED 2026-09-08 (#702). This said the partition made
                        // "brute-force attempts against ANY document share the same bucket
                        // per IP / per code". It does not: the key IS the supplied code, so
                        // each guess opens its own bucket and a guessing run is unbounded
                        // here. What this actually caps is repeated use of ONE known code.
                        // The run is bounded by the per-IP partition chained in the
                        // secondary limiter below, added by the same issue.
                        var key = ResolveDocumentUploadPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"doc-upload:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = 5,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsExternalSignupRegisterPath(httpContext))
                    {
                        // 2026-05-13 -- rate-limit the anonymous register
                        // endpoint so the BUG-001 fix (generic error
                        // message that no longer echoes the input email)
                        // is not still brute-forceable as an enumeration
                        // oracle via timing or response-byte differentials.
                        // Partition by client IP since this endpoint is
                        // anonymous (no JWT sub).
                        var key = ResolveExternalSignupPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"signup:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                // 2026-07-10 QA: raised 5 -> 15 per-IP/hour so a clinic
                                // behind one NAT'd IP can register several patients in a
                                // session without tripping the anti-enumeration limit.
                                PermitLimit = 15,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsExternalSignupAnonymousLookupPath(httpContext))
                    {
                        // Every OTHER anonymous call under the external-signup prefix: office
                        // resolution by name, invite-token validation, and anything added later.
                        // resolve-tenant turns a guessed name into an office id and validate-invite
                        // probes tokens, so both are enumeration surfaces. Before this branch they
                        // matched nothing and fell through to the unlimited partition.
                        //
                        // Its OWN bucket, not register's: the sign-up page calls these on every
                        // load, and sharing would spend the 15/hour registration budget a clinic
                        // behind one NAT'd address needs.
                        var key = ResolveExternalSignupPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"signup-lookup:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = ExternalSignupLookupRequestsPerHour,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsFeedPath(httpContext))
                    {
                        // #927 -- BEFORE the integration branch, so the feed never shares the 300/hour
                        // bucket reconcile and attendance use.
                        return ResolveFeedPartition(httpContext);
                    }
                    if (IsIntegrationPath(httpContext))
                    {
                        // 2026-07-29 -- the Case Tracker reconcile GET under
                        // /api/integration is anonymous: a shared token is the
                        // only barrier, and since the claim/party payload landed
                        // it returns claim numbers, injury dates, body parts,
                        // employer/insurer details and attorney contacts. A
                        // leaked token previously permitted unbounded
                        // enumeration. Prefix-scoped rather than route-scoped so
                        // any future /api/integration endpoint inherits the cap
                        // instead of having to remember to ask for one.
                        var key = ResolveIntegrationPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"integration:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                // Each reconcile call is ~8-10 indexed reads on ONE office
                                // database, so a post-outage repair sweep needs real
                                // headroom -- throttling their recovery path would be a
                                // worse failure than the one being prevented. 300/hour
                                // leaves that room while capping enumeration at a bounded
                                // rate. Single constant to raise if their sweep outgrows it.
                                PermitLimit = IntegrationRequestsPerHour,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsChangeRequestConsentPath(httpContext))
                    {
                        // 2026-09-08 (#702) -- this prefix previously matched NO partition and
                        // fell through to GetNoLimiter below, so the opposing-consent surface
                        // was entirely unthrottled. Three places said otherwise: the
                        // controller docstring, issue #702, and the phase 5.1 hotspot
                        // rationale. There is no global IP fallback for unnamed paths.
                        //
                        // What this bounds is unauthenticated DATABASE load. Both the GET
                        // landing page and the POST decision call ResolveByRawTokenAsync,
                        // which hashes the token and searches two stores. It is NOT a
                        // guessing control: the token is 32 cryptographic random bytes
                        // (~256 bits), so exhausting it is not a threat a rate limit changes.
                        var key = ResolveClientIpPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"consent:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = ConsentRequestsPerHour,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsDocumentDownloadTicketPath(httpContext))
                    {
                        // 2026-12-18 -- the one-time download link is ANONYMOUS (it carries a ticket
                        // in the path instead of a bearer token), so this bucket is per source IP.
                        // It bounds unauthenticated cost: every redeem hashes the ticket and reads
                        // the cache. It is not what protects the ticket, which is 32 random bytes,
                        // single use and 60 seconds long. nginx has its own limit_req in front.
                        var key = ResolveClientIpPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"doc-download-ticket:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = DocumentDownloadTicketRequestsPerMinute,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    return System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("non-rate-limited");
                });

            // BUG-035: per-IP secondary limiter, generous threshold so
            // NAT/CGNAT-shared users don't block each other under
            // normal usage but a single IP can't fan out across 1000
            // emails.
            //
            // CORRECTED 2026-09-08 (#702). This said "other prefixes already have their
            // own IP-based partitions", which was not true of document-upload: its
            // partition is per-CODE, and a per-code key cannot bound a guessing run
            // because every guess opens its own bucket. Signup and integration ARE
            // IP-partitioned; document-upload is now chained here so it is too.
            var perIpSecondaryLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.Create<Microsoft.AspNetCore.Http.HttpContext, string>(
                httpContext =>
                {
                    if (IsPasswordResetPath(httpContext))
                    {
                        var key = ResolvePasswordResetIpPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"pwd-reset-ip:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = 50,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    if (IsDocumentUploadByCodePath(httpContext))
                    {
                        // 2026-09-08 (#702) -- the per-CODE partition in the primary limiter
                        // caps reuse of one known code; it cannot cap guessing, because a
                        // guessing run supplies a different code each time and so opens a
                        // fresh 5-permit bucket on every attempt. This IP partition is what
                        // actually bounds such a run.
                        //
                        // Guessing is infeasible regardless -- the code is a Guid.NewGuid()
                        // (AppointmentDocumentManager.cs:100, ~122 bits) -- so the value here
                        // is bounding unauthenticated request cost, not protecting the code.
                        var key = ResolveClientIpPartitionKey(httpContext);
                        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                            partitionKey: $"doc-upload-ip:{key}",
                            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                            {
                                PermitLimit = DocumentUploadRequestsPerHourPerIp,
                                Window = TimeSpan.FromHours(1),
                                QueueLimit = 0,
                                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                                AutoReplenishment = true,
                            });
                    }
                    return System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("non-rate-limited-secondary");
                });

            options.GlobalLimiter = System.Threading.RateLimiting.PartitionedRateLimiter.CreateChained(
                perEmailLimiter,
                perIpSecondaryLimiter);
        });
    }

    /// <summary>Policy name used by the password-reset endpoints.</summary>
    public const string PasswordResetRateLimitPolicy = "password-reset-by-email";

    /// <summary>Path prefix matched by the password-reset rate limiter.</summary>
    public const string PasswordResetPathPrefix = "/api/public/external-account";

    /// <summary>Phase 14b: path prefix matched by the document-upload-by-code limiter.</summary>
    public const string DocumentUploadByCodePathPrefix = "/api/public/appointment-documents";

    /// <summary>2026-05-13: full path matched by the register rate limiter.</summary>
    public const string ExternalSignupRegisterPath = "/api/public/external-signup/register";

    /// <summary>Prefix of every external-signup route, anonymous or not.</summary>
    public const string ExternalSignupPathPrefix = "/api/public/external-signup";

    /// <summary>
    /// Anonymous external-signup lookups per client address per hour. Four times the register
    /// budget: the sign-up page makes one or two lookups per load, so a clinic registering its
    /// full 15 patients an hour from one address stays well inside it.
    /// </summary>
    public const int ExternalSignupLookupRequestsPerHour = 60;

    /// <summary>
    /// 2026-07-29: path prefix matched by the machine-to-machine integration limiter
    /// (the Case Tracker reconcile GET and anything added beside it later).
    /// </summary>
    public const string IntegrationPathPrefix = "/api/integration";

    /// <summary>Requests per hour, per source IP, allowed under <see cref="IntegrationPathPrefix"/>.</summary>
    public const int IntegrationRequestsPerHour = 300;

    /// <summary>
    /// #927 -- true for the routes served with the feed token and their own allowances, any verb: the changes feed
    /// (<c>/api/integration/offices/{officeId}/feed</c>), the office list (<c>/api/integration/offices</c>) and the
    /// two blank forms (<c>/api/integration/offices/{officeId}/forms/patient-packet</c> and <c>.../doctor-packet</c>).
    /// Checked BEFORE <see cref="IsIntegrationPath"/> by the limiter, because these have their own allowances and
    /// must not spend the one reconcile and attendance share. A request with the token skips the middleware limiter
    /// (the controllers count it); one without is capped per address and refused with the 403 envelope.
    /// Nothing else matches: reconcile and attendance (<c>offices/{id}/appointments/...</c>) stay in the shared bucket.
    /// </summary>
    internal static bool IsFeedPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (!httpContext.Request.Path.StartsWithSegments(IntegrationPathPrefix + "/offices", out var rest))
        {
            return false;
        }

        var text = (rest.Value ?? string.Empty).Trim('/');
        if (text.Length == 0)
        {
            return true;
        }

        var segments = text.Split('/');
        return segments.Length switch
        {
            2 => Is(segments[1], "feed"),
            3 => Is(segments[1], "forms") && (Is(segments[2], "patient-packet") || Is(segments[2], "doctor-packet")),
            _ => false,
        };
    }

    private static bool Is(string segment, string expected) =>
        string.Equals(segment, expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// #927 -- whether the request carries the valid feed token. False when the validator cannot be resolved,
    /// so a request is never waved past the token-less cap by accident.
    /// </summary>
    internal static bool HasValidFeedToken(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        var validator = httpContext.RequestServices?.GetService<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.FeedTokenValidator>();
        return validator != null
            && validator.IsValid(httpContext.Request.Headers[HealthcareSupport.CaseEvaluation.Integration.CaseTracker.CaseTrackerFeedConsts.FeedTokenHeaderName]);
    }

    /// <summary>
    /// #927 -- the feed's middleware partition. A request WITH the valid token passes: its office's allowance is
    /// counted in the controller after the token check (<see cref="CaseTrackerFeedAllowance"/>), so nobody
    /// without the token can spend it. A request WITHOUT is capped per address, which bounds what a caller
    /// without the token can cost us.
    /// </summary>
    internal static System.Threading.RateLimiting.RateLimitPartition<string> ResolveFeedPartition(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (HasValidFeedToken(httpContext))
        {
            return System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("feed-authenticated");
        }

        var key = ResolveClientIpPartitionKey(httpContext);
        return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"feed-unauth:{key}",
            factory: _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = HealthcareSupport.CaseEvaluation.Integration.CaseTracker.CaseTrackerFeedConsts.UnauthenticatedRequestsPerHourPerIp,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0,
                QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                AutoReplenishment = true,
            });
    }

    /// <summary>#927 -- a feed refusal from the middleware: 403 with the same generic body as a bad token.</summary>
    private static System.Threading.Tasks.ValueTask WriteFeedRejectionAsync(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        httpContext.Response.StatusCode = StatusCodes.Status403Forbidden;
        httpContext.Response.ContentType = "application/json";
        var body = HealthcareSupport.CaseEvaluation.Integration.CaseTracker.CaseTrackerFeedResponseWriter.WriteError(
            "forbidden", "The request is not authorised.", null, Guid.NewGuid(), DateTime.UtcNow);
        return new System.Threading.Tasks.ValueTask(httpContext.Response.WriteAsync(body, httpContext.RequestAborted));
    }

    /// <summary>
    /// 2026-09-08 (#702): path prefix matched by the public opposing-consent limiter.
    /// Until this issue, the prefix matched NO partition and was therefore entirely
    /// unthrottled -- both the controller docstring and #702 wrongly described it as
    /// falling back to a global per-IP limiter. No such fallback exists: the chained
    /// limiter returns <c>GetNoLimiter</c> for every path it does not name.
    /// </summary>
    public const string ChangeRequestConsentPathPrefix = "/api/public/change-request-consent";

    /// <summary>
    /// Requests per hour, per source IP, allowed under <see cref="ChangeRequestConsentPathPrefix"/>.
    ///
    /// <para>Deliberately generous. This limiter exists to bound unauthenticated DATABASE
    /// LOAD -- every request costs a token-hash lookup across two stores -- not to stop
    /// token guessing, which a 256-bit token already makes infeasible. The recipient of a
    /// consent email sends one or two requests; a shared corporate NAT (a law firm, an
    /// insurer) can legitimately send many. 100/hour caps a single source's cost while
    /// staying far above real traffic.</para>
    /// </summary>
    public const int ConsentRequestsPerHour = 100;

    /// <summary>
    /// Requests per hour, per source IP, allowed under <see cref="DocumentUploadByCodePathPrefix"/>.
    ///
    /// <para>2026-09-08 (#702): the per-CODE partition alongside this one cannot throttle
    /// guessing, because each guessed code lands in its own fresh bucket. This IP partition
    /// is what actually bounds a guessing run. Matched to the password-reset IP secondary
    /// (50/hour) rather than the per-code limit of 5, so a clinic uploading for several
    /// patients from one address is unaffected.</para>
    /// </summary>
    public const int DocumentUploadRequestsPerHourPerIp = 50;

    /// <summary>
    /// The anonymous one-time download link, <c>GET /api/app/document-download/{ticket}</c>
    /// (PR-3, 2026-12-18). Matched by prefix so a route added under it later arrives throttled.
    /// </summary>
    public const string DocumentDownloadTicketPathPrefix = "/api/app/document-download";

    /// <summary>
    /// Redeems per minute, per source IP. A clinic behind one address downloads several files in a
    /// row, each one a redeem; 60 a minute is far above that and still caps a flood.
    /// </summary>
    public const int DocumentDownloadTicketRequestsPerMinute = 60;

    /// <summary>
    /// True for any request under <see cref="DocumentDownloadTicketPathPrefix"/>. Internal-static so
    /// unit tests can pin path-matching edge cases.
    /// </summary>
    internal static bool IsDocumentDownloadTicketPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        return httpContext.Request.Path.StartsWithSegments(DocumentDownloadTicketPathPrefix);
    }

    /// <summary>
    /// True when the request targets one of the password-reset endpoints
    /// (<c>send-password-reset-code</c> or <c>reset-password</c>) under
    /// <see cref="PasswordResetPathPrefix"/>. Internal-static so unit
    /// tests can pin path-matching edge cases.
    /// </summary>
    internal static bool IsPasswordResetPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        return httpContext.Request.Path.StartsWithSegments(PasswordResetPathPrefix);
    }

    /// <summary>
    /// Phase 14b -- true when the request targets the anonymous
    /// document-upload-by-code endpoint under
    /// <see cref="DocumentUploadByCodePathPrefix"/>. Internal-static so
    /// unit tests can pin path-matching edge cases.
    /// </summary>
    internal static bool IsDocumentUploadByCodePath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (!httpContext.Request.Path.StartsWithSegments(DocumentUploadByCodePathPrefix))
        {
            return false;
        }
        // Only POSTs to .../{id}/upload-by-code/{code} are rate limited;
        // a future GET on the same prefix should not be throttled.
        if (!HttpMethods.IsPost(httpContext.Request.Method))
        {
            return false;
        }
        var path = httpContext.Request.Path.Value;
        if (path?.Contains("/upload-by-code/", StringComparison.Ordinal) != true)
        {
            return false;
        }
        // Chunked upload (release 2): opening a session is one counted request, but finishing one is not. A
        // second counted request per file would let a party send only two big files an hour. What bounds the
        // page instead is that complete needs an open session owned by the code, and a link may have only one.
        return !path.EndsWith("/complete", StringComparison.Ordinal);
    }

    /// <summary>
    /// 2026-05-13 -- true when the request targets the anonymous
    /// external-signup register endpoint
    /// (<see cref="ExternalSignupRegisterPath"/>). Only POST is matched
    /// (a future GET on the same path -- e.g. for client-side checks --
    /// would not be brute-forceable in the same way).
    /// <para>That reasoning holds for the register path only. Sibling GETs under the same prefix
    /// DO enumerate, and they used to fall through to no limit at all; they are covered by
    /// <see cref="IsExternalSignupAnonymousLookupPath"/>.</para>
    /// </summary>
    internal static bool IsExternalSignupRegisterPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (!HttpMethods.IsPost(httpContext.Request.Method))
        {
            return false;
        }
        return httpContext.Request.Path.Equals(
            ExternalSignupRegisterPath,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True for an ANONYMOUS request anywhere under <see cref="ExternalSignupPathPrefix"/>, except the
    /// register POST (its own bucket) and the Development-only <c>dev/</c> helpers, which refuse to
    /// run outside Development and would otherwise throttle local test tooling.
    /// <para>Prefix-scoped, like the integration matcher, so an anonymous route added here later
    /// arrives already throttled instead of having to remember to ask. Signed-in callers are left
    /// alone: the booking form's external-user lookup runs as the user types, and it is attributable
    /// and bound to a token. The limiter runs after authentication, so the user is known here.</para>
    /// </summary>
    internal static bool IsExternalSignupAnonymousLookupPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (httpContext.User.Identity?.IsAuthenticated == true || IsExternalSignupRegisterPath(httpContext))
        {
            return false;
        }
        var path = httpContext.Request.Path;
        return path.StartsWithSegments(ExternalSignupPathPrefix, StringComparison.OrdinalIgnoreCase)
            && !path.StartsWithSegments(ExternalSignupPathPrefix + "/dev", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 2026-07-29 -- true when the request targets the machine-to-machine integration
    /// surface under <see cref="IntegrationPathPrefix"/>.
    ///
    /// <para>Unlike the other matchers this does NOT filter by HTTP method. The other
    /// three guard endpoints where only one verb is abusable; here the whole prefix is
    /// anonymous and token-gated, so a verb added later should arrive already throttled
    /// rather than depend on someone remembering to widen this check.</para>
    /// </summary>
    internal static bool IsIntegrationPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        return httpContext.Request.Path.StartsWithSegments(IntegrationPathPrefix);
    }

    /// <summary>
    /// 2026-09-08 (#702) -- true when the request targets the anonymous opposing-consent
    /// surface under <see cref="ChangeRequestConsentPathPrefix"/>.
    ///
    /// <para>Like the integration matcher and unlike the other three, this does NOT filter
    /// by HTTP method, and that is deliberate. The cost being bounded is the token-hash
    /// lookup in <c>ChangeRequestConsentManager.ResolveByRawTokenAsync</c>, which BOTH the
    /// GET landing page and the POST decision perform. Matching POST only would leave the
    /// database load reachable through GET.</para>
    ///
    /// <para>The GET is prefetched by email scanners, which is why
    /// <see cref="ConsentRequestsPerHour"/> is set far above real per-recipient traffic
    /// rather than at the per-code limit used elsewhere: a throttle tight enough to catch
    /// a scanner would lock out the legitimate recipient behind the same address.</para>
    /// </summary>
    internal static bool IsChangeRequestConsentPath(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        return httpContext.Request.Path.StartsWithSegments(ChangeRequestConsentPathPrefix);
    }

    /// <summary>
    /// 2026-09-08 (#702) -- pure client-IP partition key, shared by the consent limiter and
    /// the document-upload IP secondary. Returns <c>ip:{address}</c>, or <c>global</c> when
    /// the address is unknown, so the limiter always has a deterministic key.
    ///
    /// <para>The token or code is deliberately NOT part of the key, for the same reason
    /// <see cref="ResolveIntegrationPartitionKey"/> excludes the shared secret: keying on
    /// the credential puts it in partition names, and -- as the existing per-code partition
    /// on document upload shows -- a key that varies with each guess cannot throttle
    /// guessing at all.</para>
    /// </summary>
    /// <para>2026-09-09 (#654): this is now the single implementation of per-IP partitioning.
    /// Three other resolvers carried byte-identical copies of this body; they remain as named
    /// seams -- each documents why ITS endpoint partitions by IP, and keeps the limiter config
    /// readable -- but they delegate here so the keying rule exists once. Sharing one resolver
    /// across policies was already this file's pattern: two policies call this method directly.
    /// If a policy ever needs a different key, change that policy's own method, not this one.</para>
    internal static string ResolveClientIpPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString();
        return string.IsNullOrWhiteSpace(ip) ? "global" : $"ip:{ip}";
    }

    /// <summary>
    /// 2026-07-29 -- partition key for the integration limiter. Purely IP-based: the
    /// caller is a server, so there is no account or code to partition on, and the
    /// shared token deliberately is NOT used as a key (keying on the secret would put
    /// it in partition names and defeat the point, since a leaked token is exactly the
    /// scenario being contained).
    /// </summary>
    internal static string ResolveIntegrationPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
        => ResolveClientIpPartitionKey(httpContext);

    /// <summary>
    /// 2026-05-13 -- partition key for the external-signup register
    /// limiter. Anonymous endpoint -- partition by client IP (and a
    /// "global" fallback if the connection has no remote IP, e.g.
    /// in some test harnesses).
    /// </summary>
    internal static string ResolveExternalSignupPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
        => ResolveClientIpPartitionKey(httpContext);

    /// <summary>
    /// Phase 14b -- partition key for the document-upload-by-code
    /// limiter. Precedence: verification-code path segment (so brute
    /// force against ONE code is throttled) -> client IP (so brute
    /// force across many codes is also throttled). Internal-static for
    /// unit-test reach.
    /// </summary>
    internal static string ResolveDocumentUploadPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        var path = httpContext.Request.Path.Value ?? string.Empty;
        const string Marker = "/upload-by-code/";
        var idx = path.IndexOf(Marker, StringComparison.Ordinal);
        if (idx >= 0)
        {
            var afterMarker = path.Substring(idx + Marker.Length);
            // Trim any trailing slash / query.
            var slash = afterMarker.IndexOf('/');
            var code = slash >= 0 ? afterMarker.Substring(0, slash) : afterMarker;
            if (!string.IsNullOrWhiteSpace(code))
            {
                return $"code:{code}";
            }
        }
        var ip = httpContext.Connection.RemoteIpAddress?.ToString();
        if (!string.IsNullOrWhiteSpace(ip))
        {
            return $"ip:{ip}";
        }
        return "global";
    }

    /// <summary>
    /// BUG-035 fix (2026-05-22) -- resolves the per-account
    /// partition key for the password-reset primary limiter.
    /// Precedence:
    /// <list type="number">
    /// <item><description>Email peeked from the JSON body by
    /// <see cref="RateLimiting.PasswordResetEmailPeekMiddleware"/>
    /// and stashed in <c>HttpContext.Items</c> -- the canonical
    /// per-account control per OWASP Forgot Password Cheat Sheet.</description></item>
    /// <item><description><c>?email=</c> query-string (kept for
    /// backward-compatible test access).</description></item>
    /// <item><description>JWT <c>sub</c> claim (only relevant when
    /// the password-reset endpoint is called from an authenticated
    /// context, e.g. self-service profile flows).</description></item>
    /// <item><description>Client IP -- last-resort fallback for
    /// requests where the body peek failed (malformed JSON, body
    /// too large, etc).</description></item>
    /// </list>
    /// Internal-static so unit tests can verify edge cases without
    /// standing up the middleware pipeline.
    /// </summary>
    internal static string ResolvePasswordResetEmailPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
    {
        if (httpContext.Items.TryGetValue(RateLimiting.PasswordResetEmailPeekMiddleware.ContextItemKey, out var stashed)
            && stashed is string stashedEmail
            && !string.IsNullOrWhiteSpace(stashedEmail))
        {
            return $"email:{stashedEmail}";
        }
        var fromQuery = httpContext.Request.Query["email"].ToString();
        if (!string.IsNullOrWhiteSpace(fromQuery))
        {
            return $"email:{fromQuery.Trim().ToLowerInvariant()}";
        }
        var sub = httpContext.User?.FindFirst("sub")?.Value;
        if (!string.IsNullOrWhiteSpace(sub))
        {
            return $"sub:{sub}";
        }
        var ip = httpContext.Connection.RemoteIpAddress?.ToString();
        if (!string.IsNullOrWhiteSpace(ip))
        {
            return $"ip:{ip}";
        }
        return "global";
    }

    /// <summary>
    /// BUG-035 fix (2026-05-22) -- resolves the per-IP secondary
    /// partition key for the password-reset rate limiter. Pure
    /// IP-based; falls back to <c>"global"</c> when the IP isn't
    /// resolvable.
    /// </summary>
    internal static string ResolvePasswordResetIpPartitionKey(Microsoft.AspNetCore.Http.HttpContext httpContext)
        => ResolveClientIpPartitionKey(httpContext);

    private static void ConfigureAuthentication(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddAbpJwtBearer(options =>
            {
                options.Authority = configuration["AuthServer:Authority"];
                options.RequireHttpsMetadata = configuration.GetValue<bool>("AuthServer:RequireHttpsMetadata");
                options.Audience = "CaseEvaluation";

                // Docker/K8s split-horizon: the API reaches AuthServer via internal DNS
                // (e.g. http://authserver:8080) but tokens carry the public issuer URL
                // (e.g. http://localhost:44368). Three things must align:
                //   1. MetadataAddress  -> internal URL for OIDC discovery fetch
                //   2. ValidIssuer      -> public URL matching the "iss" claim in tokens
                //   3. Authority        -> public URL for default issuer validation
                // When MetaAddress == Authority (local dev), this block is skipped entirely.
                var metaAddress = configuration["AuthServer:MetaAddress"];
                if (!string.IsNullOrEmpty(metaAddress) && metaAddress != configuration["AuthServer:Authority"])
                {
                    options.MetadataAddress = $"{metaAddress.TrimEnd('/')}/.well-known/openid-configuration";
                    options.TokenValidationParameters.ValidIssuer = configuration["AuthServer:Authority"]!.TrimEnd('/') + "/";
                    // In-house hosting (2026-07-09, CHECKPOINT 1): the discovery fetch uses the
                    // INTERNAL http MetaAddress (e.g. http://authserver:8080), which JwtBearer
                    // rejects when RequireHttpsMetadata=true. The metadata hop stays on the trusted
                    // docker network (never host-published) and token security is unchanged -- the
                    // issuer is still validated as https via ValidIssuer + the IssuerValidator below.
                    // So disable require-https-metadata for THIS handler when an internal
                    // MetaAddress is configured (it stays true when MetaAddress == Authority).
                    options.RequireHttpsMetadata = false;
                }

                // ADR-006 (2026-05-05) -- subdomain tenant routing.
                //
                // With each tenant served on its own subdomain
                // (e.g. http://falkinstein.localhost:44368), tokens are issued with
                // `iss: http://falkinstein.localhost:44368/` -- one issuer per tenant.
                // The default ValidIssuer set above is the bare-host URL
                // (http://localhost:44368/) and would reject the per-tenant variants.
                //
                // The IssuerValidator callback accepts any issuer whose host pattern
                // is `<slug>.<authority-host>` on the same scheme + port. This turns
                // a single registered ValidIssuer into a wildcard that mirrors the
                // resolver's `{0}.localhost` format. Compromises nothing: the
                // signing key still has to come from the AuthServer's discovery
                // doc, which the API fetches from the internal MetaAddress.
                //
                // Cross-reference: ADR-006 + Volosoft Medium article on Angular +
                // OpenIddict subdomain resolution.
                var authority = configuration["AuthServer:Authority"]!;
                var authorityUri = new Uri(authority);
                var authorityHost = authorityUri.Host;
                var authorityPort = authorityUri.Port;
                var authorityScheme = authorityUri.Scheme;

                options.TokenValidationParameters.IssuerValidator = (issuer, _, _) =>
                {
                    if (string.IsNullOrEmpty(issuer))
                    {
                        throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException("Empty issuer");
                    }

                    var issuerUri = new Uri(issuer);
                    if (issuerUri.Scheme != authorityScheme || issuerUri.Port != authorityPort)
                    {
                        throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException(
                            $"Issuer scheme/port {issuerUri.Scheme}://...:{issuerUri.Port} does not match authority {authorityScheme}://...:{authorityPort}");
                    }

                    // Accept exact-host match (host context, e.g. admin.localhost
                    // resolves to no tenant) OR any single-label subdomain of the
                    // authority host (e.g. falkinstein.localhost when authority
                    // host is localhost). Reject deeper paths, IPs, and unrelated
                    // hosts.
                    var issuerHost = issuerUri.Host;
                    if (string.Equals(issuerHost, authorityHost, StringComparison.OrdinalIgnoreCase))
                    {
                        return issuer;
                    }
                    if (issuerHost.EndsWith("." + authorityHost, StringComparison.OrdinalIgnoreCase))
                    {
                        var slugPart = issuerHost.Substring(0, issuerHost.Length - authorityHost.Length - 1);
                        if (slugPart.Length > 0 && !slugPart.Contains('.', StringComparison.Ordinal))
                        {
                            return issuer;
                        }
                    }
                    throw new Microsoft.IdentityModel.Tokens.SecurityTokenInvalidIssuerException(
                        $"Issuer host {issuerHost} is not the authority host or a single-label subdomain of it ({authorityHost}).");
                };
                // Clear ValidIssuer so the framework defers to the callback above.
                options.TokenValidationParameters.ValidIssuer = null;
                options.TokenValidationParameters.ValidateIssuer = true;
            });

        context.Services.Configure<AbpClaimsPrincipalFactoryOptions>(options =>
        {
            options.IsDynamicClaimsEnabled = true;
        });
    }

    private static void ConfigureSwagger(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddAbpSwaggerGenWithOidc(
            configuration["AuthServer:Authority"]!,
            ["CaseEvaluation"],
            [AbpSwaggerOidcFlows.AuthorizationCode],
            configuration["AuthServer:MetaAddress"],
            options =>
            {
                options.SwaggerDoc("v1", new OpenApiInfo { Title = "CaseEvaluation API", Version = "v1" });
                options.DocInclusionPredicate((docName, description) => true);
                options.CustomSchemaIds(type => type.FullName);
            });
    }

    /// <summary>
    /// Data Protection for this process: the shared key ring from
    /// <see cref="CaseEvaluationKeyRing"/> (application name, protection at rest), persisted to
    /// Redis whenever a Redis connection is configured, in BOTH dev and prod. The AuthServer and the
    /// API run as separate containers with separate filesystems, so a per-container key store would
    /// leave a token minted by one unreadable at the other (a confirm-email link from the API
    /// returned 403 "Volo.Abp.Identity:InvalidToken" at the AuthServer). The other process's copy of
    /// this method must stay identical; <c>DataProtectionKeyRingTests</c> checks that each reads what
    /// the other protects. <c>internal</c> for those tests, like <c>ConfigureMultiTenancy</c>.
    /// </summary>
    internal static void ConfigureDataProtection(
        ServiceConfigurationContext context,
        IConfiguration configuration)
    {
        var dataProtectionBuilder = CaseEvaluationKeyRing.AddCaseEvaluationDataProtection(context.Services, configuration);

        var redisConfig = configuration["Redis:Configuration"];
        if (!string.IsNullOrWhiteSpace(redisConfig))
        {
            var redis = ConnectionMultiplexer.Connect(redisConfig);
            dataProtectionBuilder.PersistKeysToStackExchangeRedis(redis, CaseEvaluationKeyRing.RedisKey);
        }
    }

    private static void ConfigureDistributedLocking(
        ServiceConfigurationContext context,
        IConfiguration configuration)
    {
        if (AbpStudioAnalyzeHelper.IsInAnalyzeMode)
        {
            return;
        }

        context.Services.AddSingleton<IDistributedLockProvider>(sp =>
        {
            var connection = ConnectionMultiplexer.Connect(configuration["Redis:Configuration"]!);
            return new RedisDistributedSynchronizationProvider(connection.GetDatabase());
        });
    }

    /// <summary>
    /// Wires Hangfire with SQL Server storage to back ABP's background-jobs runtime.
    /// Wave 0 lays the runtime; Wave 1 capabilities (scheduler-notifications) add the
    /// recurring-job classes. Schema is auto-created on first connection via
    /// <c>PrepareSchemaIfNecessary = true</c> (Hangfire default). The dashboard is mounted
    /// at <c>/hangfire</c> in <c>OnApplicationInitialization</c> below; see
    /// <c>CreateHangfireDashboardOptions</c> for who may open it.
    /// </summary>
    private static void ConfigureHangfire(ServiceConfigurationContext context, IConfiguration configuration)
    {
        if (AbpStudioAnalyzeHelper.IsInAnalyzeMode)
        {
            return;
        }

        context.Services.AddHangfire(config =>
        {
            config.UseSqlServerStorage(
                configuration.GetConnectionString("Default"),
                new SqlServerStorageOptions
                {
                    CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                    SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                    QueuePollInterval = TimeSpan.Zero,
                    UseRecommendedIsolationLevel = true,
                    DisableGlobalLocks = true,
                });
        });

        // T7: pin the Hangfire worker pool. The default is ProcessorCount*5 (20 on
        // the 4 vCPU box) -- far more than the 2-worker packet-renderer + the SMTP
        // relay can absorb, so a burst oversubscribes them into timeouts + retries.
        // ABP's AbpBackgroundJobsHangfireModule applies these ServerOptions to the
        // processing server it starts (only HttpApi.Host runs it; AuthServer sets
        // IsJobExecutionEnabled=false).
        context.Services.Configure<AbpHangfireOptions>(options =>
        {
            options.ServerOptions = new BackgroundJobServerOptions
            {
                WorkerCount = 6,
            };
        });

        // G-04-10 (2026-06-02): replace Hangfire's default 10-attempt retry
        // with an explicit 5-attempt policy that KEEPS an exhausted job in the
        // Failed state (a dead-letter) for manual retry from /hangfire, instead
        // of discarding it. AutomaticRetry is a global job filter, so this also
        // covers jobs enqueued through ABP's IBackgroundJobManager adapter
        // (e.g. SendAppointmentEmailJob). Applies to all background jobs;
        // tightening 10 -> 5 is a deliberate SLA choice for transactional work.
        // Docs: https://docs.hangfire.io/en/latest/background-processing/dealing-with-exceptions.html
        foreach (var existing in GlobalJobFilters.Filters
                     .Where(f => f.Instance is AutomaticRetryAttribute)
                     .ToList())
        {
            GlobalJobFilters.Filters.Remove(existing.Instance);
        }
        GlobalJobFilters.Filters.Add(new AutomaticRetryAttribute
        {
            Attempts = 5,
            OnAttemptsExceeded = AttemptsExceededAction.Fail,
        });
    }

    private static void ConfigureCors(ServiceConfigurationContext context, IConfiguration configuration)
    {
        context.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(builder =>
            {
                builder
                    .WithOrigins(
                        configuration["App:CorsOrigins"]?
                            .Split(",", StringSplitOptions.RemoveEmptyEntries)
                            .Select(o => o.Trim().RemovePostFix("/"))
                            .ToArray() ?? Array.Empty<string>()
                    )
                    .WithAbpExposedHeaders()
                    // F-M02 (2026-06-25): expose Retry-After so the cross-origin
                    // AuthServer register page can show how long the rate-limit
                    // throttle (429) lasts instead of a generic failure.
                    .WithExposedHeaders("Retry-After")
                    .SetIsOriginAllowedToAllowWildcardSubdomains()
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            });
        });
    }

    private static void ConfigureExternalProviders(ServiceConfigurationContext context)
    {
        context.Services
            .AddDynamicExternalLoginProviderOptions<GoogleOptions>(
                GoogleDefaults.AuthenticationScheme,
                options =>
                {
                    options.WithProperty(x => x.ClientId);
                    options.WithProperty(x => x.ClientSecret, isSecret: true);
                }
            )
            .AddDynamicExternalLoginProviderOptions<MicrosoftAccountOptions>(
                MicrosoftAccountDefaults.AuthenticationScheme,
                options =>
                {
                    options.WithProperty(x => x.ClientId);
                    options.WithProperty(x => x.ClientSecret, isSecret: true);
                }
            )
            .AddDynamicExternalLoginProviderOptions<TwitterOptions>(
                TwitterDefaults.AuthenticationScheme,
                options =>
                {
                    options.WithProperty(x => x.ConsumerKey);
                    options.WithProperty(x => x.ConsumerSecret, isSecret: true);
                }
            );
    }


    public override void OnApplicationInitialization(ApplicationInitializationContext context)
    {
        var app = context.GetApplicationBuilder();
        var env = context.GetEnvironment();

        // In-house hosting (2026-07-09, G7): forwarded headers first so every
        // downstream middleware sees the original https scheme + client IP from
        // TLS-terminating nginx. Options via ConfigureForwardedHeaders.
        app.UseForwardedHeaders();

        if (env.IsDevelopment())
        {
            app.UseDeveloperExceptionPage();
        }

        app.UseAbpRequestLocalization();
        // One line per request, path only; see CaseEvaluationHost.ConfigureLevels.
        app.UseSerilogRequestLogging();
        app.UseRouting();
        app.MapAbpStaticAssets();
        app.UseAbpStudioLink();
        app.UseAbpSecurityHeaders();
        app.UseCors();
        app.UseAuthentication();

        if (MultiTenancyConsts.IsEnabled)
        {
            app.UseMultiTenancy();
        }

        app.UseUnitOfWork();
        app.UseDynamicClaims();
        app.UseAuthorization();

        // BUG-035 fix (2026-05-22) -- peek the JSON body's `email` field
        // for anonymous password-reset POSTs and stash it in
        // HttpContext.Items so the rate-limiter partitioner can use it
        // as the partition key. Must run before UseRateLimiter so the
        // stash is available when the partitioner executes.
        app.UseMiddleware<RateLimiting.PasswordResetEmailPeekMiddleware>();

        // Phase 10 (2026-05-03) -- enable rate limiter middleware so the
        // [EnableRateLimiting] attribute on the password-reset endpoints
        // takes effect. Placed AFTER UseAuthorization so authenticated
        // callers' JWT sub claim is available to the partitioner.
        app.UseRateLimiter();

        // Development only; the decision and the act of applying it are ApiDocumentationPipeline's.
        ApiDocumentationPipeline.Apply(app, env, context.GetConfiguration()["AuthServer:SwaggerClientId"]);

        // Hangfire dashboard at /hangfire; CreateHangfireDashboardOptions decides who may open it.
        // Hangfire server starts automatically via AbpBackgroundJobsHangFireModule.
        if (!AbpStudioAnalyzeHelper.IsInAnalyzeMode)
        {
            app.UseHangfireDashboard("/hangfire", CreateHangfireDashboardOptions(env.IsDevelopment()));

            // W2-10: register the 3 CCR-driven recurring jobs. Cron timezone is
            // explicit America/Los_Angeles per the deep-dive (08:00 PT for CCR
            // jobs, 07:00 PT for the appointment-day job). Job classes are
            // resolved through ABP DI inside an AbpBackgroundJobExecutionWrapper
            // shape that the lambda invokes via the IServiceProvider.
            ConfigureHangfireRecurringJobs();
        }

        app.UseAuditing();
        app.UseAbpSerilogEnrichers();
        app.UseConfiguredEndpoints();
    }

    /// <summary>
    /// The job dashboard's options for this environment. In Development the dashboard is open, for
    /// local work. Everywhere else it needs a signed-in HOST user holding
    /// <see cref="CaseEvaluationPermissions.BackgroundJobsDashboard.Default"/>: ABP's filter refuses a
    /// request that resolves to an office, then requires an authenticated user and the permission.
    /// This host authenticates by bearer token only, so outside Development a browser gets 401 until
    /// the dashboard has a sign-in of its own.
    /// <para><c>Authorization</c> is set to empty on purpose: Hangfire evaluates it as well as
    /// <c>AsyncAuthorization</c>, and its default is a local-requests-only filter.</para>
    /// </summary>
    internal static DashboardOptions CreateHangfireDashboardOptions(bool isDevelopment)
    {
        if (isDevelopment)
        {
            return new DashboardOptions
            {
                Authorization = [new DevelopmentHangfireDashboardAuthorizationFilter()],
                IgnoreAntiforgeryToken = true,
            };
        }

        return new DashboardOptions
        {
            Authorization = [],
            AsyncAuthorization =
            [
                new AbpHangfireAuthorizationFilter(
                    requiredPermissionName: CaseEvaluationPermissions.BackgroundJobsDashboard.Default),
            ],
        };
    }

    /// <summary>
    /// W2-10: register the 3 CCR-driven Hangfire recurring jobs.
    /// Each cron runs in America/Los_Angeles timezone (per CCR text + OLD's
    /// scheduler convention).
    /// </summary>
    private static void ConfigureHangfireRecurringJobs()
    {
        var options = new RecurringJobOptions { TimeZone = PacificTime.Zone };

        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.RequestSchedulingReminderJob>(
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.RequestSchedulingReminderJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.RequestSchedulingReminderJob.CronExpression,
            options);

        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.CancellationRescheduleReminderJob>(
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.CancellationRescheduleReminderJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.CancellationRescheduleReminderJob.CronExpression,
            options);

        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.AppointmentDayReminderJob>(
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.AppointmentDayReminderJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Appointments.Notifications.Jobs.AppointmentDayReminderJob.CronExpression,
            options);

        // Phase 4c (2026-08-05): without this sweep a consent token nobody clicks stays Pending
        // past its TTL forever and blocks finalize with no signal to staff -- expiry was only
        // ever evaluated when a party followed their link.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.AppointmentChangeRequests.Jobs.ChangeRequestConsentExpirySweepJob>(
            HealthcareSupport.CaseEvaluation.AppointmentChangeRequests.Jobs.ChangeRequestConsentExpirySweepJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.AppointmentChangeRequests.Jobs.ChangeRequestConsentExpirySweepJob.CronExpression,
            options);

        // Phase 14 (2026-05-04) -- JDF overdue sweep, daily 06:00 PT. Ahead of the
        // AppointmentDayReminderJob (07:00) so staff see the flag before the day's
        // reminders go out. Renamed 2026-08-08 from JointDeclarationAutoCancelJob
        // when it stopped cancelling; RecurringJobId still reads "appt-jdf-auto-cancel"
        // because Hangfire keys the persisted registration by that string.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Notifications.Jobs.JointDeclarationOverdueJob>(
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.JointDeclarationOverdueJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.JointDeclarationOverdueJob.CronExpression,
            options);

        // Group F (2026-06-09) -- ONE consolidated appointment-reminder job at
        // 08:15 PT replaces the three former reminder jobs (DueDateApproaching,
        // DueDateDocumentIncomplete, PackageDocumentReminder). It fires once per
        // active appointment on the configured anchors and emits a single
        // due-date + outstanding-documents email per appointment. RecurringJobId
        // is kept at "appt-duedate-approaching", so this updates that existing
        // entry in place; the two retired jobs' recurring entries are purged
        // below so they stop invoking their now-deleted job types.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Notifications.Jobs.AppointmentReminderJob>(
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.AppointmentReminderJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.AppointmentReminderJob.CronExpression,
            options);

        // Retired Group F job IDs -- remove their leftover Hangfire recurring
        // entries (the job types no longer exist).
        global::Hangfire.RecurringJob.RemoveIfExists("appt-duedate-document-incomplete");
        global::Hangfire.RecurringJob.RemoveIfExists("appt-package-doc-reminder");

        // 2026-11-03: the two daily digests are replaced by ONE twice-daily summary job (08:00 and
        // 16:00 PT, the Pacific options above); their recurring entries are purged.
        foreach (var retiredId in HealthcareSupport.CaseEvaluation.Notifications.Jobs.RetiredRecurringJobs.Ids)
        {
            global::Hangfire.RecurringJob.RemoveIfExists(retiredId);
        }

        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Notifications.Jobs.StaffSummaryJob>(
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.StaffSummaryJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.StaffSummaryJob.CronExpression,
            options);

        // #15 (2026-06-22) -- daily 03:00 PT TTL purge of stale booking drafts
        // (transient PHI). Physical delete; minimizes data at rest.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.AppointmentDrafts.Jobs.DraftCleanupJob>(
            HealthcareSupport.CaseEvaluation.AppointmentDrafts.Jobs.DraftCleanupJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.AppointmentDrafts.Jobs.DraftCleanupJob.CronExpression,
            options);

        // Phase 2 T11 (2026-07-15) -- approval reconciliation sweep (every 15 min).
        // Per office: re-enqueue incomplete / stale packet kinds and drain the
        // notification outbox. The crash backstop for the atomic-outbox design --
        // recovers a packet job lost in the approval->enqueue window and any outbox
        // row whose prompt drain enqueue was lost to a shutdown.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Notifications.Jobs.ApprovalReconciliationJob>(
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.ApprovalReconciliationJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Notifications.Jobs.ApprovalReconciliationJob.CronExpression,
            options);

        // Case Tracker integration Part 1 (2026-07-27) -- per-office outbox drain sweep (every
        // 15 min). Backstop for a drain enqueue lost between the approval commit and Hangfire
        // accepting the job, and the mechanism that flushes rows accumulated while an office had
        // the push switched off.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerReconciliationJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerReconciliationJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerReconciliationJob.CronExpression,
            options);

        // #917 (2026-09-23) -- kicks every office's outbox drain every 5 minutes, so a failed push is
        // retried when its wait (5, 10, 20, then 30 minutes) expires rather than at the next 15-minute
        // sweep. Enqueue only; the drain itself skips if that office already has a pass running.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerDrainKickJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerDrainKickJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerDrainKickJob.CronExpression,
            options);

        // #927 (2026-09-24) -- every 5 minutes, checks each office on the Case Tracker changes feed for a silent
        // consumer (no request for 15 minutes) or a stalled position (a row waiting 30 minutes, position not
        // moving), and emails the technical list when either starts and when it clears. Shipped with the
        // endpoint: under the feed nothing is marked Failed, so the failures screen cannot show undelivered rows.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFeedHealthJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFeedHealthJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFeedHealthJob.CronExpression,
            options);

        // Case Tracker integration Part 5 (2026-07-28) -- alerts internal staff about dead-lettered
        // pushes (every 15 min). A permanently failed push means a case silently never reached the
        // Case Tracker; without this it is visible only in the server logs. Batched per office, so a
        // systemic failure sends one email rather than one per row.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFailureAlertJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFailureAlertJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerFailureAlertJob.CronExpression,
            options);

        // Case Tracker integration Part 5 (2026-07-28) -- hourly completeness sweep. Catches the one
        // gap the retry, dead-letter and alert paths all miss: an approval whose enqueue itself threw,
        // leaving NO outbox row, so there is nothing to retry or alert on. Hourly because it reads every
        // published appointment per office and detects a rare bug, not a routine transient.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerCompletenessSweepJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerCompletenessSweepJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerCompletenessSweepJob.CronExpression,
            options);

        // #944 (2026-09-24) -- weekly missing-intake report. The sweep above must keep its 7-day floor, so an
        // approval with no intake row older than that is invisible to it; this READ-ONLY report covers it and
        // emails the technical list only when something is likely lost. Mondays 08:00 Pacific.
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerMissingIntakeReportJob>(
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerMissingIntakeReportJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Jobs.CaseTrackerMissingIntakeReportJob.CronExpression,
            options);

        // 2026-12-17 (large uploads): every minute, hand every waiting virus check to a worker again (the
        // retry for a busy slot or a scanner that was down) and alert on uploads waiting over an hour; daily,
        // purge old quarantined files and orphaned held files. Both run here, in the api, because only the
        // api mounts the uploadstaging volume; the AuthServer runs no jobs (IsJobExecutionEnabled = false).
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.DocumentScanSweepJob>(
            HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.DocumentScanSweepJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.DocumentScanSweepJob.CronExpression,
            options);
        global::Hangfire.RecurringJob.AddOrUpdate<HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.UploadStagingHousekeepingJob>(
            HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.UploadStagingHousekeepingJob.RecurringJobId,
            j => j.ExecuteAsync(),
            HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs.UploadStagingHousekeepingJob.CronExpression,
            options);
    }

}
