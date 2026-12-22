using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.Input;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;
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
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.ViewModel.CanGoBack.Should().BeFalse();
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
    public async Task Play_ignores_library_filters_remembers_each_group_and_returns_from_the_library_tile()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [
            WorkspaceTestData.Card("eco:first", "Atlas"),
            WorkspaceTestData.Card("eco:other", "Crossing"),
            WorkspaceTestData.Card("eco:missing", "Delta", installState: LauncherGameInstallState.NotInstalled),
        ], []);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
        await using var host = await OpenLibraryAsync(api);
        var window = (MainWindow)host.Window!;
        host.ViewModel.Library.SearchText = "Delta";
        window.HandlePad(PadKey.Back);
        var play = host.ViewModel.Play;
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && play.Current != null);
        play.Current!.DisplayName.Should().Be("Atlas");
        window.HandlePad(PadKey.Right);
        play.Current!.DisplayName.Should().Be("Crossing");
        window.HandlePad(PadKey.Next);
        play.Current!.DisplayName.Should().Be("Atlas");
        window.HandlePad(PadKey.Previous);
        play.Current!.DisplayName.Should().Be("Crossing");
        window.HandlePad(PadKey.Right);
        play.AcceptLabel.Should().Be("Library");
        window.HandlePad(PadKey.Back);
        play.Current!.DisplayName.Should().Be("Crossing");
        play.Search("Delta");
        play.HasGame.Should().BeFalse();
        window.HandlePad(PadKey.Back);
        play.Current!.DisplayName.Should().Be("Crossing");
        host.ViewModel.Library.SearchText.Should().Be("Delta");
        window.HandlePad(PadKey.Right);
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
    }

    [AvaloniaFact]
    public async Task Play_target_choice_reaches_preview_and_controller_requires_explicit_consent()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>(
            [WorkspaceTestData.Target("eco:test", "one", active: true), WorkspaceTestData.Target("eco:test", "two")], null, Stamp));
        LaunchCommand? preview = null;
        api.PreviewLaunch = (command, _) =>
        {
            preview = command;
            return Task.FromResult(WorkspaceTestData.LaunchPlan());
        };
        await using var host = await OpenLibraryAsync(api);
        var window = (MainWindow)host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.Play.HasOptions);
        await host.PumpAsync();
        window.HandlePad(PadKey.Option);
        await host.PumpAsync();
        window.HandlePad(PadKey.Down);
        window.HandlePad(PadKey.Down);
        window.HandlePad(PadKey.Accept);
        await host.PumpAsync();
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog?.NeedsConsent == true);
        preview!.TargetId.Should().Be("two");
        var dialog = host.ViewModel.ConsentDialog!;
        dialog.CanApply.Should().BeFalse();
        await host.PumpAsync();
        window.HandlePad(PadKey.Down);
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => dialog.CanApply);
        window.HandlePad(PadKey.Back);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog == null);
        window.HandlePad(PadKey.About);
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive);
        host.ViewModel.ParentShelf.Should().Be("Play");
        window.HandlePad(PadKey.Back);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
    }

    [AvaloniaFact]
    public async Task Last_recent_cover_stays_inside_the_library_after_resizing_on_page_two()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, Enumerable.Range(1, 8).Select(i =>
            WorkspaceTestData.Card($"eco:{i}", $"Title {i}") with
            {
                Stats = new($"eco:{i}", 60, 1, WorkspaceTestData.At, WorkspaceTestData.At, 60, 60, [], false, 0),
            }).ToArray(), []);
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        window.Width = 1280;
        await host.PumpAsync();
        var view = FindLibraryView(host);
        var track = view.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "Track");
        var covers = track.GetVisualDescendants().OfType<GameArtwork>().ToArray();
        void AssertRightEdge(GameArtwork cover) =>
            cover.TranslatePoint(new Point(cover.Bounds.Width, 0), view)!.Value.X
                .Should().BeApproximately(view.Bounds.Width, 1);

        AssertRightEdge(covers[3]);
        track.Offset = new Vector(track.Extent.Width - track.Viewport.Width, 0);
        await host.PumpAsync();
        AssertRightEdge(covers[^1]);
        window.Width = 1366;
        await host.PumpAsync();
        AssertRightEdge(covers[^1]);
    }

    [AvaloniaFact]
    public async Task Game_breadcrumb_returns_to_the_library_scope_even_when_opened_from_overview()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await OpenLibraryAsync(api);
        host.ViewModel.Library.SelectScopeCommand.Execute("favorites");
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.Overview.Games.Count == 1);
        host.ViewModel.Overview.Games.Single().OpenCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive);
        await host.PumpAsync();
        var window = host.Window!;
        var parent = window.GetVisualDescendants().OfType<Button>()
            .Single(b => b.IsEffectivelyVisible && b.Classes.Contains("crumb"));
        RenderedTexts(parent).Should().Contain("Favorites");
        var center = parent.TranslatePoint(new Rect(parent.Bounds.Size).Center, window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        host.ViewModel.Library.FavoritesSelected.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Poster_options_and_keyboard_preserve_reading_direction_and_undo_follows_the_game()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [WorkspaceTestData.Card("eco:one", "Arc")], []);
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        var view = FindLibraryView(host);
        Button Action(string name) => view.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains(name));
        void Click(Button button, MouseButton mouseButton = MouseButton.Left)
        {
            var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, mouseButton);
            window.MouseUp(center, mouseButton);
        }
        ContextMenu? opened = null;
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu);
        Click(Action("game"), MouseButton.Right);
        await host.PumpUntilAsync(() => opened?.IsOpen == true);
        opened!.FlowDirection.Should().Be(window.FlowDirection);
        var favorite = opened.Items.OfType<MenuItem>().Single(item => item.Header as string == "Add to favorites");
        favorite.Command!.Execute(null);
        opened.Close();
        await host.PumpAsync();
        await host.PumpUntilAsync(() => host.ViewModel.Library.FavoriteCount == 1);
        host.ViewModel.Library.SelectScopeCommand.Execute("favorites");
        await host.PumpAsync();
        Click(window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Undo" && b.IsEffectivelyVisible));
        await host.PumpUntilAsync(() => host.ViewModel.Library.InstalledGames.Count == 0);
        host.ViewModel.Library.FavoriteCount.Should().Be(0);
        host.ViewModel.Library.SelectScopeCommand.Execute("all");
        await host.PumpAsync();
        opened = null;
        Action("game").Focus(NavigationMethod.Tab);
        window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
        await host.PumpUntilAsync(() => opened?.IsOpen == true);
        opened!.FlowDirection.Should().Be(window.FlowDirection);
        opened.Close();
    }

    [AvaloniaFact]
    public async Task Editing_another_collection_keeps_the_current_shelf_and_keyboard_focus()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [WorkspaceTestData.Card("eco:one", "Arc")], []);
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        library.CollectionName = "Weekend";
        library.CreateCollectionCommand.Execute(null);
        library.SelectScopeCommand.Execute("all");
        await host.PumpAsync();
        var card = FindLibraryView(host).GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("game"));
        card.Focus(NavigationMethod.Tab);
        var key = library.InstalledGames.Single().Key;
        library.ToggleCollection("Weekend", key);
        await host.PumpAsync();
        library.Collections.Single().Count.Should().Be(1);
        card.IsFocused.Should().BeTrue();
        library.SelectScopeCommand.Execute("collection:Weekend");
        library.ToggleCollection("Weekend", key);
        library.InstalledGames.Should().BeEmpty();
    }

    [AvaloniaFact]
    public async Task Personalization_survives_search_navigation_and_preference_round_trip()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api,
        [
            WorkspaceTestData.Card("eco:one", "Arc", ready: false),
            WorkspaceTestData.Card("eco:two", "Atlas") with
            {
                Stats = new("eco:two", 7200, 1, WorkspaceTestData.At, WorkspaceTestData.At, 7200, 7200, [], false, 0),
            },
        ], [GameOffer("third", "Atlas expansion")]);
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        var key = library.InstalledGames.Single(game => game.DisplayName == "Atlas").Key;
        library.ToggleFavorite(key);
        library.TogglePin(key);
        library.CollectionName = "  Weekend  ";
        library.CreateCollectionCommand.Execute(null);
        library.ToggleCollection("Weekend", key);
        library.InstalledGames.Should().ContainSingle().Which.PlayTime.Should().Be("2 h");
        library.SearchText = "Arc";
        library.InstalledGames.Should().BeEmpty();
        library.Pins.Should().ContainSingle().Which.DisplayName.Should().Be("Atlas");
        library.SelectScopeCommand.Execute("recent");
        library.InstalledGames.Should().ContainSingle().Which.Key.Should().Be(key);
        library.SelectScopeCommand.Execute("favorites");
        library.SetFilter("setup");
        library.InstalledGames.Should().BeEmpty();
        library.ResetCommand.Execute(null);
        library.InstalledGames.Should().ContainSingle("clearing a filter must stay in Favorites").Which.Key.Should().Be(key);
        library.SelectScopeCommand.Execute("all");
        library.SetSort("time", true);
        library.InstalledGames.First().Key.Should().Be(key);
        library.LayoutCommand.Execute("table");
        library.ToggleDensity();
        await host.PumpAsync();
        RenderedTexts(FindLibraryView(host)).Should().Contain("Setup needed");
        library.SearchText = "Atlas";
        library.FindGamesCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsDiscoverActive);
        host.ViewModel.Discover.SearchText.Should().Be("Atlas");
        host.ViewModel.BackCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        library.SearchText.Should().Be("Atlas");
        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(host.PreferencesPath).LoadAsync()).Library;
        saved.Collections["Weekend"].Should().Equal(key);
        saved.Favorites.Should().Equal(key);
        saved.Pins.Should().Equal(key);
        saved.Layout.Should().Be("table");
        saved.Dense.Should().BeTrue();
        saved.Sort.Should().Be("time");
    }

    [AvaloniaFact]
    public async Task Installation_tabs_count_files_not_readiness_and_intersect_with_the_source()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api,
        [
            WorkspaceTestData.Card("eco:one", "Arc", ready: false, installState: LauncherGameInstallState.FilesCorrupt)
                with { Source = "Local" },
            WorkspaceTestData.Card("eco:two", "Atlas", ready: false, installState: LauncherGameInstallState.NotInstalled)
                with { Source = "Store" },
            WorkspaceTestData.Card("eco:three", "Amber", installState: LauncherGameInstallState.Unknown)
                with { Source = "Store" },
        ], []);
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        library.SetAvailability("local");
        library.InstalledGames.Should().ContainSingle().Which.Caption.Should().Be("Repair needed");
        library.SetSource("Store");
        library.HasNoMatches.Should().BeTrue();
        library.LocalCount.Should().Be(0);
        library.MissingCount.Should().Be(1);
        library.SetAvailability("missing");
        library.InstalledGames.Should().ContainSingle().Which.DisplayName.Should().Be("Atlas");
        library.SetAvailability("all");
        library.InstalledGames.Select(game => game.DisplayName).Should().BeEquivalentTo("Atlas", "Amber");
    }

    [AvaloniaFact]
    public async Task Large_library_realizes_only_visible_bands_and_retains_the_last_partial_row()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, Enumerable.Range(1, 503).Select(i =>
            WorkspaceTestData.Card($"eco:{i}", $"Title {i:D3}")).ToArray(), []);
        await using var host = await OpenLibraryAsync(api);
        var view = FindLibraryView(host);
        var shelf = view.GetVisualDescendants().OfType<ItemsControl>().Single(control => control.Name == "Shelf");
        var scroll = shelf.GetVisualDescendants().OfType<ScrollViewer>().First();
        RenderedTexts(view).Should().Contain("Title 001").And.NotContain("Title 503");
        var poster = shelf.GetVisualDescendants().OfType<GameArtwork>().First().Bounds;
        poster.Height.Should().BeGreaterThan(poster.Width / 2, "artwork must fill the tile, not shrink to its caption");
        scroll.ScrollToEnd();
        await host.PumpAsync();
        RenderedTexts(view).Should().Contain("Title 503").And.NotContain("Title 001");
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
            .Single(button => button.Command == host.ViewModel.Discover.AvailableGames.Single().InstallCommand);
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
