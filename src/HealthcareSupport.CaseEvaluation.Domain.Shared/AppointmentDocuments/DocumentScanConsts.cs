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

    /// <summary>The longest any one scan attempt may take, however large the file and however many tries it has had.</summary>
    public static readonly TimeSpan MaxScanTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// After this many attempts in which clamd was reached but gave no verdict in time, the file is quarantined as
    /// too complex to check (Levon, 2026-12-17) instead of being tried for ever. A clamd that cannot be reached is
    /// not counted here: those checks stay queued with no limit and raise the stuck alert.
    /// </summary>
    public const int MaxScanTimeouts = 3;

    /// <summary>The signature recorded for a file quarantined because every scan of it ran out of time.</summary>
    public const string ScanTimeLimitSignature = LimitsExceededSignaturePrefix + ".ScanTime";

    /// <summary>
    /// Scan budget for a file of <paramref name="sizeBytes"/> that has already timed out
    /// <paramref name="priorTimeouts"/> times: 60 seconds plus one second per 2 MB, times the attempt number
    /// (x1, x2, x3), never more than <see cref="MaxScanTimeout"/>. A 2 GB file gets about 17 minutes on its first try.
    /// </summary>
    public static TimeSpan ScanTimeoutFor(long sizeBytes, int priorTimeouts = 0)
    {
        var baseSeconds = 60L + Math.Max(0, sizeBytes) / (2L * 1000L * 1000L);
        var seconds = baseSeconds * (Math.Max(0, priorTimeouts) + 1);
        return TimeSpan.FromSeconds(Math.Min(seconds, (long)MaxScanTimeout.TotalSeconds));
    }
}
