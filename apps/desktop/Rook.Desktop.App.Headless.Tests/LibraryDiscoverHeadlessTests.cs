using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class LibraryDiscoverHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static ModuleOffer GameOffer(
        string id,
        string displayName,
        bool installed = false,
        string? installedVersion = null,
        IReadOnlyList<string>? tags = null) =>
        new(
            id,
            "1.0.0",
            ModuleKinds.Game,
            displayName,
            displayName + " summary.",
            Optional: false,
            Default: false,
            Group: "games",
            Tags: tags ?? [],
            Platforms: ["linux"],
            Dependencies: [],
            PackageUrl: $"https://example.invalid/{id}.tar.gz",
            Sha256: new string('a', 64),
            License: "MIT",
            Homepage: $"https://example.invalid/{id}",
            Source: "fixture",
            Installed: installed,
            InstalledVersion: installedVersion,
            UpdateAvailable: false)
        {
            Triggers = [],
        };

    private static void ConfigureLibrary(
        ScriptedApplicationApi api,
        IReadOnlyList<GameCard> cards,
        IReadOnlyList<ModuleOffer> offers)
    {
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.SnapshotAt(cards, Stamp));
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/tmp/modules",
            [],
            new ModuleAuditSummary(
                true,
                [],
                [],
                "none",
                "test",
                "/tmp/trust",
                0),
            [],
            [],
            true,
            WorkspaceTestData.At));
        api.QueryModuleRegistry = (_, _) => Task.FromResult(new ModuleRegistryPage(
            offers,
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "fixture",
            "Fixture Registry",
            WorkspaceTestData.At,
            WorkspaceTestData.At.AddDays(1),
            false,
            null,
            [],
            0));
    }

    private static LibraryView FindLibraryView(UiTestHost host) =>
        host.Window!.GetVisualDescendants().OfType<LibraryView>().Single();

    private static DiscoverView FindDiscoverView(UiTestHost host) =>
        host.Window!.GetVisualDescendants().OfType<DiscoverView>().Single();

    private static IReadOnlyList<string> RenderedTexts(Control view) =>
        view.GetVisualDescendants()
            .OfType<TextBlock>()
            .Select(block => block.Text ?? string.Empty)
            .Where(text => text.Length > 0)
            .ToArray();

    private static async Task<UiTestHost> OpenLibraryAsync(ScriptedApplicationApi api)
    {
        var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateLibraryCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    private static async Task<UiTestHost> OpenDiscoverAsync(ScriptedApplicationApi api)
    {
        var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateDiscoverCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastDiscoverActivation,
            () => host.ViewModel.IsDiscoverActive && host.ViewModel.Discover.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    [AvaloniaFact]
    public async Task Library_lists_only_installed_games_by_default_and_search_adds_bounded_discover_matches()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(
            api,
            [WorkspaceTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [
                GameOffer("rimworld", "RimWorld", installed: true, installedVersion: "0.1.0"),
                GameOffer("hytale", "Hytale", tags: ["fantasy"]),
            ]);
        await using var host = await OpenLibraryAsync(api);

        host.ViewModel.Library.InstalledGames.Should().ContainSingle()
            .Which.DisplayName.Should().Be("RimWorld");
        host.ViewModel.Library.DiscoverMatches.Should().BeEmpty(
            "Library must not show the available registry catalog when the search is empty");
        host.ViewModel.Library.HasDiscoverMatches.Should().BeFalse();
        host.ViewModel.Library.IsEmpty.Should().BeFalse();
        host.Shell.Library.InstalledGames.Should().ContainSingle();
        host.Shell.Library.AvailableGames.Select(row => row.OfferId).Should().Equal("hytale");
        var texts = RenderedTexts(FindLibraryView(host));
        texts.Should().Contain("RimWorld");
        texts.Should().NotContain(text => text.Contains("Hytale"));
        texts.Should().NotContain("Available games");

        host.ViewModel.Library.SearchText = "hytale";
        await host.PumpAsync();
        host.ViewModel.Library.InstalledGames.Should().BeEmpty();
        host.ViewModel.Library.HasNoMatches.Should().BeTrue();
        host.ViewModel.Library.DiscoverMatches.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Hytale");
        RenderedTexts(FindLibraryView(host)).Should().Contain("Found in Discover");

        host.ViewModel.Library.SearchText = string.Empty;
        await host.PumpAsync();
        host.ViewModel.Library.DiscoverMatches.Should().BeEmpty();
        host.ViewModel.Library.InstalledGames.Should().ContainSingle();
    }

    [AvaloniaFact]
    public async Task Library_empty_state_find_games_cta_navigates_to_discover_without_listing_offers()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [], [GameOffer("hytale", "Hytale")]);
        await using var host = await OpenLibraryAsync(api);

        host.ViewModel.Library.IsEmpty.Should().BeTrue();
        host.ViewModel.Library.HasInstalledGames.Should().BeFalse();
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        var libraryTexts = RenderedTexts(FindLibraryView(host));
        libraryTexts.Should().Contain("No installed games yet.");
        libraryTexts.Should().NotContain(text => text.Contains("Hytale"));
        var button = FindLibraryView(host).GetVisualDescendants().OfType<Button>()
            .Single(item => string.Equals(item.Content?.ToString(), "Find games", StringComparison.Ordinal));
        button.Command.Should().NotBeNull();

        button.Command!.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastDiscoverActivation,
            () => host.ViewModel.IsDiscoverActive
                && host.ViewModel.Discover.HasLoaded
                && host.ViewModel.Discover.AvailableGames.Count == 1);
        await host.PumpAsync();

        host.Shell.CurrentRoute.Should().Be(new DiscoverRoute());
        host.ViewModel.IsLibraryActive.Should().BeFalse();
        host.ViewModel.IsDiscoverActive.Should().BeTrue();
        host.ViewModel.RouteToken.Should().Be("discover");
        host.ViewModel.Discover.AvailableGames.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Hytale");
        var discoverTexts = RenderedTexts(FindDiscoverView(host));
        discoverTexts.Should().Contain("Available games");
        discoverTexts.Should().Contain("Hytale");
    }

    [AvaloniaFact]
    public async Task Library_in_place_refresh_shows_refreshing_not_initial_loading()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(
            api,
            [WorkspaceTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [GameOffer("rimworld", "RimWorld", installed: true, installedVersion: "0.1.0")]);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blockOverview = 0;
        var baseGetOverview = api.GetOverview!;
        api.GetOverview = async (query, ct) =>
        {
            if (Volatile.Read(ref blockOverview) != 0)
                await refreshGate.Task.WaitAsync(ct).ConfigureAwait(false);
            return await baseGetOverview(query, ct).ConfigureAwait(false);
        };
        await using var host = await OpenLibraryAsync(api);

        host.ViewModel.Library.IsInitialLoading.Should().BeFalse();
        host.ViewModel.Library.IsRefreshing.Should().BeFalse();
        Volatile.Write(ref blockOverview, 1);
        var refresh = host.ViewModel.Library.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => host.ViewModel.Library.IsRefreshing);

        host.ViewModel.Library.IsLoading.Should().BeTrue();
        host.ViewModel.Library.IsInitialLoading.Should().BeFalse(
            "an in-place refresh must not show the initial loading message");
        var libraryView = FindLibraryView(host);
        libraryView.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => string.Equals(block.Text, "Loading library...", StringComparison.Ordinal))
            .IsVisible.Should().BeFalse();
        libraryView.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => string.Equals(block.Text, "Refreshing library...", StringComparison.Ordinal))
            .IsVisible.Should().BeTrue();

        refreshGate.TrySetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() =>
            !host.ViewModel.Library.IsRefreshing && !host.ViewModel.Library.IsLoading);
        host.ViewModel.Library.IsInitialLoading.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Discover_offer_install_opens_core_plan_consent_dialog()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [], [GameOffer("hytale", "Hytale")]);
        await using var host = await OpenDiscoverAsync(api);

        host.ViewModel.Discover.AvailableGames.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Hytale");
        host.ViewModel.ConsentDialog.Should().BeNull();
        var install = FindDiscoverView(host).GetVisualDescendants().OfType<Button>()
            .Single(button => string.Equals(button.Content?.ToString(), "Install", StringComparison.Ordinal));
        install.Command.Should().NotBeNull();

        install.Command!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);

        var dialog = host.ViewModel.ConsentDialog!;
        dialog.Title.Should().Be("Install Hytale");
        dialog.Description.Should().Contain("signed module install plan");
        host.ViewModel.HasConsentDialog.Should().BeTrue();
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpAsync();
        dialog.Title.Should().Be("Install Hytale");

        dialog.Close();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
    }
}
