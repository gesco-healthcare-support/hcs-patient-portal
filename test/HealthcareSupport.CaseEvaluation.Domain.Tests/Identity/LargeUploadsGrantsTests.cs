using System.Linq;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Identity;

/// <summary>
/// Who holds the large-uploads permissions by the role seed (release 2): IT Admin may see and change the per-office
/// switch; the host Staff Supervisor may only SEE it; no other seeded role holds either.
/// </summary>
public class LargeUploadsGrantsTests
{
    private const string See = "CaseEvaluation.Uploads";
    private const string Manage = "CaseEvaluation.Uploads.ManageLargeFiles";

    [Fact]
    public void IT_Admin_may_see_and_manage_large_uploads()
    {
        var grants = InternalUserRoleDataSeedContributor.ItAdminGrants().ToList();

        grants.ShouldContain(See);
        grants.ShouldContain(Manage);
    }

    [Fact]
    public void The_host_Staff_Supervisor_sees_the_state_but_cannot_manage_it()
    {
        var grants = InternalUserRoleDataSeedContributor.StaffSupervisorHostGrants().ToList();

        grants.ShouldContain(See);
        grants.ShouldNotContain(Manage);
    }

    [Fact]
    public void Neither_the_intake_roles_nor_the_office_supervisor_hold_any_large_uploads_permission()
    {
        foreach (var grants in new[]
        {
            InternalUserRoleDataSeedContributor.IntakeOperatorHostGrants().ToList(),
            InternalUserRoleDataSeedContributor.IntakeStaffGrants().ToList(),
            InternalUserRoleDataSeedContributor.StaffSupervisorTenantGrants().ToList(),
        })
        {
            grants.ShouldNotContain(See);
            grants.ShouldNotContain(Manage);
        }
    }
}
