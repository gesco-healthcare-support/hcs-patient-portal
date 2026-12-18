using System;
using System.IO;
using System.Linq;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Hosting;

/// <summary>
/// 2026-12-17 (large uploads): pins where held uploads wait for their virus check, and that only the
/// api can run that check.
/// </summary>
/// <remarks>
/// <para>FOUR FILES ARE COUPLED HERE AND NONE OF THEM MENTIONS ALL THE OTHERS: the api's
/// <c>UploadStaging__RootPath</c> and its <c>uploadstaging</c> mount in <c>docker-compose.prod.yml</c>,
/// the <c>mkdir</c>/<c>chown</c> in the api Dockerfile, and the AuthServer's
/// <c>IsJobExecutionEnabled = false</c>.</para>
/// <para>The api's startup check refuses to start when the path is not a mount point, so a path drift
/// fails a deploy loudly. The AuthServer side would fail QUIETLY: a scan job picked up there would find
/// no held file (it does not mount the volume) and mark every waiting upload as lost. Nothing at runtime
/// would say why. This test is what says so.</para>
/// </remarks>
public class ProductionComposeUploadStagingTests
{
    private const string StagingPath = "/app/upload-staging";

    [Fact]
    public void The_api_mounts_the_named_staging_volume_exactly_where_it_is_told_to_hold_uploads()
    {
        var block = ServiceBlock("api");
        // CONTROL: the right service block.
        block.ShouldContain("dockerfile: src/HealthcareSupport.CaseEvaluation.HttpApi.Host/Dockerfile");

        block.ShouldContain($"UploadStaging__RootPath: {StagingPath}");
        block.Split('\n').Select(l => l.Trim()).ShouldContain($"- \"uploadstaging:{StagingPath}\"");
        DeclaredVolumes().ShouldContain("uploadstaging");
    }

    [Fact]
    public void Only_the_api_mounts_the_staging_volume()
    {
        var compose = File.ReadAllText(Path.Combine(RepoRoot(), "docker-compose.prod.yml"));
        var mounts = compose.Split('\n').Count(l => l.Trim().StartsWith("- \"uploadstaging:", StringComparison.Ordinal));
        mounts.ShouldBe(1, "held uploads must live in the api alone; a second mount means a second scanner");

        ServiceBlock("authserver").ShouldNotContain("uploadstaging");
        ServiceBlock("authserver").ShouldNotContain("UploadStaging__RootPath");
    }

    [Fact]
    public void The_api_image_creates_the_staging_directory_owned_by_the_app_user()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "src/HealthcareSupport.CaseEvaluation.HttpApi.Host/Dockerfile"));

        // The named volume is initialised FROM this directory, ownership included.
        text.ShouldContain($"mkdir -p {StagingPath} && chown app:app {StagingPath}");
    }

    [Fact]
    public void The_authserver_never_runs_background_jobs()
    {
        var module = File.ReadAllText(Path.Combine(
            RepoRoot(), "src/HealthcareSupport.CaseEvaluation.AuthServer/CaseEvaluationAuthServerModule.cs"));

        module.ShouldContain("options.IsJobExecutionEnabled = false;");
        module.ShouldNotContain("options.IsJobExecutionEnabled = true");
    }

    /// <summary>The names declared under the top-level <c>volumes:</c> key.</summary>
    private static string[] DeclaredVolumes()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "docker-compose.prod.yml"));
        var start = Array.FindIndex(lines, l => l == "volumes:");
        start.ShouldBeGreaterThanOrEqualTo(0, "no top-level 'volumes:' key in docker-compose.prod.yml");

        return lines.Skip(start + 1)
            .TakeWhile(l => l.Length == 0 || l.StartsWith("  ", StringComparison.Ordinal))
            .Select(l => l.Trim())
            .Where(l => l.EndsWith(':') && !l.StartsWith('#'))
            .Select(l => l.TrimEnd(':'))
            .ToArray();
    }

    /// <summary>The lines of one top-level service (two-space indent) in docker-compose.prod.yml.</summary>
    private static string ServiceBlock(string service)
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "docker-compose.prod.yml"));
        var start = Array.FindIndex(lines, l => l == $"  {service}:");
        start.ShouldBeGreaterThanOrEqualTo(0, $"no '{service}:' service in docker-compose.prod.yml");

        var end = Array.FindIndex(lines, start + 1,
            l => l.Length > 2 && l.StartsWith("  ", StringComparison.Ordinal) && l[2] != ' ' && l[2] != '#');
        var count = (end < 0 ? lines.Length : end) - start;
        return string.Join('\n', lines.Skip(start).Take(count));
    }

    /// <summary>Walks up from the test assembly to the directory holding the solution file.</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "HealthcareSupport.CaseEvaluation.slnx")))
        {
            dir = dir.Parent;
        }

        dir.ShouldNotBeNull("repository root (HealthcareSupport.CaseEvaluation.slnx) not found");
        return dir!.FullName;
    }
}
