using System.Linq;
using Microsoft.Extensions.Localization;
using Volo.Abp;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Turns an <see cref="UploadFileVerdict"/> into the message the uploader sees (2026-12-18), shared by the
/// single-request upload and the chunked upload so a refusal reads the same on both.
/// </summary>
public static class UploadFormatCheck
{
    /// <summary>
    /// Returns the content type to store for an accepted file; throws the refusal otherwise. The code is
    /// <see cref="CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty"/> for an empty file and
    /// <see cref="CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat"/> for any other refusal,
    /// both mapped to HTTP 400.
    /// </summary>
    public static string Ensure(IStringLocalizer localizer, UploadFileVerdict verdict)
    {
        if (verdict.Outcome == UploadFileOutcome.Accepted)
        {
            return verdict.ContentType;
        }

        if (verdict.Outcome == UploadFileOutcome.Empty)
        {
            throw new UserFriendlyException(
                "File is empty or corrupted.",
                code: CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }

        throw new UserFriendlyException(
            RefusalMessage(localizer, verdict),
            code: CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
    }

    public static string RefusalMessage(IStringLocalizer localizer, UploadFileVerdict verdict)
    {
        const string prefix = "CaseEvaluation:AppointmentDocument.";
        var office = verdict.Type?.OfficeLabel;
        var isExcel = verdict.Extension == ".xlsx";
        return verdict.Outcome switch
        {
            UploadFileOutcome.ZipNotAccepted => localizer[prefix + "ZipNotAccepted"],
            UploadFileOutcome.XlsNotAccepted => localizer[prefix + "XlsNotAccepted"],
            UploadFileOutcome.NoExtension => localizer[prefix + "NoExtension"],
            UploadFileOutcome.MacroEnabled => localizer[prefix + (isExcel ? "MacroEnabledExcel" : "MacroEnabledWord")],
            UploadFileOutcome.UnusualStructure => localizer[prefix + "UnusualStructure", office ?? string.Empty],
            UploadFileOutcome.TooExpanded => localizer[prefix + "TooExpanded", office ?? string.Empty],
            UploadFileOutcome.TextEncodingNotSupported => localizer[prefix + "TextEncodingNotSupported"],
            UploadFileOutcome.NotReallyThatType => localizer[prefix + "NotReallyThatType", verdict.Type?.Label ?? string.Empty],
            _ => localizer[prefix + "TypeNotAccepted", DisplayExtension(verdict.Extension)],
        };
    }

    /// <summary>The user's own extension, shown back in a message: capped and stripped of control characters.</summary>
    private static string DisplayExtension(string extension)
    {
        var cleaned = new string(extension.Where(c => !char.IsControl(c)).Take(12).ToArray());
        return cleaned;
    }
}
