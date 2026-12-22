using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Volo.Abp.DependencyInjection;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The staging store on a local folder: <c>{root}/staged/{id}.bin</c> while a file waits for its
/// virus check, <c>{root}/quarantine/{id}.bin</c> once it is blocked (2026-12-17, large uploads).
/// </summary>
/// <remarks>
/// <para>A write goes to <c>{id}.part</c> first and is renamed into place only when complete, so a
/// file the scan job can open is always whole: an upload cut off mid-write leaves a <c>.part</c> the
/// orphan sweep removes, never a truncated file that could be scanned and stored.</para>
/// <para>Ids are generated here (a GUID in "N" form) and validated on every call, so a stored id can
/// never be turned into a path outside the root.</para>
/// </remarks>
public class FileSystemUploadStagingStore : IUploadStagingStore, ISingletonDependency
{
    private const int CopyBufferBytes = 81920;
    private const string StagedFolder = "staged";
    private const string QuarantineFolder = "quarantine";
    private const string Extension = ".bin";
    private const string PartialExtension = ".part";

    private static readonly Regex IdPattern = new("^[0-9a-f]{32}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly string _stagedRoot;
    private readonly string _quarantineRoot;

    public FileSystemUploadStagingStore(IOptions<UploadStagingOptions> options)
    {
        var root = Path.GetFullPath(options.Value.RootPath);
        _stagedRoot = Path.Combine(root, StagedFolder);
        _quarantineRoot = Path.Combine(root, QuarantineFolder);
    }

    public async Task<string> WriteAsync(Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(_stagedRoot);

        var id = Guid.NewGuid().ToString("N");
        var partial = Path.Combine(_stagedRoot, id + PartialExtension);
        try
        {
            await using (var target = new FileStream(
                partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferBytes, FileOptions.Asynchronous))
            {
                await content.CopyToAsync(target, CopyBufferBytes, cancellationToken);
            }

            File.Move(partial, StagedPath(id));
            return id;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    public async Task<string> CreateReservedAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_stagedRoot);
        var id = Guid.NewGuid().ToString("N");
        await using var created = new FileStream(
            StagedPath(id), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.Asynchronous);
        return id;
    }

    public async Task<long> WriteAtAsync(
        string stagedFileId, long offset, Stream content, long maxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (offset < 0 || maxBytes < 0)
        {
            throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(maxBytes));
        }

        var path = StagedPath(stagedFileId);
        FileStream target;
        try
        {
            target = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, CopyBufferBytes, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException ex)
        {
            EnsureStagedRootReadable();
            throw new UploadStagingUnavailableException("The held file of an upload session is gone.", ex);
        }

        await using (target)
        {
            target.Seek(offset, SeekOrigin.Begin);
            var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferBytes);
            try
            {
                long written = 0;
                while (true)
                {
                    // Ask for one byte more than is left, so a body longer than allowed is noticed
                    // without ever writing the extra byte.
                    var room = (int)Math.Min(buffer.Length, maxBytes - written + 1);
                    var read = await content.ReadAsync(buffer.AsMemory(0, room), cancellationToken);
                    if (read == 0)
                    {
                        return written;
                    }

                    var allowed = (int)Math.Min(read, maxBytes - written);
                    if (allowed > 0)
                    {
                        await target.WriteAsync(buffer.AsMemory(0, allowed), cancellationToken);
                        written += allowed;
                    }

                    if (allowed < read)
                    {
                        throw new UploadChunkTooLongException(maxBytes);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    public long? GetLength(string stagedFileId)
    {
        var info = new FileInfo(StagedPath(stagedFileId));
        if (info.Exists)
        {
            return info.Length;
        }

        EnsureStagedRootReadable();
        return null;
    }

    public Stream? OpenRead(string stagedFileId)
    {
        var path = StagedPath(stagedFileId);
        if (!File.Exists(path))
        {
            // File.Exists is also false when the FOLDER is missing or unreadable. Only call the file
            // lost when the folder itself can be read; otherwise the uploader would be told to upload
            // again for a problem on our side.
            EnsureStagedRootReadable();
            return null;
        }

        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            EnsureStagedRootReadable();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UploadStagingUnavailableException("A held upload exists but cannot be read.", ex);
        }
    }

    /// <summary>Throws <see cref="UploadStagingUnavailableException"/> unless the held-files folder exists and can be listed.</summary>
    private void EnsureStagedRootReadable()
    {
        try
        {
            if (!Directory.Exists(_stagedRoot))
            {
                throw new UploadStagingUnavailableException("The folder for held uploads is missing or unreadable.");
            }

            using var entries = Directory.EnumerateFileSystemEntries(_stagedRoot).GetEnumerator();
            entries.MoveNext();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UploadStagingUnavailableException("The folder for held uploads cannot be read.", ex);
        }
    }

    /// <summary>Removes the held file and any leftover <c>.part</c> of it.</summary>
    public void Delete(string stagedFileId)
    {
        TryDelete(StagedPath(stagedFileId));
        TryDelete(Path.Combine(_stagedRoot, ValidId(stagedFileId) + PartialExtension));
    }

    public void MoveToQuarantine(string stagedFileId)
    {
        var source = StagedPath(stagedFileId);
        if (!File.Exists(source))
        {
            return;
        }

        Directory.CreateDirectory(_quarantineRoot);
        File.Move(source, Path.Combine(_quarantineRoot, ValidId(stagedFileId) + Extension), overwrite: true);
    }

    public int PurgeQuarantine(DateTime olderThanUtc)
    {
        if (!Directory.Exists(_quarantineRoot))
        {
            return 0;
        }

        var purged = 0;
        foreach (var file in Directory.EnumerateFiles(_quarantineRoot, "*" + Extension))
        {
            if (File.GetLastWriteTimeUtc(file) < olderThanUtc && TryDelete(file))
            {
                purged++;
            }
        }

        return purged;
    }

    public IReadOnlyList<StagedFileInfo> ListStaged()
    {
        if (!Directory.Exists(_stagedRoot))
        {
            return Array.Empty<StagedFileInfo>();
        }

        // .part files are listed too: an interrupted write is an orphan like any other.
        return Directory.EnumerateFiles(_stagedRoot)
            .Select(file => (Id: Path.GetFileNameWithoutExtension(file), Path: file))
            .Where(f => IdPattern.IsMatch(f.Id))
            .Select(f => new StagedFileInfo(f.Id, File.GetLastWriteTimeUtc(f.Path)))
            .ToList();
    }

    private string StagedPath(string stagedFileId) => Path.Combine(_stagedRoot, ValidId(stagedFileId) + Extension);

    private static string ValidId(string stagedFileId)
    {
        if (stagedFileId is null || !IdPattern.IsMatch(stagedFileId))
        {
            throw new ArgumentException("Not a staged file id.", nameof(stagedFileId));
        }

        return stagedFileId;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
