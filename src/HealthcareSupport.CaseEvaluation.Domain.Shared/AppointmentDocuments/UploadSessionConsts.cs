using System;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Limits of the chunked, resumable upload (release 2 of the large-uploads work).
/// </summary>
/// <remarks>
/// <para>The chunk size is a constant on purpose: every chunk request must stay under the limits that
/// already exist (Kestrel 12 MiB, nginx 15m, the Azure gateway 15 MB), so those limits never move. A
/// python test fails if the chunk size plus its overhead reaches any of them.</para>
/// </remarks>
public static class UploadSessionConsts
{
    /// <summary>8 MiB per chunk: under the 12 MiB Kestrel cap, with room for the request overhead.</summary>
    public const int ChunkSizeBytes = 8 * 1024 * 1024;

    /// <summary>The largest file a session may declare (about 2 GB).</summary>
    public const long CeilingBytes = AppointmentDocumentConsts.UploadCeilingBytes;

    /// <summary>ceil(2,000,000,000 / 8 MiB) = 239 chunks at most.</summary>
    public const int MaxChunks = (int)((CeilingBytes + ChunkSizeBytes - 1) / ChunkSizeBytes);

    /// <summary>One bit per chunk, rounded up to whole bytes.</summary>
    public const int ReceivedMapMaxBytes = (MaxChunks + 7) / 8;

    public const int ClientIpMaxLength = 64;

    /// <summary>A session untouched for this long is expired and its held file removed.</summary>
    public static readonly TimeSpan IdleExpiry = TimeSpan.FromHours(48);

    /// <summary>No session lives longer than this, however active.</summary>
    public static readonly TimeSpan AbsoluteLife = TimeSpan.FromDays(7);

    // Back-pressure: over any of these the create is answered 429 with Retry-After, and the SPA waits and retries.

    public const int MaxOpenSessionsPerUser = 3;

    public const int MaxOpenSessionsPerOffice = 10;

    /// <summary>The emailed-link page: one open upload per code, two per address.</summary>
    public const int MaxOpenSessionsPerCode = 1;

    public const int MaxOpenSessionsPerIp = 2;

    /// <summary>Default total of DECLARED sizes of open sessions across all offices (a reservation).</summary>
    public const long DefaultStagedQuotaBytes = 40L * 1000 * 1000 * 1000;

    /// <summary>Default share of the staging drive that must stay free for a new session to be accepted.</summary>
    public const int DefaultMinFreeSpacePercent = 15;

    /// <summary>The lowest and highest value of the per-office size setting, in megabytes (MiB).</summary>
    public const int MinOfficeMegabytes = 11;

    public const int MaxOfficeMegabytes = 512;

    /// <summary>
    /// What an office gets when it has stored no limit of its own: the value
    /// <c>CaseEvaluationSettingDefinitionProvider</c> defines for
    /// <c>Uploads.LargeFilesMaxMegabytes</c>.
    /// </summary>
    /// <remarks>
    /// NOT the same as <see cref="MaxOfficeMegabytes"/>, and the difference is load-bearing.
    /// An office with nothing stored resolves to THIS (the real ISettingManager returns the
    /// defined default); a stored value that is missing, not a whole number, or outside
    /// <see cref="MinOfficeMegabytes"/>..<see cref="MaxOfficeMegabytes"/> fails open to the
    /// MAXIMUM instead. While default and maximum were both 2048 those two paths were
    /// indistinguishable and no test could tell them apart; they are distinguishable now.
    /// Keep this in step with the provider, which reads it.
    /// </remarks>
    public const int DefaultOfficeMegabytes = 256;

    private const long BytesPerMegabyte = 1024L * 1024;

    /// <summary>
    /// The most a file may be in an office whose size setting reads <paramref name="rawSetting"/>: the setting in
    /// megabytes, never above the hard code ceiling. A value that is missing, not a whole number, or outside
    /// 11..512 counts as 512, so a damaged setting can never lift the ceiling and never locks uploads below it.
    /// 512 is deliberately well under libclamav's internal 1,073,741,824-byte allocation cap: above that cap
    /// ClamAV refuses the file outright, so it can only ever end Quarantined, never Accepted (measured 2026-12-22).
    /// Falling back to the MAXIMUM is kept on purpose; it is safe only while the maximum is safe, which it now is.
    /// </summary>
    public static long EffectiveCeilingBytes(string? rawSetting) =>
        Math.Min(CeilingBytes, ParseOfficeMegabytes(rawSetting) * BytesPerMegabyte);

    /// <summary>The setting as a whole number of megabytes in range, else <see cref="MaxOfficeMegabytes"/>.</summary>
    public static int ParseOfficeMegabytes(string? rawSetting) =>
        int.TryParse(rawSetting, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var mb)
            && mb is >= MinOfficeMegabytes and <= MaxOfficeMegabytes
            ? mb
            : MaxOfficeMegabytes;

    /// <summary>True for the codes a client should wait and retry on: the controller adds Retry-After for these.</summary>
    public static bool IsBackPressureCode(string? code) => code is
        CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser
        or CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForOffice
        or CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForLink
        or CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForAddress
        or CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached
        or CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow;

    /// <summary>What the 429 tells a client to wait before asking again.</summary>
    public const int RetryAfterSeconds = 60;

    /// <summary>Number of chunks a file of <paramref name="declaredSize"/> bytes is cut into.</summary>
    public static int TotalChunks(long declaredSize) =>
        declaredSize <= 0 ? 0 : (int)((declaredSize + ChunkSizeBytes - 1) / ChunkSizeBytes);

    /// <summary>The exact length chunk <paramref name="index"/> must have: a full chunk, or the remainder for the last.</summary>
    public static long ExpectedChunkLength(long declaredSize, int index)
    {
        var total = TotalChunks(declaredSize);
        if (index < 0 || index >= total)
        {
            return 0;
        }

        return index == total - 1 ? declaredSize - (long)index * ChunkSizeBytes : ChunkSizeBytes;
    }
}
