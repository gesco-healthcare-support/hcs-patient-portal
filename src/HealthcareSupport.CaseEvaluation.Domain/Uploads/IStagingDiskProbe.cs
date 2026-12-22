namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// How much room the staging drive has left (release 2, large uploads). An interface so the free-space
/// floor of the upload back-pressure can be tested without filling a disk.
/// </summary>
public interface IStagingDiskProbe
{
    /// <summary>The share of the staging drive that is free, 0 to 100. 100 when it cannot be measured (the quota and the disk alert still apply).</summary>
    double FreeSpacePercent();
}
