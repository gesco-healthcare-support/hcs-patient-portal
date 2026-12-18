using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Pdf;
using HealthcareSupport.CaseEvaluation.Localization;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using System;
using Volo.Abp.Data;
using Volo.Abp.Localization;
using Volo.Abp.Modularity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement.Identity;
using Volo.Abp.SettingManagement;
using Volo.Abp.Timing;
using Volo.Abp.BlobStoring;
using Volo.Abp.BlobStoring.Database;
using Volo.Abp.BlobStoring.Minio;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker;
using HealthcareSupport.CaseEvaluation.Uploads;
using Volo.Abp.Caching;
using Volo.Abp.OpenIddict;
using Volo.Abp.PermissionManagement.OpenIddict;
using Volo.Abp.AuditLogging;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.Emailing;
using Volo.Abp.FeatureManagement;
using Volo.Abp.MailKit;
using MailKit.Security;
using Volo.Abp.Identity;
using Volo.Abp.Commercial.SuiteTemplates;
using Volo.Abp.LanguageManagement;
using Volo.FileManagement;
using Volo.Abp.TextTemplateManagement;
using Volo.Saas;
using Volo.Abp.Gdpr;

namespace HealthcareSupport.CaseEvaluation;

[DependsOn(
    typeof(CaseEvaluationDomainSharedModule),
    typeof(AbpAuditLoggingDomainModule),
    typeof(AbpCachingModule),
    typeof(AbpBackgroundJobsDomainModule),
    typeof(AbpFeatureManagementDomainModule),
    typeof(AbpPermissionManagementDomainIdentityModule),
    typeof(AbpPermissionManagementDomainOpenIddictModule),
    typeof(AbpSettingManagementDomainModule),
    typeof(AbpEmailingModule),
    typeof(AbpMailKitModule),
    typeof(AbpIdentityProDomainModule),
    typeof(AbpOpenIddictProDomainModule),
    typeof(SaasDomainModule),
    typeof(TextTemplateManagementDomainModule),
    typeof(LanguageManagementDomainModule),
    typeof(FileManagementDomainModule),
    typeof(VoloAbpCommercialSuiteTemplatesModule),
    typeof(AbpGdprDomainModule),
    typeof(BlobStoringDatabaseDomainModule),
    typeof(AbpBlobStoringMinioModule)
    )]
public class CaseEvaluationDomainModule : AbpModule
{
    public override void ConfigureServices(ServiceConfigurationContext context)
    {
        Configure<AbpMultiTenancyOptions>(options =>
        {
            options.IsEnabled = MultiTenancyConsts.IsEnabled;
        });

        // CaseEvaluationIdentityDataSeedContributor replaces ABP's IdentityDataSeedContributor in DI,
        // so the framework's own contributor entry already resolves to it. Its own entry, added
        // automatically because it is also an IDataSeedContributor, would run it a second time.
        Configure<AbpDataSeedOptions>(options =>
        {
            options.Contributors.RemoveAll(type => type == typeof(Identity.CaseEvaluationIdentityDataSeedContributor));
        });

        // 2026-08-27: pin the clock kind. ABP's default is Unspecified, which makes IClock.Now
        // return DateTime.Now -- i.e. SERVER LOCAL time, stamped with no Kind. That happened to be
        // correct only because the API container's clock is UTC (TZ unset, /etc/timezone = UTC), so
        // every audit column held a UTC value that claimed to know nothing about its own zone.
        //
        // Two things went wrong with that. Consumers had to ASSUME: IntegrationTimestamp documents
        // treating Unspecified as already-UTC and warns that "if a TZ is ever set on the API
        // container, audit-sourced timestamps such as submittedAtUtc would silently shift". And
        // domain code had to defend against it (see AppointmentChangeRequest's Kind check).
        //
        // Pinning Utc removes the assumption rather than restating it: values are now explicitly UTC
        // and stay correct even if a container ever gets a TZ. Storage stays UTC by decision
        // (Adrian, 2026-08-27); rendering Pacific is the job of the display formatters, not of the
        // stored value.
        Configure<AbpClockOptions>(options =>
        {
            options.Kind = DateTimeKind.Utc;
        });

        ConfigureBlobStoring(context);

        // 2026-05-11: MailKit replaces the legacy System.Net.Mail.SmtpClient via
        // Volo.Abp.MailKit. ABP MailKit defaults SecureSocketOption based on
        // Abp.Mailing.Smtp.EnableSsl (true => SslOnConnect, false => StartTlsWhenAvailable),
        // but SslOnConnect targets implicit-TLS port 465 -- our provider uses STARTTLS on
        // port 587. Explicitly pin StartTls so the upgrade negotiation matches the server.
        Configure<AbpMailKitOptions>(options =>
        {
            options.SecureSocketOption = SecureSocketOptions.StartTls;
        });

        // Phase 1 (2026-05-05): QuestPDF community-license registration.
        // Required before any QuestPDF render call -- the library throws on
        // first use otherwise. Community license is free for our scale (Gesco
        // is well below QuestPDF's 1M ARR / 10-employee threshold). License
        // text: https://www.questpdf.com/license/community.html
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

        // packet-renderer sidecar typed HttpClient for the packet pipeline's
        // HTML -> fillable PDF conversion (WeasyPrint). URL from configuration
        // (env var `PacketRenderer__Url` in docker-compose); the fallback
        // hostname matches the packet-renderer compose service so dev stacks
        // work without explicit env-var setup. This is the sole packet
        // renderer -- the DOCX -> Gotenberg path was removed 2026-06-10.
        //
        // T6: the client timeout is aligned with the sidecar's gunicorn
        // --timeout (120s, see docker/packet-renderer/Dockerfile). Keeping the
        // client >= the server timeout stops the client aborting at 60s while
        // gunicorn keeps rendering to 120s -- which orphaned the request and
        // wasted one of only two worker slots under concurrent load.
        var pdfConfiguration = context.Services.GetConfiguration();
        var packetRendererUrl = pdfConfiguration["PacketRenderer:Url"] ?? "http://packet-renderer:3001";
        context.Services.AddHttpClient<IHtmlPacketRenderer, WeasyPrintPacketRenderer>(client =>
        {
            client.BaseAddress = new Uri(packetRendererUrl);
            client.Timeout = TimeSpan.FromSeconds(120);
        });

        ConfigureCaseTrackerClient(context);



        // Adrian (2026-04-30 / W-A-10): the previous `#if DEBUG` guard never fired in the
        // Docker dev stack because the API is published Release. Switch to a runtime env-var
        // check so Development containers swap in the no-op email sender and Hangfire stops
        // false-reporting Succeeded on auth-failed SMTP sends. Production builds (no
        // ASPNETCORE_ENVIRONMENT=Development) keep the real SMTP sender wired.
        //
        // S-5.7 (2026-04-30): the original W-A-10 swap was unconditional on
        // ASPNETCORE_ENVIRONMENT=Development, which silently no-op'd email
        // delivery in the Docker dev stack even after real Azure ACS SMTP
        // credentials landed in appsettings.secrets.json -- step 6.1's email
        // fan-out could never be verified end-to-end. Gate the swap on
        // placeholder-credential detection: only swap to NullEmailSender when
        // the SMTP UserName / Password is missing or still contains the
        // `REPLACE_ME_LOCALLY` sentinel. Once Adrian fills in real
        // credentials, the real MailKit sender stays wired in Development too,
        // and 6.1 can be exercised against the Hangfire job pipeline. This
        // preserves W-A-10's intent (no false-success Hangfire log spam when
        // credentials are placeholders) without blocking 6.1 verification.
        var environmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        if (string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
        {
            var configuration = context.Services.GetConfiguration();
            var smtpUserName = configuration["Settings:Abp.Mailing.Smtp.UserName"];
            var smtpPassword = configuration["Settings:Abp.Mailing.Smtp.Password"];
            if (HasPlaceholderSmtpCredentials(smtpUserName, smtpPassword))
            {
                context.Services.Replace(
                    ServiceDescriptor.Singleton<IEmailSender, NullEmailSender>());
            }
        }
    }

    /// <summary>
    /// 2026-05-13 -- Route the seven document-bearing blob containers to
    /// MinIO via the official MinIO .NET client (Volo.Abp.BlobStoring.Minio).
    /// Other ABP-internal containers (audit logs, etc.) keep using the
    /// default <c>BlobStoringDatabase</c> provider, so this is a
    /// per-container swap, not a global default swap.
    ///
    /// MinIO config comes from <c>BlobStoring:Minio:*</c> with sensible
    /// dev defaults that match the docker-compose <c>minio</c> service.
    /// Production swaps the endpoint to a managed MinIO host (self-hosted
    /// or BYO) -- AWS / S3 are explicitly out of scope per Adrian's
    /// 2026-05-13 directive (no AWS dependency in this stack).
    /// </summary>
    private void ConfigureBlobStoring(ServiceConfigurationContext context)
    {
        var configuration = context.Services.GetConfiguration();
        var minioSection = configuration.GetSection("BlobStoring:Minio");
        // MinIO client wants host:port (no scheme); WithSSL controls http
        // vs https. A scheme-prefixed value would throw InvalidEndpointException.
        var endpoint = minioSection["Endpoint"] ?? "minio:9000";
        var accessKey = minioSection["AccessKey"] ?? "minioadmin";
        var secretKey = minioSection["SecretKey"] ?? "minioadmin";
        var bucketName = minioSection["BucketName"] ?? "case-evaluation-documents";
        var withSsl = bool.TryParse(minioSection["WithSsl"], out var sslFlag) && sslFlag;
        var createBucketIfNotExists = !bool.TryParse(minioSection["CreateBucketIfNotExists"], out var createFlag) || createFlag;

        // B11: where clamd listens. No default host on purpose -- unset, every scan fails closed.
        Configure<ClamdOptions>(configuration.GetSection(ClamdOptions.SectionName));
        // 2026-12-17: where held uploads wait for their background virus check (the api's uploadstaging volume).
        Configure<UploadStagingOptions>(configuration.GetSection(UploadStagingOptions.SectionName));

        Configure<AbpBlobStoringOptions>(options =>
        {
            // `scan` routes the container through ScanningMinioBlobProvider, which checks each file
            // with clamd before it is stored (B11, decision D2). It is set for every container that
            // holds a user-supplied file, and NOT for appointment-packets, which the app generates.
            void UseMinio<TContainer>(bool scan)
            {
                options.Containers.Configure<TContainer>(container =>
                {
                    container.UseMinio(minio =>
                    {
                        minio.EndPoint = endpoint;
                        minio.AccessKey = accessKey;
                        minio.SecretKey = secretKey;
                        minio.BucketName = bucketName;
                        minio.WithSSL = withSsl;
                        minio.CreateBucketIfNotExists = createBucketIfNotExists;
                    });
                    if (scan)
                    {
                        container.ProviderType = typeof(ScanningMinioBlobProvider);
                    }
                });
            }

            UseMinio<AppointmentDocumentsContainer>(scan: true);
            UseMinio<AnonymousUploadsContainer>(scan: true);
            UseMinio<DocumentPackagesContainer>(scan: true);
            UseMinio<MasterDocumentsContainer>(scan: true);
            UseMinio<JointDeclarationsContainer>(scan: true);
            UseMinio<AppointmentPacketsContainer>(scan: false);
            UseMinio<UserSignaturesContainer>(scan: true);
            UseMinio<OfficeLogosContainer>(scan: true);
            UseMinio<OfficeSignaturesContainer>(scan: true);
        });
    }

    /// <summary>
    /// 2026-07-27 -- typed HttpClient for the Case Tracker intake API (integration Part 1).
    ///
    /// <para>The base address is set ONLY when <c>CaseTracker:BaseUrl</c> is configured. Leaving it
    /// unset is deliberate rather than defaulting to a guessed host: the push is gated off by
    /// default (<c>CaseTrackerPushEnabled</c>), and if it were ever enabled without a URL the
    /// resulting request fails as a transport error, which the outbox records and surfaces --
    /// whereas a wrong-but-plausible default could POST PHI at the wrong host.</para>
    ///
    /// <para>The token is NOT captured here; the client reads it per request so rotating the secret
    /// does not need a restart.</para>
    /// </summary>
    private static void ConfigureCaseTrackerClient(ServiceConfigurationContext context)
    {
        var configuration = context.Services.GetConfiguration();
        var baseUrl = configuration["CaseTracker:BaseUrl"];
        var timeoutSeconds = int.TryParse(configuration["CaseTracker:TimeoutSeconds"], out var parsed) && parsed > 0
            ? parsed
            : 30;

        context.Services.AddHttpClient<ICaseTrackerClient, CaseTrackerClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(baseUrl))
            {
                client.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
            }
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        });
    }

    private static bool HasPlaceholderSmtpCredentials(string? userName, string? password)
    {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
        {
            return true;
        }
        // S-5.7: detect ANY placeholder marker by the `REPLACE_` prefix, not a
        // single literal sentinel. Two known placeholder strings exist in the
        // repo today and they differ between the two secrets locations:
        //   - `src/.../appsettings.json`            : "REPLACE_ME_LOCALLY"
        //   - `docker/appsettings.secrets.json`     : "REPLACE_WITH_ACS_USERNAME"
        //                                              "REPLACE_WITH_ACS_PASSWORD_CONNECTION_STRING"
        // Matching on the prefix means a future contributor can introduce a
        // new placeholder ("REPLACE_BEFORE_DEPLOY", etc.) without us having to
        // update this list. Real ACS credentials never start with `REPLACE_`,
        // so false positives are not a concern.
        return IsPlaceholder(userName) || IsPlaceholder(password);
    }

    private static bool IsPlaceholder(string value)
    {
        return value.StartsWith("REPLACE_", StringComparison.OrdinalIgnoreCase);
    }
}
