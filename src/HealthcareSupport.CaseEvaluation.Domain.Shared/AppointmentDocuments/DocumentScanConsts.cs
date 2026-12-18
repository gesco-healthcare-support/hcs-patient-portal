using System;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Limits of the background virus-check queue (2026-12-17, large uploads).
/// </summary>
public static class DocumentScanConsts
{
    /// <summary>clamd signature names are short; anything longer is cut, never refused.</summary>
    public const int SignatureMaxLength = 200;

    /// <summary>Opaque id of the held file in the staging store (a GUID in "N" form).</summary>
    public const int StagedFileIdMaxLength = 64;

    /// <summary>
    /// At most this many scans run at once across the api. A rush of uploads waits in the queue
    /// instead of loading clamd or memory.
    /// </summary>
    public const int ConcurrentScanSlots = 2;

    /// <summary>The prefix clamd puts on a "could not check it all" verdict when AlertExceedsMax is on.</summary>
    public const string LimitsExceededSignaturePrefix = "Heuristics.Limits.Exceeded";

    /// <summary>A document still Scanning after this long raises one technical alert.</summary>
    public static readonly TimeSpan StuckAlertAfter = TimeSpan.FromHours(1);

    /// <summary>A Queued check not attempted for this long is picked up again by the sweeper (which runs every minute).</summary>
    public static readonly TimeSpan RequeueAfter = TimeSpan.FromMinutes(1);

    /// <summary>Quarantined files are kept this long for IT, then purged (Levon, 2026-12-17).</summary>
    public static readonly TimeSpan QuarantineRetention = TimeSpan.FromDays(14);

    /// <summary>A held file with no queued check older than this is an orphan and is removed.</summary>
    public static readonly TimeSpan OrphanAfter = TimeSpan.FromDays(2);

    /// <summary>
    /// Scan budget for a file of <paramref name="sizeBytes"/>: 60 seconds plus one second per 10 MB,
    /// so a 2 GB file gets about 4.5 minutes and a small one keeps a short budget.
    /// </summary>
    public static TimeSpan ScanTimeoutFor(long sizeBytes) =>
        TimeSpan.FromSeconds(60 + Math.Max(0, sizeBytes) / (10L * 1000L * 1000L));
}
