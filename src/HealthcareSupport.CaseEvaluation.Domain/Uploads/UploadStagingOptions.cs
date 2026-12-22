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

    /// <summary>
    /// The most the open chunked uploads may add up to, counting each at its DECLARED size (a reservation, so many
    /// slow uploads cannot together overfill the disk), summed over every office. Configure with
    /// <c>UploadStaging__StagedQuotaBytes</c>. A new upload session over it is answered 429.
    /// </summary>
    public long StagedQuotaBytes { get; set; } = HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadSessionConsts.DefaultStagedQuotaBytes;

    /// <summary>
    /// A new chunked upload is refused (429) while less than this share of the staging drive is free.
    /// Configure with <c>UploadStaging__MinFreeSpacePercent</c>.
    /// </summary>
    public int MinFreeSpacePercent { get; set; } = HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadSessionConsts.DefaultMinFreeSpacePercent;
}
