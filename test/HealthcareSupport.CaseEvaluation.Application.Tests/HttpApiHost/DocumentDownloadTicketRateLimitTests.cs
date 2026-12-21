using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shouldly;
using Volo.Abp.Modularity;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.HttpApiHost.Tests;

/// <summary>
/// The anonymous one-time download link is throttled per source address (PR-3). Same shape as
/// <see cref="ExternalSignupLookupRateLimitTests"/>: the predicate facts are necessary and not sufficient, so
/// the facts that drive the real configured limiter are the ones that fail when the wiring is removed.
/// </summary>
public class DocumentDownloadTicketRateLimitTests
{
    private const string Path = "/api/app/document-download/";

    private static PartitionedRateLimiter<HttpContext> BuildConfiguredGlobalLimiter()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        CaseEvaluationHttpApiHostModule.ConfigurePasswordResetRateLimiter(new ServiceConfigurationContext(services));
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<RateLimiterOptions>>().Value;
        options.GlobalLimiter.ShouldNotBeNull();
        return options.GlobalLimiter!;
    }

    private static DefaultHttpContext Request(string path, string ip = "203.0.113.9")
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = path;
        ctx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
        return ctx;
    }

    [Theory]
    [InlineData(Path + "abc")]
    [InlineData("/API/APP/DOCUMENT-DOWNLOAD/abc")]
    [InlineData("/api/app/document-download")]
    [InlineData(Path + "a-route-added-later/x")]
    public void Anything_under_the_prefix_is_matched(string path)
    {
        CaseEvaluationHttpApiHostModule.IsDocumentDownloadTicketPath(Request(path)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("/api/app/appointments/1/documents/2/download")]
    [InlineData("/api/app/document-downloads")]
    [InlineData("/api/app/document-download-ticket")]
    [InlineData("/")]
    public void Neighbouring_paths_are_not(string path)
    {
        CaseEvaluationHttpApiHostModule.IsDocumentDownloadTicketPath(Request(path)).ShouldBeFalse();
    }

    [Fact]
    public void Redeems_are_refused_once_the_per_minute_limit_is_spent_from_one_address()
    {
        var limiter = BuildConfiguredGlobalLimiter();
        RateLimitLease? last = null;

        for (var i = 0; i <= CaseEvaluationHttpApiHostModule.DocumentDownloadTicketRequestsPerMinute; i++)
        {
            last = limiter.AttemptAcquire(Request(Path + "t" + i));
        }

        last!.IsAcquired.ShouldBeFalse();
    }

    [Fact]
    public void The_limit_is_per_address_and_the_guessed_ticket_does_not_open_a_fresh_bucket()
    {
        var limiter = BuildConfiguredGlobalLimiter();
        for (var i = 0; i <= CaseEvaluationHttpApiHostModule.DocumentDownloadTicketRequestsPerMinute; i++)
        {
            // A different ticket every time, as a guessing run would send: the key is the address, not the ticket.
            limiter.AttemptAcquire(Request(Path + "guess" + i, "198.51.100.50"));
        }

        limiter.AttemptAcquire(Request(Path + "guess-next", "198.51.100.50")).IsAcquired.ShouldBeFalse();
        limiter.AttemptAcquire(Request(Path + "other-caller", "192.0.2.51")).IsAcquired.ShouldBeTrue();
    }

    [Fact]
    public void Other_traffic_from_the_same_address_is_not_spent_by_download_redeems()
    {
        var limiter = BuildConfiguredGlobalLimiter();
        for (var i = 0; i <= CaseEvaluationHttpApiHostModule.DocumentDownloadTicketRequestsPerMinute; i++)
        {
            limiter.AttemptAcquire(Request(Path + "t" + i, "198.51.100.60"));
        }

        limiter.AttemptAcquire(Request("/api/app/appointments", "198.51.100.60")).IsAcquired.ShouldBeTrue();
    }
}
