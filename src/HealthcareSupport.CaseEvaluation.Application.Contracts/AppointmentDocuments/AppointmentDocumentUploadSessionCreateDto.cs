using System;
using System.ComponentModel.DataAnnotations;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Opens a chunked upload (release 2, large uploads). Carries what the single-request upload carries in its
/// form fields, so every check the old route makes can be made once, up front.
/// </summary>
public class AppointmentDocumentUploadSessionCreateDto
{
    [Required]
    [StringLength(AppointmentDocumentConsts.FileNameMaxLength)]
    public string FileName { get; set; } = null!;

    /// <summary>The whole file's size in bytes: 1 up to about 2 GB (2,000,000,000).</summary>
    public long FileSize { get; set; }

    /// <summary>For a new document: its name. Defaults to the file name. Ignored for a replacement and on the emailed-link page.</summary>
    [StringLength(AppointmentDocumentConsts.DocumentNameMaxLength)]
    public string? DocumentName { get; set; }

    public Guid? AppointmentDocumentTypeId { get; set; }

    [StringLength(AppointmentDocumentConsts.OtherDocumentTypeNameMaxLength)]
    public string? OtherDocumentTypeName { get; set; }

    public bool IsPanelStrikeList { get; set; }

    /// <summary>Set to replace this REJECTED document in place (same rules as the single-request replace). Not used on the emailed-link page.</summary>
    public Guid? ReplaceDocumentId { get; set; }
}
