using System;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.MultiTenancy;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.Settings;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Security.Claims;
using Volo.Abp.SettingManagement;
using Volo.Saas.Tenants;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.EntityFrameworkCore.RealAuthorization;

/// <summary>
/// The per-office large-uploads switch under REAL permissions (release 2): only a host operator holding
/// <c>Uploads.ManageLargeFiles</c> (the System owner / IT Admin shape) may change it. An office admin, even one
/// carrying old rows for these permissions, and a host Staff Supervisor (who may only SEE it) are refused, and
/// what an admitted call stores is read back from the real host settings table: a tenant row for that office
/// and no global row.
/// </summary>
[Collection(RealAuthorizationCollection.Name)]
public class LargeUploadsRealAuthorizationTests : CaseEvaluationRealAuthorizationTestBase
{
    private const string OfficeAdminRoleName = "F2-uploads-office-admin";
    private const string SupervisorRoleName = "F2-uploads-host-supervisor";
    private const string ManagerRoleName = "F2-uploads-host-manager";
    private const string SecondOfficeName = "f2-cleanup-uploads-office-b";

    private static readonly SemaphoreSlim FixtureLock = new(1, 1);
    private static bool _fixtureReady;
    private static Guid _secondOfficeId;

    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly ICurrentTenant _currentTenant;

    public LargeUploadsRealAuthorizationTests()
    {
        _principalAccessor = GetRequiredService<ICurrentPrincipalAccessor>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_office_admin_is_refused_on_get_and_set_even_holding_old_rows_for_the_permissions(bool set)
    {
        // The caller sits in the shared office and names the OTHER office, which no test ever switches on.
        var (officeId, otherId) = await EnsureFixtureAsync();

        await WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(officeId))
            using (WithCurrentUser.Run(_principalAccessor, Guid.NewGuid(), OfficeAdminRoleName))
            {
                var service = ServiceProvider.GetRequiredService<ILargeUploadsSettingsAppService>();
                await Should.ThrowAsync<AbpAuthorizationException>(
                    () => set ? service.SetAsync(otherId, true, 250) : service.GetAsync(otherId));
            }
        }, requiresNew: true);

        (await ReadRowAsync(otherId, CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled, "T")).ShouldBeNull();
    }

    [Fact]
    public async Task A_host_supervisor_who_may_only_see_the_state_can_read_but_not_change_it()
    {
        var (_, otherId) = await EnsureFixtureAsync();

        var state = await RunAsHostAsync(SupervisorRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().GetAsync(otherId));
        state.Enabled.ShouldBeFalse();
        state.MaxMegabytes.ShouldBe(2048);

        await Should.ThrowAsync<AbpAuthorizationException>(() => RunAsHostAsync(
            SupervisorRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().SetAsync(otherId, true, 250)));
        (await ReadRowAsync(otherId, CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled, "T")).ShouldBeNull();
    }

    [Fact]
    public async Task A_host_operator_with_manage_stores_a_tenant_row_for_that_office_only_and_never_a_global_row()
    {
        var (officeId, otherId) = await EnsureFixtureAsync();

        var set = await RunAsHostAsync(ManagerRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().SetAsync(officeId, true, 250));

        set.Enabled.ShouldBeTrue();
        set.MaxMegabytes.ShouldBe(250);
        foreach (var name in new[]
        {
            CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled,
            CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes,
        })
        {
            var tenantRow = (await ReadRowAsync(officeId, name, "T")).ShouldNotBeNull($"a T row for {name} in the host settings table");
            tenantRow.ProviderKey.ShouldBe(officeId.ToString());
            (await ReadRowAsync(null, name, "G")).ShouldBeNull($"no global row for {name}: no 'on for everyone'");
            (await ReadRowAsync(otherId, name, "T")).ShouldBeNull("the other office has no row");
        }

        var other = await RunAsHostAsync(SupervisorRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().GetAsync(otherId));
        other.Enabled.ShouldBeFalse("turning one office on leaves another off");
        other.MaxMegabytes.ShouldBe(2048);

        var read = await RunAsHostAsync(SupervisorRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().GetAsync(officeId));
        read.Enabled.ShouldBeTrue();
        read.MaxMegabytes.ShouldBe(250);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(2049)]
    public async Task An_out_of_range_size_is_refused_with_its_code_and_stores_nothing(int megabytes)
    {
        var (officeId, otherId) = await EnsureFixtureAsync();

        var ex = await Should.ThrowAsync<BusinessException>(() => RunAsHostAsync(
            ManagerRoleName, sp => sp.GetRequiredService<ILargeUploadsSettingsAppService>().SetAsync(otherId, true, megabytes)));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsMaxMegabytesInvalid);
        (await ReadRowAsync(otherId, CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes, "T")).ShouldBeNull();
        officeId.ShouldNotBe(otherId);
    }

    // ------------------------------------------------------------------------

    private Task<T> RunAsHostAsync<T>(string roleName, Func<IServiceProvider, Task<T>> call) =>
        WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(null))
            using (WithCurrentUser.Run(_principalAccessor, Guid.NewGuid(), roleName))
            {
                return await call(ServiceProvider);
            }
        }, requiresNew: true);

    /// <summary>The raw row in the host settings table, as the store keeps it.</summary>
    private Task<Setting> ReadRowAsync(Guid? officeId, string name, string providerName) =>
        WithUnitOfWorkAsync(async () =>
        {
            using (_currentTenant.Change(null))
            {
                return await GetRequiredService<ISettingRepository>().FindAsync(name, providerName, officeId?.ToString());
            }
        }, requiresNew: true);

    private async Task<(Guid OfficeId, Guid OtherOfficeId)> EnsureFixtureAsync()
    {
        var fixture = await GetFixtureAsync();
        var officeId = fixture.Office.OfficeId;
        if (_fixtureReady)
        {
            return (officeId, _secondOfficeId);
        }

        await FixtureLock.WaitAsync();
        try
        {
            if (_fixtureReady)
            {
                return (officeId, _secondOfficeId);
            }

            var tenantManager = GetRequiredService<ITenantManager>();
            var tenantRepository = GetRequiredService<IRepository<Tenant, Guid>>();
            var roleManager = GetRequiredService<IdentityRoleManager>();
            var grants = GetRequiredService<IPermissionGrantRepository>();

            await WithUnitOfWorkAsync(async () =>
            {
                using (_currentTenant.Change(null))
                {
                    var second = await tenantManager.CreateAsync(SecondOfficeName);
                    second.SetDefaultConnectionString(TenantNaming.BuildStoredConnectionString(TenantNaming.DeriveSlug(SecondOfficeName)));
                    await tenantRepository.InsertAsync(second, autoSave: true);
                    _secondOfficeId = second.Id;

                    await roleManager.CreateAsync(new IdentityRole(Guid.NewGuid(), SupervisorRoleName, tenantId: null));
                    await Grant(grants, CaseEvaluationPermissions.Uploads.Default, SupervisorRoleName, null);

                    await roleManager.CreateAsync(new IdentityRole(Guid.NewGuid(), ManagerRoleName, tenantId: null));
                    await Grant(grants, CaseEvaluationPermissions.Uploads.Default, ManagerRoleName, null);
                    await Grant(grants, CaseEvaluationPermissions.Uploads.ManageLargeFiles, ManagerRoleName, null);
                }

                using (_currentTenant.Change(officeId))
                {
                    await roleManager.CreateAsync(new IdentityRole(Guid.NewGuid(), OfficeAdminRoleName, officeId));
                    await Grant(grants, CaseEvaluationPermissions.Uploads.Default, OfficeAdminRoleName, officeId);
                    await Grant(grants, CaseEvaluationPermissions.Uploads.ManageLargeFiles, OfficeAdminRoleName, officeId);
                }
            }, requiresNew: true);

            _fixtureReady = true;
            return (officeId, _secondOfficeId);
        }
        finally
        {
            FixtureLock.Release();
        }
    }

    private static Task<PermissionGrant> Grant(IPermissionGrantRepository grants, string permission, string roleName, Guid? tenantId) =>
        grants.InsertAsync(new PermissionGrant(Guid.NewGuid(), permission, "R", roleName, tenantId), autoSave: true);
}
