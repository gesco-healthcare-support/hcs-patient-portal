using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using HealthcareSupport.CaseEvaluation.NotificationTemplates;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EventBus;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.Notifications.Handlers;

/// <summary>
/// Tells the uploader and the office that an upload was not added (2026-12-17, large uploads):
/// one email To the uploader, CC the office inbox and Intake.
/// </summary>
/// <remarks>
/// <para>Every reason says what happened AND what to do, in plain words (Levon, 2026-12-17: every
/// refusal tells the user what to do). A lost file is described as our fault and never as a virus.</para>
/// <para>The To is resolved exactly as for the "document uploaded" email
/// (<see cref="DocumentUploadedEmailHandler"/>): the uploader's account email, else the patient's
/// email, else the booker's. The anonymous emailed-link upload has no account, so it reaches the
/// patient (or the booker). With none of them, the office gets it alone. Unlike that email, a STAFF
/// uploader stays the To: staff uploaded the file and are the ones to upload it again.</para>
/// <para>The file name is the uploader's own text and the template engine does not escape, so it
/// is HTML-encoded here (as <see cref="DocumentEmailLinkAndListBuilder"/> does for document names,
/// #1010). Otherwise a name like <c>&lt;a href=...&gt;</c> would put a live link into a portal
/// email to the office.</para>
/// </remarks>
public class DocumentUploadProblemEmailHandler :
    ILocalEventHandler<AppointmentDocumentUploadProblemEto>,
    ITransientDependency
{
    private readonly INotificationDispatcher _dispatcher;
    private readonly OfficeNotificationRecipients _officeRecipients;
    private readonly DocumentEmailContextResolver _contextResolver;
    private readonly ICurrentTenant _currentTenant;
    private readonly ILogger<DocumentUploadProblemEmailHandler> _logger;

    public DocumentUploadProblemEmailHandler(
        INotificationDispatcher dispatcher,
        OfficeNotificationRecipients officeRecipients,
        DocumentEmailContextResolver contextResolver,
        ICurrentTenant currentTenant,
        ILogger<DocumentUploadProblemEmailHandler> logger)
    {
        _dispatcher = dispatcher;
        _officeRecipients = officeRecipients;
        _contextResolver = contextResolver;
        _currentTenant = currentTenant;
        _logger = logger;
    }

    [UnitOfWork]
    public virtual async Task HandleEventAsync(AppointmentDocumentUploadProblemEto eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);

        using (_currentTenant.Change(eventData.TenantId))
        {
            var ctx = await _contextResolver.ResolveAsync(eventData.AppointmentId, eventData.AppointmentDocumentId);
            var contextTag = NotificationOccurrence.At(
                $"{NotificationTemplateConsts.Codes.DocumentUploadProblem}/{eventData.AppointmentDocumentId}", eventData.OccurredAt);

            var office = await _officeRecipients.GetOfficeInboxAndIntakeAsync(contextTag);
            // Same order as the "document uploaded" email: the uploader's account, else the patient,
            // else the booker (the anonymous emailed-link upload has no account).
            var uploaderEmail = await _contextResolver.ResolveUploaderEmailAsync(
                eventData.UploadedByUserId, ctx?.PatientEmail ?? ctx?.BookerEmail);
            var uploader = string.IsNullOrWhiteSpace(uploaderEmail)
                ? null
                : new NotificationRecipient(email: uploaderEmail, isRegistered: eventData.UploadedByUserId.HasValue);

            var to = uploader ?? office.FirstOrDefault();
            if (to == null)
            {
                _logger.LogWarning(
                    "DocumentUploadProblemEmailHandler: no uploader address and no office inbox or Intake for document {DocumentId}; nobody was told.",
                    eventData.AppointmentDocumentId);
                return;
            }

            var cc = office
                .Where(r => !string.Equals(r.Email, to.Email, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var variables = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["AppointmentRequestConfirmationNumber"] = ctx?.RequestConfirmationNumber ?? string.Empty,
                ["FileName"] = EncodeFileName(eventData.FileName),
                ["UploadProblemDetail"] = DetailFor(eventData.Reason),
                ["UploadProblemNextStep"] = NextStepFor(eventData.Reason),
            };

            await _dispatcher.DispatchToWithCcAsync(
                notificationCase: NotificationCase.Of(eventData.AppointmentId),
                templateCode: NotificationTemplateConsts.Codes.DocumentUploadProblem,
                to: to,
                cc: cc,
                variables: variables,
                contextTag: contextTag);
        }
    }

    /// <summary>What happened, in words an uploader understands. An unknown reason throws rather than mislead.</summary>
    public static string DetailFor(DocumentUploadProblemReason reason) => reason switch
    {
        DocumentUploadProblemReason.VirusFound =>
            "the virus check found a virus in the file, so it was blocked and not added.",
        DocumentUploadProblemReason.TooComplexToCheck =>
            "the virus check could not check the whole file (it is very large or very complex), so it was blocked to be safe.",
        DocumentUploadProblemReason.Lost =>
            "the file was lost on our side before it could be checked. This was not caused by the file.",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown upload problem."),
    };

    public static string NextStepFor(DocumentUploadProblemReason reason) => reason switch
    {
        DocumentUploadProblemReason.VirusFound =>
            "please scan the file with your own antivirus, then upload a clean copy.",
        DocumentUploadProblemReason.TooComplexToCheck =>
            "please split the file into smaller parts (for example one file per record set) and upload them one by one.",
        DocumentUploadProblemReason.Lost =>
            "please upload the same file again. We are sorry for the trouble.",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown upload problem."),
    };

    /// <summary>The uploader-chosen file name, safe to place in an HTML email body.</summary>
    public static string EncodeFileName(string? fileName) => WebUtility.HtmlEncode(fileName ?? string.Empty);
}
