using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;
using Volo.Abp.SettingManagement;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Unit coverage for <see cref="LargeUploadsSettingsAppService"/>, the per-office large-uploads switch and size
/// limit (release 2). Built like <c>CaseTrackerPushSettingsAppServiceTests</c>: the setting manager is a recorder, so
/// "written for THIS office only, with the tenant provider, never the global one" is a fact about the calls made.
/// Synthetic data only.
/// </summary>
public class LargeUploadsSettingsAppServiceTests
{
    private static readonly Guid OfficeA = new("aaaaaaaa-0000-0000-0000-0000000000a1");
    private static readonly Guid OfficeB = new("bbbbbbbb-0000-0000-0000-0000000000b1");

    private sealed record Write(string Name, string? Value, string Provider, Guid? Scope);

    private sealed class Rig
    {
        public List<Write> Writes { get; } = new();

        /// <summary>The stored value per (office, setting), as the tenant provider would hold it.</summary>
        public Dictionary<(Guid Office, string Name), string?> Stored { get; } = new();

        private Guid? _scope;
        public Guid? Scope => _scope;

        public LargeUploadsSettingsAppService Build()
        {
            var currentTenant = Substitute.For<ICurrentTenant>();
            currentTenant.Change(Arg.Any<Guid?>(), Arg.Any<string?>()).Returns(ci =>
            {
                _scope = ci.ArgAt<Guid?>(0);
                return Substitute.For<IDisposable>();
            });

            var settings = Substitute.For<ISettingManager>();
            settings.GetOrNullAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>())
                .Returns(ci => _scope.HasValue && Stored.TryGetValue((_scope.Value, ci.ArgAt<string>(0)), out var raw) ? raw : null);
            settings.SetAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>())
                .Returns(ci =>
                {
                    Writes.Add(new Write(ci.ArgAt<string>(0), ci.ArgAt<string?>(1), ci.ArgAt<string>(2), _scope));
                    if (_scope.HasValue)
                    {
                        Stored[(_scope.Value, ci.ArgAt<string>(0))] = ci.ArgAt<string?>(1);
                    }
                    return Task.CompletedTask;
                });

            var tenantStore = Substitute.For<ITenantStore>();
            tenantStore.FindAsync(OfficeA).Returns(new TenantConfiguration(OfficeA, "TEST-Office A"));
            tenantStore.FindAsync(OfficeB).Returns(new TenantConfiguration(OfficeB, "TEST-Office B"));

            return new LargeUploadsSettingsAppService(
                tenantStore, currentTenant, settings, NullLogger<LargeUploadsSettingsAppService>.Instance)
            {
                LazyServiceProvider = Substitute.For<IAbpLazyServiceProvider>(),
            };
        }
    }

    [Fact]
    public void The_switch_defaults_to_off_and_the_size_to_256_in_the_setting_definitions()
    {
        var context = new Volo.Abp.Settings.SettingDefinitionContext(new Dictionary<string, Volo.Abp.Settings.SettingDefinition>());
        new CaseEvaluationSettingDefinitionProvider(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build())
            .Define(context);

        var enabled = context.GetOrNull(CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled).ShouldNotBeNull();
        enabled.DefaultValue.ShouldBe("false");
        enabled.IsVisibleToClients.ShouldBeTrue();
        enabled.IsInherited.ShouldBeTrue();

        var size = context.GetOrNull(CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes).ShouldNotBeNull();
        size.DefaultValue.ShouldBe("256");
        size.IsVisibleToClients.ShouldBeTrue();
        size.IsInherited.ShouldBeTrue();
    }

    [Fact]
    public async Task An_office_with_nothing_stored_falls_back_to_the_maximum_512()
    {
        var state = await new Rig().Build().GetAsync(OfficeA);

        state.Enabled.ShouldBeFalse();
        state.MaxMegabytes.ShouldBe(512);
        state.OfficeId.ShouldBe(OfficeA);
    }

    [Fact]
    public async Task Turning_one_office_on_with_a_250_MB_limit_leaves_the_other_off_at_the_512_fallback()
    {
        var rig = new Rig();
        var service = rig.Build();

        var a = await service.SetAsync(OfficeA, true, 250);

        a.Enabled.ShouldBeTrue();
        a.MaxMegabytes.ShouldBe(250);
        var b = await service.GetAsync(OfficeB);
        b.Enabled.ShouldBeFalse();
        b.MaxMegabytes.ShouldBe(512);
    }

    [Fact]
    public async Task Both_values_are_written_inside_the_offices_scope_with_the_tenant_provider_only()
    {
        var rig = new Rig();

        await rig.Build().SetAsync(OfficeA, true, 250);

        rig.Writes.Select(w => w.Name).ShouldBe(new[]
        {
            CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled,
            CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes,
        });
        rig.Writes.ShouldAllBe(w => w.Provider == "T", "never the global (G) or default provider: no 'on for everyone'");
        rig.Writes.ShouldAllBe(w => w.Scope == OfficeA, "written inside the office's own scope, not the host's");
        rig.Writes.Single(w => w.Name == CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled).Value.ShouldBe("true");
        rig.Writes.Single(w => w.Name == CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes).Value.ShouldBe("250");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(513)]
    [InlineData(int.MaxValue)]
    public async Task A_size_outside_11_to_512_is_refused_with_its_code_and_nothing_is_written(int megabytes)
    {
        var rig = new Rig();

        var ex = await Should.ThrowAsync<BusinessException>(() => rig.Build().SetAsync(OfficeA, true, megabytes));

        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.UploadsMaxMegabytesInvalid);
        rig.Writes.ShouldBeEmpty();
        rig.Scope.ShouldBeNull("refused before any office scope is entered");
    }

    [Theory]
    [InlineData(11)]
    [InlineData(512)]
    public async Task The_edges_11_and_512_are_accepted(int megabytes)
    {
        (await new Rig().Build().SetAsync(OfficeA, true, megabytes)).MaxMegabytes.ShouldBe(megabytes);
    }

    [Theory]
    [InlineData("TEST-garbage")]
    [InlineData("5")]
    [InlineData("99999")]
    [InlineData(null)]
    public async Task A_garbage_stored_size_falls_back_to_the_maximum_512(string? stored)
    {
        var rig = new Rig();
        rig.Stored[(OfficeA, CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes)] = stored;

        (await rig.Build().GetAsync(OfficeA)).MaxMegabytes.ShouldBe(512);
    }

    [Theory]
    [InlineData("TEST-yes")]
    [InlineData("false")]
    [InlineData(null)]
    public async Task Only_a_stored_true_reads_as_on(string? stored)
    {
        var rig = new Rig();
        rig.Stored[(OfficeA, CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled)] = stored;

        (await rig.Build().GetAsync(OfficeA)).Enabled.ShouldBeFalse();
    }

    [Fact]
    public async Task An_unknown_office_is_refused_before_any_scope_is_entered()
    {
        var rig = new Rig();

        await Should.ThrowAsync<EntityNotFoundException>(() => rig.Build().SetAsync(Guid.NewGuid(), true, 250));

        rig.Scope.ShouldBeNull();
        rig.Writes.ShouldBeEmpty();
    }
}
