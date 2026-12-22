namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>The body of the per-office large-uploads switch call (release 2).</summary>
public class LargeUploadsSetInput
{
    public bool Enabled { get; set; }

    /// <summary>The largest file in megabytes, 11 to 2048.</summary>
    public int MaxMegabytes { get; set; }
}
