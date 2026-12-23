namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

public static class AppointmentDocumentConsts
{
    public const int FileNameMaxLength = 255;
    public const int ContentTypeMaxLength = 100;
    public const int DocumentNameMaxLength = 200;
    public const int BlobNameMaxLength = 100;

    /// <summary>A SHA-256 as lower-case hex: 64 characters.</summary>
    public const int ContentSha256Length = 64;

    /// <summary>G-03-03: free-text label captured when the uploader picks the
    /// "Other" document-type option. Matches AppointmentDocumentType.NameMaxLength.</summary>
    public const int OtherDocumentTypeNameMaxLength = 100;

    /// <summary>
    /// The <c>BlobName</c> and <c>FileName</c> a queued package row carries until its first upload.
    /// It names no stored object, so nothing may fetch it, publish it, or record it as a replaced
    /// file. Declared once because three callers compare against it.
    /// </summary>
    public const string PendingUploadPlaceholder = "(pending-upload)";

    /// <summary>
    /// AF7 / BUG-025 (2026-06-05) -- single source of truth for the per-document
    /// upload cap, 10 MB. The Application <c>AppointmentDocumentsAppService</c>
    /// cap aliases this, the Domain <c>AppointmentDocumentManager</c> rejects
    /// against it, and the Angular client mirrors the same value, so the
    /// friendly "too large" message fires client-side before the 12 MB
    /// Kestrel/multipart framework cap returns a raw 413.
    /// </summary>
    public const long MaxFileSizeBytes = 10L * 1024L * 1024L;

    /// <summary>
    /// The honest ceiling for a single upload once resumable chunked upload ships (release 2 of the
    /// upload rework): about 2 GB. UNUSED until then -- nothing reads this value today, and every
    /// upload path is still capped at <see cref="MaxFileSizeBytes"/>. Declared now so the two numbers
    /// sit side by side and the later change is a switch, not a hunt.
    /// </summary>
    public const long UploadCeilingBytes = 2_000_000_000L;
}
