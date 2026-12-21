namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Where a chunked upload session stands (release 2, large uploads). Stored as an int on
/// <c>AppointmentDocumentUploadSession</c>; the numbers never move.
/// </summary>
public enum UploadSessionStatus
{
    /// <summary>Chunks may still arrive. Counts against the back-pressure limits.</summary>
    Open = 1,

    /// <summary>All chunks arrived, the file passed its type check and was handed to the virus-check queue.</summary>
    Completed = 2,

    /// <summary>The uploader cancelled, or the first chunk showed the file is not the type its name claims.</summary>
    Aborted = 3,

    /// <summary>Idle for 48 hours or older than 7 days; the held file was removed.</summary>
    Expired = 4,
}
