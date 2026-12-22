using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Kernel;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Product.Api;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

/// <summary>Loader release-authority candidate admission with a valid unsandboxed grant, force-guest
/// precedence and daemon generation reload behavior for typed grant/revoke operations.</summary>
public sealed class ModuleUnsandboxedHostTests
{
    private static readonly string[] EnvironmentVariables =
    [
        "RL_MODULES",
        "RL_RELEASE_INVENTORY",
        "RL_RELEASE_ROOT",
        "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
        "RL_MODULE_TRUST_MODE",
        "RL_MODULE_PLACEMENT",
        "RL_MODULE_TRUST_KEY",
        "RL_MODULE_REVOCATIONS",
        "RL_MODULE_ENROLLMENT",
        "RL_REVOCATION_TRUST_KEY",
        "RL_ENROLLMENT_TRUST_KEY",
        "RL_UPDATE_TRUST_KEY",
        "RL_UPDATE_PREVIOUS_TRUST_KEY",
        "RL_OFFICIAL_ADDONS_CHANNEL",
        "RL_OFFICIAL_ADDONS_INVENTORY",
        "RL_OFFICIAL_ADDONS_URL",
        "RL_REGISTRY_TRUST_KEY",
    ];

    [Fact]
    public async Task Loader_admits_third_party_module_with_grant_override_and_revocation_restores_guest()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.CreatePackage("dummy-official", "1.0.0")], installIntoStore: false);
            var releaseRoot = Path.Combine(fixture.Work, "release-root");
            Directory.CreateDirectory(releaseRoot);
            CopyDirectory(
                fixture.CreatePackage("release-member", "1.0.0"),
                Path.Combine(releaseRoot, "release-member"));
            var inventory = ModuleReleaseInventory.Generate(
                releaseRoot,
                "grant-release-test",
                OfficialAddonHost.Rid);
            var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
            inventory.Write(inventoryPath);
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                withGrants: true,
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "fixture");
            CopyDirectory(thirdParty, target);
            fixture.SetEnvironment();
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);

            using var runtime = await CreateRuntimeAsync(fixture);
            runtime.ReleaseAuthority.Should().NotBeNull(runtime.ReleaseInventoryError);
            var services = Services(runtime);
            var dispatcher = new RecordingDispatcher();

            using (var beforeGrant = Load(runtime, services, dispatcher, ModulePlacementPolicy.OfficialGuest))
            {
                beforeGrant.Errors.Should().BeEmpty(string.Join("; ", beforeGrant.Errors));
                beforeGrant.Modules.Should().ContainSingle(
                    candidate => candidate.Module.Id == "fixture")
                    .Which.Module.Should().BeOfType<GuestModuleShim>();
            }

            var management = new ModuleManagementOperations(
                runtime.ModuleDeployment,
                services,
                runtime.StartupRevocations);
            var planned = (await management.BuildUnsandboxedPlanCoreAsync(
                "fixture", false, CancellationToken.None)).Plan;
            planned.CanApply.Should().BeTrue(planned.RefusalMessage);
            planned.Role.Should().Be("publisher-registry");
            planned.Policy.Should().Be("official-guest");
            var applied = await management.ApplyUnsandboxedGrantAsync(
                planned, "test", CancellationToken.None);
            applied.Succeeded.Should().BeTrue(applied.ErrorMessage);
            applied.GrantId.Should().NotBeNullOrWhiteSpace();

            using (var admitted = Load(runtime, services, dispatcher, ModulePlacementPolicy.OfficialGuest))
            {
                admitted.Errors.Should().BeEmpty(string.Join("; ", admitted.Errors));
                var module = admitted.Modules.Should()
                    .ContainSingle(candidate => candidate.Module.Id == "fixture").Subject;
                module.Module.GetType().Name.Should().Be("InstallFixtureModule");
                module.Module.Should().NotBeOfType<GuestModuleShim>();
            }

            // Under force-guest the grant is ignored and the signed package stays in the guest.
            using (var forced = Load(runtime, services, dispatcher, ModulePlacementPolicy.ForceGuest))
            {
                forced.Errors.Should().BeEmpty(string.Join("; ", forced.Errors));
                forced.Modules.Should().ContainSingle(
                    candidate => candidate.Module.Id == "fixture")
                    .Which.Module.Should().BeOfType<GuestModuleShim>();
            }

            // Revocation leaves a durable tombstone and the package returns to guest placement.
            var revokePlan = (await management.BuildUnsandboxedPlanCoreAsync(
                "fixture", true, CancellationToken.None)).Plan;
            revokePlan.CanApply.Should().BeTrue(revokePlan.RefusalMessage);
            var revoked = await management.ApplyUnsandboxedRevokeAsync(
                revokePlan, "test", CancellationToken.None);
            revoked.Succeeded.Should().BeTrue(revoked.ErrorMessage);

            using (var afterRevoke = Load(runtime, services, dispatcher, ModulePlacementPolicy.OfficialGuest))
            {
                afterRevoke.Errors.Should().BeEmpty(string.Join("; ", afterRevoke.Errors));
                afterRevoke.Modules.Should().ContainSingle(
                    candidate => candidate.Module.Id == "fixture")
                    .Which.Module.Should().BeOfType<GuestModuleShim>();
            }
            var stored = await runtime.ModuleUnsandboxedGrants.ReadAsync(planned.ProfileScope);
            stored.Record!.Grants!.Should().ContainSingle()
                .Which.State.Should().Be("revoked");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Daemon_generation_applies_force_guest_and_in_process_policy_reloads()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.CreatePackage("dummy-official", "1.0.0")], installIntoStore: false);
            var releaseRoot = Path.Combine(fixture.Work, "release-root");
            Directory.CreateDirectory(releaseRoot);
            CopyDirectory(
                fixture.CreatePackage("release-member", "1.0.0"),
                Path.Combine(releaseRoot, "release-member"));
            var inventory = ModuleReleaseInventory.Generate(
                releaseRoot,
                "placement-daemon-release",
                OfficialAddonHost.Rid);
            var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
            inventory.Write(inventoryPath);
            var profileRoot = fixture.Paths.ProfileRoot!;
            var paths = ProductPaths.FromProfileRoot(profileRoot);
            Directory.CreateDirectory(paths.UserModules);
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            CopyDirectory(
                thirdParty,
                Path.Combine(paths.UserModules, "fixture"));
            fixture.SetEnvironment();
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);

            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: profileRoot,
                keepProfileOnDispose: true,
                prepareRuntime: runtime =>
                {
                    runtime.ReleaseAuthority.Should().NotBeNull(runtime.ReleaseInventoryError);
                    return Task.CompletedTask;
                });

            // An ungranted third-party module runs in-process by default under the same policy
            // ladder as official add-ons.
            host.Current.Modules.Errors.Should().BeEmpty(string.Join("; ", host.Current.Modules.Errors));
            host.Current.Modules.Modules.Should().ContainSingle(
                module => module.Module.Id == "fixture", string.Join("; ", host.Current.Modules.Errors))
                .Which.Module.GetType().Name.Should().Be("InstallFixtureModule");

            // force-guest is strict: an ungranted package is refused with no in-process fallback.
            await host.Runtime.ProductSettings.SetAsync(
                ProductSettingKeys.ModulePlacement,
                "force-guest",
                CancellationToken.None);
            var forced = await host.Launcher.Generations.ReloadAsync();
            forced.Modules.Modules.Should().NotContain(
                module => module.Module.Id == "fixture");
            forced.Modules.Errors.Should().Contain(error =>
                error.Contains("force-guest", StringComparison.Ordinal)
                || error.Contains("outside the verified release image", StringComparison.Ordinal));

            // in-process is the explicit compatibility switch: the guest sandbox is disabled
            // for every admitted module.
            await host.Runtime.ProductSettings.SetAsync(
                ProductSettingKeys.ModulePlacement,
                "in-process",
                CancellationToken.None);
            var inProcess = await host.Launcher.Generations.ReloadAsync();
            inProcess.Modules.Errors.Should().BeEmpty(string.Join("; ", inProcess.Modules.Errors));
            inProcess.Modules.Modules.Should().ContainSingle(
                module => module.Module.Id == "fixture")
                .Which.Module.GetType().Name.Should().Be("InstallFixtureModule");

            await host.Runtime.ProductSettings.SetAsync(
                ProductSettingKeys.ModulePlacement,
                "official-guest",
                CancellationToken.None);
            var restored = await host.Launcher.Generations.ReloadAsync();
            restored.Modules.Errors.Should().BeEmpty(string.Join("; ", restored.Modules.Errors));
            restored.Modules.Modules.Should().ContainSingle(
                module => module.Module.Id == "fixture")
                .Which.Module.GetType().Name.Should().Be("InstallFixtureModule");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Daemon_reload_failure_rolls_back_new_grant_and_keeps_revocation_durable()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.CreatePackage("dummy-official", "1.0.0")], installIntoStore: false);
            var releaseRoot = Path.Combine(fixture.Work, "release-root");
            Directory.CreateDirectory(releaseRoot);
            CopyDirectory(
                fixture.CreatePackage("release-member", "1.0.0"),
                Path.Combine(releaseRoot, "release-member"));
            var inventory = ModuleReleaseInventory.Generate(
                releaseRoot,
                "grant-reload-failure",
                OfficialAddonHost.Rid);
            var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
            inventory.Write(inventoryPath);
            var profileRoot = fixture.Paths.ProfileRoot!;
            var paths = ProductPaths.FromProfileRoot(profileRoot);
            Directory.CreateDirectory(paths.UserModules);
            CopyDirectory(
                fixture.PackageDirectory,
                Path.Combine(paths.UserModules, "external-sample"));
            fixture.SetEnvironment();
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);

            var failReload = false;
            await using var host = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                {
                    if (failReload)
                        throw new InvalidOperationException("simulated reload failure");
                    return await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct);
                },
                profileRoot: profileRoot,
                keepProfileOnDispose: true);

            var plan = await host.Current.Api.PlanModuleUnsandboxedGrantAsync("external-sample");
            plan.CanApply.Should().BeTrue(plan.RefusalMessage);
            failReload = true;
            var failedGrant = await (await host.Current.Api.GrantModuleUnsandboxedAsync(
                    "external-sample",
                    new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants),
                    "grant-reload-fail"))
                .WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            failedGrant.Status.Should().Be(OperationStatus.Failed);
            failedGrant.Error!.Code.Should().Be(ModuleErrorCodes.UnsandboxedReloadFailed);
            failedGrant.Value!.Granted.Should().BeFalse();
            var afterGrantRollback =
                await host.Runtime.ModuleUnsandboxedGrants.ReadAsync(plan.ProfileScope);
            (afterGrantRollback.Record?.Grants?.Any(grant =>
                grant.ModuleId == "external-sample") ?? false).Should().BeFalse();

            failReload = false;
            var freshPlan = await host.Current.Api.PlanModuleUnsandboxedGrantAsync("external-sample");
            var granted = await (await host.Current.Api.GrantModuleUnsandboxedAsync(
                    "external-sample",
                    new ConsentGrant(freshPlan.PlanId, freshPlan.PlanHash, freshPlan.RequiredGrants),
                    "grant-reload-ok"))
                .WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            granted.Status.Should().Be(OperationStatus.Succeeded, granted.Error?.Message);

            var revokePlan = await host.Current.Api.PlanModuleUnsandboxedRevokeAsync("external-sample");
            failReload = true;
            var failedRevoke = await (await host.Current.Api.RevokeModuleUnsandboxedAsync(
                    "external-sample",
                    new ConsentGrant(revokePlan.PlanId, revokePlan.PlanHash, revokePlan.RequiredGrants),
                    "revoke-reload-fail"))
                .WaitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            failedRevoke.Status.Should().Be(OperationStatus.Failed);
            failedRevoke.Error!.Code.Should().Be(ModuleErrorCodes.UnsandboxedReloadFailed);
            failedRevoke.Value!.Revoked.Should().BeTrue();
            failedRevoke.Value.RestartRequired.Should().BeTrue();
            var afterRevoke =
                await host.Runtime.ModuleUnsandboxedGrants.ReadAsync(plan.ProfileScope);
            afterRevoke.Record!.Grants!.Should().ContainSingle()
                .Which.State.Should().Be("revoked");
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task Official_addon_grant_runs_in_process_but_force_guest_keeps_guest_placement()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            var package = fixture.CreatePackage(
                OfficialAddonHostFixture.AddonId,
                "1.0.0",
                withGrants: true);
            fixture.Prepare([package], installIntoStore: true);
            fixture.SetEnvironment();
            using var runtime = await CreateRuntimeAsync(fixture);
            runtime.OfficialAddons.Should().NotBeNull(runtime.OfficialAddonError);
            var services = Services(runtime);
            var dispatcher = new RecordingDispatcher();

            using (var beforeGrant = Load(runtime, services, dispatcher, ModulePlacementPolicy.OfficialGuest))
            {
                beforeGrant.Errors.Should().BeEmpty(string.Join("; ", beforeGrant.Errors));
                beforeGrant.Modules.Should().ContainSingle()
                    .Which.Module.Should().BeOfType<GuestModuleShim>();
            }
            dispatcher.DispatchCount.Should().Be(1);

            var management = new ModuleManagementOperations(
                runtime.ModuleDeployment,
                services,
                runtime.StartupRevocations,
                releaseAuthority: runtime.ReleaseAuthority);
            var plan = (await management.BuildUnsandboxedPlanCoreAsync(
                OfficialAddonHostFixture.AddonId, false, CancellationToken.None)).Plan;
            plan.CanApply.Should().BeTrue(plan.RefusalMessage);
            plan.Role.Should().Be("official-addon");
            var applied = await management.ApplyUnsandboxedGrantAsync(
                plan, "test", CancellationToken.None);
            applied.Succeeded.Should().BeTrue(applied.ErrorMessage);

            using (var granted = Load(runtime, services, dispatcher, ModulePlacementPolicy.OfficialGuest))
            {
                granted.Errors.Should().BeEmpty(string.Join("; ", granted.Errors));
                var module = granted.Modules.Should().ContainSingle().Subject;
                module.Module.GetType().Name.Should().Be("ExternalModule");
                module.Module.Should().NotBeOfType<GuestModuleShim>();
            }

            using (var forced = Load(runtime, services, dispatcher, ModulePlacementPolicy.ForceGuest))
            {
                forced.Errors.Should().BeEmpty(string.Join("; ", forced.Errors));
                forced.Modules.Should().ContainSingle()
                    .Which.Module.Should().BeOfType<GuestModuleShim>();
            }
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static ModuleServices Services(HostRuntime runtime) =>
        runtime.CreateModuleServices(
            runtime.ProductSettings,
            daemonMode: false,
            runtime.ModuleTrust,
            runtime.StartupRevocations,
            runtime.StartupRevocationError);

    private static LauncherModuleSet Load(
        HostRuntime runtime,
        ModuleServices services,
        RecordingDispatcher dispatcher,
        ModulePlacementPolicy policy)
    {
        var guestHost = new GuestModuleHost(
            dispatcher,
            services,
            runtime.Paths,
            grantConsent: new AllowAllGrantConsent(),
            placementPolicy: policy,
            unsandboxedGrants: runtime.ModuleUnsandboxedGrants);
        return LauncherModuleLoader.Load(
            runtime.ModuleDeployment.LoadRoots,
            services,
            authority: runtime.ReleaseAuthority,
            trustPolicy: runtime.ModuleTrust,
            revocations: runtime.StartupRevocations,
            revocationGate: runtime.RevocationGate,
            snapshotCacheRoot: null,
            officialAddonAuthority: runtime.OfficialAddons,
            guestHost: guestHost);
    }

    private static async Task<HostRuntime> CreateRuntimeAsync(OfficialAddonHostFixture fixture)
    {
        var paths = fixture.Paths;
        var creation = await HostRuntime.CreateAsync(
            ["--profile", paths.ProfileRoot!, "--no-color", "daemon", "run"],
            paths,
            new KernelWorkspace(paths.KernelWorkspace),
            new SqliteAppStore(paths.Store),
            new LauncherHostOptions(),
            configurePlatformPlugins: null,
            allowDevelopmentWithoutInventory: false);
        creation.RecoveryError.Should().BeNull();
        return creation.Runtime
            ?? throw new InvalidOperationException("The host runtime was not created.");
    }

    private static Dictionary<string, string?> SaveEnvironment()
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in EnvironmentVariables)
            values[key] = Environment.GetEnvironmentVariable(key);
        return values;
    }

    private static void RestoreEnvironment(Dictionary<string, string?> values)
    {
        foreach (var (key, value) in values)
            Environment.SetEnvironmentVariable(key, value);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
                CopyDirectory(entry, target);
            else
                File.Copy(entry, target, overwrite: true);
        }
    }

    private sealed class RecordingDispatcher : ISandboxModuleDispatcher
    {
        public int DispatchCount { get; private set; }

        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            DispatchCount++;
            if (!string.Equals(
                    request.Operation,
                    SandboxGuestOperations.Register,
                    StringComparison.Ordinal))
            {
                return Task.FromResult(SandboxModuleDispatchResult.Refused(
                    "test.unexpected-operation",
                    $"Unexpected operation '{request.Operation}'."));
            }
            var value = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["registration"] = new Dictionary<string, object?>
                {
                    ["moduleId"] = request.ModuleId,
                    ["groups"] = Array.Empty<object>(),
                    ["games"] = Array.Empty<object>(),
                    ["plugins"] = Array.Empty<object>(),
                    ["recordedContributions"] = Array.Empty<object>(),
                    ["unsupportedContributions"] = Array.Empty<object>(),
                    ["statusProviders"] = Array.Empty<object>(),
                    ["doctorProbes"] = Array.Empty<object>(),
                    ["contentSortProviders"] = Array.Empty<object>(),
                },
            });
            var reply = GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value));
            return Task.FromResult(SandboxModuleDispatchResult.Completed(reply));
        }
    }

    private sealed class AllowAllGrantConsent : IGuestGrantConsent
    {
        public void EnsureApproved(
            ModuleManifest manifest,
            string snapshotDirectory,
            ModuleSandboxGrants grants,
            IReadOnlyDictionary<string, string> resolvedRoots,
            IReadOnlyDictionary<string, string> resolvedWritableRoots)
        {
        }
    }
}
