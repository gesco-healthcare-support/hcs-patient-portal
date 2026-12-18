using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Distributed;
using Volo.Abp.Caching;
using Volo.Abp.DependencyInjection;
using Volo.Abp.DistributedLocking;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Timing;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// What is stored behind a download ticket. The ticket itself is never stored: the cache key is the
/// SHA-256 of it.
/// </summary>
/// <remarks>
/// <see cref="IgnoreMultiTenancyAttribute"/>: ABP would otherwise prefix the key with the current office,
/// which would make "another office's host cannot redeem it" true by an accident of key naming. The office
/// is compared explicitly against <see cref="TenantId"/> instead, so the rule is visible and testable.
/// </remarks>
[CacheName("DownloadTicket")]
[IgnoreMultiTenancy]
public class DownloadTicketCacheItem
{
    public Guid UserId { get; set; }

    public Guid? TenantId { get; set; }

    public Guid DocumentId { get; set; }

    public Guid AppointmentId { get; set; }

    public DateTime IssuedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }
}

/// <summary>
/// Issues and consumes one-time download tickets (PR-3).
/// </summary>
/// <remarks>
/// <para><b>A ticket is a 60 second bearer token.</b> The redeem route is anonymous, because a browser link
/// carries no credentials, so a ticket cannot be bound to the user who asked for it and no code here
/// claims to. What protects it: 32 random bytes (base64url, 43 characters), single use, 60 seconds, the
/// document and the office stored with it, a per-address limiter, and no logging of it. The issuing user's
/// id is stored so the redeem can refuse when that user has since been switched off or deleted.</para>
/// <para><b>An over-record is accepted.</b> The PHI access row is written when the ticket is ISSUED, never at
/// redeem, so a ticket that is issued and never redeemed leaves a row for a download that did not happen.
/// That is consistent with <c>PhiAccessRecorder</c>'s rule: an extra row is acceptable, a missing one is not.
/// It also keeps the ticket out of the access log.</para>
/// <para><b>Single use</b> is a get-then-remove under a distributed lock on the hashed key with zero wait.
/// A second redeem, concurrent or later, gets nothing: it either fails to take the lock or finds the entry
/// gone. ABP's cache has no atomic get-and-delete, so the lock is the primitive (Redis in production).</para>
/// </remarks>
public class DownloadTicketService : ITransientDependency
{
    /// <summary>Absolute lifetime of a ticket.</summary>
    public const int LifetimeSeconds = 60;

    private const int TicketBytes = 32;

    // 32 bytes -> 43 base64url characters without padding. Anything else is refused before any lookup.
    private static readonly Regex TicketShape = new(
        "^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private readonly IDistributedCache<DownloadTicketCacheItem> _cache;
    private readonly IAbpDistributedLock _distributedLock;
    private readonly IClock _clock;

    public DownloadTicketService(
        IDistributedCache<DownloadTicketCacheItem> cache,
        IAbpDistributedLock distributedLock,
        IClock clock)
    {
        _cache = cache;
        _distributedLock = distributedLock;
        _clock = clock;
    }

    /// <summary>The cache key for a ticket: its SHA-256, so the raw ticket is never a key.</summary>
    public static string KeyFor(string ticket)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
    }

    public virtual async Task<string> IssueAsync(Guid userId, Guid? tenantId, Guid documentId, Guid appointmentId)
    {
        var ticket = Base64Url(RandomNumberGenerator.GetBytes(TicketBytes));
        var now = _clock.Now.ToUniversalTime();
        await _cache.SetAsync(
            KeyFor(ticket),
            new DownloadTicketCacheItem
            {
                UserId = userId,
                TenantId = tenantId,
                DocumentId = documentId,
                AppointmentId = appointmentId,
                IssuedAtUtc = now,
                ExpiresAtUtc = now.AddSeconds(LifetimeSeconds),
            },
            new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(LifetimeSeconds),
            },
            // Errors are NOT hidden: ABP's default swallows a cache failure, which at issue would hand back a
            // ticket that was never stored, and at redeem would read as "unknown ticket" with no log.
            hideErrors: false);
        return ticket;
    }

    /// <summary>
    /// Consumes the ticket. Returns what was stored, or null when the ticket is malformed, unknown, already
    /// used, expired, or being redeemed by someone else right now.
    /// </summary>
    public virtual async Task<DownloadTicketCacheItem?> RedeemAsync(string? ticket)
    {
        if (ticket is null || !TicketShape.IsMatch(ticket))
        {
            return null;
        }

        var key = KeyFor(ticket);
        await using var handle = await _distributedLock.TryAcquireAsync("download-ticket:" + key, TimeSpan.Zero);
        if (handle is null)
        {
            return null;
        }

        var item = await _cache.GetAsync(key, hideErrors: false);
        if (item is null)
        {
            return null;
        }

        await _cache.RemoveAsync(key, hideErrors: false);
        return item.ExpiresAtUtc < _clock.Now.ToUniversalTime() ? null : item;
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
