using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Input;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ModulesManagerHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ModuleInfo Module(
        string id,
        string version = "1.0.0",
        string kind = ModuleKinds.Game,
        string distribution = "bundled",
        string origin = "user",
        string root = "/bundle/modules",
        bool signed = true,
        string? verification = null,
        string? healthState = "Loaded",
        IReadOnlyList<string>? healthErrors = null,
        IReadOnlyList<string>? permissions = null,
        IReadOnlyList<string>? settings = null,
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyList<ModuleGameContribution>? games = null) =>
        new(
            Id: id,
            Version: version,
            Kind: kind,
            Distribution: distribution,
            Execution: "in-process",
            Origin: origin,
            Root: root,
            Directory: root.TrimEnd('/') + "/" + id,
            Entry: id + ".dll",
            Assembly: id + ".dll",
            Signed: signed,
            Verification: verification ?? (signed ? "verified" : "unsigned"),
            Permissions: permissions ?? ["filesystem:read"],
            Settings: settings ?? ["sample-setting"],
            Capabilities: capabilities ?? ["sample:status"],
            Games: games ??
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["steam"] = "42" },
                    "fixture.exe",
                    ["data"],
                    ["java"]),
            ],
            Health: healthState is null
                ? null
                : new ModuleHealthState(
                    id,
                    healthState,
                    healthErrors ?? [],
                    new Dictionary<string, string>(StringComparer.Ordinal)));

    private static ModuleAuditSummary Audit(bool healthy = false) =>
        new(
            Healthy: healthy,
            Errors: healthy ? [] : ["trust store needs rotation"],
            Notes: ["audit note"],
            Revocation: "none",
            TrustStore: "test",
            TrustStorePath: "/trust",
            TrustRecords: 2);

    private static ModuleOffer Offer(
        string id,
        string version,
        string displayName,
        bool optional = false,
        bool defaultOffer = false,
        string? group = null,
        bool installed = false,
        string? installedVersion = null,
        bool updateAvailable = false,
        IReadOnlyList<string>? platforms = null,
        IReadOnlyList<string>? tags = null,
        IReadOnlyList<string>? triggers = null,
        IReadOnlyList<ModuleOfferDependency>? dependencies = null) =>
        new(
            id,
            version,
            ModuleKinds.Extension,
            displayName,
            displayName + " summary.",
            Optional: optional,
            Default: defaultOffer,
            Group: group,
            Tags: tags ?? [],
            Platforms: platforms ?? [],
            Dependencies: dependencies ?? [],
            PackageUrl: $"https://example.invalid/{id}.tar.gz",
            Sha256: new string('a', 64),
            License: "MIT",
            Homepage: $"https://example.invalid/{id}",
            Source: "fixture",
            Installed: installed,
            InstalledVersion: installedVersion,
            UpdateAvailable: updateAvailable)
        {
            Triggers = triggers ?? [],
        };

    private static ModulesView FindModulesView(UiTestHost host)
    {
        host.Window.Should().NotBeNull("the headless test host must show the main window");
        return host.Window!.GetVisualDescendants()
            .OfType<ModulesView>()
            .Single();
    }

    private static IReadOnlyList<string> RenderedTexts(ModulesView view) =>
        view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToArray();

    private static async Task<UiTestHost> NavigateModulesAsync(
        ScriptedApplicationApi api,
        Func<ModulesScreenViewModel, bool>? loaded = null)
    {
        var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateModulesCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.IsModulesActive
                && host.ViewModel.Modules.HasLoadedInstalled
                && (loaded?.Invoke(host.ViewModel.Modules) ?? true));
        await host.PumpAsync();
        return host;
    }

    [AvaloniaFact]
    public async Task Modules_manager_renders_installed_and_registry_matrix_with_groups_facts_and_badges()
    {
        var api = new ScriptedApplicationApi();
        var sampleGame = Module(
            "sample-game",
            version: "1.2.0",
            kind: ModuleKinds.Game,
            distribution: "bundled",
            origin: "bundled",
            root: "/bundle/modules",
            signed: true,
            healthState: "Loaded",
            permissions: ["filesystem:read", "network:play"],
            settings: ["sample-theme"],
            capabilities: ["game:status", "sample:launch"]);
        var brokenModule = Module(
            "bundled-broken",
            version: "1.0.0",
            kind: ModuleKinds.Extension,
            distribution: "bundled",
            origin: "bundled",
            root: "/bundle/modules",
            signed: false,
            healthState: "Failed",
            healthErrors: ["plugin crash"],
            permissions: ["filesystem:write"],
            settings: [],
            capabilities: ["sample:debug"],
            games: []);
        var registryModule = Module(
            "registry-mod",
            version: "2.0.0",
            kind: ModuleKinds.Extension,
            distribution: "registry",
            origin: "user",
            root: "/user/modules",
            signed: false,
            healthState: null,
            permissions: [],
            settings: ["registry-setting"],
            capabilities: ["sample:registry"],
            games: [new ModuleGameContribution("eco:mod", "Mod Game")]);
        var audit = Audit();
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [sampleGame, brokenModule, registryModule],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/user/modules",
            ["/bundle/modules"],
            audit,
            ["inventory warning"],
            ["bundled-broken"],
            true,
            WorkspaceTestData.At));
        api.GetModule = (id, _) => Task.FromResult(new ModuleDetail(
            id == "sample-game" ? sampleGame : Module(id),
            "permissive",
            audit,
            ["detail warning"],
            true,
            Stamp.CatalogGeneration,
            Stamp.Revision)
        {
            DaemonEpoch = Stamp.DaemonEpoch,
        });
        api.QueryModuleRegistry = (_, _) => Task.FromResult(new ModuleRegistryPage(
            [
                Offer(
                    "default-pack",
                    "2.0.0",
                    "Default Pack",
                    defaultOffer: true,
                    platforms: ["linux", "windows"],
                    dependencies: [new ModuleOfferDependency("base", "^1.0.0")]),
                Offer(
                    "tools-pack",
                    "3.0.0",
                    "Tools Pack",
                    optional: true,
                    group: "Tools",
                    installed: true,
                    installedVersion: "1.0.0",
                    updateAvailable: true,
                    platforms: ["linux"],
                    tags: ["editor"],
                    dependencies:
                    [
                        new ModuleOfferDependency("sample-game", "^1.0.0"),
                        new ModuleOfferDependency("extra", "*"),
                    ]),
                Offer(
                    "optional-pack",
                    "1.0.0",
                    "Optional Pack",
                    optional: true),
                Offer(
                    "available-pack",
                    "1.5.0",
                    "Available Pack"),
            ],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "fixture",
            "Fixture Registry",
            WorkspaceTestData.At,
            WorkspaceTestData.At.AddDays(1),
            true,
            "registry cache is stale",
            [
                new ModuleRegistrySourceInfo(
                    "Fixture Registry",
                    "fixture",
                    Stale: true,
                    Warning: "child stale"),
            ],
            3));

        await using var host = await NavigateModulesAsync(
            api,
            modules => modules.InstalledModules.Count == 3);
        var modules = host.ViewModel.Modules;

        modules.CanMutate.Should().BeFalse();
        modules.CanManageUnsandboxed.Should().BeTrue();
        modules.ReadOnlyNotice.Should().Contain(ApiErrorCodes.CapabilityUnavailable);
        modules.ReadOnlyNotice.Should().Contain("Generic module install, update, remove and rollback");
        modules.ReadOnlyNotice.Should().Contain("unsandboxed");
        modules.InstalledGroups.Select(group => group.Key).Should().Equal("bundled", "registry");
        modules.InstalledGroups[0].Title.Should().Be("Bundled modules");
        modules.InstalledGroups[0].Modules.Select(item => item.Id)
            .Should().Equal("sample-game", "bundled-broken");
        modules.InstalledGroups[0].CountText.Should().Be("2 modules");
        modules.InstalledGroups[1].Title.Should().Be("Installed from registry");
        modules.InstalledGroups[1].Modules.Select(item => item.Id)
            .Should().Equal("registry-mod");
        modules.InstalledGroups[1].CountText.Should().Be("1 module");
        modules.HasWarnings.Should().BeTrue();
        modules.HasDuplicateIds.Should().BeTrue();
        modules.HasBundledRoots.Should().BeTrue();
        modules.Warnings.Should().Equal("inventory warning");
        modules.DuplicateIds.Should().Equal("bundled-broken");
        modules.BundledRoots.Should().Equal("/bundle/modules");
        modules.AuditHealthy.Should().Be("issues");
        modules.AuditErrors.Should().Contain("trust store needs rotation");
        modules.AuditNotes.Should().Contain("audit note");
        var inventoryBadgeTexts = modules.InventoryBadges.Select(badge => badge.Text).ToArray();
        inventoryBadgeTexts.Should().Contain(text => text.Contains("Audit issues"));
        inventoryBadgeTexts.Should().Contain(text => text.Contains("Duplicate ids: 1"));
        inventoryBadgeTexts.Should().Contain(text => text.Contains("Warnings: 1"));

        var sample = modules.InstalledModules[0];
        sample.IsBundled.Should().BeTrue();
        sample.IsDuplicate.Should().BeFalse();
        sample.Signed.Should().BeTrue();
        sample.Verification.Should().Be("verified");
        sample.HealthState.Should().Be("Loaded");
        sample.HasHealthErrors.Should().BeFalse();
        sample.CapabilitiesText.Should().Be("game:status, sample:launch");
        sample.SettingsText.Should().Be("sample-theme");
        sample.PermissionsText.Should().Be("filesystem:read, network:play");
        sample.Facts.Should().Contain(fact => fact.Label == "Origin" && fact.Value == "bundled");
        sample.Facts.Should().Contain(fact => fact.Label == "Root" && fact.Value == "/bundle/modules");
        sample.Facts.Should().Contain(fact => fact.Label == "Version" && fact.Value == "1.2.0");
        sample.Facts.Should().Contain(fact => fact.Label == "Kind" && fact.Value == "game");
        sample.Games.Should().ContainSingle();
        sample.Games[0].Display.Should().Be("Fixture Game (eco:fixture)");
        sample.Games[0].Details.Should().Contain("steam: 42");
        sample.Games[0].Details.Should().Contain("executable: fixture.exe");
        sample.Games[0].Details.Should().Contain("roots: data");
        sample.Games[0].Details.Should().Contain("tools: java");
        sample.Badges.Select(badge => badge.Text).Should().Contain(
            ["Signed · verified", "Health: Loaded", "Audit issues"]);

        var broken = modules.InstalledModules[1];
        broken.IsDuplicate.Should().BeTrue();
        broken.Signed.Should().BeFalse();
        broken.HasHealthErrors.Should().BeTrue();
        broken.HealthErrors.Should().Be("plugin crash");
        broken.Badges.Select(badge => badge.Text).Should().Contain(
            ["Duplicate id", "Unsigned · unsigned", "Health: Failed (1 error)", "Audit issues"]);

        var registry = modules.InstalledModules[2];
        registry.IsBundled.Should().BeFalse();
        registry.Games.Should().ContainSingle();
        registry.Games[0].Display.Should().Be("Mod Game (eco:mod)");
        registry.HealthState.Should().BeEmpty();
        registry.CapabilitiesText.Should().Be("sample:registry");
        registry.Badges.Select(badge => badge.Text).Should().Contain(
            ["Unsigned · unsigned", "Health not observed", "Audit issues"]);

        var installedView = FindModulesView(host);
        var installedTexts = RenderedTexts(installedView);
        installedTexts.Should().Contain(
        [
            "Module Manager",
            "Module capabilities",
            "Installed modules",
            "Bundled modules",
            "Installed from registry",
            "sample-game",
            "Fixture Game (eco:fixture)",
            "Capabilities",
            "game:status, sample:launch",
            "sample-theme",
            "filesystem:read, network:play",
            "Duplicate id",
            "Health: Failed (1 error)",
            "Audit issues",
            "inventory warning",
            "bundled-broken",
            "registry-mod",
        ]);
        installedTexts.Should().Contain(text => text.Contains(ApiErrorCodes.CapabilityUnavailable));
        installedTexts.Should().Contain(text => text.Contains("steam: 42"));
        installedTexts.Should().Contain(text => text.Contains("trust store needs rotation"));
        installedTexts.Should().Contain(text => text.Contains("audit note"));
        var detailsButtons = installedView.GetVisualDescendants().OfType<Button>()
            .Where(button => string.Equals(button.Content?.ToString(), "Details", StringComparison.Ordinal))
            .ToArray();
        detailsButtons.Should().HaveCount(3);
        detailsButtons.Select(AutomationProperties.GetName).Should().Contain(
        [
            "Inspect details for module sample-game",
            "Inspect details for module bundled-broken",
            "Inspect details for module registry-mod",
        ]);

        await modules.SelectModuleAsync("sample-game");
        await host.PumpUntilAsync(() =>
            modules.HasSelectedModule
            && modules.SelectedModuleDetails is not null
            && modules.SelectedModuleDetails.Id == "sample-game");
        modules.SelectedModuleDetails!.Games.Should().ContainSingle();
        modules.SelectedModuleDetails.Badges.Select(badge => badge.Text)
            .Should().Contain(["Signed · verified", "Selected"]);
        modules.SelectedAuditSummary.Should().Be("audit issues");
        modules.SelectedWarnings.Should().Equal("detail warning");
        await host.PumpAsync();
        var selectedTexts = RenderedTexts(installedView);
        selectedTexts.Should().Contain("Selected module");
        selectedTexts.Should().Contain("detail warning");

        await modules.SelectTabAsync(ModulesTab.Registry);
        await host.PumpUntilAsync(() =>
            modules.IsRegistryTab
            && modules.HasLoadedRegistry
            && modules.RegistryOffers.Count == 4);
        modules.RegistryGroups.Select(group => group.Title).Should().Equal(
            "Default offers",
            "Tools",
            "Optional offers",
            "Available offers");
        modules.RegistryGroups[0].Offers.Select(offer => offer.Id)
            .Should().Equal("default-pack");
        modules.RegistryGroups[1].Offers.Select(offer => offer.Id)
            .Should().Equal("tools-pack");
        modules.RegistryGroups[2].Offers.Select(offer => offer.Id)
            .Should().Equal("optional-pack");
        modules.RegistryGroups[3].Offers.Select(offer => offer.Id)
            .Should().Equal("available-pack");
        modules.RegistryGroups[1].Subtitle.Should().Contain("Tools");
        modules.RegistryName.Should().Be("Fixture Registry");
        modules.RegistrySource.Should().Be("fixture");
        modules.RegistryStale.Should().BeTrue();
        modules.RegistryWarning.Should().Be("registry cache is stale");
        modules.RegistryHiddenForPlatform.Should().Be("3");
        modules.HasRegistrySources.Should().BeTrue();
        modules.RegistrySources.Should().ContainSingle();
        modules.RegistrySources[0].Name.Should().Be("Fixture Registry");
        modules.RegistrySources[0].StateText.Should().Be("stale");
        modules.RegistrySources[0].Warning.Should().Be("child stale");

        var defaultOffer = modules.RegistryOffers[0];
        defaultOffer.Id.Should().Be("default-pack");
        defaultOffer.IsDefault.Should().BeTrue();
        defaultOffer.IsOptional.Should().BeFalse();
        defaultOffer.Installed.Should().BeFalse();
        defaultOffer.HasDependencies.Should().BeTrue();
        defaultOffer.Dependencies.Select(dependency => dependency.Text)
            .Should().Equal("base ^1.0.0");
        defaultOffer.PlatformsText.Should().Be("linux, windows");
        defaultOffer.StateText.Should().Be("Not installed");
        defaultOffer.Badges.Select(badge => badge.Text).Should().Contain(
            ["Default", "Not installed"]);

        var tools = modules.RegistryOffers[1];
        tools.Id.Should().Be("tools-pack");
        tools.IsDefault.Should().BeFalse();
        tools.IsOptional.Should().BeTrue();
        tools.HasGroup.Should().BeTrue();
        tools.Group.Should().Be("Tools");
        tools.Installed.Should().BeTrue();
        tools.InstalledVersion.Should().Be("1.0.0");
        tools.UpdateAvailable.Should().BeTrue();
        tools.StateText.Should().Be("Update available from 1.0.0");
        tools.PlatformsText.Should().Be("linux");
        tools.TagsText.Should().Be("editor");
        tools.Dependencies.Select(dependency => dependency.Text)
            .Should().Equal("sample-game ^1.0.0", "extra");
        tools.Badges.Select(badge => badge.Text).Should().Contain(
            ["Optional", "Group: Tools", "Installed 1.0.0", "Update available"]);

        var optional = modules.RegistryOffers[2];
        optional.IsOptional.Should().BeTrue();
        optional.PlatformsText.Should().Be("All platforms");
        optional.HasDependencies.Should().BeFalse();

        await host.PumpAsync();
        var registryTexts = RenderedTexts(installedView);
        registryTexts.Should().Contain(
        [
            "Registry offers",
            "Default offers",
            "Tools",
            "Optional offers",
            "Available offers",
            "Default Pack",
            "Tools Pack",
            "Optional Pack",
            "Available Pack",
            "Default",
            "Optional",
            "Group: Tools",
            "Update available from 1.0.0",
            "base ^1.0.0",
            "sample-game ^1.0.0",
            "extra",
            "linux, windows",
            "All platforms",
            "Fixture Registry",
            "fixture",
            "registry cache is stale",
            "child stale",
            "Hidden for platform",
            "3",
            "None",
        ]);
    }

    [AvaloniaFact]
    public async Task Modules_manager_marks_failed_quarantined_and_degraded_health_by_state_and_errors()
    {
        var api = new ScriptedApplicationApi();
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [
                Module("failed-empty", healthState: "failed", healthErrors: []),
                Module("quarantined-empty", healthState: "quarantined", healthErrors: []),
                Module("degraded-empty", healthState: "degraded", healthErrors: []),
                Module("unknown-empty", healthState: "unknown", healthErrors: []),
                Module("loaded-empty", healthState: "loaded", healthErrors: []),
                Module("resolved-empty", healthState: "resolved", healthErrors: []),
                Module("loaded-errors", healthState: "loaded", healthErrors: ["activation failed"]),
            ],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/bundle/modules",
            ["/bundle/modules"],
            Audit(healthy: true),
            [],
            [],
            true,
            WorkspaceTestData.At));
        await using var host = await NavigateModulesAsync(
            api,
            modules => modules.InstalledModules.Count == 7);
        var modules = host.ViewModel.Modules;

        static ModuleBadgeViewModel HealthBadge(ModuleInstalledItemViewModel row) =>
            row.Badges.Single(badge => badge.Text.StartsWith("Health", StringComparison.Ordinal));

        HealthBadge(modules.InstalledModules[0]).Text.Should().Be("Health: failed");
        HealthBadge(modules.InstalledModules[0]).Error.Should().BeTrue();
        HealthBadge(modules.InstalledModules[0]).Positive.Should().BeFalse();
        HealthBadge(modules.InstalledModules[0]).Warning.Should().BeFalse();

        HealthBadge(modules.InstalledModules[1]).Text.Should().Be("Health: quarantined");
        HealthBadge(modules.InstalledModules[1]).Error.Should().BeTrue();

        HealthBadge(modules.InstalledModules[2]).Text.Should().Be("Health: degraded");
        HealthBadge(modules.InstalledModules[2]).Warning.Should().BeTrue();
        HealthBadge(modules.InstalledModules[2]).Error.Should().BeFalse();
        HealthBadge(modules.InstalledModules[2]).Positive.Should().BeFalse();

        HealthBadge(modules.InstalledModules[3]).Text.Should().Be("Health: unknown");
        HealthBadge(modules.InstalledModules[3]).Warning.Should().BeTrue();

        HealthBadge(modules.InstalledModules[4]).Text.Should().Be("Health: loaded");
        HealthBadge(modules.InstalledModules[4]).Positive.Should().BeTrue();
        HealthBadge(modules.InstalledModules[4]).Error.Should().BeFalse();
        HealthBadge(modules.InstalledModules[4]).Warning.Should().BeFalse();

        HealthBadge(modules.InstalledModules[5]).Text.Should().Be("Health: resolved");
        HealthBadge(modules.InstalledModules[5]).Positive.Should().BeTrue();

        HealthBadge(modules.InstalledModules[6]).Text.Should().Be("Health: loaded (1 error)");
        HealthBadge(modules.InstalledModules[6]).Error.Should().BeTrue();

        var view = FindModulesView(host);
        await host.PumpAsync();
        RenderedTexts(view).Should().Contain(["Health: failed", "Health: degraded", "Health: loaded"]);
        var failedBadge = view.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Child is TextBlock block && block.Text == "Health: failed");
        failedBadge.Classes.Should().Contain("error");
        failedBadge.Classes.Should().NotContain("positive");
        var degradedBadge = view.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Child is TextBlock block && block.Text == "Health: degraded");
        degradedBadge.Classes.Should().Contain("warning");
        degradedBadge.Classes.Should().NotContain("positive");
    }

    [AvaloniaFact]
    public async Task Modules_manager_exposes_no_mutation_commands_or_fake_controls()
    {
        var api = new ScriptedApplicationApi();
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [Module("sample-game")],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/bundle/modules",
            ["/bundle/modules"],
            Audit(healthy: true),
            [],
            [],
            true,
            WorkspaceTestData.At));
        await using var host = await NavigateModulesAsync(api);
        var modules = host.ViewModel.Modules;

        modules.CanMutate.Should().BeFalse();
        modules.CanManageUnsandboxed.Should().BeTrue();
        var mutationPattern = new Regex(
            "install(?!ed)|uninstall|update|disable|enable|remove|rollback|mutate",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        typeof(ModulesScreenViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => typeof(ICommand).IsAssignableFrom(property.PropertyType))
            .Select(property => property.Name)
            .Should().NotContain(name => mutationPattern.IsMatch(name));
        typeof(ModulesScreenViewModel)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName)
            .Select(method => method.Name)
            .Should().NotContain(name => mutationPattern.IsMatch(name));
        typeof(ModuleInstalledItemViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => typeof(ICommand).IsAssignableFrom(property.PropertyType))
            .Select(property => property.Name)
            .Should().Equal(nameof(ModuleInstalledItemViewModel.SelectCommand));

        var view = FindModulesView(host);
        await host.PumpAsync();
        var buttons = view.GetVisualDescendants().OfType<Button>().ToArray();
        buttons.Should().NotBeEmpty();
        foreach (var button in buttons)
        {
            var content = button.Content?.ToString() ?? string.Empty;
            mutationPattern.IsMatch(content).Should().BeFalse(
                $"the read-only module manager must not expose a generic mutation control named '{content}'");
        }
        RenderedTexts(view).Should().Contain("Module capabilities");
        RenderedTexts(view).Should().Contain(
            "Generic install, update, remove and enable/disable controls remain unavailable until the typed module mutation API exposes them. Per-module unsandboxed grant and revoke are available for the selected installed module through reviewed plan and consent; this screen never invokes a CLI fallback.");
        RenderedTexts(view).Should().Contain(text => text.Contains(ApiErrorCodes.CapabilityUnavailable));
        modules.SelectedModuleDetails.Should().BeNull();
    }

    [AvaloniaFact]
    public async Task Modules_manager_handles_loading_error_empty_and_detail_states()
    {
        var api = new ScriptedApplicationApi();
        api.QueryModules = (_, _) => Task.FromException<ModulesPage>(
            new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "module capability unavailable")));
        var host = await UiTestHost.CreateAsync(api);
        await using (host)
        {
            host.ViewModel.NavigateModulesCommand.Execute(null);
            await host.AwaitProjectedAsync(
                host.Shell.LastModulesActivation,
                () => host.ViewModel.IsModulesActive
                    && host.ViewModel.Modules.HasInstalledError);
            await host.PumpAsync();
            var modules = host.ViewModel.Modules;
            modules.HasInstalledError.Should().BeTrue();
            modules.InstalledError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
            modules.IsInstalledEmpty.Should().BeFalse();
            modules.InstalledGroups.Should().HaveCount(2);
            var view = FindModulesView(host);
            var errorTexts = RenderedTexts(view);
            errorTexts.Should().Contain(text => text.Contains("module capability unavailable"));
            errorTexts.Should().Contain(text => text.Contains(ApiErrorCodes.CapabilityUnavailable));

            var gate = new TaskCompletionSource<ModulesPage>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            api.QueryModules = (_, _) => gate.Task;
            var refresh = modules.RefreshAsync();
            await host.PumpUntilAsync(() => modules.IsLoadingInstalled);
            modules.IsInitialLoadingInstalled.Should().BeTrue();
            modules.IsRefreshingInstalled.Should().BeFalse();
            await host.PumpAsync();
            RenderedTexts(view).Should().Contain("Loading installed modules...");
            gate.SetResult(new ModulesPage(
                [],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch,
                "permissive",
                "/bundle/modules",
                ["/bundle/modules"],
                Audit(healthy: true),
                [],
                [],
                false,
                WorkspaceTestData.At));
            await refresh.WaitAsync(TimeSpan.FromSeconds(8));
            await host.PumpUntilAsync(() =>
                modules.IsInstalledEmpty && !modules.HasInstalledError);
            modules.InstalledError.Should().BeNull();
            modules.IsInitialLoadingInstalled.Should().BeFalse();
            modules.InventoryBadges.Select(badge => badge.Text)
                .Should().Contain(["Health unavailable", "Audit healthy"]);
            await host.PumpAsync();
            RenderedTexts(view).Should().Contain("No installed modules.");
            modules.SelectedModuleDetails.Should().BeNull();
            RenderedTexts(view).Should().Contain(
                "Select Details on an installed module to inspect its full projection.");
        }
    }

    [AvaloniaFact]
    public async Task Modules_manager_projects_background_state_changes_only_on_the_ui_thread()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost? host = null;
        var calls = 0;
        api.QueryModules = (_, _) =>
        {
            var call = Interlocked.Increment(ref calls);
            var stamp = host?.Composition.State.CurrentStamp ?? Stamp;
            return Task.FromResult(new ModulesPage(
                [Module("thread-module", version: call == 1 ? "1.0.0" : "2.0.0")],
                null,
                stamp.CatalogGeneration,
                stamp.Revision,
                stamp.DaemonEpoch,
                "permissive",
                "/bundle/modules",
                ["/bundle/modules"],
                Audit(healthy: true),
                [],
                [],
                true,
                WorkspaceTestData.At));
        };
        await using var created = await UiTestHost.CreateAsync(api);
        host = created;
        await host.AwaitProjectedAsync(host.Shell.LastLibraryActivation);
        Interlocked.Exchange(ref calls, 0);
        host.ViewModel.NavigateModulesCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.IsModulesActive
                && host.ViewModel.Modules.HasLoadedInstalled);
        await host.PumpAsync();
        var modules = host.ViewModel.Modules;
        modules.InstalledModules.Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");

        var offThread = new List<string>();
        var uiThreadEvents = 0;
        void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (Dispatcher.UIThread.CheckAccess())
                Interlocked.Increment(ref uiThreadEvents);
            else
                lock (offThread)
                    offThread.Add(args.PropertyName ?? "<all>");
        }

        modules.PropertyChanged += Observe;
        try
        {
            await Task.Run(() => host.Feed.Emit(new DomainChangedEvent(
                1,
                WorkspaceTestData.At,
                "modules",
                "thread-module")
            {
                DaemonEpoch = Stamp.DaemonEpoch,
            }));
            await host.PumpUntilAsync(() =>
                modules.InstalledModules.Any(item => item.Version == "2.0.0")
                && host.Composition.State.CurrentStamp == new StateStamp("gen-1", 1, "epoch-1"));
        }
        finally
        {
            modules.PropertyChanged -= Observe;
        }

        offThread.Should().BeEmpty("Core notifications must be marshaled to the UI thread before projection");
        uiThreadEvents.Should().BeGreaterThan(0);
        modules.InstalledGroups[0].Modules[0].Version.Should().Be("2.0.0");
    }

    [AvaloniaFact]
    public async Task Modules_manager_adapts_between_wide_and_compact_layouts()
    {
        var api = new ScriptedApplicationApi();
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [Module("layout-module")],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/bundle/modules",
            ["/bundle/modules"],
            Audit(healthy: true),
            [],
            [],
            true,
            WorkspaceTestData.At));
        await using var host = await NavigateModulesAsync(api);
        var view = FindModulesView(host);
        var installedGrid = view.FindControl<Grid>("InstalledGrid");
        var detailPanel = view.FindControl<Border>("InstalledDetailPanel");
        installedGrid.Should().NotBeNull();
        detailPanel.Should().NotBeNull();
        await host.PumpAsync();

        view.IsCompactLayout.Should().BeFalse("the default 1280px window provides a wide layout");
        installedGrid!.ColumnDefinitions.Count.Should().Be(2);
        Grid.GetColumn(detailPanel!).Should().Be(1);
        Grid.GetRow(detailPanel!).Should().Be(0);

        host.Window!.Width = 900;
        host.Window.Height = 700;
        await host.PumpUntilAsync(() => view.IsCompactLayout);
        installedGrid.ColumnDefinitions.Count.Should().Be(1);
        Grid.GetColumn(detailPanel!).Should().Be(0);
        Grid.GetRow(detailPanel!).Should().Be(1);

        host.Window.Width = 1440;
        host.Window.Height = 900;
        await host.PumpUntilAsync(() => !view.IsCompactLayout);
        installedGrid.ColumnDefinitions.Count.Should().Be(2);
        Grid.GetColumn(detailPanel!).Should().Be(1);
        Grid.GetRow(detailPanel!).Should().Be(0);
    }
}
