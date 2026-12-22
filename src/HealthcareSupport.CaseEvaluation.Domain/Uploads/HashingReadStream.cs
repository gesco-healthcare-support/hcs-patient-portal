using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// A read-only wrapper that computes the SHA-256 of the bytes read through it, in the same single pass
/// the storage client makes (2026-12-21, content hash for the Case Tracker). No buffering and no extra
/// read of the file.
/// </summary>
/// <remarks>
/// <para>The hash is only worth sending if it describes exactly the stored bytes, so this class would
/// rather give NO hash than a wrong one. <see cref="TryGetHash"/> answers only when the reads were one
/// sequential pass that covered exactly the expected number of bytes:</para>
/// <list type="bullet">
///   <item>a seek or position change back to 0 starts the hash over (a retry that re-reads the file
///   from the top still ends with the right answer);</item>
///   <item>any read that does not start where the last one ended (after a seek elsewhere, say) marks the
///   hash unusable for good;</item>
///   <item>the byte count must equal the expected length, so a short read or a read past the end gives none.</item>
/// </list>
/// <para>It must sit INSIDE <see cref="PreScannedStream"/>: only that wrapper tells the storage provider
/// the file was already scanned. Disposing it keeps the answer, so the caller can read it after the
/// storage client has closed the stream.</para>
/// </remarks>
internal sealed class HashingReadStream : Stream
{
    private readonly Stream _inner;
    private readonly IncrementalHash _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _bytesHashed;
    private bool _usable = true;
    private bool _disposed;
    private byte[]? _finalDigest;

    internal HashingReadStream(Stream inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (!inner.CanRead)
        {
            throw new ArgumentException("The stream to hash must be readable.", nameof(inner));
        }
    }

    /// <summary>How many bytes have been hashed in the current pass.</summary>
    internal long BytesHashed => _bytesHashed;

    /// <summary>
    /// The lower-case hex SHA-256, or null when the reads were not exactly one sequential pass over
    /// <paramref name="expectedLength"/> bytes.
    /// </summary>
    internal string? TryGetHash(long expectedLength)
    {
        if (!_usable || _bytesHashed != expectedLength)
        {
            return null;
        }

        var digest = _finalDigest ?? _hasher.GetCurrentHash();
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    public override bool CanRead => !_disposed && _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set
        {
            _inner.Position = value;
            NotePositionChange(value);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        var position = _inner.Seek(offset, origin);
        NotePositionChange(position);
        return position;
    }

    public override void Flush()
    {
        // Read-only: nothing to flush.
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        CheckSequential();
        var read = _inner.Read(buffer);
        Add(buffer[..read]);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        CheckSequential();
        var read = await _inner.ReadAsync(buffer, cancellationToken);
        Add(buffer.Span[..read]);
        return read;
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void NotePositionChange(long newPosition)
    {
        if (newPosition == 0)
        {
            // A re-read from the top: start the hash over so it still describes one full pass.
            // Any other move needs no action here: a read that then starts anywhere but where the
            // last one ended is caught in CheckSequential.
            _hasher.GetHashAndReset();
            _bytesHashed = 0;
        }
    }

    private void CheckSequential()
    {
        // A read must start exactly where the last one ended; anything else (a skipped range, a
        // position moved behind our back) means the hash would not describe the stream.
        if (_inner.CanSeek && _inner.Position != _bytesHashed)
        {
            _usable = false;
        }
    }

    private void Add(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
        {
            return;
        }

        _hasher.AppendData(data);
        _bytesHashed += data.Length;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (_usable)
            {
                _finalDigest = _hasher.GetCurrentHash();
            }

            _hasher.Dispose();
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            if (_usable)
            {
                _finalDigest = _hasher.GetCurrentHash();
            }

            _hasher.Dispose();
            await _inner.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}
