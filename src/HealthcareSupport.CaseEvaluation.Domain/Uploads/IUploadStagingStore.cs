using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Holds an uploaded file between the request that received it and the background virus check
/// that decides whether it may enter storage (2026-12-17, large uploads).
/// </summary>
/// <remarks>
/// <para>Files are addressed by an opaque id the store issues, never by a caller-supplied path,
/// so nothing outside the store can name a file on disk.</para>
/// <para>Held files are NOT in MinIO: the Case Tracker's read key and the nightly backup only ever
/// see files that came back clean. In production the root is the <c>uploadstaging</c> named
/// volume, and the api refuses to start if it is not mounted (<c>UploadStagingStartupCheck</c>),
/// because a held file written into the container's own disk would vanish at the next deploy.</para>
/// </remarks>
public interface IUploadStagingStore
{
    /// <summary>Streams <paramref name="content"/> to a new held file and returns its id. Never buffers it in memory.</summary>
    Task<string> WriteAsync(Stream content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates an EMPTY held file for a chunked upload and returns its id (release 2, large uploads). The
    /// chunks are then written into it at their offsets with <see cref="WriteAtAsync"/>. It is a normal held
    /// file from the start, so when the upload completes the same file goes to the virus-check queue with no copy.
    /// </summary>
    Task<string> CreateReservedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes <paramref name="content"/> into the held file at byte <paramref name="offset"/>, through a small
    /// copy buffer, never holding the content in memory, and returns the bytes written. Writing the same range
    /// again overwrites the same bytes. If <paramref name="content"/> is longer than <paramref name="maxBytes"/>
    /// it throws <see cref="UploadChunkTooLongException"/> after writing at most <paramref name="maxBytes"/>
    /// bytes, never more.
    /// </summary>
    Task<long> WriteAtAsync(string stagedFileId, long offset, Stream content, long maxBytes, CancellationToken cancellationToken = default);

    /// <summary>The length of a held file in bytes, or null when it is gone.</summary>
    long? GetLength(string stagedFileId);

    /// <summary>
    /// Opens a held file for reading, or returns null when it is gone. "Gone" is answered only when the
    /// store itself is readable; when it is not (folder missing or unreadable), this throws
    /// <see cref="UploadStagingUnavailableException"/>, because that is our problem, not a lost upload.
    /// </summary>
    Stream? OpenRead(string stagedFileId);

    /// <summary>Deletes a held file. A file that is already gone is not an error.</summary>
    void Delete(string stagedFileId);

    /// <summary>Moves a held file into quarantine, where nothing can read it but IT on the server.</summary>
    void MoveToQuarantine(string stagedFileId);

    /// <summary>Deletes quarantined files last written before <paramref name="olderThanUtc"/>; returns how many.</summary>
    int PurgeQuarantine(DateTime olderThanUtc);

    /// <summary>Every held (not quarantined) file with its last-write time, for the orphan sweep.</summary>
    IReadOnlyList<StagedFileInfo> ListStaged();
}

/// <summary>One held file, as the orphan sweep sees it.</summary>
public sealed record StagedFileInfo(string StagedFileId, DateTime LastWriteUtc);
