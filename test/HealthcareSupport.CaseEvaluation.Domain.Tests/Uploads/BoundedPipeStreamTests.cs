using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The streaming core of the document download (PR-3): a producer pushes an object's bytes into a bounded
/// pipe and the caller reads the other end.
/// </summary>
/// <remarks>
/// MinIO itself is not needed: <see cref="MinioStoredObjectReader"/> hands this class a callback that copies
/// the SDK's response stream into the sink, and these tests use a synthetic producer in its place. All bytes
/// are synthetic.
/// </remarks>
public class BoundedPipeStreamTests
{
    private static byte[] Pattern(int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i * 31 + i / 251);
        }

        return bytes;
    }

    private static Func<Stream, CancellationToken, Task> Writes(byte[] content, int chunk = 70_000)
    {
        return async (sink, token) =>
        {
            for (var offset = 0; offset < content.Length; offset += chunk)
            {
                var count = Math.Min(chunk, content.Length - offset);
                await sink.WriteAsync(content.AsMemory(offset, count), token);
            }
        };
    }

    private static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }

    [Fact]
    public async Task The_pipe_delivers_the_exact_bytes_and_length_across_many_pauses()
    {
        // Larger than the 1 MB pause threshold, so the writer has to wait for the reader several times.
        var content = Pattern(5 * 1024 * 1024 + 123);

        await using var stream = BoundedPipeStream.Open(Writes(content), content.Length);
        var read = await ReadAllAsync(stream);

        read.Length.ShouldBe(content.Length);
        read.AsSpan().SequenceEqual(content).ShouldBeTrue();
    }

    [Fact]
    public async Task An_empty_object_reads_as_an_empty_stream()
    {
        await using var stream = BoundedPipeStream.Open(Writes(Array.Empty<byte>()), 0);

        (await ReadAllAsync(stream)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failure_part_way_through_the_copy_throws_in_the_reader_and_is_never_a_short_success()
    {
        var failure = new InvalidOperationException("synthetic storage failure");
        await using var stream = BoundedPipeStream.Open(async (sink, token) =>
        {
            await sink.WriteAsync(Pattern(200_000), token);
            throw failure;
        });

        var thrown = await Should.ThrowAsync<InvalidOperationException>(() => ReadAllAsync(stream));

        thrown.ShouldBeSameAs(failure);
    }

    [Fact]
    public async Task A_producer_that_stops_early_is_caught_by_the_recorded_size()
    {
        var content = Pattern(100_000);
        await using var stream = BoundedPipeStream.Open(Writes(content), content.Length + 1);

        await Should.ThrowAsync<IOException>(() => ReadAllAsync(stream));
    }

    [Fact]
    public async Task A_producer_that_runs_past_the_recorded_size_is_caught_too()
    {
        var content = Pattern(100_000);
        await using var stream = BoundedPipeStream.Open(Writes(content), content.Length - 1);

        await Should.ThrowAsync<IOException>(() => ReadAllAsync(stream));
    }

    [Fact]
    public async Task Disposing_the_stream_cancels_the_copy()
    {
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = BoundedPipeStream.Open(async (sink, token) =>
        {
            var chunk = new byte[64 * 1024];
            try
            {
                while (true)
                {
                    await sink.WriteAsync(chunk, token);
                    started.TrySetResult();
                }
            }
            finally
            {
                stopped.TrySetResult();
            }
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await stream.DisposeAsync();

        // The producer was blocked on a full pipe; disposing must wake and stop it.
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        stopped.Task.IsCompletedSuccessfully.ShouldBeTrue();
    }

    [Fact]
    public async Task The_callers_token_cancels_the_copy()
    {
        using var cts = new CancellationTokenSource();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var stream = BoundedPipeStream.Open(async (sink, token) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                stopped.TrySetResult();
            }
        }, cancellationToken: cts.Token);

        await cts.CancelAsync();

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        stopped.Task.IsCompletedSuccessfully.ShouldBeTrue();
    }

    [Fact]
    public async Task It_is_a_read_only_forward_stream_and_the_synchronous_reads_deliver_the_same_bytes()
    {
        var content = Pattern(200_000);
        await using var stream = BoundedPipeStream.Open(Writes(content), content.Length);

        stream.CanRead.ShouldBeTrue();
        stream.CanWrite.ShouldBeFalse();
        stream.CanSeek.ShouldBeFalse();
        Should.Throw<NotSupportedException>(() => stream.Length);
        Should.Throw<NotSupportedException>(() => stream.Position);
        Should.Throw<NotSupportedException>(() => stream.Position = 0);
        Should.Throw<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Should.Throw<NotSupportedException>(() => stream.SetLength(1));
        Should.Throw<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
        stream.Flush();

        // Half through the synchronous Read, the rest through the array-based ReadAsync.
        using var copy = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while (copy.Length < content.Length / 2 && (read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            copy.Write(buffer, 0, read);
        }

        while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, CancellationToken.None)) > 0)
        {
            copy.Write(buffer, 0, read);
        }

        copy.ToArray().ShouldBe(content);
    }
}

/// <summary>
/// Not run beside other tests: it measures process-wide allocation, which another test's work would inflate.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class AllocationMeasurementCollection
{
    public const string Name = "Allocation measurement";
}

[Collection(AllocationMeasurementCollection.Name)]
public class BoundedPipeStreamMemoryTests
{
    [Fact]
    public async Task A_256_MB_object_streams_through_far_less_memory_than_its_size()
    {
        const long size = 256L * 1024 * 1024;
        var chunk = new byte[80 * 1024];
        new Random(7).NextBytes(chunk);

        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);

        await using (var stream = BoundedPipeStream.Open(async (sink, token) =>
        {
            for (long written = 0; written < size; written += chunk.Length)
            {
                var count = (int)Math.Min(chunk.Length, size - written);
                await sink.WriteAsync(chunk.AsMemory(0, count), token);
            }
        }, size))
        {
            var buffer = new byte[64 * 1024];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                total += read;
            }

            total.ShouldBe(size);
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        // Buffering the object (the old GetAsync path) allocates at least its size and in practice about
        // twice that as a MemoryStream grows. A bounded pipe allocates a few buffers' worth.
        allocated.ShouldBeLessThan(size / 4, $"allocated {allocated:N0} bytes streaming {size:N0}");
    }
}
