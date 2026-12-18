using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// The signature as written to a log: no control character survives, so a value from clamd can never
/// forge a second log entry or drive a terminal.
/// </summary>
public class ScanSignatureLogTextTests
{
    [Theory]
    [InlineData("Eicar-Test-Signature", "Eicar-Test-Signature")]
    [InlineData("Heuristics.Limits.Exceeded.MaxFileSize", "Heuristics.Limits.Exceeded.MaxFileSize")]
    [InlineData("Sig\r\nFORGED", "SigFORGED")]
    [InlineData("Sig\nFORGED", "SigFORGED")]
    [InlineData("Sig\rFORGED", "SigFORGED")]
    [InlineData("Sig\u001b[2J", "Sig[2J")]
    [InlineData("Sig\tTab\0Nul", "SigTabNul")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Only_printable_characters_reach_the_log(string? signature, string expected)
    {
        ScanSignatureLogText.ForLog(signature).ShouldBe(expected);
    }
}
