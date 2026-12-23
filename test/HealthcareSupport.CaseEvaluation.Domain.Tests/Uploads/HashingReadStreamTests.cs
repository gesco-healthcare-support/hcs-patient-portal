using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The read-through SHA-256 used when a scanned file is stored (2026-12-21). The one rule that matters: a hash
/// is only given when it describes exactly the bytes read in one pass, so a wrong hash is never recorded.
/// </summary>
public class HashingReadStreamTests
{
    private static byte[] Bytes(int count) => Enumerable.Range(0, count).Select(i => (byte)(i * 7)).ToArray();

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Fact]
    public async Task A_sequential_read_of_the_whole_stream_gives_the_hash_of_those_bytes()
    {
        var data = Bytes(200_000);
        using var hashing = new HashingReadStream(new MemoryStream(data));

        await hashing.CopyToAsync(Stream.Null);

        hashing.TryGetHash(data.Length).ShouldBe(Sha(data));
        hashing.BytesHashed.ShouldBe(data.Length);
    }

    [Fact]
    public void Synchronous_and_span_reads_are_hashed_the_same_way()
    {
        var data = Bytes(1000);
        using var hashing = new HashingReadStream(new MemoryStream(data));
        var buffer = new byte[300];

        while (hashing.Read(buffer, 0, buffer.Length) > 0)
        {
        }

        hashing.TryGetHash(data.Length).ShouldBe(Sha(data));

        using var spans = new HashingReadStream(new MemoryStream(data));
        Span<byte> span = stackalloc byte[128];
        while (spans.Read(span) > 0)
        {
        }

        spans.TryGetHash(data.Length).ShouldBe(Sha(data));
    }

    [Fact]
    public void It_forwards_length_position_and_seekability()
    {
        var data = Bytes(64);
        using var hashing = new HashingReadStream(new MemoryStream(data));

        hashing.CanRead.ShouldBeTrue();
        hashing.CanSeek.ShouldBeTrue();
        hashing.CanWrite.ShouldBeFalse();
        hashing.Length.ShouldBe(64);
        hashing.Read(new byte[10], 0, 10).ShouldBe(10);
        hashing.Position.ShouldBe(10);
    }

    [Fact]
    public async Task A_read_that_stopped_early_gives_no_hash()
    {
        var data = Bytes(1000);
        using var hashing = new HashingReadStream(new MemoryStream(data));

        await hashing.ReadExactlyAsync(new byte[400]);

        hashing.TryGetHash(data.Length).ShouldBeNull();
    }

    [Fact]
    public async Task Seeking_back_to_the_start_and_reading_again_restarts_the_hash_and_stays_right()
    {
        var data = Bytes(5000);
        using var hashing = new HashingReadStream(new MemoryStream(data));
        await hashing.ReadExactlyAsync(new byte[1234]);

        hashing.Position = 0;
        await hashing.CopyToAsync(Stream.Null);

        hashing.TryGetHash(data.Length).ShouldBe(Sha(data));
        hashing.BytesHashed.ShouldBe(data.Length, "the bytes read before the rewind are not counted twice");
    }

    [Fact]
    public async Task Skipping_part_of_the_stream_gives_no_hash()
    {
        var data = Bytes(1000);
        using var hashing = new HashingReadStream(new MemoryStream(data));
        await hashing.ReadExactlyAsync(new byte[100]);

        hashing.Seek(300, SeekOrigin.Begin);
        await hashing.CopyToAsync(Stream.Null);

        hashing.TryGetHash(data.Length).ShouldBeNull();
    }

    [Fact]
    public async Task Reading_part_of_the_stream_twice_gives_no_hash_even_though_the_byte_count_adds_up()
    {
        // 600 bytes, then back to 300 and 400 more: 1000 bytes were hashed in total, but not one pass.
        var data = Bytes(1000);
        using var hashing = new HashingReadStream(new MemoryStream(data));
        await hashing.ReadExactlyAsync(new byte[600]);

        hashing.Position = 300;
        await hashing.ReadExactlyAsync(new byte[400]);

        hashing.BytesHashed.ShouldBe(1000);
        hashing.TryGetHash(data.Length).ShouldBeNull();
    }

    [Fact]
    public async Task Moving_the_position_without_reading_does_no_harm()
    {
        // A client may look at the end to learn the size and come back; only a read from the wrong place matters.
        var data = Bytes(1000);
        using var hashing = new HashingReadStream(new MemoryStream(data));
        await hashing.ReadExactlyAsync(new byte[400]);

        hashing.Seek(0, SeekOrigin.End);
        hashing.Position = 400;
        await hashing.CopyToAsync(Stream.Null);

        hashing.TryGetHash(data.Length).ShouldBe(Sha(data));
    }

    [Fact]
    public async Task The_answer_survives_the_stream_being_disposed_by_the_storage_client()
    {
        var data = Bytes(2048);
        var inner = new MemoryStream(data);
        var hashing = new HashingReadStream(inner);
        await hashing.CopyToAsync(Stream.Null);

        await hashing.DisposeAsync();

        hashing.TryGetHash(data.Length).ShouldBe(Sha(data));
        inner.CanRead.ShouldBeFalse("disposing the wrapper still disposes the file it wraps");
    }

    [Fact]
    public async Task An_empty_stream_hashes_to_the_empty_digest()
    {
        using var hashing = new HashingReadStream(new MemoryStream());

        await hashing.CopyToAsync(Stream.Null);

        hashing.TryGetHash(0).ShouldBe(Sha(Array.Empty<byte>()));
    }

    [Fact]
    public void It_cannot_be_written_or_resized()
    {
        using var hashing = new HashingReadStream(new MemoryStream(Bytes(8)));

        Should.Throw<NotSupportedException>(() => hashing.Write(new byte[1], 0, 1));
        Should.Throw<NotSupportedException>(() => hashing.SetLength(1));
    }
}
