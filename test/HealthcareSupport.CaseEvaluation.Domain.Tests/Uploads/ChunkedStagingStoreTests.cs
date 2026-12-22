using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The staging store's chunk calls (release 2, large uploads): an empty held file is reserved, then chunks are
/// written into it at their offsets, in any order, never past the length they may have.
/// </summary>
public sealed class ChunkedStagingStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "chunk-staging-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FileSystemUploadStagingStore _store;

    public ChunkedStagingStoreTests()
    {
        _store = new FileSystemUploadStagingStore(Options.Create(new UploadStagingOptions { RootPath = _root }));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static byte[] Filled(int count, byte value) => Enumerable.Repeat(value, count).ToArray();

    private async Task<byte[]> ReadAllAsync(string id)
    {
        await using var read = _store.OpenRead(id);
        read.ShouldNotBeNull();
        using var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        return copy.ToArray();
    }

    [Fact]
    public async Task A_reserved_file_starts_empty_and_is_a_normal_held_file()
    {
        var id = await _store.CreateReservedAsync();

        id.ShouldMatch("^[0-9a-f]{32}$");
        _store.GetLength(id).ShouldBe(0);
        _store.ListStaged().Select(f => f.StagedFileId).ShouldContain(id);
    }

    [Fact]
    public async Task Chunks_written_out_of_order_and_twice_assemble_into_the_right_file()
    {
        var id = await _store.CreateReservedAsync();

        (await _store.WriteAtAsync(id, 8, new MemoryStream(Filled(4, 3)), maxBytes: 4)).ShouldBe(4);
        (await _store.WriteAtAsync(id, 0, new MemoryStream(Filled(8, 1)), maxBytes: 8)).ShouldBe(8);
        (await _store.WriteAtAsync(id, 0, new MemoryStream(Filled(8, 2)), maxBytes: 8)).ShouldBe(8);

        _store.GetLength(id).ShouldBe(12);
        (await ReadAllAsync(id)).ShouldBe(Filled(8, 2).Concat(Filled(4, 3)).ToArray());
    }

    [Fact]
    public async Task A_chunk_longer_than_allowed_throws_and_never_writes_past_the_limit()
    {
        var id = await _store.CreateReservedAsync();

        await Should.ThrowAsync<UploadChunkTooLongException>(
            () => _store.WriteAtAsync(id, 0, new MemoryStream(Filled(300_000, 9)), maxBytes: 100_000));

        _store.GetLength(id).ShouldBe(100_000, "the bytes up to the limit were written, and not one more");
    }

    [Fact]
    public async Task A_chunk_exactly_the_allowed_length_is_not_an_overrun()
    {
        var id = await _store.CreateReservedAsync();

        (await _store.WriteAtAsync(id, 0, new MemoryStream(Filled(100_000, 9)), maxBytes: 100_000)).ShouldBe(100_000);
    }

    [Fact]
    public async Task A_shorter_chunk_reports_how_much_arrived()
    {
        var id = await _store.CreateReservedAsync();

        (await _store.WriteAtAsync(id, 0, new MemoryStream(Filled(10, 9)), maxBytes: 100)).ShouldBe(10);
    }

    [Fact]
    public async Task Writing_into_a_file_that_is_gone_says_so_instead_of_creating_one()
    {
        var id = await _store.CreateReservedAsync();
        _store.Delete(id);

        await Should.ThrowAsync<UploadStagingUnavailableException>(
            () => _store.WriteAtAsync(id, 0, new MemoryStream(Filled(10, 9)), maxBytes: 10));

        _store.GetLength(id).ShouldBeNull();
    }

    [Fact]
    public async Task A_caller_supplied_path_is_never_a_file_id()
    {
        await Should.ThrowAsync<ArgumentException>(
            () => _store.WriteAtAsync("..\\..\\evil", 0, new MemoryStream(Filled(1, 1)), maxBytes: 1));
    }
}

/// <summary>
/// Not run beside other tests: it measures process-wide allocation, which another test's work would inflate.
/// (The collection is defined beside the PR-3 download measurement.)
/// </summary>
[Collection(AllocationMeasurementCollection.Name)]
public class ChunkedStagingStoreMemoryTests
{
    /// <summary>A body of <c>length</c> bytes produced on the fly: reading it allocates nothing, so what is measured is the store.</summary>
    private sealed class SyntheticBody : Stream
    {
        private long _remaining;

        public SyntheticBody(long length) => _remaining = length;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = (int)Math.Min(buffer.Length, _remaining);
            buffer[..n].Fill(0x5A);
            _remaining -= n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default) =>
            new(Read(buffer.Span));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_512_MB_upload_written_chunk_by_chunk_allocates_far_less_than_its_size()
    {
        var root = Path.Combine(Path.GetTempPath(), "chunk-memory-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new FileSystemUploadStagingStore(Options.Create(new UploadStagingOptions { RootPath = root }));
            const int chunk = AppointmentDocuments.UploadSessionConsts.ChunkSizeBytes;
            const int chunks = 64; // 64 x 8 MiB = 512 MiB
            var id = await store.CreateReservedAsync();

            GC.Collect();
            var before = GC.GetTotalAllocatedBytes(precise: true);

            for (var i = 0; i < chunks; i++)
            {
                (await store.WriteAtAsync(id, (long)i * chunk, new SyntheticBody(chunk), chunk)).ShouldBe(chunk);
            }

            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

            store.GetLength(id).ShouldBe((long)chunk * chunks);
            // Holding a chunk in memory would allocate 8 MiB per chunk (512 MiB in all). Streaming through one
            // pooled 80 KB buffer allocates a few small objects per chunk.
            allocated.ShouldBeLessThan(32L * 1024 * 1024, $"allocated {allocated:N0} bytes writing {(long)chunk * chunks:N0}");
            store.Delete(id);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
