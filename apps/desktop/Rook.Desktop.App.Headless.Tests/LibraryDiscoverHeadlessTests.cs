using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using FluentAssertions;
using Respect.Avalonia.UI;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;
using Rook.Desktop.App.Views;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;
using Rook.Desktop.Discover;
using Rook.Desktop.Library;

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
        IReadOnlyList<ModuleOffer> offers,
        MutableSurfaceCatalog? surface = null,
        IReadOnlyList<ModuleSurface>? surfaces = null)
    {
        IReadOnlyList<ModuleSurface> CurrentSurfaces() =>
            surface is not null ? [surface.Current] : surfaces ?? [];
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.SnapshotAt(
            cards,
            Stamp,
            surfaces: CurrentSurfaces()));
        if (surface is not null)
            api.EditSurface = (edit, ct) => surface.EditAsync(edit, ct);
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

    private static Rect BoundsIn(Control control, Visual ancestor)
    {
        if (control.TranslatePoint(new Point(0, 0), ancestor) is not { } origin)
            throw new InvalidOperationException("The control is not connected to the expected visual ancestor.");
        return new Rect(origin, control.Bounds.Size);
    }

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
        await host.EnableDetailedReviewAsync();
        host.ViewModel.NavigateDiscoverCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastDiscoverActivation,
            () => host.ViewModel.IsDiscoverActive && host.ViewModel.Discover.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    [AvaloniaFact]
    public async Task Library_uses_the_scene_when_the_poster_is_missing_and_the_poster_when_the_scene_is_broken()
    {
        using var temp = new TempDirectory();
        var image = temp.File("art.png");
        File.WriteAllBytes(image, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        var valid = new Re.Vocab.Core.ImageRef(Re.Vocab.Core.ImageRole.Generic, image);
        var missing = new Re.Vocab.Core.ImageRef(Re.Vocab.Core.ImageRole.Generic, temp.File("gone.png"));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [
            WorkspaceTestData.Card("eco:first", "Atlas") with { Image = missing, Branding = new() { Backdrop = valid } },
            WorkspaceTestData.Card("eco:second", "Crossing") with { Image = valid, Branding = new() { Backdrop = missing } },
        ], []);
        await using var host = await OpenLibraryAsync(api);
        var view = FindLibraryView(host);
        foreach (var layout in new[] { "grid", "portrait" })
        {
            host.ViewModel.Library.LayoutCommand.Execute(layout);
            await host.PumpUntilAsync(() => view.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("poster"))
                .SelectMany(b => b.GetVisualDescendants().OfType<GameArtwork>())
                .Count(a => a.HasImage && (a.Bounds.Width > a.Bounds.Height) == (layout == "grid")) == 2);
        }
    }

    [AvaloniaFact]
    public async Task Recycled_covers_are_ready_in_the_same_frame_and_never_show_another_games_image()
    {
        using var temp = new TempDirectory();
        var file = temp.File("cover.png");
        File.WriteAllBytes(file, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [
            WorkspaceTestData.Card("eco:first", "Atlas") with { Image = new(Re.Vocab.Core.ImageRole.Generic, file) },
            WorkspaceTestData.Card("eco:other", "Crossing"),
        ], []);
        await using var host = await OpenLibraryAsync(api);
        var games = host.ViewModel.Library.GamesOnDisk.OrderBy(game => game.DisplayName).ToArray();
        var window = new Window();
        var first = new GameArtwork { DataContext = games[0] };
        window.Content = first;
        window.Show();
        try
        {
            await host.PumpUntilAsync(() => first.HasImage);
            first.DataContext = games[1];
            first.HasImage.Should().BeFalse();
            var replacement = new GameArtwork { DataContext = games[0] };
            window.Content = replacement;
            window.UpdateLayout();
            replacement.HasImage.Should().BeTrue("a recycled warm cover must not wait for another dispatcher frame");
            replacement.DataContext = games[1];
            replacement.HasImage.Should().BeFalse();
            replacement.DataContext = games[0];
            replacement.HasImage.Should().BeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Play_fits_a_separate_logo_and_restores_the_right_name_when_art_is_missing()
    {
        using var temp = new TempDirectory();
        var logo = temp.File("title.png");
        File.WriteAllBytes(logo, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [
            WorkspaceTestData.Card("eco:first", "Atlas") with
            {
                Branding = new() { Logo = new(Re.Vocab.Core.ImageRole.Emblem, logo) },
            },
            WorkspaceTestData.Card("eco:other", "Crossing") with
            {
                Branding = new() { Logo = new(Re.Vocab.Core.ImageRole.Emblem, temp.File("missing.png")), Lettering = "block" },
            },
            WorkspaceTestData.Card("eco:last", "Delta") with { Branding = new() { Lettering = "unknown" } },
        ], []);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        var title = window.PresentationPage.FindControl<Button>("TitleButton")!;
        await host.PumpUntilAsync(() => title.GetVisualDescendants().OfType<GameArtwork>().Any(a => a.HasImage));
        var mark = title.GetVisualDescendants().OfType<GameArtwork>().Single();
        mark.IsEffectivelyVisible.Should().BeTrue();
        Avalonia.Automation.AutomationProperties.GetName(title).Should().Be("Atlas");
        window.HandlePad(PadKey.Right);
        mark.HasImage.Should().BeFalse();
        await host.PumpUntilAsync(() => !mark.IsVisible);
        title.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.IsEffectivelyVisible && t.Text == "CROSSING");
        window.HandlePad(PadKey.Right);
        await host.PumpAsync();
        title.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible)
            .Should().ContainSingle().Which.Text.Should().Be("Delta");
        window.HandlePad(PadKey.Left);
        window.HandlePad(PadKey.Left);
        await host.PumpAsync();
        mark.HasImage.Should().BeTrue();
        mark.IsEffectivelyVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Empty_play_opens_discovery_on_accept_and_store_offers_never_become_games()
    {
        var api = new ScriptedApplicationApi();
        var store = GameOffer("sample-store", "Sample store") with { Kind = "extension", Group = "stores" };
        ConfigureLibrary(api, [], [store]);
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && host.PlayModel().IsEmpty);
        window.PresentationPage.FindControl<ListBox>("Strip")!.IsEffectivelyVisible.Should().BeFalse();
        window.PresentationPage.FindControl<Button>("AddGames")!.IsEffectivelyVisible.Should().BeTrue();
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.IsDiscoverActive && host.ViewModel.Discover.Stores.Count == 1);
        host.ViewModel.Discover.AvailableGames.Should().BeEmpty();
        host.ViewModel.ConsentDialog.Should().BeNull();
        host.ViewModel.Discover.Stores.Single().Command.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        host.ViewModel.ConsentDialog!.Title.Should().Be("Install Sample store");
    }

    [AvaloniaFact]
    public async Task Play_shows_connection_independently_of_the_last_input_and_restores_hints_on_pad_input()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().HasGame);
        await host.PumpAsync();
        var page = window.PresentationPage;
        var badge = page.FindControl<Panel>("Controller")!;
        var hints = page.FindControl<StackPanel>("Hints")!;
        window.MouseMove(new Point(400, 350));
        page.SetController("Wireless controller");
        badge.IsEffectivelyVisible.Should().BeTrue();
        ToolTip.GetTip(badge).Should().Be("Wireless controller");
        window.MouseMove(new Point(401, 350));
        hints.Opacity.Should().Be(1);
        window.MouseMove(new Point(420, 350));
        hints.Opacity.Should().Be(0);
        badge.IsEffectivelyVisible.Should().BeTrue();
        window.HandlePad(PadKey.Right);
        hints.Opacity.Should().Be(1);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        hints.Opacity.Should().Be(0);
        window.HandlePad(PadKey.Right);
        hints.Opacity.Should().Be(1);
        page.SetController(null);
        badge.IsVisible.Should().BeFalse();
        hints.Opacity.Should().Be(0);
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
        var play = host.PlayModel();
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
        play.Current!.DisplayName.Should().Be("Delta");
        play.Primary.Should().Be("Play");
        play.CanAccept.Should().BeFalse();
        play.Target.Should().BeNull();
        play.Search("not in the catalog");
        play.HasGame.Should().BeFalse();
        window.HandlePad(PadKey.Back);
        play.Current!.DisplayName.Should().Be("Crossing");
        host.ViewModel.Library.SearchText.Should().Be("Delta");
        window.HandlePad(PadKey.Right);
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
    }

    [AvaloniaFact]
    public async Task Play_keeps_its_label_and_cannot_launch_before_the_selected_target_is_resolved()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [WorkspaceTestData.Card("eco:first", "Atlas")], []);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryTargets = async (_, ct) =>
        {
            await pending.Task.WaitAsync(ct);
            return WorkspaceTestData.Page([WorkspaceTestData.Target("eco:first", "main", active: true)], null, Stamp);
        };
        await using var host = await OpenLibraryAsync(api);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        var play = host.PlayModel();
        var launch = host.Window!.PresentationPage.FindControl<Button>("Launch")!;
        await host.PumpUntilAsync(() => play.HasGame && launch.IsEffectivelyVisible);
        launch.IsEnabled.Should().BeFalse();
        play.AcceptLabel.Should().Be("Play");
        host.Window!.HandlePad(PadKey.Accept);
        host.ViewModel.IsPlayActive.Should().BeTrue();
        pending.SetResult();
        await host.PumpUntilAsync(() => launch.IsEnabled && play.Target?.Id == "main");
        play.AcceptLabel.Should().Be("Play");
    }

    [AvaloniaFact]
    public async Task Play_installed_opens_instance_creation_for_a_managed_game_without_instances()
    {
        const string id = "eco:test";
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, id) with
        {
            InstallState = LauncherGameInstallState.NotInstalled,
            Capabilities = new GameCapabilities
            {
                ManagesInstall = true,
                ContributesInstances = true,
                Workspace = new GameWorkspaceLayout("Instances", GameTargetKind.Instance),
            },
        };
        ConfigureLibrary(api, [card], []);
        api.GetGame = (_, _) => Task.FromResult(card);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([
            WorkspaceTestData.Target(id, "install", active: true, kind: GameTargetKind.Global) with { Installed = false },
        ], null, Stamp));
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, Stamp));
        await using var host = await OpenLibraryAsync(api);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().Primary == "Add instance");
        host.Window!.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.Window!.GetVisualDescendants()
            .OfType<AddTargetView>().Any(view => view.IsEffectivelyVisible));
    }

    [AvaloniaFact]
    public async Task Play_couch_mode_keeps_game_details_full_bleed_and_restores_the_shell_on_back()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await OpenLibraryAsync(api);
        var window = (MainWindow)host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().HasGame);
        var rail = window.FindControl<Border>("Rail")!;
        var bar = window.FindControl<Border>("AppBar")!;
        var exit = window.FindControl<Button>("CouchReturn")!;
        var previous = window.WindowState;

        window.HandlePad(PadKey.Couch);
        await host.PumpAsync();
        rail.IsVisible.Should().BeFalse();
        bar.IsVisible.Should().BeFalse();
        window.HandlePad(PadKey.About);
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive);
        await host.PumpAsync();
        exit.IsEffectivelyVisible.Should().BeTrue();
        rail.IsVisible.Should().BeFalse();
        window.HandlePad(PadKey.Back);
        await host.PumpUntilAsync(() => host.PlayModel().HasGame);
        bar.IsVisible.Should().BeFalse();
        window.HandlePad(PadKey.Back);
        await host.PumpAsync();
        window.WindowState.Should().Be(previous);
        bar.IsVisible.Should().BeTrue();
        rail.IsVisible.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Play_uses_the_providers_subtitle_and_omits_profiles_without_a_launch_route()
    {
        var api = new ScriptedApplicationApi();
        const string id = "eco:test";
        var card = UiTestHost.ConfigureWorkspace(api, id) with
        {
            Capabilities = new GameCapabilities
            {
                CanLaunch = true,
                Workspace = new GameWorkspaceLayout("Presets", GameTargetKind.Profile) { SubtitleKeys = ["channel"] },
            },
        };
        ConfigureLibrary(api, [card], []);
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([
            WorkspaceTestData.Target(id, "stored", kind: GameTargetKind.Profile),
            WorkspaceTestData.Target(id, "current", active: true, kind: GameTargetKind.Profile) with
            {
                Facts = new Dictionary<string, string> { ["launch.kind"] = "test:profile", ["channel"] = "Stable" },
            }], null, Stamp));
        await using var host = await OpenLibraryAsync(api);
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().Target is not null);
        var play = host.PlayModel();
        play.Target!.Id.Should().Be("current");
        play.OptionDetail.Should().Be("Stable");
        play.HasOptions.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Play_target_choice_reaches_preview_and_controller_requires_explicit_consent()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>(
            [WorkspaceTestData.Target("eco:test", "one", active: true, version: "1.21.4") with { Name = "North" },
             WorkspaceTestData.Target("eco:test", "two", version: "") with { Name = "With friends" }], null, Stamp));
        LaunchCommand? preview = null;
        var ordinary = WorkspaceTestData.LaunchPlan();
        var plan = ordinary with
        {
            Effects = [.. ordinary.Effects, new Effect(EffectKind.Process, "game:eco:test/target:main")],
        };
        api.PreviewLaunch = (command, _) =>
        {
            preview = command;
            return Task.FromResult(plan);
        };
        await using var host = await OpenLibraryAsync(api);
        await host.EnableDetailedReviewAsync();
        var window = (MainWindow)host.Window!;
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.PlayModel().HasOptions);
        await host.PumpAsync();
        var page = window.PresentationPage;
        var name = page.FindControl<TextBlock>("OptionName")!;
        var version = page.FindControl<TextBlock>("OptionVersion")!;
        name.Text.Should().Be("North");
        version.Text.Should().Be("1.21.4");
        version.IsEffectivelyVisible.Should().BeTrue();
        version.Bounds.Top.Should().BeGreaterThanOrEqualTo(name.Bounds.Bottom);
        window.HandlePad(PadKey.Option);
        await host.PumpAsync();
        host.PlayModel().Target!.Id.Should().Be("one");
        window.HandlePad(PadKey.Down);
        window.HandlePad(PadKey.Accept);
        await host.PumpAsync();
        name.Text.Should().Be("With friends");
        version.IsEffectivelyVisible.Should().BeFalse();
        window.HandlePad(PadKey.Accept);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog?.NeedsConsent == true);
        preview!.TargetId.Should().Be("two");
        var dialog = host.ViewModel.ConsentDialog!;
        dialog.PlanId.Should().Be(plan.PlanId);
        dialog.PlanHash.Should().Be(plan.PlanHash);
        dialog.Effects.Should().HaveCount(3);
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
        var surface = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            "library.catalog", "Library", [SurfaceTestData.Game("arc", "eco:one", "Arc")]));
        ConfigureLibrary(api, [WorkspaceTestData.Card("eco:one", "Arc")], [], surface);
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
        surface.Current.Catalog!.Games.Single().Favorite.Should().BeTrue();
        host.ViewModel.Library.SelectScopeCommand.Execute("favorites");
        await host.PumpAsync();
        Click(window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Undo" && b.IsEffectivelyVisible));
        await host.PumpUntilAsync(() => host.ViewModel.Library.InstalledGames.Count == 0);
        host.ViewModel.Library.FavoriteCount.Should().Be(0);
        surface.Current.Catalog!.Games.Single().Favorite.Should().BeFalse();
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
        var surface = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            "library.catalog", "Library", [SurfaceTestData.Game("arc", "eco:one", "Arc")]));
        ConfigureLibrary(api, [WorkspaceTestData.Card("eco:one", "Arc")], [], surface);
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
        await host.PumpUntilAsync(() => surface.Current.Catalog!.Collections.Any(
            collection => collection.Name == "Weekend" && collection.Members.Contains("arc")));
        surface.Edits.Select(edit => edit.Kind).Should().ContainInOrder(
            SurfaceEditKinds.CreateCollection,
            SurfaceEditKinds.SetMember);
        card.IsFocused.Should().BeTrue();
        library.SelectScopeCommand.Execute("collection:Weekend");
        library.ToggleCollection("Weekend", key);
        await host.PumpUntilAsync(() => library.InstalledGames.Count == 0);
    }

    [AvaloniaFact]
    public async Task Personalization_survives_search_navigation_and_preference_round_trip()
    {
        var api = new ScriptedApplicationApi();
        var surface = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            "library.catalog", "Library",
            [
                SurfaceTestData.Game("arc", "eco:one", "Arc"),
                SurfaceTestData.Game("atlas", "eco:two", "Atlas"),
            ]));
        ConfigureLibrary(api,
        [
            WorkspaceTestData.Card("eco:one", "Arc", ready: false),
            WorkspaceTestData.Card("eco:two", "Atlas") with
            {
                Stats = new("eco:two", 7200, 1, WorkspaceTestData.At, WorkspaceTestData.At, 7200, 7200, [], false, 0),
            },
        ], [GameOffer("third", "Atlas expansion")], surface);
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;
        var key = library.InstalledGames.Single(game => game.DisplayName == "Atlas").Key;
        library.ToggleFavorite(key);
        library.TogglePin(key);
        library.CollectionName = "  Weekend  ";
        library.CreateCollectionCommand.Execute(null);
        library.ToggleCollection("Weekend", key);
        await host.PumpUntilAsync(() =>
            surface.Current.Catalog!.Games.Any(game => game.Id == "atlas" && game.Favorite)
            && surface.Current.Catalog.Collections.Any(
                collection => collection.Name == "Weekend" && collection.Members.Contains("atlas")));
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
        await host.PumpUntilAsync(() =>
            surface.Current.Catalog!.Collections.Single(collection => collection.Name == "Weekend")
                .Members.Contains("atlas"));
        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(host.PreferencesPath).LoadAsync()).Library;
        saved.Collections.Should().BeNull("collections are owned by the catalog surface");
        saved.Favorites.Should().BeNull("favorites are owned by the catalog surface");
        saved.Pins.Should().Equal(key);
        saved.Layout.Should().Be("table");
        saved.Dense.Should().BeTrue();
        saved.Sort.Should().Be("time");
        surface.Current.Catalog!.Games.Single(game => game.Id == "atlas").Favorite.Should().BeTrue();
        surface.Edits.Should().Contain(edit =>
            edit.Kind == SurfaceEditKinds.SetFavorite && edit.ItemId == "atlas" && edit.Value == true);
        surface.Edits.Should().Contain(edit =>
            edit.Kind == SurfaceEditKinds.SetMember
            && edit.Collection == "Weekend"
            && edit.ItemId == "atlas"
            && edit.Value == true);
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
            {
                await refreshGate.Task.WaitAsync(ct).ConfigureAwait(false);
                return WorkspaceTestData.SnapshotAt([WorkspaceTestData.Card("eco:rimworld", displayName: "RimWorld")
                    with { SelectedAccountId = "second", InstallState = LauncherGameInstallState.UpdatePending }], Stamp);
            }
            return await baseGetOverview(query, ct).ConfigureAwait(false);
        };
        await using var host = await OpenLibraryAsync(api);
        var link = host.Window!.GetVisualDescendants().OfType<NavigationItem>().Single(item => item.Tag as string == "library");
        var shelf = FindLibraryView(host).FindControl<ItemsControl>("Shelf")!;
        var before = shelf.TranslatePoint(default, host.Window!);
        var cover = shelf.GetVisualDescendants().OfType<GameArtwork>().First();
        var detached = false;
        cover.DetachedFromVisualTree += (_, _) => detached = true;

        host.ViewModel.Library.IsInitialLoading.Should().BeFalse();
        host.ViewModel.Library.IsRefreshing.Should().BeFalse();
        Volatile.Write(ref blockOverview, 1);
        var refresh = host.ViewModel.Library.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => host.ViewModel.Library.IsRefreshing);

        host.ViewModel.Library.IsLoading.Should().BeTrue();
        host.ViewModel.Library.IsInitialLoading.Should().BeFalse(
            "an in-place refresh must not show the initial loading message");
        link.IsBusy.Should().BeTrue();
        shelf.TranslatePoint(default, host.Window!).Should().Be(before, "refresh must not displace the games");

        refreshGate.TrySetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() =>
            !host.ViewModel.Library.IsRefreshing && !host.ViewModel.Library.IsLoading);
        host.ViewModel.Library.IsInitialLoading.Should().BeFalse();
        link.IsBusy.Should().BeFalse();
        var updated = host.ViewModel.Library.InstalledGames.Single();
        updated.Card!.SelectedAccountId.Should().Be("second");
        updated.Status.Should().Be("Update pending");
        detached.Should().BeFalse("the existing artwork and its card shadow must stay mounted through refresh");
        cover.DataContext.Should().BeSameAs(updated);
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
        dialog.Description.Should().Contain("signed module");
        host.ViewModel.HasConsentDialog.Should().BeTrue();
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpAsync();
        dialog.Title.Should().Be("Install Hytale");

        dialog.Close();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
    }

    [AvaloniaFact]
    public async Task Library_layout_changes_rerender_the_same_rows_in_place_for_every_template()
    {
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, Enumerable.Range(1, 8)
            .Select(i => WorkspaceTestData.Card($"eco:{i}", $"Title {i}")).ToArray(), []);
        await using var host = await OpenLibraryAsync(api);
        host.Window!.Width = 1480;
        await host.PumpAsync();
        var view = FindLibraryView(host);
        var library = host.ViewModel.Library;
        var rows = library.InstalledGames;
        var header = view.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("tablehead"));

        Button Card(int index) => view.GetVisualDescendants().OfType<Button>().Single(button =>
            button.IsEffectivelyVisible && button.Classes.Contains("game") && button.DataContext == rows[index]);

        async Task<Rect> Switch(string layout, string template)
        {
            library.LayoutCommand.Execute(layout);
            await host.PumpAsync();
            header.IsEffectivelyVisible.Should().Be(layout == "table");
            var first = Card(0);
            first.Classes.Should().Contain(template);
            RenderedTexts(first).Should().Contain(rows[0].DisplayName);
            var bounds = BoundsIn(first, view);
            var next = BoundsIn(Card(1), view);
            if (template == "poster")
                next.Left.Should().BeGreaterThanOrEqualTo(bounds.Right);
            else
                next.Top.Should().BeGreaterThanOrEqualTo(bounds.Bottom);
            return bounds;
        }

        var grid = await Switch("grid", "poster");
        grid.Width.Should().BeGreaterThan(grid.Height);
        var portrait = await Switch("portrait", "poster");
        portrait.Height.Should().BeGreaterThan(portrait.Width);
        var list = await Switch("list", "list");
        var table = await Switch("table", "table");
        table.Height.Should().BeLessThan(list.Height);
        (await Switch("grid", "poster")).Size.Should().Be(grid.Size);

        library.ToggleCaptions();
        await host.PumpAsync();
        var card = Card(0);
        var art = card.GetVisualDescendants().OfType<GameArtwork>().Single();
        var title = card.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == rows[0].DisplayName);
        BoundsIn(title, card).Top.Should().BeGreaterThanOrEqualTo(BoundsIn(art, card).Bottom);
        library.ToggleCaptions();
        await host.PumpAsync();
        Card(0).Bounds.Size.Should().Be(grid.Size);
        library.ToggleDensity();
        await host.PumpAsync();
        Card(0).Bounds.Width.Should().BeLessThan(grid.Width);
    }

    [Fact]
    public void Source_labels_format_known_tokens_and_respect_cased_names()
    {
        Presentation.SourceLabel(null).Should().BeNull();
        Presentation.SourceLabel("   ").Should().BeNull();
        Presentation.SourceLabel("local").Should().Be("On this PC");
        Presentation.SourceLabel(" local ").Should().Be("On this PC");
        Presentation.SourceLabel("module").Should().Be("Rook");
        Presentation.SourceLabel("steam").Should().Be("Steam");
        Presentation.SourceLabel("store").Should().Be("Store");
        Presentation.SourceLabel("epic").Should().Be("Epic");
        Presentation.SourceLabel("Steam").Should().Be("Steam");
        Presentation.SourceLabel("GOG").Should().Be("GOG");
        Presentation.SourceLabel("Local").Should().Be("Local");
        Presentation.SourceLabel("MODULE").Should().Be("MODULE");
        Presentation.SourceLabel("Epic Games").Should().Be("Epic Games");
    }

    [AvaloniaFact]
    public async Task Library_source_display_labels_keep_raw_filters_and_instance_names()
    {
        var api = new ScriptedApplicationApi();
        var instance = new LauncherInstanceView(
            "instance-1",
            "My Steam Profile",
            "eco:instance",
            null,
            Selected: true,
            Installed: true,
            PendingInstall: false,
            AccountId: null);
        ConfigureLibrary(api, [
            WorkspaceTestData.Card("eco:gog", "GOG Game") with { Source = "GOG" },
            WorkspaceTestData.Card("eco:local", "Local Game") with { Source = "local" },
            WorkspaceTestData.Card("eco:module", "Module Game") with { Source = "module" },
            WorkspaceTestData.Card("eco:steam", "Steam Game") with { OwningStore = "steam" },
            WorkspaceTestData.Card("eco:instance", "Instance Game", instances: [instance])
                with { Source = "local" },
            WorkspaceTestData.Card("eco:broken", "Broken Local Game", ready: false,
                installState: LauncherGameInstallState.FilesCorrupt) with { Source = "local" },
            WorkspaceTestData.Card("eco:plain", "Unnamed Source"),
        ], []);
        api.QueryTargets = (_, _) => Task.FromResult(
            WorkspaceTestData.Page<GameTarget>([], null, Stamp));
        await using var host = await OpenLibraryAsync(api);
        var library = host.ViewModel.Library;

        var rows = library.InstalledGames.ToDictionary(row => row.DisplayName);
        rows["Local Game"].Source.Should().Be("local");
        rows["Local Game"].Detail.Should().Be("On this PC");
        rows["Local Game"].Caption.Should().Be("On this PC");
        rows["Module Game"].Source.Should().Be("module");
        rows["Module Game"].Detail.Should().Be("Rook");
        rows["Steam Game"].Source.Should().Be("steam");
        rows["Steam Game"].Detail.Should().Be("Steam");
        rows["GOG Game"].Source.Should().Be("GOG");
        rows["GOG Game"].Detail.Should().Be("GOG");
        rows["Instance Game"].Source.Should().Be("local");
        rows["Instance Game"].Detail.Should().Be("My Steam Profile");
        rows["Broken Local Game"].Detail.Should().Be("On this PC");
        rows["Broken Local Game"].Caption.Should().Be("Repair needed");
        rows["Unnamed Source"].Source.Should().BeNull();
        rows["Unnamed Source"].Detail.Should().Be("Ready");

        library.Sources.Should().BeEquivalentTo("GOG", "local", "module", "steam");
        library.SetSource("local");
        library.SourceFilter.Should().Be("local");
        library.FilterLabel.Should().Be("Source: On this PC");
        library.InstalledGames.Select(row => row.DisplayName).Should().BeEquivalentTo(
            "Local Game", "Instance Game", "Broken Local Game");
        library.SetFilter("ready");
        library.FilterLabel.Should().Be("On this PC  ·  Ready");
        library.InstalledGames.Select(row => row.DisplayName).Should().BeEquivalentTo(
            "Local Game", "Instance Game");
        library.SetFilter("all");
        library.ClearRefinements();
        library.SetSource("GOG");
        library.FilterLabel.Should().Be("Source: GOG");
        library.InstalledGames.Select(row => row.DisplayName).Should().Equal("GOG Game");
        library.SetSource("gog");
        library.FilterLabel.Should().Be("Source: Gog");
        library.InstalledGames.Select(row => row.DisplayName).Should().Equal("GOG Game");
        library.ClearRefinements();

        // Filter menu shows readable choices while the raw id stays the filter key.
        var window = host.Window!;
        var view = FindLibraryView(host);
        var filters = view.GetVisualDescendants().OfType<Button>().Single(button =>
            ToolTip.GetTip(button) as string == "Source and status");
        library.SetSource("local");
        await host.PumpAsync();
        ContextMenu? opened = null;
        using var listener = ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>(
            (menu, _) => opened = menu);
        var center = filters.TranslatePoint(
            new Point(filters.Bounds.Width / 2, filters.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await host.PumpUntilAsync(() => opened?.IsOpen == true);
        var group = opened!.Items.OfType<MenuItem>()
            .Single(item => item.Items.OfType<MenuItem>().Any());
        group.Header.Should().Be("On this PC");
        var labels = group.Items.OfType<MenuItem>()
            .Select(item => item.Header as string)
            .OfType<string>()
            .ToArray();
        labels.Should().Contain(["All sources", "On this PC", "Rook", "Steam", "GOG"]);
        var steamItem = group.Items.OfType<MenuItem>()
            .Single(item => item.Header as string == "Steam");
        steamItem.Command!.Execute(null);
        opened.Close();
        await host.PumpAsync();
        library.SourceFilter.Should().Be("steam");
        library.FilterLabel.Should().Be("Source: Steam");
        library.ClearRefinements();

        // Play hero uses the same labels while keeping raw source values for state and routing.
        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        var play = host.PlayModel();
        await PlaySourceShowsAsync("Local Game", "On this PC", "local");
        await PlaySourceShowsAsync("Module Game", "Rook", "module");
        await PlaySourceShowsAsync("Steam Game", "Steam", "steam");
        await PlaySourceShowsAsync("GOG Game", "GOG", "GOG");
        await PlaySourceShowsAsync("Instance Game", "On this PC", "local");
        await PlaySourceShowsAsync("Unnamed Source", "Ready", null);

        async Task PlaySourceShowsAsync(string name, string label, string? raw)
        {
            play.Search(name);
            await host.PumpAsync();
            play.Current!.DisplayName.Should().Be(name);
            play.Current.Source.Should().Be(raw);
            play.Source.Should().Be(label);
            RenderedTexts(window.PresentationPage).Should().Contain(label);
        }
    }
}
