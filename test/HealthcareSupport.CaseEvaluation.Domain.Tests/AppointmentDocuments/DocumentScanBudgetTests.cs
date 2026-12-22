using System;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The background virus check's time budget (release 2, large uploads): 60 s plus 1 s per 2 MB, growing with each
/// attempt that ran out of time, never above 30 minutes.
/// </summary>
public class DocumentScanBudgetTests
{
    [Theory]
    [InlineData(0L, 0, 60)]
    [InlineData(10_000_000L, 0, 65)]
    [InlineData(1_000_000_000L, 0, 560)]
    [InlineData(1_000_000_000L, 1, 1120)]
    [InlineData(1_000_000_000L, 2, 1680)]
    [InlineData(2_000_000_000L, 0, 1060)]
    [InlineData(2_000_000_000L, 1, 1800)]
    [InlineData(2_000_000_000L, 2, 1800)]
    public void The_budget_grows_per_timed_out_attempt_and_is_capped_at_30_minutes(long size, int priorTimeouts, int seconds)
    {
        DocumentScanConsts.ScanTimeoutFor(size, priorTimeouts).ShouldBe(TimeSpan.FromSeconds(seconds));
    }

    [Fact]
    public void A_file_gets_a_fixed_number_of_timed_out_attempts()
    {
        DocumentScanConsts.MaxScanTimeouts.ShouldBe(3);
        DocumentScanConsts.ScanTimeLimitSignature.ShouldStartWith(DocumentScanConsts.LimitsExceededSignaturePrefix);
    }
}
