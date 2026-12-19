using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Serilog.Core;
using Serilog.Events;
using Volo.Abp.AspNetCore.Auditing;

namespace HealthcareSupport.CaseEvaluation.Hosting;

/// <summary>
/// Keeps the one-time download ticket out of every place a request path ends up: the audit log and
/// the Serilog output.
/// </summary>
/// <remarks>
/// <para>The ticket is a PATH segment of <c>GET /api/app/document-download/{ticket}</c>. It is a 60 second,
/// single-use bearer link, so it is short-lived, but the rule here is stricter than "expires soon": it
/// never reaches a log or an audit row at all.</para>
/// <para>Places it could be written, and how each is closed:</para>
/// <list type="bullet">
/// <item><description>ABP audit rows (<c>AbpAuditLogs.Url</c>): the action carries <c>[DisableAuditing]</c> and the
/// whole prefix is added to <see cref="AbpAspNetCoreAuditingOptions.IgnoredUrls"/>, which also covers the
/// "always log on exception" path that an attribute does not.</description></item>
/// <item><description>Serilog request logging and the MVC "Route matched" line: <see cref="Enricher"/> rewrites
/// every string property that holds the path or the route values.</description></item>
/// <item><description>The PHI access log: the row is written when the ticket is ISSUED, and holds ids only.</description></item>
/// <item><description>nginx access log: a redacting map in the proxy template (<c>$portal_log_uri</c>).</description></item>
/// </list>
/// </remarks>
public static class DownloadTicketHosting
{
    /// <summary>The anonymous redeem route's prefix, with the trailing slash.</summary>
    public const string PathPrefix = "/api/app/document-download/";

    /// <summary>What replaces the ticket wherever it would have been written.</summary>
    public const string Redacted = "REDACTED";

    // Case-insensitive because ASP.NET Core routing is.
    private static readonly Regex PathPattern = new(
        "(/api/app/document-download/)[^/?#\\s\"'}]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    // MVC's "Route matched with {action = ..., ticket = "xyz"}" renders the route values.
    private static readonly Regex RouteValuePattern = new(
        "(ticket\\s*=\\s*\\\\?\")[^\"\\\\]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    /// <summary>Applies the audit exclusion. Called once from the host module.</summary>
    public static void ExcludeFromAuditing(AbpAspNetCoreAuditingOptions options)
    {
        if (!options.IgnoredUrls.Contains(PathPrefix))
        {
            options.IgnoredUrls.Add(PathPrefix);
        }
    }

    /// <summary>Returns <paramref name="value"/> with any ticket in a download path or route value replaced.</summary>
    public static string Redact(string value)
    {
        var redacted = PathPattern.Replace(value, "$1" + Redacted);
        return RouteValuePattern.Replace(redacted, "$1" + Redacted);
    }

    /// <summary>Rewrites string properties that carry the request path or the route values.</summary>
    public sealed class RedactionEnricher : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            // Collected first: AddOrUpdateProperty changes the dictionary being walked.
            var rewrites = new List<LogEventProperty>();
            foreach (var property in logEvent.Properties)
            {
                if (property.Value is ScalarValue { Value: string text })
                {
                    var redacted = Redact(text);
                    if (!string.Equals(redacted, text, StringComparison.Ordinal))
                    {
                        rewrites.Add(propertyFactory.CreateProperty(property.Key, redacted));
                    }
                }
            }

            foreach (var rewrite in rewrites)
            {
                logEvent.AddOrUpdateProperty(rewrite);
            }
        }
    }
}
