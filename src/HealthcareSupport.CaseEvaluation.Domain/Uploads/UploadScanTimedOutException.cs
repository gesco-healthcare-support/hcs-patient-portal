namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// clamd WAS reached and took the file, but gave no verdict within the time allowed (release 2, large uploads).
/// </summary>
/// <remarks>
/// A kind of <see cref="UploadScanUnavailableException"/>, so a request-time scan still refuses the upload exactly
/// as before. The background check tells the two apart: a scanner that cannot be reached is not the file's fault
/// and is retried without limit, while a file that times out again and again is quarantined as too complex to
/// check (<c>DocumentScanConsts.MaxScanTimeouts</c>).
/// </remarks>
public class UploadScanTimedOutException : UploadScanUnavailableException
{
    public UploadScanTimedOutException(string message)
        : base(message)
    {
    }
}
