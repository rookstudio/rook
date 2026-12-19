using FluentAssertions;
using Re.Module.Sdk;
using Re.Product.Api;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Modules;

public sealed class ModuleManagerProjectionTests
{
    private static readonly StateStamp Stamp0 = new("gen-1", 0, "epoch-1");

    [Fact]
    public async Task Installed_projection_groups_bundled_and_registry_modules_with_status_and_contributions()
    {
        var bundledGame = new ModuleGameContribution(
            "eco:one",
            "Eco One",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["steam"] = "100" },
            "eco.exe",
            ["data"],
            ["java"]);
        var api = new ScriptedApplicationApi
        {
            QueryModules = (_, _) => Task.FromResult(ModuleTestData.Page(
                [
                    ModuleTestData.Info(
                        "bundled-signed",
                        version: "2.1.0",
                        kind: ModuleKinds.Game,
                        distribution: "bundled",
                        origin: "bundled",
                        root: "/bundle/modules",
                        signed: true,
                        verification: "verified",
                        healthState: "loaded",
                        permissions: ["filesystem:read", "network:play"],
                        settings: ["sample-theme"],
                        capabilities: ["game:status"],
                        games: [bundledGame]),
                    ModuleTestData.Info(
                        "bundled-duplicate",
                        distribution: "bundled",
                        origin: "bundled",
                        root: "/bundle/modules",
                        healthState: "failed",
                        healthErrors: ["plugin activation failed", "manifest mismatch"]),
                    ModuleTestData.Info(
                        "registry-user",
                        distribution: "registry",
                        origin: "user",
                        root: "/user/modules",
                        signed: false,
                        healthState: null),
                    ModuleTestData.Info(
                        "fallback-bundled",
                        distribution: "custom",
                        origin: "bundled",
                        root: "/bundle/modules"),
                    ModuleTestData.Info(
                        "fallback-registry",
                        distribution: "custom",
                        origin: "user",
                        root: "/elsewhere/modules"),
                ],
                null,
                Stamp0,
                root: "/user/modules",
                bundledRoots: ["/bundle/modules"],
                audit: ModuleTestData.Audit(
                    healthy: false,
                    errors: ["trust store needs rotation"],
                    notes: ["audit note"]),
                warnings: ["Modules run as trusted code.", "one bundle is read-only"],
                duplicateIds: ["bundled-duplicate"],
                healthAvailable: true)),
        };
        using var modules = new ModulesViewModel(api, pageSize: 10);

        await modules.LoadInstalledAsync();

        var projection = modules.InstalledProjection;
        projection.Groups.Select(group => group.Group)
            .Should().Equal(ModuleInstallGroup.Bundled, ModuleInstallGroup.Registry);
        projection.BundledCount.Should().Be(3);
        projection.RegistryCount.Should().Be(2);
        projection.Count.Should().Be(5);
        projection.Modules.Select(module => module.Id).Should().Equal(
            "bundled-signed",
            "bundled-duplicate",
            "registry-user",
            "fallback-bundled",
            "fallback-registry");
        projection.Groups[0].Modules.Select(module => module.Id).Should().Equal(
            "bundled-signed",
            "bundled-duplicate",
            "fallback-bundled");
        projection.Groups[0].HasModules.Should().BeTrue();
        projection.Groups[1].Modules.Select(module => module.Id).Should().Equal(
            "registry-user",
            "fallback-registry");
        projection.Groups[1].HasModules.Should().BeTrue();
        projection.AuditObserved.Should().BeTrue();
        projection.AuditHealthy.Should().BeFalse();
        projection.HasAuditIssues.Should().BeTrue();
        projection.Warnings.Should().Equal("Modules run as trusted code.", "one bundle is read-only");
        projection.DuplicateIds.Should().Equal("bundled-duplicate");
        projection.HasWarnings.Should().BeTrue();
        projection.HasDuplicates.Should().BeTrue();

        var signed = projection.Modules[0];
        signed.Group.Should().Be(ModuleInstallGroup.Bundled);
        signed.IsBundled.Should().BeTrue();
        signed.IsRegistryInstalled.Should().BeFalse();
        signed.IsDuplicate.Should().BeFalse();
        signed.IsSelected.Should().BeFalse();
        signed.Signed.Should().BeTrue();
        signed.Verification.Should().Be("verified");
        signed.HasHealth.Should().BeTrue();
        signed.HealthState.Should().Be("loaded");
        signed.HasHealthErrors.Should().BeFalse();
        signed.AuditObserved.Should().BeTrue();
        signed.AuditHealthy.Should().BeFalse();
        signed.HasAuditIssues.Should().BeTrue();
        signed.Version.Should().Be("2.1.0");
        signed.Kind.Should().Be(ModuleKinds.Game);
        signed.Distribution.Should().Be("bundled");
        signed.Origin.Should().Be("bundled");
        signed.Root.Should().Be("/bundle/modules");
        signed.Permissions.Should().Equal("filesystem:read", "network:play");
        signed.Settings.Should().Equal("sample-theme");
        signed.Capabilities.Should().Equal("game:status");
        signed.HasPermissions.Should().BeTrue();
        signed.HasSettings.Should().BeTrue();
        signed.HasCapabilities.Should().BeTrue();
        signed.Games.Should().ContainSingle();
        var game = signed.Games[0];
        game.Id.Should().Be("eco:one");
        game.Name.Should().Be("Eco One");
        game.StoreIds.Should().NotBeNull();
        game.StoreIds!["steam"].Should().Be("100");
        game.Executable.Should().Be("eco.exe");
        game.Roots.Should().Equal("data");
        game.Tools.Should().Equal("java");

        var duplicate = projection.Modules[1];
        duplicate.IsDuplicate.Should().BeTrue();
        duplicate.HasHealthErrors.Should().BeTrue();
        duplicate.HealthErrors.Should().Equal("plugin activation failed", "manifest mismatch");
        duplicate.HasAuditIssues.Should().BeTrue();

        var registry = projection.Modules[2];
        registry.Group.Should().Be(ModuleInstallGroup.Registry);
        registry.IsBundled.Should().BeFalse();
        registry.IsRegistryInstalled.Should().BeTrue();
        registry.HasHealth.Should().BeFalse();
        registry.HealthState.Should().BeEmpty();
        registry.HealthErrors.Should().BeEmpty();
        registry.Signed.Should().BeFalse();
        registry.Verification.Should().Be("unsigned");
        registry.Origin.Should().Be("user");
        registry.Root.Should().Be("/user/modules");

        ModuleManagerProjection.ClassifyInstalledGroup(projection.Modules[3].Module, modules.Inventory)
            .Should().Be(ModuleInstallGroup.Bundled, "origin and bundled-root fallback classify unknown tokens");
        ModuleManagerProjection.ClassifyInstalledGroup(projection.Modules[4].Module, modules.Inventory)
            .Should().Be(ModuleInstallGroup.Registry);
    }

    [Fact]
    public void Registry_projection_normalizes_missing_or_null_triggers()
    {
        const string offerJson = """
            {"id":"missing-triggers","version":"2.0.0","kind":"extension","displayName":"Missing Triggers","summary":"A registry offer.","optional":false,"default":false,"group":null,"tags":[],"platforms":[],"dependencies":[],"packageUrl":"https://example.invalid/missing-triggers-2.0.0.tar.gz","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","license":"MIT","homepage":null,"source":"registry","installed":false,"installedVersion":null,"updateAvailable":false}
            """;
        var missing = System.Text.Json.JsonSerializer.Deserialize(
            offerJson, Re.Product.Api.ApplicationApiJsonContext.Default.ModuleOffer);
        missing.Should().NotBeNull();
        missing!.Triggers.Should().NotBeNull().And.BeEmpty();

        var nullTriggers = System.Text.Json.JsonSerializer.Deserialize(
            offerJson.Replace(
                "\"platforms\":[]",
                "\"platforms\":[],\"triggers\":null",
                StringComparison.Ordinal),
            Re.Product.Api.ApplicationApiJsonContext.Default.ModuleOffer);
        nullTriggers.Should().NotBeNull();
        nullTriggers!.Triggers.Should().NotBeNull().And.BeEmpty(
            "the contract boundary normalizes explicit null triggers to an empty list");

        var projection = ModuleManagerProjection.ProjectRegistry([missing, nullTriggers]);

        projection.Count.Should().Be(2);
        projection.Offers.Should().OnlyContain(offer => !offer.HasTriggers);
        projection.Offers.Should().OnlyContain(offer => offer.Triggers.Count == 0);
    }

    [Fact]
    public async Task Installed_projection_prefers_location_evidence_over_distribution_token()
    {
        var api = new ScriptedApplicationApi
        {
            QueryModules = (_, _) => Task.FromResult(ModuleTestData.Page(
                [
                    ModuleTestData.Info(
                        "user-local-bundled-token",
                        distribution: "bundled",
                        origin: "user",
                        root: "/user/modules"),
                    ModuleTestData.Info(
                        "bundled-origin-registry-token",
                        distribution: "registry",
                        origin: "bundled",
                        root: "/bundle/modules"),
                    ModuleTestData.Info(
                        "unknown-origin-bundled-fallback",
                        distribution: "bundled",
                        origin: "manifest",
                        root: "/elsewhere/modules"),
                    ModuleTestData.Info(
                        "unknown-origin-registry-fallback",
                        distribution: "registry",
                        origin: "manifest",
                        root: "/elsewhere/modules"),
                    ModuleTestData.Info(
                        "root-evidence-bundled",
                        distribution: "registry",
                        origin: "manifest",
                        root: "/bundle/modules"),
                ],
                null,
                Stamp0,
                root: "/user/modules",
                bundledRoots: ["/bundle/modules"])),
        };
        using var modules = new ModulesViewModel(api);

        await modules.LoadInstalledAsync();

        var projection = modules.InstalledProjection;
        projection.Groups[0].Modules.Select(module => module.Id).Should().Equal(
            "bundled-origin-registry-token",
            "unknown-origin-bundled-fallback",
            "root-evidence-bundled");
        projection.Groups[1].Modules.Select(module => module.Id).Should().Equal(
            "user-local-bundled-token",
            "unknown-origin-registry-fallback");
        projection.BundledCount.Should().Be(3);
        projection.RegistryCount.Should().Be(2);
        var userLocal = projection.Modules.Single(module => module.Id == "user-local-bundled-token");
        userLocal.Group.Should().Be(ModuleInstallGroup.Registry);
        userLocal.Distribution.Should().Be("bundled");
        userLocal.Origin.Should().Be("user");
        userLocal.Root.Should().Be("/user/modules");
        userLocal.IsBundled.Should().BeFalse();
        userLocal.IsRegistryInstalled.Should().BeTrue();
        ModuleManagerProjection.ClassifyInstalledGroup(userLocal.Module, modules.Inventory)
            .Should().Be(ModuleInstallGroup.Registry);
    }

    [Fact]
    public async Task Registry_projection_groups_default_named_group_optional_and_available_offers()
    {
        var api = new ScriptedApplicationApi
        {
            QueryModuleRegistry = (_, _) => Task.FromResult(ModuleTestData.RegistryPage(
                [
                    ModuleTestData.Offer(
                        "available",
                        defaultOffer: false,
                        optional: false,
                        group: null,
                        displayName: "Available Offer"),
                    ModuleTestData.Offer(
                        "optional",
                        defaultOffer: false,
                        optional: true,
                        group: null,
                        displayName: "Optional Offer"),
                    ModuleTestData.Offer(
                        "tools-one",
                        installed: true,
                        installedVersion: "1.0.0",
                        updateAvailable: true,
                        defaultOffer: false,
                        optional: true,
                        group: "Tools",
                        platforms: ["linux", "windows"],
                        tags: ["editor", "tool"],
                        triggers: ["app-installed:epic", "app-installed:steam"],
                        dependencies:
                        [
                            new ModuleOfferDependency("base", "^1.0.0"),
                            new ModuleOfferDependency("helper", "*"),
                        ]),
                    ModuleTestData.Offer(
                        "default-offer",
                        defaultOffer: true,
                        optional: false,
                        group: "Samples",
                        displayName: "Default Offer"),
                    ModuleTestData.Offer(
                        "accounts",
                        defaultOffer: false,
                        optional: false,
                        group: "Accounts"),
                    ModuleTestData.Offer(
                        "tools-two",
                        defaultOffer: false,
                        optional: false,
                        group: "Tools"),
                    ModuleTestData.Offer(
                        "whitespace-group",
                        defaultOffer: false,
                        optional: false,
                        group: "   "),
                ],
                null,
                Stamp0)),
        };
        using var modules = new ModulesViewModel(api);

        await modules.LoadRegistryAsync();

        var projection = modules.RegistryProjection;
        projection.Count.Should().Be(7);
        projection.Groups.Select(group => group.Key).Should().Equal(
            "default",
            "group:Accounts",
            "group:Tools",
            "optional",
            "available");
        projection.Groups.Select(group => group.Section).Should().Equal(
            ModuleOfferSection.Default,
            ModuleOfferSection.Group,
            ModuleOfferSection.Group,
            ModuleOfferSection.Optional,
            ModuleOfferSection.Available);
        projection.Groups[0].Offers.Select(offer => offer.Id).Should().Equal("default-offer");
        projection.Groups[1].GroupName.Should().Be("Accounts");
        projection.Groups[1].Offers.Select(offer => offer.Id).Should().Equal("accounts");
        projection.Groups[2].GroupName.Should().Be("Tools");
        projection.Groups[2].Offers.Select(offer => offer.Id).Should().Equal("tools-one", "tools-two");
        projection.Groups[3].Offers.Select(offer => offer.Id).Should().Equal("optional");
        projection.Groups[4].Offers.Select(offer => offer.Id).Should().Equal("available", "whitespace-group");
        projection.InstalledCount.Should().Be(1);
        projection.UpdateAvailableCount.Should().Be(1);
        projection.DefaultCount.Should().Be(1);
        projection.OptionalCount.Should().Be(2);
        projection.HasInstalled.Should().BeTrue();
        projection.HasUpdates.Should().BeTrue();
        projection.HasDefaults.Should().BeTrue();
        projection.HasOptionals.Should().BeTrue();
        projection.Offers.Select(offer => offer.Id).Should().Equal(
            "available",
            "optional",
            "tools-one",
            "default-offer",
            "accounts",
            "tools-two",
            "whitespace-group");

        var defaultOffer = projection.Offers.Single(offer => offer.Id == "default-offer");
        defaultOffer.Section.Should().Be(ModuleOfferSection.Default);
        defaultOffer.IsDefault.Should().BeTrue();
        defaultOffer.IsOptional.Should().BeFalse();
        defaultOffer.Group.Should().Be("Samples");
        defaultOffer.HasGroup.Should().BeTrue();
        defaultOffer.Installed.Should().BeFalse();
        defaultOffer.UpdateAvailable.Should().BeFalse();

        var tools = projection.Offers.Single(offer => offer.Id == "tools-one");
        tools.Section.Should().Be(ModuleOfferSection.Group);
        tools.IsDefault.Should().BeFalse();
        tools.IsOptional.Should().BeTrue();
        tools.Group.Should().Be("Tools");
        tools.Installed.Should().BeTrue();
        tools.InstalledVersion.Should().Be("1.0.0");
        tools.UpdateAvailable.Should().BeTrue();
        tools.Platforms.Should().Equal("linux", "windows");
        tools.Tags.Should().Equal("editor", "tool");
        tools.Triggers.Should().Equal("app-installed:epic", "app-installed:steam");
        tools.Dependencies.Select(dependency => dependency.Id).Should().Equal("base", "helper");
        tools.Dependencies[0].Range.Should().Be("^1.0.0");
        tools.HasDependencies.Should().BeTrue();
        tools.HasPlatforms.Should().BeTrue();
        tools.HasTags.Should().BeTrue();
        tools.HasTriggers.Should().BeTrue();

        var optional = projection.Offers.Single(offer => offer.Id == "optional");
        optional.Section.Should().Be(ModuleOfferSection.Optional);
        optional.IsOptional.Should().BeTrue();
        optional.HasGroup.Should().BeFalse();

        var available = projection.Offers.Single(offer => offer.Id == "available");
        available.Section.Should().Be(ModuleOfferSection.Available);
        available.IsDefault.Should().BeFalse();
        available.IsOptional.Should().BeFalse();
        available.HasGroup.Should().BeFalse();

        var whitespace = projection.Offers.Single(offer => offer.Id == "whitespace-group");
        whitespace.Section.Should().Be(ModuleOfferSection.Available);
        whitespace.HasGroup.Should().BeFalse();
        whitespace.Group.Should().BeNull();
    }

    [Fact]
    public async Task Projections_follow_paging_stale_restart_refresh_and_selection_without_changing_existing_state()
    {
        var api = new ScriptedApplicationApi();
        var listCalls = 0;
        api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref listCalls);
            var cursor = query.Page?.Cursor;
            if (cursor == "c1")
                throw new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "stale cursor"));
            return call switch
            {
                1 => Task.FromResult(ModuleTestData.Page(
                    [ModuleTestData.Info("bundled-a", distribution: "bundled", origin: "bundled")],
                    "c1",
                    Stamp0,
                    warnings: ["first"],
                    duplicateIds: ["bundled-a"])),
                3 => Task.FromResult(ModuleTestData.Page(
                    [
                        ModuleTestData.Info("bundled-b", distribution: "bundled", origin: "bundled"),
                        ModuleTestData.Info("registry-c", distribution: "registry", origin: "user"),
                    ],
                    null,
                    new StateStamp("gen-1", 1, "epoch-1"),
                    warnings: ["restarted"],
                    duplicateIds: ["registry-c"])),
                _ => Task.FromResult(ModuleTestData.Page(
                    [ModuleTestData.Info("registry-d", distribution: "registry", origin: "user")],
                    null,
                    new StateStamp("gen-1", 2, "epoch-1"),
                    audit: ModuleTestData.Audit(healthy: false, notes: ["refreshed note"]),
                    warnings: ["refreshed"])),
            };
        };
        api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(
                    moduleId,
                    distribution: "registry",
                    origin: "user"),
                "gen-1",
                1));
        };
        using var modules = new ModulesViewModel(api, pageSize: 2);

        await modules.LoadInstalledAsync();

        var first = modules.InstalledProjection;
        first.Count.Should().Be(1);
        first.BundledCount.Should().Be(1);
        first.RegistryCount.Should().Be(0);
        first.Groups[0].Modules.Select(module => module.Id).Should().Equal("bundled-a");
        first.Groups[1].HasModules.Should().BeFalse();
        first.Warnings.Should().Equal("first");
        first.HasDuplicates.Should().BeTrue();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("bundled-a");
        modules.InstalledHasMore.Should().BeTrue();
        modules.InstalledNextCursor.Should().Be("c1");

        await modules.LoadMoreInstalledAsync();

        listCalls.Should().Be(3, "the stale cursor restarts from the first page");
        var restarted = modules.InstalledProjection;
        restarted.Count.Should().Be(2);
        restarted.BundledCount.Should().Be(1);
        restarted.RegistryCount.Should().Be(1);
        restarted.Groups[0].Modules.Select(module => module.Id).Should().Equal("bundled-b");
        restarted.Groups[1].Modules.Select(module => module.Id).Should().Equal("registry-c");
        restarted.Warnings.Should().Equal("restarted");
        restarted.DuplicateIds.Should().Equal("registry-c");
        restarted.Modules.Single(module => module.Id == "registry-c").IsDuplicate.Should().BeTrue();
        modules.InstalledHasMore.Should().BeFalse();
        modules.InstalledError.Should().BeNull();

        await modules.SelectModuleAsync("registry-c");

        modules.SelectedModuleId.Should().Be("registry-c");
        modules.SelectedModule.Should().NotBeNull();
        var selectedRow = modules.SelectedModuleRow!;
        selectedRow.Id.Should().Be("registry-c");
        selectedRow.Group.Should().Be(ModuleInstallGroup.Registry);
        selectedRow.IsSelected.Should().BeTrue();
        selectedRow.IsDuplicate.Should().BeTrue();
        selectedRow.AuditHealthy.Should().BeTrue();
        modules.InstalledProjection.Modules
            .Single(module => module.Id == "registry-c")
            .IsSelected.Should().BeTrue();

        await modules.RefreshAsync();

        listCalls.Should().Be(4);
        var refreshed = modules.InstalledProjection;
        refreshed.Count.Should().Be(1);
        refreshed.RegistryCount.Should().Be(1);
        refreshed.Modules[0].Id.Should().Be("registry-d");
        refreshed.Warnings.Should().Equal("refreshed");
        refreshed.HasAuditIssues.Should().BeTrue();
        modules.SelectedModuleId.Should().Be("registry-c");
        modules.SelectedModuleRow!.IsSelected.Should().BeTrue();
        modules.SelectedModuleRow.AuditHealthy.Should().BeFalse();

        modules.ClearSelection();

        modules.SelectedModuleRow.Should().BeNull();
        modules.InstalledProjection.Modules[0].IsSelected.Should().BeFalse();
        modules.ActiveTab.Should().Be(ModulesTab.Installed);
    }
}
