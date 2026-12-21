namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// A one-time download link for one document (PR-3).
/// </summary>
/// <remarks>
/// <para>This is a 60 second BEARER token. A browser link carries no credentials, so the redeem route is
/// anonymous and cannot be bound to the person who asked for it. It is NOT a user binding, and nothing
/// enforces one.</para>
/// <para>What protects it: 32 random bytes; single use; 60 seconds; the document and the office are stored
/// with it and re-checked when it is redeemed; a per-address limiter; and it is never written to a log or
/// an audit row. The issuing user's id is stored only so the redeem can refuse when that user was switched
/// off or deleted in the meantime.</para>
/// </remarks>
public class DownloadTicketDto
{
    /// <summary>The opaque ticket. Appended to <c>/api/app/document-download/</c>.</summary>
    public string Ticket { get; set; } = string.Empty;

    /// <summary>How long the ticket stays valid, in seconds.</summary>
    public int ExpiresInSeconds { get; set; }
}
