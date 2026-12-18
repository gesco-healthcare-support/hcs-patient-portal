using System;

namespace HealthcareSupport.CaseEvaluation.Notifications.Events;

/// <summary>
/// An upload did not make it into storage (2026-12-17, large uploads): the background virus check
/// blocked it, or the held file was lost before the check ran. The uploader and the office are told
/// what happened and what to do; a lost file is never described as a virus.
/// </summary>
public class AppointmentDocumentUploadProblemEto
{
    public Guid AppointmentId { get; set; }

    public Guid AppointmentDocumentId { get; set; }

    public Guid? TenantId { get; set; }

    /// <summary>Null for the anonymous emailed-link upload, which has no account to write to.</summary>
    public Guid? UploadedByUserId { get; set; }

    public DocumentUploadProblemReason Reason { get; set; }

    /// <summary>The file name the uploader chose, so they can tell which upload it was.</summary>
    public string FileName { get; set; } = string.Empty;

    public DateTime OccurredAt { get; set; }
}

/// <summary>Why an upload did not make it into storage. The numbers never move.</summary>
public enum DocumentUploadProblemReason
{
    /// <summary>The virus check found a virus. The file is quarantined.</summary>
    VirusFound = 1,

    /// <summary>The virus check could not check the whole file. Treated like a finding; split the file and upload again.</summary>
    TooComplexToCheck = 2,

    /// <summary>The held file was lost before its check (a disk fault on our side). Upload it again.</summary>
    Lost = 3,
}
