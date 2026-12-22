using System;
using System.Threading.Tasks;
using Volo.Abp.Application.Services;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Host-side control of the per-office large-uploads switch (release 2). Reading needs
/// <c>CaseEvaluation.Uploads</c>; changing it needs <c>CaseEvaluation.Uploads.ManageLargeFiles</c>, held by the
/// System owner and IT Admin only. Every method refuses a caller who is inside an office.
/// </summary>
public interface ILargeUploadsSettingsAppService : IApplicationService
{
    Task<LargeUploadsStateDto> GetAsync(Guid officeId);

    /// <summary>Sets both values for one office. <paramref name="maxMegabytes"/> must be a whole number from 11 to 2048, else 400.</summary>
    Task<LargeUploadsStateDto> SetAsync(Guid officeId, bool enabled, int maxMegabytes);
}
