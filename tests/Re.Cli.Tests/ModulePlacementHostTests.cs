using System.Text.Json;
using FluentAssertions;
using Re.Kernel;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

/// <summary>End-to-end loader placement through the real host GuestModuleHost and a fake dispatcher.
/// Official and publisher registry packages follow the same grant/no-grant ladder; the explicit
/// in-process policy disables the guest and protected release members remain in-process.</summary>
public sealed class ModulePlacementHostTests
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
    public async Task OfficialWithGrantsInOfficialInProcessLoadsInProcessWithoutGuestWork()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: true);
            var dispatcher = new RecordingDispatcher();
            var consent = new ThrowingGrantConsent();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialInProcess,
                consent);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.GetType().Name.Should().Be("ExternalModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task OfficialWithGrantsInOfficialGuestLoadsGuest()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: true);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.Should().BeOfType<GuestModuleShim>();
            dispatcher.DispatchCount.Should().Be(1);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Theory]
    [InlineData("official-guest")]
    [InlineData("official-in-process")]
    public async Task OfficialWithoutGrantsLoadsInProcessForBothNonStrictPolicies(
        string policyText)
    {
        var policy = ModulePlacementPolicyText.Parse(policyText);
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: false);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(runtime, dispatcher, policy, new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.GetType().Name.Should().Be("ExternalModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task OfficialWithGrantsInForceGuestLoadsGuest()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: true);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.ForceGuest,
                new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.Should().BeOfType<GuestModuleShim>();
            dispatcher.DispatchCount.Should().Be(1);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task OfficialWithoutGrantsInForceGuestIsRefusedAndNeverLoadsInProcess()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: false);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.ForceGuest,
                new ThrowingGrantConsent());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(message =>
                message.Contains("force-guest", StringComparison.Ordinal)
                && message.Contains(ModuleSandboxGrantsFile.FileName, StringComparison.Ordinal)
                && message.Contains("in-process", StringComparison.Ordinal));
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task PublisherRegistryPackageWithGrantsStaysGuestUnderOfficialInProcess()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                withGrants: true,
                moduleType: typeof(Re.Sandbox.Guest.Fixture.FixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialInProcess,
                new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var guest = loaded.Modules.Should().ContainSingle(
                module => module.Module.Id == "fixture").Subject;
            guest.Module.Should().BeOfType<GuestModuleShim>();
            dispatcher.DispatchCount.Should().Be(1);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task OfficialGuestWithHostTrustedComponentLoadsParentInGuestAndComponentInProcess()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            var package = fixture.CreatePackage(
                OfficialAddonHostFixture.AddonId,
                "1.0.0",
                withGrants: true,
                componentType: typeof(Re.Sandbox.Guest.Fixture.HostComponentFixtureModule));
            fixture.Prepare([package]);
            fixture.SetEnvironment();
            using var runtime = await CreateRuntimeAsync(fixture);
            runtime.OfficialAddons.Should().NotBeNull(runtime.OfficialAddonError);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should().ContainSingle().Subject;
            module.Module.Should().BeOfType<GuestModuleShim>();
            loaded.Plugins.Select(plugin => plugin.Id.Value)
                .Should().Contain("fixture.host-component");
            loaded.AccountProviders.Select(provider => provider.Id)
                .Should().Contain("fixture.account");
            var provider = loaded.AccountProviders.Single(p => p.Id == "fixture.account");
            ModulePlacementMap.FromModules(loaded).ResolveOwner(provider.GetType())
                .Should().Be(ModuleOwnership.Owned(module.Module.Id));
            dispatcher.DispatchCount.Should().BeGreaterThan(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task ForceGuestSkipsHostTrustedComponentWhileMainGuestModuleLoads()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            var package = fixture.CreatePackage(
                OfficialAddonHostFixture.AddonId,
                "1.0.0",
                withGrants: true,
                componentType: typeof(Re.Sandbox.Guest.Fixture.HostComponentFixtureModule));
            fixture.Prepare([package]);
            fixture.SetEnvironment();
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.ForceGuest,
                new AllowAllGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.Should().BeOfType<GuestModuleShim>();
            loaded.Plugins.Select(plugin => plugin.Id.Value)
                .Should().NotContain("fixture.host-component");
            loaded.AccountProviders.Select(provider => provider.Id)
                .Should().NotContain("fixture.account");
            loaded.Warnings.Should().Contain(message =>
                message.Contains("fixture-host-component", StringComparison.Ordinal)
                && message.Contains("not loaded", StringComparison.Ordinal));
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task OfficialWithGrantsLoadsInProcessWhenGuestUnavailable()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: true);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new ThrowingGrantConsent(),
                guestAvailable: () => false);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.GetType().Name.Should().Be("ExternalModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task ThirdPartyModuleWithHostTrustedComponentLoadsComponentInProcessByDefault()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.CreatePackage("dummy-official", "1.0.0")], installIntoStore: false);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "external-sample",
                "1.0.0",
                componentType: typeof(Re.Sandbox.Guest.Fixture.HostComponentFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new ThrowingGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should()
                .ContainSingle(candidate => candidate.Module.Id == "external-sample").Subject;
            module.Module.GetType().Name.Should().Be("ExternalModule");
            loaded.Plugins.Select(plugin => plugin.Id.Value)
                .Should().Contain("fixture.host-component");
            loaded.AccountProviders.Select(provider => provider.Id)
                .Should().Contain("fixture.account");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task GuestPlacedThirdPartyModuleWithComponentIsRefusedWithoutUnsandboxedGrant()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.CreatePackage("dummy-official", "1.0.0")], installIntoStore: false);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "external-sample",
                "1.0.0",
                withGrants: true,
                componentType: typeof(Re.Sandbox.Guest.Fixture.HostComponentFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new AllowAllGrantConsent());

            loaded.Modules.Should().NotContain(module => module.Module.Id == "external-sample");
            loaded.Errors.Should().Contain(message =>
                message.Contains("host-trusted package components", StringComparison.Ordinal)
                && message.Contains("unsandboxed grant", StringComparison.Ordinal));
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task PublisherWithGrantsFallsBackToInProcessWhenGuestUnavailable()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                withGrants: true,
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new AllowAllGrantConsent(),
                guestAvailable: () => false);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should()
                .ContainSingle(candidate => candidate.Module.Id == "fixture").Subject;
            module.Module.GetType().Name.Should().Be("InstallFixtureModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task PublisherWithoutGrantsLoadsInProcessUnderDefaultPolicy()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new ThrowingGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should()
                .ContainSingle(candidate => candidate.Module.Id == "fixture").Subject;
            module.Module.GetType().Name.Should().Be("InstallFixtureModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task InProcessPolicyDisablesGuestPlacementForThirdPartyModules()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            var thirdParty = fixture.CreatePackage(
                "fixture",
                "1.0.0",
                withGrants: true,
                moduleType: typeof(Re.Sandbox.Guest.Fixture.InstallFixtureModule));
            var target = Path.Combine(fixture.Paths.UserModules, "third-party");
            CopyDirectory(thirdParty, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.InProcess,
                new ThrowingGrantConsent());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should()
                .ContainSingle(candidate => candidate.Module.Id == "fixture").Subject;
            module.Module.GetType().Name.Should().Be("InstallFixtureModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task PublisherWithValidUnsandboxedGrantLoadsInProcessWhenGuestUnavailable()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare(
                [fixture.CreatePackage("dummy-official", "1.0.0")],
                installIntoStore: false);
            fixture.SetEnvironment();
            var target = Path.Combine(fixture.Paths.UserModules, "external-sample");
            CopyDirectory(fixture.PackageDirectory, target);
            using var runtime = await CreateRuntimeAsync(fixture);
            var services = runtime.CreateModuleServices(
                runtime.ProductSettings,
                daemonMode: false,
                runtime.ModuleTrust,
                runtime.StartupRevocations,
                runtime.StartupRevocationError);
            var management = new ModuleManagementOperations(
                runtime.ModuleDeployment,
                services,
                runtime.StartupRevocations,
                releaseAuthority: runtime.ReleaseAuthority);
            var plan = (await management.BuildUnsandboxedPlanCoreAsync(
                "external-sample", false, CancellationToken.None)).Plan;
            plan.CanApply.Should().BeTrue(plan.RefusalMessage);
            var applied = await management.ApplyUnsandboxedGrantAsync(
                plan, "test", CancellationToken.None);
            applied.Succeeded.Should().BeTrue(applied.ErrorMessage);

            var dispatcher = new RecordingDispatcher();
            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.OfficialGuest,
                new ThrowingGrantConsent(),
                guestAvailable: () => false);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should()
                .ContainSingle(candidate => candidate.Module.Id == "external-sample").Subject;
            module.Module.GetType().Name.Should().Be("ExternalModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task ForceGuestWithGrantsRefusesWhenGuestUnavailable()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            using var runtime = await PrepareOfficialRuntimeAsync(fixture, withGrants: true);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.ForceGuest,
                new AllowAllGrantConsent(),
                guestAvailable: () => false);

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(message =>
                message.Contains("guest runtime is unavailable", StringComparison.Ordinal)
                && message.Contains("force-guest", StringComparison.Ordinal)
                && message.Contains("in-process", StringComparison.Ordinal));
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task ProtectedHostReleaseMemberStaysInProcessUnderForceGuest()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            var package = fixture.CreatePackage(
                OfficialAddonHostFixture.AddonId,
                "1.0.0",
                withGrants: true);
            fixture.Prepare([fixture.PackageDirectory], installIntoStore: false);
            fixture.SetEnvironment();
            var releaseRoot = Path.Combine(fixture.Work, "release-root");
            Directory.CreateDirectory(releaseRoot);
            var releaseModule = Path.Combine(releaseRoot, "external-sample");
            CopyDirectory(package, releaseModule);
            var inventory = ModuleReleaseInventory.Generate(
                releaseRoot,
                "placement-release-test",
                "linux-x64");
            var inventoryPath = Path.Combine(fixture.Work, "release-inventory.json");
            inventory.Write(inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", inventoryPath);
            Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", releaseRoot);
            using var runtime = await CreateRuntimeAsync(fixture);
            runtime.ReleaseAuthority.Should().NotBeNull(runtime.ReleaseInventoryError);
            var dispatcher = new RecordingDispatcher();

            using var loaded = Load(
                runtime,
                dispatcher,
                ModulePlacementPolicy.ForceGuest,
                new ThrowingGrantConsent(),
                [releaseRoot]);

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Module.GetType().Name.Should().Be("ExternalModule");
            dispatcher.DispatchCount.Should().Be(0);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    [Fact]
    public async Task DaemonGenerationReadsCurrentPlacementSettingOnPrepareAndReload()
    {
        using var fixture = new OfficialAddonHostFixture();
        var previous = SaveEnvironment();
        try
        {
            fixture.Prepare([fixture.PackageDirectory]);
            fixture.SetEnvironment();
            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", "force-guest");
            await using var generation = await LauncherGenerationFixture.CreateAsync(
                async (launcher, trust, ct) =>
                    await LauncherGenerationFactory.PrepareAsync(
                        launcher.Runtime,
                        trust,
                        launcher.Time,
                        ct),
                profileRoot: fixture.Paths.ProfileRoot!,
                keepProfileOnDispose: true);

            generation.Current.Modules.Modules.Should().BeEmpty();
            generation.Current.Modules.Errors.Should().Contain(message =>
                message.Contains("force-guest", StringComparison.Ordinal));

            Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", null);
            await generation.Runtime.ProductSettings.SetAsync(
                ProductSettingKeys.ModulePlacement,
                "official-guest",
                CancellationToken.None);
            var next = await generation.Launcher.Generations.ReloadAsync();
            next.Modules.Errors.Should().BeEmpty(string.Join("; ", next.Modules.Errors));
            next.Modules.Modules.Should().ContainSingle()
                .Which.Module.Id.Should().Be(OfficialAddonHostFixture.AddonId);
        }
        finally
        {
            RestoreEnvironment(previous);
        }
    }

    private static async Task<HostRuntime> PrepareOfficialRuntimeAsync(
        OfficialAddonHostFixture fixture,
        bool withGrants)
    {
        if (withGrants)
            fixture.CreatePackage(OfficialAddonHostFixture.AddonId, "1.0.0", withGrants: true);
        fixture.Prepare([fixture.PackageDirectory]);
        fixture.SetEnvironment();
        var runtime = await CreateRuntimeAsync(fixture);
        runtime.OfficialAddons.Should().NotBeNull(runtime.OfficialAddonError);
        return runtime;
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
            allowDevelopmentWithoutInventory: true);
        creation.RecoveryError.Should().BeNull();
        return creation.Runtime
            ?? throw new InvalidOperationException("The host runtime was not created.");
    }

    private static LauncherModuleSet Load(
        HostRuntime runtime,
        ISandboxModuleDispatcher dispatcher,
        ModulePlacementPolicy policy,
        IGuestGrantConsent consent,
        IReadOnlyList<string>? roots = null,
        Func<bool>? guestAvailable = null)
    {
        var services = runtime.CreateModuleServices(
            runtime.ProductSettings,
            daemonMode: false,
            runtime.ModuleTrust,
            runtime.StartupRevocations,
            runtime.StartupRevocationError);
        var guestHost = new GuestModuleHost(
            dispatcher,
            services,
            runtime.Paths,
            grantConsent: consent,
            placementPolicy: policy,
            unsandboxedGrants: runtime.ModuleUnsandboxedGrants,
            guestAvailable: guestAvailable);
        return LauncherModuleLoader.Load(
            roots ?? runtime.ModuleDeployment.LoadRoots,
            services,
            authority: runtime.ReleaseAuthority,
            trustPolicy: runtime.ModuleTrust,
            revocations: runtime.StartupRevocations,
            revocationGate: runtime.RevocationGate,
            snapshotCacheRoot: null,
            officialAddonAuthority: runtime.OfficialAddons,
            guestHost: guestHost);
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
            if (!string.Equals(request.Operation, SandboxGuestOperations.Register, StringComparison.Ordinal))
                return Task.FromResult(SandboxModuleDispatchResult.Refused(
                    "test.unexpected-operation",
                    $"Unexpected operation '{request.Operation}'."));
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

    private sealed class ThrowingGrantConsent : IGuestGrantConsent
    {
        public void EnsureApproved(
            ModuleManifest manifest,
            string snapshotDirectory,
            ModuleSandboxGrants grants,
            IReadOnlyDictionary<string, string> resolvedRoots,
            IReadOnlyDictionary<string, string> resolvedWritableRoots) =>
            throw new InvalidOperationException(
                "Guest grant consent must not be requested for in-process placement.");
    }
}
