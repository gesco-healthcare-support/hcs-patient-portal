using System;

namespace HealthcareSupport.CaseEvaluation.Notifications.Events;

/// <summary>
/// Technical alert (2026-12-17, large uploads): uploads in an office have waited more than an hour
/// for their virus check. Usually the scanner is down. Sent once per waiting upload to the technical
/// list; nothing is lost while they wait, but parties cannot see those files until the check runs.
/// Carries ids, counts and times only: never a file name or a patient field.
/// </summary>
public class DocumentScanStuckEto
{
    public Guid OfficeId { get; set; }

    public string OfficeName { get; set; } = string.Empty;

    /// <summary>How many uploads are newly past the hour in this office.</summary>
    public int WaitingCount { get; set; }

    public DateTime OldestWaitingSince { get; set; }

    /// <summary>The most scan attempts any of them has had; zero means the scan never even started.</summary>
    public int MaxAttempts { get; set; }

    public DateTime OccurredAt { get; set; }
}
