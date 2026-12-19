using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using Microsoft.AspNetCore.Mvc;

namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// Turns a <see cref="DownloadResult"/> into the streamed file response (PR-3).
/// </summary>
internal static class DownloadResponse
{
    /// <summary>
    /// A <see cref="FileStreamResult"/> over the stream, with Content-Length set when the store reported the
    /// size. A stream that ends before that many bytes fails the response instead of finishing as a short
    /// file. No range support: a ranged read of a streamed object would need a second storage read.
    /// </summary>
    public static IActionResult File(ControllerBase controller, DownloadResult result)
    {
        if (result.ContentLength is { } length)
        {
            controller.Response.ContentLength = length;
        }

        return controller.File(result.Content, result.ContentType, result.FileName);
    }
}
