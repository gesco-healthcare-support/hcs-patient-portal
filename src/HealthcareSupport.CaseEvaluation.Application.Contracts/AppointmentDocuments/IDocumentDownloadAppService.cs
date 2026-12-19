using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Redeems a one-time download ticket issued by
/// <see cref="IAppointmentDocumentsAppService.IssueDownloadTicketAsync"/>.
/// </summary>
public interface IDocumentDownloadAppService
{
    /// <summary>
    /// Consumes the ticket and opens the document, or returns null. Null covers every refusal alike
    /// (unknown, used, expired, another office, user switched off, document gone or not cleared), so a
    /// caller learns nothing about which check failed.
    /// </summary>
    Task<DownloadResult?> RedeemAsync(string ticket);
}
