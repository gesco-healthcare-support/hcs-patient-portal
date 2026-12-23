using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>The chunk arithmetic, the per-office size setting and the session entity (release 2, large uploads).</summary>
public class UploadSessionTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    private static AppointmentDocumentUploadSession NewSession(long size = 20L * 1024 * 1024) =>
        new(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid(), false, null, null, "TEST-file.pdf", ".pdf", size,
            "TEST-doc", null, null, false, Guid.NewGuid().ToString("N"), T0);

    [Fact]
    public void The_ceiling_is_two_billion_bytes_in_239_chunks_and_the_bitmap_fits_30_bytes()
    {
        UploadSessionConsts.CeilingBytes.ShouldBe(2_000_000_000L);
        UploadSessionConsts.ChunkSizeBytes.ShouldBe(8 * 1024 * 1024);
        UploadSessionConsts.MaxChunks.ShouldBe(239);
        UploadSessionConsts.ReceivedMapMaxBytes.ShouldBe(30);
        UploadSessionConsts.TotalChunks(UploadSessionConsts.CeilingBytes).ShouldBe(UploadSessionConsts.MaxChunks);
    }

    [Theory]
    [InlineData(1L, 1, 1L)]
    [InlineData(8388608L, 1, 8388608L)]
    [InlineData(8388609L, 2, 1L)]
    [InlineData(20971520L, 3, 4194304L)]
    public void The_last_chunk_is_the_remainder_and_every_other_is_full(long size, int total, long lastLength)
    {
        UploadSessionConsts.TotalChunks(size).ShouldBe(total);
        UploadSessionConsts.ExpectedChunkLength(size, total - 1).ShouldBe(lastLength);
        for (var i = 0; i < total - 1; i++)
        {
            UploadSessionConsts.ExpectedChunkLength(size, i).ShouldBe(UploadSessionConsts.ChunkSizeBytes);
        }

        UploadSessionConsts.ExpectedChunkLength(size, total).ShouldBe(0, "no chunk past the end");
        UploadSessionConsts.ExpectedChunkLength(size, -1).ShouldBe(0);
    }

    [Theory]
    [InlineData(null, 512)]
    [InlineData("", 512)]
    [InlineData("512", 512)]
    [InlineData("250", 250)]
    [InlineData("11", 11)]
    [InlineData("10", 512)]
    [InlineData("513", 512)]
    [InlineData("2048", 512)]
    [InlineData("-5", 512)]
    [InlineData("250.5", 512)]
    [InlineData("TEST-garbage", 512)]
    [InlineData("99999999999999", 512)]
    public void A_stored_size_that_is_missing_garbage_or_out_of_range_reads_as_the_512_maximum(string? raw, int expectedMegabytes)
    {
        UploadSessionConsts.ParseOfficeMegabytes(raw).ShouldBe(expectedMegabytes);
    }

    [Fact]
    public void The_effective_ceiling_is_the_setting_in_megabytes_and_never_above_the_code_constant()
    {
        UploadSessionConsts.EffectiveCeilingBytes("250").ShouldBe(250L * 1024 * 1024);

        // DO NOT "simplify" these back to asserting CeilingBytes. The relationship INVERTED when the office
        // maximum came down to 512 MB, and the old assertions are now false rather than merely redundant.
        //   BEFORE: max 2048 MiB = 2,147,483,648 B EXCEEDED CeilingBytes (2e9), so Math.Min picked the
        //           constant, and null/garbage/out-of-range all read as CeilingBytes. Asserting that was correct.
        //   NOW:    max 512 MiB = 536,870,912 B is well BELOW CeilingBytes, so Math.Min always picks the OFFICE
        //           value and CeilingBytes is unreachable through this path. Asserting CeilingBytes here would
        //           pass only if someone raised the office maximum back above ~1907 MiB -- which is exactly the
        //           change this test exists to catch.
        var maxBytes = (long)UploadSessionConsts.MaxOfficeMegabytes * 1024 * 1024;
        maxBytes.ShouldBeLessThan(UploadSessionConsts.CeilingBytes);
        UploadSessionConsts.EffectiveCeilingBytes("512").ShouldBe(maxBytes);
        UploadSessionConsts.EffectiveCeilingBytes("2048").ShouldBe(maxBytes, "out of range, so it falls back to the 512 maximum");
        UploadSessionConsts.EffectiveCeilingBytes(null).ShouldBe(maxBytes);
        UploadSessionConsts.EffectiveCeilingBytes("garbage").ShouldBe(maxBytes);
    }

    [Fact]
    public void Only_the_six_wait_codes_are_back_pressure()
    {
        UploadSessionConsts.IsBackPressureCode(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached).ShouldBeTrue();
        UploadSessionConsts.IsBackPressureCode(CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow).ShouldBeTrue();
        UploadSessionConsts.IsBackPressureCode(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled).ShouldBeFalse();
        UploadSessionConsts.IsBackPressureCode(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid).ShouldBeFalse();
        UploadSessionConsts.IsBackPressureCode(null).ShouldBeFalse();
    }

    [Fact]
    public void A_new_session_has_no_chunks_and_every_chunk_is_missing()
    {
        var session = NewSession();

        session.TotalChunks.ShouldBe(3);
        session.ReceivedChunks().ShouldBeEmpty();
        session.MissingChunks().ShouldBe(new[] { 0, 1, 2 });
        session.IsComplete.ShouldBeFalse();
        session.Status.ShouldBe(UploadSessionStatus.Open);
    }

    [Fact]
    public void Chunks_are_recorded_in_any_order_and_a_repeat_changes_nothing()
    {
        var session = NewSession();

        session.MarkChunkReceived(2, T0.AddMinutes(1));
        session.MarkChunkReceived(0, T0.AddMinutes(2));
        session.MarkChunkReceived(0, T0.AddMinutes(3));

        session.ReceivedChunks().ShouldBe(new[] { 0, 2 });
        session.MissingChunks().ShouldBe(new[] { 1 });
        session.ReceivedCount.ShouldBe(2);
        session.LastActivityAt.ShouldBe(T0.AddMinutes(3));

        session.MarkChunkReceived(1, T0.AddMinutes(4));
        session.IsComplete.ShouldBeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void A_chunk_outside_the_file_is_refused(int index)
    {
        Should.Throw<ArgumentOutOfRangeException>(() => NewSession().MarkChunkReceived(index, T0));
    }

    [Fact]
    public void A_biggest_file_session_keeps_every_chunk_distinct_in_its_30_byte_map()
    {
        var session = NewSession(UploadSessionConsts.CeilingBytes);
        for (var i = 0; i < session.TotalChunks; i += 2)
        {
            session.MarkChunkReceived(i, T0);
        }

        session.ReceivedChunkMap.Length.ShouldBe(30);
        session.ReceivedChunks().ShouldBe(Enumerable.Range(0, 239).Where(i => i % 2 == 0));
    }

    [Fact]
    public void Idle_for_exactly_48_hours_is_expired_and_one_minute_less_is_not()
    {
        var session = NewSession();

        session.IsPastItsTime(T0 + UploadSessionConsts.IdleExpiry - TimeSpan.FromMinutes(1)).ShouldBeFalse();
        session.IsPastItsTime(T0 + UploadSessionConsts.IdleExpiry).ShouldBeTrue();
    }

    [Fact]
    public void Activity_keeps_a_session_alive_but_never_past_seven_days()
    {
        var session = NewSession();
        var busy = T0.AddHours(40);
        session.MarkChunkReceived(0, busy);
        session.IsPastItsTime(busy.AddHours(40)).ShouldBeFalse("40 hours after the last chunk is inside the 48-hour idle limit");

        var lateChunk = T0 + UploadSessionConsts.AbsoluteLife - TimeSpan.FromHours(1);
        session.MarkChunkReceived(1, lateChunk);
        session.IsPastItsTime(T0 + UploadSessionConsts.AbsoluteLife - TimeSpan.FromMinutes(1)).ShouldBeFalse();
        session.IsPastItsTime(T0 + UploadSessionConsts.AbsoluteLife).ShouldBeTrue("however active, 7 days is the end");
    }

    [Fact]
    public void A_session_finishes_once_and_a_completed_one_remembers_its_document()
    {
        var session = NewSession();
        var documentId = Guid.NewGuid();

        session.MarkCompleted(T0, documentId);

        session.Status.ShouldBe(UploadSessionStatus.Completed);
        session.CompletedDocumentId.ShouldBe(documentId);
        Should.Throw<InvalidOperationException>(() => session.MarkAborted(T0));
        Should.Throw<InvalidOperationException>(() => session.MarkExpired(T0));
    }

    [Fact]
    public void A_session_cannot_declare_nothing_or_more_than_the_ceiling()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => NewSession(0));
        Should.Throw<ArgumentOutOfRangeException>(() => NewSession(UploadSessionConsts.CeilingBytes + 1));
    }

    /// <summary>
    /// Pins the per-office ceiling. 512 MB is NOT arbitrary and must not be raised without deciding to.
    /// libclamav refuses to scan any file needing an allocation above 1,073,741,824 bytes
    /// ("cli_max_calloc(): File or section is too large to scan"). Above that cap a file can only ever end
    /// Quarantined, never Accepted -- measured on a real 2 GB upload 2026-12-22, which took 37 scan attempts
    /// over ~1 hour before quarantining. A 1 GiB file passed, but sits EXACTLY on the cap with zero margin,
    /// so the ceiling is deliberately set well below it rather than at the proven failure boundary.
    /// Raising this means re-testing against clamd, not just editing the number.
    /// </summary>
    [Fact]
    public void The_per_office_ceiling_stays_well_under_the_clamav_allocation_cap()
    {
        UploadSessionConsts.MaxOfficeMegabytes.ShouldBe(512);
        UploadSessionConsts.MinOfficeMegabytes.ShouldBe(11);
        UploadSessionConsts.DefaultOfficeMegabytes.ShouldBe(256);

        // The default is what an office with nothing stored actually gets, and it is NOT the maximum.
        // Keep it inside the accepted range, or an office would be born refusing its own default.
        UploadSessionConsts.DefaultOfficeMegabytes.ShouldBeGreaterThanOrEqualTo(UploadSessionConsts.MinOfficeMegabytes);
        UploadSessionConsts.DefaultOfficeMegabytes.ShouldBeLessThanOrEqualTo(UploadSessionConsts.MaxOfficeMegabytes);

        // Named officeMaxBytes, NOT ceilingBytes: in this file CeilingBytes already means the 2 GB
        // code constant, and two different quantities sharing one word three lines apart is the exact
        // confusion this whole change came out of.
        const long clamavAllocationCapBytes = 1073741824L;
        var officeMaxBytes = (long)UploadSessionConsts.MaxOfficeMegabytes * 1024 * 1024;
        officeMaxBytes.ShouldBeLessThan(clamavAllocationCapBytes);
    }
}

public class UploadSessionActivityGateTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Complete_waits_while_a_chunk_is_being_written_and_goes_ahead_once_it_is_done()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();

        gate.TryBeginChunk(id, T0).ShouldBeTrue();
        gate.TryBeginComplete(id, T0).ShouldBeFalse();
        gate.EndChunk(id);

        gate.TryBeginComplete(id, T0).ShouldBeTrue();
    }

    [Fact]
    public void No_chunk_is_accepted_once_complete_has_begun_and_one_complete_at_a_time()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();

        gate.TryBeginComplete(id, T0).ShouldBeTrue();
        gate.TryBeginChunk(id, T0).ShouldBeFalse();
        gate.TryBeginComplete(id, T0).ShouldBeFalse("a second complete is refused while the first is under way");
    }

    [Fact]
    public void A_complete_that_did_not_go_through_releases_the_session()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();
        gate.TryBeginComplete(id, T0).ShouldBeTrue();

        gate.AbandonComplete(id);

        gate.TryBeginChunk(id, T0).ShouldBeTrue();
        gate.EndChunk(id);
        gate.TryBeginComplete(id, T0).ShouldBeTrue();
    }

    [Fact]
    public void Two_chunks_in_flight_both_have_to_finish_before_complete()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();
        gate.TryBeginChunk(id, T0).ShouldBeTrue();
        gate.TryBeginChunk(id, T0).ShouldBeTrue();

        gate.EndChunk(id);
        gate.TryBeginComplete(id, T0).ShouldBeFalse();
        gate.EndChunk(id);
        gate.TryBeginComplete(id, T0).ShouldBeTrue();
    }

    [Fact]
    public void A_seal_is_forgotten_after_an_hour_so_the_gate_never_grows_without_end()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();
        gate.TryBeginComplete(id, T0).ShouldBeTrue();

        gate.TryBeginChunk(id, T0.AddMinutes(59)).ShouldBeFalse();
        gate.TryBeginChunk(id, T0.AddMinutes(61)).ShouldBeTrue();
    }

    [Fact]
    public async System.Threading.Tasks.Task The_bitmap_lock_lets_one_holder_in_at_a_time()
    {
        var gate = new UploadSessionActivityGate();
        var id = Guid.NewGuid();

        var first = await gate.LockBitmapAsync(id);
        var second = gate.LockBitmapAsync(id);
        second.IsCompleted.ShouldBeFalse();

        first.Dispose();
        (await second).Dispose();
    }
}
