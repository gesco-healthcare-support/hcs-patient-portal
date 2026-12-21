using System;
using System.IO;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Chunked, resumable upload of a document up to about 2 GB (release 2, large uploads). Every chunk goes
/// straight to the staging volume and is never held in memory; at complete the assembled file joins the same
/// background virus check as any other upload.
///
/// <para>Behind a per-office switch that defaults to OFF: creating a session in an office where it is off is
/// refused. A session already open may still finish after the switch goes off.</para>
/// </summary>
public interface IDocumentUploadSessionsAppService
{
    /// <summary>
    /// Opens a session after the same permission, party-access and upload-gate checks as the single-request upload
    /// (or replace). Over a back-pressure limit it throws a code that maps to 429 with Retry-After.
    /// </summary>
    Task<AppointmentDocumentUploadSessionDto> CreateUploadSessionAsync(
        Guid appointmentId, AppointmentDocumentUploadSessionCreateDto input);

    /// <summary>
    /// Stores one chunk. The body is read as a stream; <paramref name="contentLength"/>, when the client sent it,
    /// is checked against the length the chunk must have before a byte is read. Sending a chunk again is harmless.
    /// </summary>
    Task UploadChunkAsync(Guid appointmentId, Guid sessionId, int index, Stream content, long? contentLength = null);

    Task<AppointmentDocumentUploadSessionStatusDto> GetUploadSessionAsync(Guid appointmentId, Guid sessionId);

    /// <summary>Checks the assembled file and hands it to the virus check. The returned document is Scanning.</summary>
    Task<AppointmentDocumentDto> CompleteUploadSessionAsync(Guid appointmentId, Guid sessionId);

    /// <summary>Cancels the session and removes its file.</summary>
    Task AbortUploadSessionAsync(Guid appointmentId, Guid sessionId);

    // The emailed-link (anonymous) page: the verification code of the document is the authorization.

    Task<AppointmentDocumentUploadSessionDto> CreateUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, string? clientIp, AppointmentDocumentUploadSessionCreateDto input);

    Task UploadChunkByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId, int index, Stream content, long? contentLength = null);

    Task<AppointmentDocumentUploadSessionStatusDto> GetUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId);

    Task<AppointmentDocumentDto> CompleteUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId);

    Task AbortUploadSessionByVerificationCodeAsync(Guid documentId, Guid verificationCode, Guid sessionId);
}
