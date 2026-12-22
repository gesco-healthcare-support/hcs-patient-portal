using System;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>Whether one office has large file uploads switched on.</summary>
public class LargeUploadsStateDto
{
    public Guid OfficeId { get; set; }

    public bool Enabled { get; set; }

    /// <summary>The largest file this office accepts through large uploads, in megabytes: 11 to 2048.</summary>
    public int MaxMegabytes { get; set; }
}
