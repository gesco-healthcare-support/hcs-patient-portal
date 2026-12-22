using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using Microsoft.AspNetCore.Http;
using Volo.Abp;
using Volo.Abp.AspNetCore.Mvc;

namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// Shared by the two chunked-upload controllers: the 429 answers carry a <c>Retry-After</c> header.
/// </summary>
public abstract class UploadSessionControllerBase : AbpController
{
    /// <summary>
    /// Runs the call; when it is refused for a back-pressure limit, adds <c>Retry-After</c> to the response and
    /// lets the exception continue, so ABP still writes the localized error body and the 429 status. (The status
    /// comes from the code mapping; a header cannot be set from there.)
    /// </summary>
    protected async Task<T> WithRetryAfterAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (BusinessException ex) when (UploadSessionConsts.IsBackPressureCode(ex.Code))
        {
            Response.Headers.RetryAfter = UploadSessionConsts.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            throw;
        }
    }
}
