using Asp.Versioning;
using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// Chunked upload for the emailed-link page (no sign-in; release 2, large uploads). The document's verification
/// code is the authorization and is re-checked on every call. Routes and what the host's rate limiter counts on
/// them: see <see cref="UploadSessionRoutes"/>.
/// </summary>
[Authorize]
[IgnoreAntiforgeryToken]
[RemoteService]
[Area("app")]
[ControllerName("PublicDocumentUploadSessions")]
[Route(UploadSessionRoutes.Anonymous)]
public class PublicDocumentUploadSessionsController : UploadSessionControllerBase
{
    private readonly IDocumentUploadSessionsAppService _service;

    public PublicDocumentUploadSessionsController(IDocumentUploadSessionsAppService service)
    {
        _service = service;
    }

    [AllowAnonymous]
    [HttpPost]
    public virtual Task<AppointmentDocumentUploadSessionDto> CreateAsync(
        Guid documentId, Guid verificationCode, [FromBody] AppointmentDocumentUploadSessionCreateDto input)
    {
        // The address is read the way the host's own limiters read it, after forwarded headers are applied.
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString();
        return WithRetryAfterAsync(() =>
            _service.CreateUploadSessionByVerificationCodeAsync(documentId, verificationCode, clientIp, input));
    }

    [AllowAnonymous]
    [HttpPut(UploadSessionRoutes.Chunk)]
    [Consumes("application/octet-stream")]
    public virtual async Task UploadChunkAsync(Guid documentId, Guid verificationCode, Guid sessionId, int index)
    {
        await _service.UploadChunkByVerificationCodeAsync(
            documentId, verificationCode, sessionId, index, Request.Body, Request.ContentLength);
    }

    [AllowAnonymous]
    [HttpGet("{sessionId}")]
    public virtual Task<AppointmentDocumentUploadSessionStatusDto> GetAsync(
        Guid documentId, Guid verificationCode, Guid sessionId)
    {
        return _service.GetUploadSessionByVerificationCodeAsync(documentId, verificationCode, sessionId);
    }

    [AllowAnonymous]
    [HttpPost(UploadSessionRoutes.Complete)]
    public virtual Task<AppointmentDocumentDto> CompleteAsync(Guid documentId, Guid verificationCode, Guid sessionId)
    {
        return _service.CompleteUploadSessionByVerificationCodeAsync(documentId, verificationCode, sessionId);
    }

    [AllowAnonymous]
    [HttpDelete("{sessionId}")]
    public virtual Task AbortAsync(Guid documentId, Guid verificationCode, Guid sessionId)
    {
        return _service.AbortUploadSessionByVerificationCodeAsync(documentId, verificationCode, sessionId);
    }
}
