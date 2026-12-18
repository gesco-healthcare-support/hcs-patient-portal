using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Appointments.Notifications;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Handlers;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using HealthcareSupport.CaseEvaluation.NotificationTemplates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EventBus;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;

namespace HealthcareSupport.CaseEvaluation.Notifications.Handlers;

/// <summary>
/// Emails the technical list when uploads have waited more than an hour for their virus check
/// (2026-12-17, large uploads). The same list as the Case Tracker alerts
/// (<c>CaseTracker:FeedAlertRecipients</c>): whoever runs the servers is who can restart a scanner.
/// </summary>
/// <remarks>
/// An empty list is an ERROR in the log, never a silent drop. The body carries the office, counts and
/// times only: no file names and no patient fields.
/// </remarks>
public class DocumentScanStuckEmailHandler :
    ILocalEventHandler<DocumentScanStuckEto>,
    ITransientDependency
{
    private readonly INotificationDispatcher _dispatcher;
    private readonly ICurrentTenant _currentTenant;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DocumentScanStuckEmailHandler> _logger;

    public DocumentScanStuckEmailHandler(
        INotificationDispatcher dispatcher,
        ICurrentTenant currentTenant,
        IConfiguration configuration,
        ILogger<DocumentScanStuckEmailHandler> logger)
    {
        _dispatcher = dispatcher;
        _currentTenant = currentTenant;
        _configuration = configuration;
        _logger = logger;
    }

    [UnitOfWork]
    public virtual async Task HandleEventAsync(DocumentScanStuckEto eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);

        var addresses = CaseTrackerFeedAlertEmailHandler.ParseRecipients(
            _configuration[CaseTrackerFeedConsts.AlertRecipientsConfigurationKey]);
        if (addresses.Count == 0)
        {
            _logger.LogError(
                "DocumentScanStuckEmailHandler: no recipients are configured under {Key}; the stuck-scan alert for office {OfficeId} was NOT sent.",
                CaseTrackerFeedConsts.AlertRecipientsConfigurationKey, eventData.OfficeId);
            return;
        }

        using (_currentTenant.Change(eventData.OfficeId))
        {
            var recipients = addresses
                .Select(address => new NotificationRecipient(email: address, role: RecipientRole.OfficeAdmin, isRegistered: false))
                .ToList();

            var variables = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                // The template engine does not escape. The office name is a validated slug today, but it
                // is encoded anyway, so a later change to where it comes from cannot put markup in a mail.
                ["OfficeName"] = WebUtility.HtmlEncode(eventData.OfficeName ?? string.Empty),
                ["WaitingCount"] = eventData.WaitingCount.ToString(CultureInfo.InvariantCulture),
                ["ScanStuckDetail"] = WebUtility.HtmlEncode(DetailFor(eventData)),
            };

            await _dispatcher.DispatchAsync(
                notificationCase: NotificationCase.None,
                templateCode: NotificationTemplateConsts.Codes.DocumentScanStuck,
                recipients: recipients,
                variables: variables,
                contextTag: NotificationOccurrence.At($"{NotificationTemplateConsts.Codes.DocumentScanStuck}/{eventData.OfficeId}", eventData.OccurredAt));
        }
    }

    /// <summary>Plain text for a <c>pre</c> block. The handler HTML-encodes it, because the template engine does not.</summary>
    public static string DetailFor(DocumentScanStuckEto e)
    {
        ArgumentNullException.ThrowIfNull(e);
        var attempts = e.MaxAttempts == 0
            ? "No scan has started yet (every slot busy, or the job never ran)."
            : string.Create(CultureInfo.InvariantCulture, $"The scan has been tried up to {e.MaxAttempts} time(s); the scanner did not answer.");
        return string.Create(CultureInfo.InvariantCulture,
            $"Office: {e.OfficeName} ({e.OfficeId})\nWaiting over an hour: {e.WaitingCount}\nOldest waiting since: {e.OldestWaitingSince:u}\n{attempts}\nChecked: {e.OccurredAt:u}");
    }
}
