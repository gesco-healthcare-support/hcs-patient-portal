using System;
using System.Collections.Generic;
using HealthcareSupport.CaseEvaluation.Hosting;
using Microsoft.Extensions.Configuration;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The api refuses to start unless the staging folder is the mounted volume (2026-12-17). Without
/// it, held uploads would be written into the container's own disk and lost at the next deploy.
/// </summary>
public class UploadStagingStartupCheckTests
{
    // Real-shaped /proc/self/mountinfo lines: the fifth field is the mount point.
    private const string MountedVolume =
        "1205 1188 8:17 /var/lib/docker/volumes/hcs_uploadstaging/_data /app/upload-staging rw,relatime master:1 - ext4 /dev/sdb1 rw\n" +
        "1206 1188 8:17 /var/lib/docker/volumes/hcs_apilogs/_data /app/Logs rw,relatime master:1 - ext4 /dev/sdb1 rw\n";

    private const string NotMounted =
        "1206 1188 8:17 /var/lib/docker/volumes/hcs_apilogs/_data /app/Logs rw,relatime master:1 - ext4 /dev/sdb1 rw\n";

    [Fact]
    public void A_mounted_writable_volume_passes()
    {
        UploadStagingStartupCheck.FindProblem("/app/upload-staging", MountedVolume, _ => true).ShouldBeNull();
    }

    [Fact]
    public void A_trailing_slash_in_the_setting_still_matches_the_mount()
    {
        UploadStagingStartupCheck.FindProblem("/app/upload-staging/", MountedVolume, _ => true).ShouldBeNull();
    }

    [Fact]
    public void A_path_that_is_only_a_folder_in_the_container_is_refused()
    {
        UploadStagingStartupCheck.FindProblem("/app/upload-staging", NotMounted, _ => true)
            .ShouldNotBeNull().ShouldContain("not a mounted volume");
    }

    [Fact]
    public void A_mounted_volume_the_api_cannot_write_is_refused()
    {
        UploadStagingStartupCheck.FindProblem("/app/upload-staging", MountedVolume, _ => false)
            .ShouldNotBeNull().ShouldContain("cannot write");
    }

    [Fact]
    public void No_mount_table_at_all_is_refused()
    {
        UploadStagingStartupCheck.FindProblem("/app/upload-staging", null, _ => true).ShouldNotBeNull();
    }

    [Fact]
    public void An_unset_path_is_refused()
    {
        UploadStagingStartupCheck.FindProblem(" ", MountedVolume, _ => true).ShouldNotBeNull();
    }

    [Fact]
    public void Kernel_octal_escapes_in_a_mount_point_are_undone()
    {
        var info = "1 1 8:17 / /srv/upload\\040staging rw - ext4 /dev/sdb1 rw\n";

        UploadStagingStartupCheck.MountPoints(info).ShouldContain("/srv/upload staging");
    }

    [Fact]
    public void Outside_Development_the_api_refuses_to_start_without_the_volume()
    {
        var ex = Should.Throw<AbpException>(() => HostingConfigValidator.ValidateOrThrow(
            Configuration("/app/upload-staging"), isDevelopment: false, requireSigningCertificate: false,
            requireUploadScanner: false, requireUploadStaging: true,
            readMountInfo: () => NotMounted, canWrite: _ => true));

        ex.Message.ShouldContain("Upload staging is not ready");
    }

    [Fact]
    public void In_Development_and_for_the_AuthServer_the_staging_check_does_not_run()
    {
        // Development: no mount needed. requireUploadStaging false (the AuthServer): never checked.
        Should.NotThrow(() => HostingConfigValidator.ValidateOrThrow(
            Configuration(null), isDevelopment: true, requireSigningCertificate: false,
            requireUploadScanner: false, requireUploadStaging: true,
            readMountInfo: () => null, canWrite: _ => false));

        var authServer = Record.Exception(() => HostingConfigValidator.ValidateOrThrow(
            Configuration(null), isDevelopment: false, requireSigningCertificate: false,
            requireUploadScanner: false, requireUploadStaging: false,
            readMountInfo: () => null, canWrite: _ => false));
        (authServer?.Message ?? string.Empty).ShouldNotContain("Upload staging");
    }

    private static IConfiguration Configuration(string? rootPath) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [UploadStagingOptions.RootPathKey] = rootPath })
            .Build();
}
