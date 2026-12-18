using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Shouldly;
using Volo.Abp.Auditing;
using Volo.Abp.AspNetCore.Auditing;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.HttpApiHost.Tests;

/// <summary>
/// The one-time download ticket is a path segment, so it must never reach a log line or an audit row (PR-3).
/// </summary>
/// <remarks>
/// <para>The log proof runs a REAL request: Kestrel on a loopback port, the same Serilog level and redaction
/// configuration the hosts use, <c>UseSerilogRequestLogging</c>, and an MVC controller on the real route, so
/// ASP.NET Core's own "Route matched" line (which prints the route values) is exercised too. Every rendered
/// event and every property of every event is searched for the ticket.</para>
/// <para>Nothing about the ticket is real: it is a random-looking string in the right shape.</para>
/// </remarks>
public class DownloadTicketLogRedactionTests
{
    private const string Ticket = "Zm9vYmFyLXRpY2tldC1zZWNyZXQtMTIzNDU2Nzg5MDEyMzQ";

    [Fact]
    public async Task A_real_request_for_the_download_route_leaves_the_ticket_in_no_log_event()
    {
        var sink = new CapturingSink();
        await using var app = await StartAsync(sink);

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        using var response = await client.GetAsync($"/api/app/document-download/{Ticket}");

        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.NotFound);
        await WaitForRequestLogAsync(sink);

        var events = sink.Events;
        events.ShouldNotBeEmpty();
        foreach (var logEvent in events)
        {
            Flatten(logEvent).ShouldNotContain(Ticket, customMessage: Flatten(logEvent));
        }

        // Anti-vacuity: the redacted forms are really there, so the search above looked at the lines that
        // would have carried the ticket.
        events.Select(Flatten).ShouldContain(text => text.Contains("/api/app/document-download/REDACTED"));
        if (!events.Select(Flatten).Any(text => text.Contains("Route matched") && text.Contains("REDACTED")))
        {
            throw new Xunit.Sdk.XunitException("no redacted 'Route matched' event; events were: " + string.Join(" || ", events.Select(Flatten)));
        }
    }

    [Fact]
    public async Task Without_the_redaction_the_same_request_would_log_the_ticket()
    {
        // The control: proves the pipeline above really does print the ticket when nothing redacts it.
        var sink = new CapturingSink();
        await using var app = await StartAsync(sink, redact: false);

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        await client.GetAsync($"/api/app/document-download/{Ticket}");
        await WaitForRequestLogAsync(sink);

        sink.Events.Select(Flatten).ShouldContain(text => text.Contains(Ticket));
    }

    [Theory]
    [InlineData("/api/app/document-download/abc123", "/api/app/document-download/REDACTED")]
    [InlineData("/API/APP/DOCUMENT-DOWNLOAD/abc123", "/API/APP/DOCUMENT-DOWNLOAD/REDACTED")]
    [InlineData("GET /api/app/document-download/abc_-123 responded 200", "GET /api/app/document-download/REDACTED responded 200")]
    [InlineData("{action = \"Redeem\", ticket = \"abc123\"}", "{action = \"Redeem\", ticket = \"REDACTED\"}")]
    [InlineData("/api/app/appointments/1/documents/2/download", "/api/app/appointments/1/documents/2/download")]
    public void Redact_replaces_only_the_ticket(string input, string expected)
    {
        DownloadTicketHosting.Redact(input).ShouldBe(expected);
    }

    // ------------------------------------------------------------------ audit rows

    [Fact]
    public void The_redeem_action_is_anonymous_on_an_authorized_controller_and_never_audited()
    {
        typeof(DocumentDownloadController).GetCustomAttribute<AuthorizeAttribute>().ShouldNotBeNull();
        var action = typeof(DocumentDownloadController).GetMethod(nameof(DocumentDownloadController.RedeemAsync))!;
        action.GetCustomAttribute<AllowAnonymousAttribute>().ShouldNotBeNull();
        action.GetCustomAttribute<DisableAuditingAttribute>().ShouldNotBeNull();
        action.GetCustomAttribute<HttpGetAttribute>()!.Template.ShouldBe("{ticket}");
        typeof(DocumentDownloadController).GetCustomAttribute<RouteAttribute>()!.Template.ShouldBe("api/app/document-download");
    }

    [Fact]
    public void The_whole_download_prefix_is_ignored_by_ABP_auditing()
    {
        var options = new AbpAspNetCoreAuditingOptions();

        DownloadTicketHosting.ExcludeFromAuditing(options);
        DownloadTicketHosting.ExcludeFromAuditing(options);

        options.IgnoredUrls.Count(url => url == DownloadTicketHosting.PathPrefix).ShouldBe(1);
        DownloadTicketHosting.PathPrefix.ShouldBe("/api/app/document-download/");
    }

    // ------------------------------------------------------------------ harness

    private static async Task<WebApplication> StartAsync(CapturingSink sink, bool redact = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseSerilog((_, _, configuration) =>
        {
            var levels = CaseEvaluationHost.ConfigureLevels(configuration);
            (redact ? CaseEvaluationHost.ConfigureRedaction(levels) : levels).WriteTo.Sink(sink);
        });
        var mvc = builder.Services.AddControllers();
        mvc.PartManager.ApplicationParts.Add(new SingleControllerPart(typeof(TicketProbeController)));
        var app = builder.Build();
        app.UseSerilogRequestLogging();
        app.UseRouting();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static async Task WaitForRequestLogAsync(CapturingSink sink)
    {
        for (var i = 0; i < 100 && !sink.Events.Any(e => e.MessageTemplate.Text.StartsWith("HTTP {RequestMethod}", StringComparison.Ordinal)); i++)
        {
            await Task.Delay(50);
        }
    }

    private static string Flatten(LogEvent logEvent)
    {
        var properties = string.Join(" ", logEvent.Properties.Select(p => p.Key + "=" + p.Value));
        return logEvent.RenderMessage() + " | " + properties + " | " + logEvent.Exception;
    }

    private sealed class CapturingSink : ILogEventSink
    {
        private readonly List<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return _events.ToList();
                }
            }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_events)
            {
                _events.Add(logEvent);
            }
        }
    }

    /// <summary>Exposes exactly one controller instead of every controller in a test assembly.</summary>
    private sealed class SingleControllerPart : ApplicationPart, IApplicationPartTypeProvider
    {
        private readonly TypeInfo _type;

        public SingleControllerPart(Type type) => _type = type.GetTypeInfo();

        public override string Name => "TicketProbe";

        public IEnumerable<TypeInfo> Types => new[] { _type };
    }
}

/// <summary>
/// Stands in for the real redeem controller, on the same route. Top-level and public because MVC only
/// discovers public, non-nested controllers.
/// </summary>
[ApiController]
[Route("api/app/document-download/{ticket}")]
public class TicketProbeController : ControllerBase
{
    [HttpGet]
    public IActionResult Redeem(string ticket) => NotFound();
}
