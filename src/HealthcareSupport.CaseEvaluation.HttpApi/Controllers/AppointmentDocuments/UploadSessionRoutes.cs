namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// The routes of the chunked upload (release 2, large uploads), in one place so a test can drive the host's
/// rate-limit predicate with the REAL paths.
/// </summary>
/// <remarks>
/// <para>The anonymous routes sit under <c>/upload-by-code/{code}/</c> on purpose. The host's per-code limiter
/// (5 per hour) and per-address limiter match only POSTs whose path contains <c>/upload-by-code/</c>
/// (<c>IsDocumentUploadByCodePath</c>), so:</para>
/// <list type="bullet">
/// <item>session create (POST) is counted, once per upload attempt;</item>
/// <item>complete (POST) is NOT counted: <c>IsDocumentUploadByCodePath</c> excludes paths ending in <c>/complete</c>,
/// so a party is not held to two large files an hour;</item>
/// <item>the chunk PUTs, the status GET and the abort DELETE are not counted, because they are not POSTs.</item>
/// </list>
/// <para>A file at the 512 MB office maximum is 64 chunk requests, which a 5-an-hour request budget could never carry. What bounds the
/// anonymous page instead is the session limits: one open upload per link and two per address.</para>
/// </remarks>
public static class UploadSessionRoutes
{
    public const string Signed = "api/app/appointments/{appointmentId}/document-uploads";

    public const string Anonymous = "api/public/appointment-documents/{documentId}/upload-by-code/{verificationCode}/sessions";

    public const string Chunk = "{sessionId}/chunks/{index}";

    public const string Complete = "{sessionId}/complete";
}
