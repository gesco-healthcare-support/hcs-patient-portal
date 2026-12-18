using System.IO;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Where held uploads live, bound from the <c>UploadStaging</c> configuration section.
/// </summary>
/// <remarks>
/// Production sets <c>UploadStaging__RootPath=/app/upload-staging</c>, the mount point of the
/// <c>uploadstaging</c> named volume (docker-compose.prod.yml). Outside Development the api refuses to
/// start unless that path is a real mount point it can write to. Development and the tests fall back
/// to a folder under the system temp directory.
/// </remarks>
public class UploadStagingOptions
{
    public const string SectionName = "UploadStaging";

    public const string RootPathKey = SectionName + ":RootPath";

    public string RootPath { get; set; } = Path.Combine(Path.GetTempPath(), "caseeval-upload-staging");
}
