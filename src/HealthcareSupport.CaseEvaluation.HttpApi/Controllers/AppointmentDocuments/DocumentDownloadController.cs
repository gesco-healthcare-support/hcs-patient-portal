using Asp.Versioning;
using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.AspNetCore.Mvc;

namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// The anonymous half of the one-time download link (PR-3): <c>GET /api/app/document-download/{ticket}</c>.
/// </summary>
/// <remarks>
/// <para>The ticket in the path IS the credential, so this is a 60 second bearer link, not a user-bound one.
/// See <see cref="DownloadTicketDto"/> for what protects it.</para>
/// <para>The class stays <c>[Authorize]</c> so a route added here later is closed by default; only the
/// redeem action is <c>[AllowAnonymous]</c>. The action is <c>[DisableAuditing]</c> so the URL, and the ticket
/// in it, never reaches <c>AbpAuditLogs</c>; the host also ignores the whole prefix for auditing, which covers
/// the always-log-on-exception path an attribute does not.</para>
/// <para>Every failure is the same bare 404. Nothing says which check refused.</para>
/// <para><c>IsMetadataEnabled = false</c> keeps this out of the generated client: it is a link a browser
/// follows, not a call the SPA makes.</para>
/// </remarks>
[RemoteService(IsMetadataEnabled = false)]
[Area("app")]
[ControllerName("DocumentDownload")]
[Route("api/app/document-download")]
[Authorize]
public class DocumentDownloadController : AbpController
{
    private readonly IDocumentDownloadAppService _service;
    private readonly ILogger<DocumentDownloadController> _logger;

    public DocumentDownloadController(IDocumentDownloadAppService service, ILogger<DocumentDownloadController> logger)
    {
        _service = service;
        _logger = logger;
    }

    [HttpGet("{ticket}")]
    [AllowAnonymous]
    [DisableAuditing]
    public virtual async Task<IActionResult> RedeemAsync(string ticket)
    {
        DownloadResult? result;
        try
        {
            result = await _service.RedeemAsync(ticket);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Same answer as any other refusal. The exception is logged; the ticket is not in it.
            _logger.LogWarning(ex, "A download ticket redeem failed");
            result = null;
        }

        if (result is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        return DownloadResponse.File(this, result);
    }
}
