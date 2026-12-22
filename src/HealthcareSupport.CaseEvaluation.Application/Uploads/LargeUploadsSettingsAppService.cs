using System;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Reads and writes the per-office <c>Uploads.LargeFilesEnabled</c> switch from the host surface (release 2,
/// large uploads). Built exactly like <c>CaseTrackerPushSettingsAppService</c>.
///
/// <para><b>Who.</b> Reading needs the Host-only <see cref="CaseEvaluationPermissions.Uploads.Default"/> (host
/// Supervisors see the state); changing it needs <see cref="CaseEvaluationPermissions.Uploads.ManageLargeFiles"/>,
/// held by the System owner and IT Admin only. Every method also refuses a caller inside an office, so the
/// refusal holds even if a permission's side is ever widened.</para>
///
/// <para><b>Where it is stored.</b> One row per office in the HOST settings table, <c>ProviderName T</c>, key = the
/// office id, written with <c>SetForCurrentTenantAsync</c> after entering the office's scope. Nothing here ever writes
/// a global or host-level value, so there is no "on for everyone". ABP deletes the row when the value equals the
/// default, so an office that was switched off has no row, which reads as off.</para>
///
/// <para><b>Audit.</b> A WARN log line (ids only) and, because this is a non-GET request, ABP's own audit-log row
/// for the call (who, when, which office id in the URL). The per-appointment Change log and the PHI access log are
/// about patient data and do not fit a setting, so nothing was added to them.</para>
/// </summary>
// Not auto-exposed: the hand-written LargeUploadsController is the only HTTP surface.
[RemoteService(IsEnabled = false)]
[Authorize]
public class LargeUploadsSettingsAppService : CaseEvaluationAppService, ILargeUploadsSettingsAppService
{
    private readonly ITenantStore _tenantStore;
    private readonly ICurrentTenant _currentTenant;
    private readonly ISettingManager _settingManager;
    private readonly ILogger<LargeUploadsSettingsAppService> _logger;

    public LargeUploadsSettingsAppService(
        ITenantStore tenantStore,
        ICurrentTenant currentTenant,
        ISettingManager settingManager,
        ILogger<LargeUploadsSettingsAppService> logger)
    {
        _tenantStore = tenantStore;
        _currentTenant = currentTenant;
        _settingManager = settingManager;
        _logger = logger;
    }

    [Authorize(CaseEvaluationPermissions.Uploads.Default)]
    public virtual async Task<LargeUploadsStateDto> GetAsync(Guid officeId)
    {
        EnsureHostCaller();
        await EnsureOfficeExistsAsync(officeId);

        using (_currentTenant.Change(officeId))
        {
            return await ReadStateAsync(officeId);
        }
    }

    [Authorize(CaseEvaluationPermissions.Uploads.ManageLargeFiles)]
    public virtual async Task<LargeUploadsStateDto> SetAsync(Guid officeId, bool enabled, int maxMegabytes)
    {
        EnsureHostCaller();
        if (maxMegabytes < UploadSessionConsts.MinOfficeMegabytes || maxMegabytes > UploadSessionConsts.MaxOfficeMegabytes)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsMaxMegabytesInvalid);
        }

        await EnsureOfficeExistsAsync(officeId);

        using (_currentTenant.Change(officeId))
        {
            // The caller has entered the office's scope: the setting store follows the current tenant, so the
            // row lands where the upload service reads it when it enters the same scope. Writing with
            // SetForTenantAsync from host scope risks a row the readers never see.
            await _settingManager.SetForCurrentTenantAsync(
                CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled,
                enabled ? "true" : "false");
            await _settingManager.SetForCurrentTenantAsync(
                CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes,
                maxMegabytes.ToString(System.Globalization.CultureInfo.InvariantCulture));

            _logger.LogWarning(
                "LargeUploadsSettingsAppService: office {OfficeId} large uploads {State}, largest file {MaxMegabytes} MB, by user {UserId}.",
                officeId, enabled ? "ON" : "OFF", maxMegabytes, CurrentUser.Id);

            return await ReadStateAsync(officeId);
        }
    }

    /// <summary>Absent or unparseable reads as off: sending large files is opt-in, so anything ambiguous means no.</summary>
    private async Task<LargeUploadsStateDto> ReadStateAsync(Guid officeId)
    {
        var raw = await _settingManager.GetOrNullForCurrentTenantAsync(CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled);
        return new LargeUploadsStateDto
        {
            OfficeId = officeId,
            Enabled = bool.TryParse(raw, out var parsed) && parsed,
            MaxMegabytes = UploadSessionConsts.ParseOfficeMegabytes(
                await _settingManager.GetOrNullForCurrentTenantAsync(CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes)),
        };
    }

    /// <summary>Refuses an id that names no office, before any office scope is entered.</summary>
    private async Task EnsureOfficeExistsAsync(Guid officeId)
    {
        if (await _tenantStore.FindAsync(officeId) == null)
        {
            throw new EntityNotFoundException(typeof(TenantConfiguration), officeId);
        }
    }

    private void EnsureHostCaller()
    {
        if (_currentTenant.IsAvailable)
        {
            throw new AbpAuthorizationException("Large uploads are managed from the host, not from inside an office.");
        }
    }
}
