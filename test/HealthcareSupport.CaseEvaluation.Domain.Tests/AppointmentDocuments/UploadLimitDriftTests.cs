using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Pins the upload-limit numbers that exist in more than one place, so they cannot drift apart silently.
/// </summary>
/// <remarks>
/// Written because they DID drift, twice, in one change:
///   - the browser kept its own copy of the office maximum (2048) after the server moved to 512, so it
///     would have advertised a limit the server refuses and routed a file the server then rejects;
///   - the setting DEFAULT had no constant at all, only a bare "256" in the provider, so nothing could
///     reference it, every test hardcoded it, and the maximum got used in its place.
/// A one-directional pin is nearly worthless here: it stops protecting the moment someone edits the side
/// it does not read. Each fact below is asserted so that changing EITHER side fails.
/// </remarks>
public class UploadLimitDriftTests
{
    private const string AngularRouting =
        "angular/src/app/appointment-documents/document-upload-routing.ts";

    private const string SettingProvider =
        "src/HealthcareSupport.CaseEvaluation.Domain/Settings/CaseEvaluationSettingDefinitionProvider.cs";

    [Fact]
    public void The_browser_office_maximum_equals_the_server_constant()
    {
        ReadExportedNumber(AngularRouting, "MAX_OFFICE_MEGABYTES")
            .ShouldBe(UploadSessionConsts.MaxOfficeMegabytes,
                AngularRouting + " and UploadSessionConsts.MaxOfficeMegabytes must agree, or the browser "
                + "advertises a limit the server refuses at session create.");
    }

    [Fact]
    public void The_browser_office_minimum_equals_the_server_constant()
    {
        ReadExportedNumber(AngularRouting, "MIN_OFFICE_MEGABYTES")
            .ShouldBe(UploadSessionConsts.MinOfficeMegabytes,
                AngularRouting + " and UploadSessionConsts.MinOfficeMegabytes must agree, or the two sides "
                + "disagree about which stored values are in range, and so about when to fail open.");
    }

    [Fact]
    public void The_setting_provider_reads_the_default_constant_rather_than_a_literal()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), SettingProvider));
        var define = DefineFor(text, "LargeFilesMaxMegabytes");

        // Reading the registered default back through the provider would compare the constant to itself.
        // What actually prevents drift is that the provider holds no number of its own, so pin that.
        define.Contains("UploadSessionConsts.DefaultOfficeMegabytes", StringComparison.Ordinal)
            .ShouldBeTrue(
                "the provider must take the default from the constant; a literal here is a second copy, "
                + "and the second copy is what nothing could reference and every test hardcoded.");
        Regex.IsMatch(define, "defaultValue:\\s*\"\\d+\"").ShouldBeFalse(
            "a bare numeric defaultValue is the drift this test exists to stop.");
    }

    private static int ReadExportedNumber(string relativePath, string name)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), relativePath));
        var m = Regex.Match(text, "(?:export\\s+)?const\\s+" + Regex.Escape(name) + "\\s*=\\s*(\\d+)\\s*;");
        m.Success.ShouldBeTrue(name + " not found in " + relativePath + "; if it was renamed, update this pin.");
        return int.Parse(m.Groups[1].Value);
    }

    private static string DefineFor(string text, string settingName)
    {
        var start = text.IndexOf("UploadsPolicy." + settingName, StringComparison.Ordinal);
        start.ShouldBeGreaterThan(-1, "Define(...) for " + settingName + " not found; update this pin.");
        var end = text.IndexOf(';', start);
        return text.Substring(start, end - start);
    }

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !d.GetFiles("*.slnx").Any())
        {
            d = d.Parent;
        }
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
