using System;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Turns a "push the bytes into this stream" producer into a pull-style read stream, with a hard cap
/// on how many bytes sit in between.
/// </summary>
/// <remarks>
/// <para>The MinIO SDK delivers an object through a callback that runs while the HTTP response is open.
/// That shape cannot be returned from a method, so the callback runs on a background task and writes
/// into a <see cref="Pipe"/>; the caller reads the other end. The writer pauses at
/// <see cref="PauseThresholdBytes"/>, so memory stays flat however large the object is and however slow
/// the client reads.</para>
/// <para>A failure in the producer completes the pipe with that exception, so the reader THROWS rather
/// than seeing a clean end of stream. Disposing the returned stream cancels the producer.</para>
/// </remarks>
public static class BoundedPipeStream
{
    /// <summary>The writer waits for the reader once this many bytes are unread.</summary>
    public const int PauseThresholdBytes = 1024 * 1024;

    /// <param name="produce">Writes the object's bytes into the stream it is given. Receives the cancellation token.</param>
    /// <param name="expectedLength">
    /// When known, the reader throws <see cref="IOException"/> if the producer ends early or runs long, so a
    /// short copy can never look like a finished download.
    /// </param>
    /// <param name="cancellationToken">Stops the producer; the returned stream's disposal does too.</param>
    public static Stream Open(
        Func<Stream, CancellationToken, Task> produce,
        long? expectedLength = null,
        CancellationToken cancellationToken = default)
    {
        var pipe = new Pipe(new PipeOptions(
            pauseWriterThreshold: PauseThresholdBytes,
            resumeWriterThreshold: PauseThresholdBytes / 2,
            useSynchronizationContext: false));
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pump = Task.Run(() => PumpAsync(produce, pipe.Writer, cts.Token), CancellationToken.None);
        return new PipeReadStream(pipe.Reader, cts, pump, expectedLength);
    }

    private static async Task PumpAsync(Func<Stream, CancellationToken, Task> produce, PipeWriter writer, CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            await produce(writer.AsStream(), token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        await writer.CompleteAsync(failure).ConfigureAwait(false);
    }

    private sealed class PipeReadStream : Stream
    {
        private readonly PipeReader _reader;
        private readonly Stream _inner;
        private readonly CancellationTokenSource _cts;
        private readonly Task _pump;
        private readonly long? _expectedLength;
        private long _bytesRead;
        private bool _disposed;

        public PipeReadStream(PipeReader reader, CancellationTokenSource cts, Task pump, long? expectedLength)
        {
            _reader = reader;
            _inner = reader.AsStream();
            _cts = cts;
            _pump = pump;
            _expectedLength = expectedLength;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            return Account(_inner.Read(buffer, offset, count), count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            return Account(read, buffer.Length);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        private int Account(int read, int requested)
        {
            _bytesRead += read;
            if (_expectedLength is { } expected)
            {
                if (_bytesRead > expected)
                {
                    throw new IOException("The stored object is longer than its recorded size.");
                }

                if (read == 0 && requested > 0 && _bytesRead != expected)
                {
                    throw new IOException("The stored object ended before its recorded size.");
                }
            }

            return read;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _cts.Cancel();
                _reader.Complete();
                // The pump swallows its own failures and never throws; this only stops the CTS being
                // disposed while the producer still holds its token.
                _pump.ContinueWith(_ => _cts.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }

            base.Dispose(disposing);
        }
    }
}
