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
/// Chunked, resumable upload for a signed-in user (release 2, large uploads). The chunk body is read from
/// the request stream and handed on as a stream: it is never bound to a model and never buffered, so api memory
/// stays flat however large the file is.
/// </summary>
[Authorize]
[RemoteService]
[Area("app")]
[ControllerName("DocumentUploadSessions")]
[Route(UploadSessionRoutes.Signed)]
public class DocumentUploadSessionsController : UploadSessionControllerBase
{
    private readonly IDocumentUploadSessionsAppService _service;

    public DocumentUploadSessionsController(IDocumentUploadSessionsAppService service)
    {
        _service = service;
    }

    [HttpPost]
    public virtual Task<AppointmentDocumentUploadSessionDto> CreateAsync(
        Guid appointmentId, [FromBody] AppointmentDocumentUploadSessionCreateDto input)
    {
        return WithRetryAfterAsync(() => _service.CreateUploadSessionAsync(appointmentId, input));
    }

    [HttpPut(UploadSessionRoutes.Chunk)]
    [Consumes("application/octet-stream")]
    public virtual async Task UploadChunkAsync(Guid appointmentId, Guid sessionId, int index)
    {
        await _service.UploadChunkAsync(appointmentId, sessionId, index, Request.Body, Request.ContentLength);
    }

    [HttpGet("{sessionId}")]
    public virtual Task<AppointmentDocumentUploadSessionStatusDto> GetAsync(Guid appointmentId, Guid sessionId)
    {
        return _service.GetUploadSessionAsync(appointmentId, sessionId);
    }

    [HttpPost(UploadSessionRoutes.Complete)]
    public virtual Task<AppointmentDocumentDto> CompleteAsync(Guid appointmentId, Guid sessionId)
    {
        return _service.CompleteUploadSessionAsync(appointmentId, sessionId);
    }

    [HttpDelete("{sessionId}")]
    public virtual Task AbortAsync(Guid appointmentId, Guid sessionId)
    {
        return _service.AbortUploadSessionAsync(appointmentId, sessionId);
    }
}
