using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Redeems a one-time download ticket (PR-3). Anonymous by design: see <see cref="DownloadTicketDto"/> for
/// why the ticket is a bearer token and what protects it.
/// </summary>
/// <remarks>
/// <para>Exposed only through <c>DocumentDownloadController</c>, whose action is the one anonymous action on
/// an otherwise <c>[Authorize]</c> controller. There is deliberately no <c>[Authorize]</c> here, and
/// <c>[RemoteService(IsEnabled = false)]</c> stops ABP publishing a second, auto-generated route.</para>
/// <para>Every refusal returns null, so the caller sends one 404 and nothing says which check failed.</para>
/// <para>Re-checks at redeem, because up to 60 seconds have passed since issue:</para>
/// <list type="number">
/// <item><description>the ticket's office does not contradict the host the link arrived on, so a link cannot be
/// used on ANOTHER office's host. A request on the host origin carries no office - that is where internal staff
/// work - and takes the office from the ticket;</description></item>
/// <item><description>the issuing user still exists, is active and is not locked out, so switching someone off
/// stops their already-issued links;</description></item>
/// <item><description>the document is still there, still on the same appointment, not the placeholder, and still
/// passes <c>DocumentUploadGate.EnsureFileChecked</c> (not Scanning, Quarantined or UploadLost) - the same rules as the
/// authorized GET.</description></item>
/// </list>
/// </remarks>
[RemoteService(IsEnabled = false)]
public class DocumentDownloadAppService : CaseEvaluationAppService, IDocumentDownloadAppService
{
    private readonly DownloadTicketService _tickets;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IdentityUserManager _userManager;
    private readonly IStoredObjectReader _objectReader;

    public DocumentDownloadAppService(
        DownloadTicketService tickets,
        IRepository<AppointmentDocument, Guid> documentRepository,
        IdentityUserManager userManager,
        IStoredObjectReader objectReader)
    {
        _tickets = tickets;
        _documentRepository = documentRepository;
        _userManager = userManager;
        _objectReader = objectReader;
    }

    [AllowAnonymous]
    public virtual async Task<DownloadResult?> RedeemAsync(string ticket)
    {
        var item = await _tickets.RedeemAsync(ticket);
        if (item is null)
        {
            return null;
        }

        // The redeem is anonymous, so the office comes from the HOST HEADER, not from a user. Internal staff
        // work inside an office from the HOST origin (the reserved host slug), which resolves to no office at
        // all, so their ticket arrives here with a null office while the ticket itself carries the office it
        // was issued in. Take the office from the ticket. A ticket that arrives on a DIFFERENT office's host
        // is still refused, which is the whole of what the stamp was ever for.
        if (CurrentTenant.Id is not null && item.TenantId != CurrentTenant.Id)
        {
            return null;
        }

        // Not optional, and not a tidy-up. Everything below resolves against the CURRENT office: the issuer
        // lookup and the document query read that office's database, and the blob's bucket and key are
        // computed from it inside OpenAsync. In host context all three would resolve against the host, which
        // holds none of them, so relaxing the check above without this would only move the 404.
        using (CurrentTenant.Change(item.TenantId))
        {
            if (!await IssuerCanStillDownloadAsync(item.UserId))
            {
                return null;
            }

            var entity = await _documentRepository.FindAsync(item.DocumentId);
            if (entity is null || entity.AppointmentId != item.AppointmentId || !IsDownloadable(entity))
            {
                return null;
            }

            // The stream outlives this scope, which is safe: OpenAsync resolves the bucket and key here and
            // captures them, so nothing read later consults the ambient office.
            var stored = await _objectReader.OpenAsync<AppointmentDocumentsContainer>(entity.BlobName);
            if (stored is null)
            {
                return null;
            }

            Logger.LogInformation(
                "Download ticket redeemed: document {DocumentId}, issued by user {UserId}",
                entity.Id, item.UserId);
            return new DownloadResult
            {
                Content = stored.Content,
                ContentLength = stored.Length,
                FileName = entity.FileName,
                ContentType = entity.ContentType ?? "application/octet-stream",
            };
        }
    }

    private async Task<bool> IssuerCanStillDownloadAsync(Guid userId)
    {
        var user = await _userManager.FindByIdAsync(userId.ToString());
        return user is { IsActive: true } && !await _userManager.IsLockedOutAsync(user);
    }

    private static bool IsDownloadable(AppointmentDocument entity)
    {
        if (string.Equals(entity.BlobName, AppointmentDocumentConsts.PendingUploadPlaceholder, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            DocumentUploadGate.EnsureFileChecked(entity);
            return true;
        }
        catch (BusinessException)
        {
            return false;
        }
    }
}
