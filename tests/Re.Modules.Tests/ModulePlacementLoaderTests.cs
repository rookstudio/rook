using FluentAssertions;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

/// <summary>Host placement policy is evaluated by the loader after verified admission role is
/// known. Official add-ons and publisher registry packages follow the same grant/no-grant ladder;
/// the explicit in-process policy disables the guest for every admitted module and protected
/// release members stay in-process.</summary>
public sealed class ModulePlacementLoaderTests
{
    [Fact]
    public void OfficialAddonWithGrantsInOfficialInProcessLoadsInProcessWithoutGuestCreation()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var userRoot = Path.Combine(support.BaseRoot, "official-in-process");
        var inventory = support.CreateInventory([package]);
        support.InstallIntoStore(userRoot, [package], inventory);
        var authority = support.CreateAuthority(inventory, userRoot);
        var guest = new FakeGuestHost(ModulePlacementPolicy.OfficialInProcess);

        using var loaded = Load(userRoot, support, authority, guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.OfficialAddon);
    }

    [Fact]
    public void OfficialAddonWithGrantsInOfficialGuestLoadsGuest()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var userRoot = Path.Combine(support.BaseRoot, "official-guest");
        var inventory = support.CreateInventory([package]);
        support.InstallIntoStore(userRoot, [package], inventory);
        var authority = support.CreateAuthority(inventory, userRoot);
        var guest = new FakeGuestHost(ModulePlacementPolicy.OfficialGuest);

        using var loaded = Load(userRoot, support, authority, guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.Should().BeOfType<FakeGuestModule>();
        guest.CreateGuestCount.Should().Be(1);
        guest.Roles.Should().Equal(ModulePlacementRole.OfficialAddon);
    }

    [Theory]
    [InlineData("official-guest")]
    [InlineData("official-in-process")]
    public void OfficialAddonWithoutGrantsLoadsInProcessForBothNonStrictPolicies(
        string policyText)
    {
        var policy = ModulePlacementPolicyText.Parse(policyText);
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample");
        var userRoot = Path.Combine(support.BaseRoot, "official-no-grants-" + policyText);
        var inventory = support.CreateInventory([package]);
        support.InstallIntoStore(userRoot, [package], inventory);
        var authority = support.CreateAuthority(inventory, userRoot);
        var guest = new FakeGuestHost(policy);

        using var loaded = Load(userRoot, support, authority, guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.OfficialAddon);
    }

    [Fact]
    public void OfficialAddonWithGrantsInForceGuestLoadsGuest()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var userRoot = Path.Combine(support.BaseRoot, "force-guest-with-grants");
        var inventory = support.CreateInventory([package]);
        support.InstallIntoStore(userRoot, [package], inventory);
        var authority = support.CreateAuthority(inventory, userRoot);
        var guest = new FakeGuestHost(ModulePlacementPolicy.ForceGuest);

        using var loaded = Load(userRoot, support, authority, guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.Should().BeOfType<FakeGuestModule>();
        guest.CreateGuestCount.Should().Be(1);
        guest.Roles.Should().Equal(ModulePlacementRole.OfficialAddon);
    }

    [Fact]
    public void OfficialAddonWithoutGrantsInForceGuestIsRefusedAndNeverLoadedInProcess()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample");
        var userRoot = Path.Combine(support.BaseRoot, "force-guest-no-grants");
        var inventory = support.CreateInventory([package]);
        support.InstallIntoStore(userRoot, [package], inventory);
        var authority = support.CreateAuthority(inventory, userRoot);
        var guest = new FakeGuestHost(ModulePlacementPolicy.ForceGuest);

        using var loaded = Load(userRoot, support, authority, guest);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(message =>
            message.Contains("force-guest", StringComparison.Ordinal)
            && message.Contains(ModuleSandboxGrantsFile.FileName, StringComparison.Ordinal)
            && message.Contains("in-process", StringComparison.Ordinal));
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.OfficialAddon);
    }

    [Fact]
    public void PublisherRegistryModuleWithGrantsStaysGuestUnderOfficialInProcess()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var moduleRoot = Directory.CreateDirectory(
            Path.Combine(support.BaseRoot, "publisher")).FullName;
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(moduleRoot, "external-sample"));
        var guest = new FakeGuestHost(ModulePlacementPolicy.OfficialInProcess);

        using var loaded = LauncherModuleLoader.Load(
            moduleRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: null,
            guestHost: guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.Should().BeOfType<FakeGuestModule>();
        guest.CreateGuestCount.Should().Be(1);
        guest.Roles.Should().Equal(ModulePlacementRole.PublisherRegistry);
    }

    [Fact]
    public void PublisherRegistryModuleWithoutGrantsLoadsInProcessByDefault()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample");
        var moduleRoot = Directory.CreateDirectory(
            Path.Combine(support.BaseRoot, "publisher")).FullName;
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(moduleRoot, "external-sample"));
        var guest = new FakeGuestHost(ModulePlacementPolicy.OfficialGuest);

        using var loaded = LauncherModuleLoader.Load(
            moduleRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: null,
            guestHost: guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.PublisherRegistry);
    }

    [Fact]
    public void PublisherRegistryModuleWithGrantsLoadsInProcessWhenGuestUnavailable()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var moduleRoot = Directory.CreateDirectory(
            Path.Combine(support.BaseRoot, "publisher")).FullName;
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(moduleRoot, "external-sample"));
        var guest = new FakeGuestHost(
            ModulePlacementPolicy.OfficialGuest,
            guestAvailable: false);

        using var loaded = LauncherModuleLoader.Load(
            moduleRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: null,
            guestHost: guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.PublisherRegistry);
    }

    [Fact]
    public void InProcessPolicyDisablesGuestPlacementForGrantedPublisherModules()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var moduleRoot = Directory.CreateDirectory(
            Path.Combine(support.BaseRoot, "publisher")).FullName;
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(moduleRoot, "external-sample"));
        var guest = new FakeGuestHost(ModulePlacementPolicy.InProcess);

        using var loaded = LauncherModuleLoader.Load(
            moduleRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: null,
            guestHost: guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.PublisherRegistry);
    }

    [Fact]
    public void PublisherRegistryModuleWithoutGrantsInForceGuestIsRefused()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample");
        var moduleRoot = Directory.CreateDirectory(
            Path.Combine(support.BaseRoot, "publisher")).FullName;
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(moduleRoot, "external-sample"));
        var guest = new FakeGuestHost(ModulePlacementPolicy.ForceGuest);

        using var loaded = LauncherModuleLoader.Load(
            moduleRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: null,
            guestHost: guest);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(message =>
            message.Contains("force-guest", StringComparison.Ordinal)
            && message.Contains(ModuleSandboxGrantsFile.FileName, StringComparison.Ordinal));
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.PublisherRegistry);
    }

    [Fact]
    public void ProtectedHostReleaseMemberStaysInProcessUnderForceGuestEvenWithGrants()
    {
        using var support = new OfficialAddonTestSupport();
        var package = support.CreatePackage("external-sample", withGrants: true);
        var releaseRoot = Path.Combine(support.BaseRoot, "release", "modules");
        Directory.CreateDirectory(releaseRoot);
        OfficialAddonTestSupport.CopyDirectory(package, Path.Combine(releaseRoot, "external-sample"));
        var inventory = ModuleReleaseInventory.Generate(
            releaseRoot,
            "placement-release",
            OfficialAddonHost.Rid);
        var inventoryPath = Path.Combine(support.BaseRoot, "release-inventory.json");
        inventory.Write(inventoryPath);
        ModuleReleaseAuthority.TryLoad(
                inventoryPath,
                releaseRoot,
                out var authority,
                out var error)
            .Should().BeTrue(error);
        var guest = new FakeGuestHost(ModulePlacementPolicy.ForceGuest);

        using var loaded = LauncherModuleLoader.Load(
            releaseRoot,
            Services(),
            authority: authority,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            guestHost: guest);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.GetType().Name.Should().Be("ExternalModule");
        guest.CreateGuestCount.Should().Be(0);
        guest.Roles.Should().Equal(ModulePlacementRole.HostRelease);
    }

    private static LauncherModuleSet Load(
        string userRoot,
        OfficialAddonTestSupport support,
        OfficialAddonAuthority authority,
        FakeGuestHost guest)
    {
        return LauncherModuleLoader.Load(
            userRoot,
            Services(),
            authority: null,
            trustPolicy: support.Policy,
            snapshotCacheRoot: null,
            officialAddonAuthority: authority,
            guestHost: guest);
    }

    private static ModuleServices Services()
    {
        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)));
        return services;
    }

    private sealed class FakeGuestHost(
        ModulePlacementPolicy policy,
        bool guestAvailable = true) : IModuleGuestHost
    {
        private readonly ModulePlacementPolicy _policy = policy;
        private readonly bool _guestAvailable = guestAvailable;

        internal List<ModulePlacementRole> Roles { get; } = [];

        internal int CreateGuestCount { get; private set; }

        public ModulePlacementDecision DecidePlacement(
            ModuleManifest manifest,
            ModulePlacementRole role,
            string snapshotDirectory)
        {
            Roles.Add(role);
            var hasGrants = File.Exists(
                Path.Combine(snapshotDirectory, ModuleSandboxGrantsFile.FileName));
            return ModulePlacementRules.Decide(
                _policy,
                role,
                hasGrants,
                manifest.Id,
                guestAvailable: _guestAvailable);
        }

        public ILauncherModule CreateGuestModule(
            ModuleManifest manifest,
            string snapshotDirectory,
            string snapshotAssemblyPath,
            ModuleTrustCheck trust,
            string generationId,
            IReadOnlyList<Re.Product.IStoreIntegration> stores)
        {
            CreateGuestCount++;
            return new FakeGuestModule(manifest.Id);
        }
    }

    private sealed class FakeGuestModule(string id) : ILauncherModule
    {
        public string Id { get; } = id;

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder)
        {
        }
    }
}
