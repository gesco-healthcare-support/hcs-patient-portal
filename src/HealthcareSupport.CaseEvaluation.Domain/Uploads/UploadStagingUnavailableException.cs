using System;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The staging store itself cannot be read right now: its folder is missing or unreadable (a volume
/// detached or remounted, a permission change). Thrown instead of answering "the file is gone", which
/// would tell every waiting uploader to upload again for a problem on our side (2026-12-17).
/// </summary>
/// <remarks>The check stays queued and is retried; the stuck-upload alert fires after an hour.</remarks>
public class UploadStagingUnavailableException : Exception
{
    public UploadStagingUnavailableException()
    {
    }

    public UploadStagingUnavailableException(string message)
        : base(message)
    {
    }

    public UploadStagingUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
