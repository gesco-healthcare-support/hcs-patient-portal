using Asp.Versioning;
using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace HealthcareSupport.CaseEvaluation.Controllers.Uploads;

/// <summary>
/// Host-side switch for large file uploads, per office (release 2). The permissions live on the app service.
/// </summary>
[Authorize]
[RemoteService]
[Area("app")]
[ControllerName("LargeUploads")]
[Route("api/app/large-uploads")]
public class LargeUploadsController : AbpController
{
    private readonly ILargeUploadsSettingsAppService _service;

    public LargeUploadsController(ILargeUploadsSettingsAppService service)
    {
        _service = service;
    }

    [HttpGet("{officeId}")]
    public virtual Task<LargeUploadsStateDto> GetAsync(Guid officeId)
    {
        return _service.GetAsync(officeId);
    }

    /// <summary>Turns large uploads on or off for one office. Setting the value it already has changes nothing.</summary>
    [HttpPut("{officeId}")]
    public virtual Task<LargeUploadsStateDto> SetAsync(Guid officeId, [FromBody] LargeUploadsSetInput input)
    {
        return _service.SetAsync(officeId, input.Enabled, input.MaxMegabytes);
    }
}

/// <summary>The body of the switch call.</summary>
public class LargeUploadsSetInput
{
    public bool Enabled { get; set; }

    /// <summary>The largest file in megabytes, 11 to 2048.</summary>
    public int MaxMegabytes { get; set; }
}
