using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// A held file that the background virus check has ALREADY scanned clean, on its way into storage
/// (2026-12-17, large uploads). <see cref="ScanningMinioBlobProvider"/> stores it without scanning
/// it a second time; every other stream it receives is still scanned.
/// </summary>
/// <remarks>
/// <para><c>internal sealed</c> on purpose: only this assembly can make one, and only
/// <c>DocumentScanProcessor</c> does, right after a clean verdict on the same file. Application and
/// HttpApi code cannot construct it, so no upload path can use it to skip the scan.</para>
/// <para>It only forwards to the file stream it wraps; it adds no buffering of its own.</para>
/// </remarks>
internal sealed class PreScannedStream : Stream
{
    private readonly Stream _inner;

    internal PreScannedStream(Stream inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public override bool CanRead => _inner.CanRead;

    public override bool CanSeek => _inner.CanSeek;

    public override bool CanWrite => false;

    public override long Length => _inner.Length;

    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush()
    {
        // Read-only: nothing to flush.
    }

    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

    public override int Read(Span<byte> buffer) => _inner.Read(buffer);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _inner.ReadAsync(buffer, offset, count, cancellationToken);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(buffer, cancellationToken);

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync();
        await base.DisposeAsync();
    }
}
