using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The staging store that holds uploads until their background virus check (2026-12-17). Each test
/// gets its own temporary root, removed afterwards.
/// </summary>
public sealed class FileSystemUploadStagingStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "staging-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FileSystemUploadStagingStore _store;

    public FileSystemUploadStagingStoreTests()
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

    private static byte[] Bytes(int count) => Enumerable.Range(0, count).Select(i => (byte)(i * 7)).ToArray();

    [Fact]
    public async Task A_written_file_reads_back_byte_for_byte_under_a_store_issued_id()
    {
        var id = await _store.WriteAsync(new MemoryStream(Bytes(200_000)));

        id.ShouldMatch("^[0-9a-f]{32}$");
        await using var read = _store.OpenRead(id);
        read.ShouldNotBeNull();
        using var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        copy.ToArray().ShouldBe(Bytes(200_000));
    }

    [Fact]
    public async Task A_missing_file_opens_as_null_rather_than_throwing()
    {
        // The folder exists (another upload is held), so a missing file really is gone.
        await _store.WriteAsync(new MemoryStream(Bytes(10)));

        _store.OpenRead(Guid.NewGuid().ToString("N")).ShouldBeNull();
    }

    /// <summary>
    /// A missing or unreadable FOLDER is our problem, not a lost upload. Answering "gone" here would
    /// tell every waiting uploader to upload again, so the store says it is unavailable instead and the
    /// check keeps waiting.
    /// </summary>
    [Fact]
    public void A_missing_staging_folder_is_unavailable_not_a_lost_file()
    {
        Directory.Exists(_root).ShouldBeFalse("CONTROL: nothing has created the folder");

        Should.Throw<UploadStagingUnavailableException>(() => _store.OpenRead(Guid.NewGuid().ToString("N")));
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789")]
    [InlineData("")]
    public void An_id_the_store_did_not_issue_is_refused_and_never_becomes_a_path(string id)
    {
        Should.Throw<ArgumentException>(() => _store.OpenRead(id));
        Should.Throw<ArgumentException>(() => _store.Delete(id));
        Should.Throw<ArgumentException>(() => _store.MoveToQuarantine(id));
    }

    [Fact]
    public async Task A_write_cut_off_part_way_leaves_no_file_the_scan_could_mistake_for_whole()
    {
        await Should.ThrowAsync<IOException>(() => _store.WriteAsync(new FailingStream(after: 100_000)));

        _store.ListStaged().ShouldBeEmpty();
    }

    [Fact]
    public async Task Delete_removes_the_held_file_and_is_quiet_when_it_is_already_gone()
    {
        var id = await _store.WriteAsync(new MemoryStream(Bytes(10)));

        _store.Delete(id);
        _store.Delete(id);

        _store.OpenRead(id).ShouldBeNull();
    }

    [Fact]
    public async Task A_quarantined_file_leaves_the_staged_area_and_is_purged_only_when_old()
    {
        var id = await _store.WriteAsync(new MemoryStream(Bytes(10)));

        _store.MoveToQuarantine(id);

        _store.OpenRead(id).ShouldBeNull();
        _store.ListStaged().ShouldBeEmpty();
        _store.PurgeQuarantine(DateTime.UtcNow.AddDays(-1)).ShouldBe(0); // written now: not old enough
        _store.PurgeQuarantine(DateTime.UtcNow.AddMinutes(1)).ShouldBe(1);
    }

    [Fact]
    public async Task ListStaged_reports_every_held_file_with_its_write_time()
    {
        var first = await _store.WriteAsync(new MemoryStream(Bytes(10)));
        var second = await _store.WriteAsync(new MemoryStream(Bytes(20)));

        var listed = _store.ListStaged();

        listed.Select(f => f.StagedFileId).ShouldBe(new[] { first, second }, ignoreOrder: true);
        listed.ShouldAllBe(f => f.LastWriteUtc > DateTime.UtcNow.AddMinutes(-5));
    }

    /// <summary>Yields <c>after</c> bytes, then fails like a dropped connection.</summary>
    private sealed class FailingStream : Stream
    {
        private readonly int _after;
        private int _given;

        public FailingStream(int after) => _after = after;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _given; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_given >= _after)
            {
                throw new IOException("connection dropped");
            }

            var n = Math.Min(count, _after - _given);
            _given += n;
            return n;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_given >= _after)
            {
                throw new IOException("connection dropped");
            }

            var n = Math.Min(buffer.Length, _after - _given);
            _given += n;
            return ValueTask.FromResult(n);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
