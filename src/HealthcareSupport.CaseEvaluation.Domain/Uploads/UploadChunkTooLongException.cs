using System;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// A chunk body was longer than the length it was allowed (release 2, large uploads). At most the allowed
/// number of bytes was written before this was thrown; the caller treats the chunk as not received.
/// </summary>
public class UploadChunkTooLongException : Exception
{
    public UploadChunkTooLongException(long allowedBytes)
        : base($"The chunk is longer than the {allowedBytes} bytes it may be.")
    {
        AllowedBytes = allowedBytes;
    }

    public long AllowedBytes { get; }
}
