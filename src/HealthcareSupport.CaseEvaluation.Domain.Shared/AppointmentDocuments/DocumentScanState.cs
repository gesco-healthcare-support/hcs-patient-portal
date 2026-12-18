namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Where one queued virus check stands (2026-12-17, large uploads). Stored as an int on
/// <c>AppointmentDocumentScan</c>; the numbers never move.
/// </summary>
public enum DocumentScanState
{
    /// <summary>Waiting for a free scan slot, or waiting for the scanner to come back.</summary>
    Queued = 1,

    /// <summary>Clean: the file is in storage and the document carries it.</summary>
    Clean = 2,

    /// <summary>A virus signature was found. The file is held in quarantine, never in storage.</summary>
    Infected = 3,

    /// <summary>The scanner could not check the whole file (a scan limit was hit). Treated like a finding: never stored.</summary>
    TooComplex = 4,

    /// <summary>The held file was gone before the check could run. Nothing was stored.</summary>
    Lost = 5,

    /// <summary>A newer upload onto the same document replaced this one while it waited; it is never checked.</summary>
    Superseded = 6,
}
