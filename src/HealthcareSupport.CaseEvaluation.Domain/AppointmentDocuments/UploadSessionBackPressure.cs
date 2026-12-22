using System;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.Options;
using Volo.Abp;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Domain.Services;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The limits that make a rush of large uploads WAIT instead of filling the disk (release 2, large uploads):
/// open sessions per user, per emailed link, per address and per office, the staged-bytes quota, and the
/// free-space floor of the staging drive. Over any of them a new session is refused with a code that maps to
/// 429 + Retry-After; the SPA then shows "waiting for a free slot" and asks again by itself.
/// </summary>
/// <remarks>
/// <para>"Open" means Open AND not past its time: a session that has gone idle but has not been swept yet does
/// not count, so a user is never blocked by their own abandoned upload.</para>
/// <para>The quota is a RESERVATION: the sum of the DECLARED sizes of open sessions across every office (the
/// staging drive is shared), not the bytes that happened to have arrived.</para>
/// </remarks>
public class UploadSessionBackPressure : DomainService
{
    private readonly IRepository<AppointmentDocumentUploadSession, Guid> _sessions;
    private readonly ITenantWorkRunner _tenantWorkRunner;
    private readonly IStagingDiskProbe _diskProbe;
    private readonly IOptions<UploadStagingOptions> _options;

    public UploadSessionBackPressure(
        IRepository<AppointmentDocumentUploadSession, Guid> sessions,
        ITenantWorkRunner tenantWorkRunner,
        IStagingDiskProbe diskProbe,
        IOptions<UploadStagingOptions> options)
    {
        _sessions = sessions;
        _tenantWorkRunner = tenantWorkRunner;
        _diskProbe = diskProbe;
        _options = options;
    }

    /// <summary>The checks for a signed-in uploader's new session, in the current office.</summary>
    public virtual async Task EnsureRoomForUserAsync(Guid userId, long declaredSize)
    {
        var now = Clock.Now;
        var open = await OpenSessionsAsync(now);

        var forUser = await _sessions.AsyncExecuter.CountAsync(open.Where(s => s.CreatedByUserId == userId));
        if (forUser >= UploadSessionConsts.MaxOpenSessionsPerUser)
        {
            throw Busy(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser);
        }

        await EnsureOfficeQuotaAndDiskAsync(open, declaredSize);
    }

    /// <summary>The checks for an emailed-link session: one open per link, two per address, then the shared limits.</summary>
    public virtual async Task EnsureRoomForLinkAsync(Guid documentId, string? clientIp, long declaredSize)
    {
        var now = Clock.Now;
        var open = await OpenSessionsAsync(now);

        var forLink = await _sessions.AsyncExecuter.CountAsync(open.Where(s => s.IsAnonymous && s.TargetDocumentId == documentId));
        if (forLink >= UploadSessionConsts.MaxOpenSessionsPerCode)
        {
            throw Busy(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForLink);
        }

        if (!string.IsNullOrEmpty(clientIp))
        {
            var forAddress = await _sessions.AsyncExecuter.CountAsync(open.Where(s => s.IsAnonymous && s.ClientIp == clientIp));
            if (forAddress >= UploadSessionConsts.MaxOpenSessionsPerIp)
            {
                throw Busy(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForAddress);
            }
        }

        await EnsureOfficeQuotaAndDiskAsync(open, declaredSize);
    }

    private async Task EnsureOfficeQuotaAndDiskAsync(IQueryable<AppointmentDocumentUploadSession> open, long declaredSize)
    {
        var inOffice = await _sessions.AsyncExecuter.CountAsync(open);
        if (inOffice >= UploadSessionConsts.MaxOpenSessionsPerOffice)
        {
            throw Busy(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForOffice);
        }

        // Every office shares the one staging drive, so the reservation is summed over all of them.
        var perOffice = await _tenantWorkRunner.AggregateAcrossOfficesAsync(async _ =>
        {
            var inThatOffice = await OpenSessionsAsync(Clock.Now);
            return await _sessions.AsyncExecuter.SumAsync(inThatOffice, s => (long?)s.DeclaredSize) ?? 0L;
        });
        if (perOffice.Sum() + declaredSize > _options.Value.StagedQuotaBytes)
        {
            throw Busy(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached);
        }

        if (_diskProbe.FreeSpacePercent() < _options.Value.MinFreeSpacePercent)
        {
            throw Busy(CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow);
        }
    }

    private async Task<IQueryable<AppointmentDocumentUploadSession>> OpenSessionsAsync(DateTime now)
    {
        var idleBefore = now - UploadSessionConsts.IdleExpiry;
        var queryable = await _sessions.GetQueryableAsync();
        return queryable.Where(s => s.Status == UploadSessionStatus.Open
                                    && s.ExpiresAt > now
                                    && s.LastActivityAt > idleBefore);
    }

    private static BusinessException Busy(string code) =>
        new BusinessException(code).WithData("RetryAfterSeconds", UploadSessionConsts.RetryAfterSeconds);
}
