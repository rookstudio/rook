using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ShellLayoutTests
{
    [AvaloniaFact]
    public async Task Sidebar_customization_survives_reopen_without_disabling_Play_or_losing_defaults()
    {
        using var temp = new TempDirectory();
        await using (var host = await UiTestHost.CreateAsync(temp: temp))
        {
            var window = host.Window!;
            var editor = window.LayoutEditor;
            var sidebar = editor.For(SurfaceSlots.Sidebar).ToArray();
            var rail = window.FindControl<StackPanel>("Destinations")!;
            rail.GetVisualDescendants().OfType<NavigationItem>().Select(link => link.Content).Should().Equal("Play", "Library");
            var play = sidebar.Single(p => p.Title == "Play");
            editor.Toggle(play);
            editor.Toggle(sidebar.Single(p => p.Title == "Pinned"));
            editor.Toggle(sidebar.Single(p => p.Title == "Collections"));
            var favorites = sidebar.Single(p => p.Title == "Favorites");
            editor.Toggle(favorites);
            editor.Move(favorites, -1);
            await host.PumpAsync();
            rail.Children.Should().HaveCount(3);
            rail.GetVisualDescendants().OfType<NavigationItem>().Select(link => link.Content).Should().Equal("Play", "Favorites", "Library");
            ((NavigationItem)rail.Children[0]).Command!.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
            window.PresentationPage.IsEffectivelyVisible.Should().BeTrue();
        }
        await using var reopened = await UiTestHost.CreateAsync(temp: temp);
        var restored = reopened.Window!.FindControl<StackPanel>("Destinations")!;
        restored.Children.Should().HaveCount(3);
        restored.GetVisualDescendants().OfType<NavigationItem>().Select(link => link.Content).Should().Equal("Play", "Favorites", "Library");
        reopened.Window!.LayoutEditor.Reset();
        await reopened.PumpAsync();
        restored.Children.Should().HaveCount(4);
        restored.GetVisualDescendants().OfType<NavigationItem>().Select(link => link.Content).Should().Equal("Play", "Library");
    }

    [AvaloniaFact]
    public async Task Legacy_library_layout_migrates_to_shell_and_reset_preserves_library_preferences()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(
            preferencesPath,
            """
            {
              "library": {
                "layout": "table",
                "sort": "name",
                "dense": true,
                "captionsBelow": true,
                "flatGrid": true,
                "pinsCollapsed": true,
                "collectionsCollapsed": true,
                "pins": ["game:eco:one"],
                "visibilityOverrides": ["surface:a"],
                "placementOrder": ["surface:b", "surface:a"],
                "foldedGroups": ["group:one"]
              }
            }
            """);
        await using var host = await UiTestHost.CreateAsync(temp: temp, preferencesPath: preferencesPath);
        var vm = host.ViewModel;
        vm.LayoutPreferences.VisibilityOverrides.Should().Equal("surface:a");
        vm.LayoutPreferences.PlacementOrder.Should().Equal("surface:b", "surface:a");
        vm.LayoutPreferences.FoldedGroups.Should().Equal("group:one");
        vm.Library.LayoutPreferences.Layout.Should().Be("table");
        vm.Library.LayoutPreferences.Pins.Should().Equal("game:eco:one");

        vm.ResetLayout();
        await vm.FlushPreferencesAsync();
        await host.PumpAsync();

        vm.LayoutPreferences.VisibilityOverrides.Should().BeEmpty();
        vm.LayoutPreferences.PlacementOrder.Should().BeEmpty();
        vm.LayoutPreferences.FoldedGroups.Should().BeEmpty();
        var library = vm.Library.LayoutPreferences;
        library.Layout.Should().Be("table");
        library.Sort.Should().Be("name");
        library.Dense.Should().BeTrue();
        library.CaptionsBelow.Should().BeTrue();
        library.FlatGrid.Should().BeTrue();
        library.PinsCollapsed.Should().BeTrue("shell layout reset must not reset library-specific preferences");
        library.CollectionsCollapsed.Should().BeTrue("shell layout reset must not reset library-specific preferences");
        library.Pins.Should().Equal("game:eco:one");

        var saved = await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync();
        saved.Layout.Should().Be(new LayoutPreferences());
        saved.Library.Layout.Should().Be("table");
        saved.Library.Sort.Should().Be("name");
        saved.Library.Dense.Should().BeTrue();
        saved.Library.CaptionsBelow.Should().BeTrue();
        saved.Library.FlatGrid.Should().BeTrue();
        saved.Library.PinsCollapsed.Should().BeTrue();
        saved.Library.CollectionsCollapsed.Should().BeTrue();
        saved.Library.Pins.Should().Equal("game:eco:one");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(preferencesPath));
        var rawLibrary = document.RootElement.GetProperty("library");
        rawLibrary.TryGetProperty("visibilityOverrides", out _).Should().BeFalse();
        rawLibrary.TryGetProperty("placementOrder", out _).Should().BeFalse();
        rawLibrary.TryGetProperty("foldedGroups", out _).Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Shell_layout_updates_race_with_preference_saves_without_losing_changes()
    {
        using var temp = new TempDirectory();
        await using var host = await UiTestHost.CreateAsync(temp: temp);
        var vm = host.ViewModel;
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.CustomizeLayout(["surface:one"], ["surface:one"]);
        var windowTask = vm.UpdateWindowPreferencesAsync(1024, 700, "normal");
        vm.CustomizeLayout(["surface:one", "surface:two"], ["surface:two", "surface:one"]);
        vm.FoldGroup("group:one");
        var themeTask = vm.SetThemeAsync("dark");
        vm.FoldGroup("group:one");
        vm.FoldGroup("group:one");
        vm.FoldGroup(" ");
        await themeTask;
        await windowTask;
        await vm.FlushPreferencesAsync();
        await host.PumpAsync();

        var layout = vm.LayoutPreferences;
        layout.VisibilityOverrides.Should().Equal("surface:one", "surface:two");
        layout.PlacementOrder.Should().Equal("surface:two", "surface:one");
        layout.FoldedGroups.Should().Equal("group:one");
        changed.Should().Contain(nameof(ShellWindowViewModel.LayoutPreferences));
        var saved = await new JsonDesktopPreferencesStore(host.PreferencesPath).LoadAsync();
        saved.Layout.Should().Be(layout);
        saved.WindowWidth.Should().Be(1024);
        saved.WindowHeight.Should().Be(700);
        saved.WindowState.Should().Be("normal");
        saved.ThemeId.Should().Be("dark");
    }

    [AvaloniaFact]
    public async Task Detailed_review_preference_defaults_off_and_round_trips_across_reopen()
    {
        using var temp = new TempDirectory();
        await using (var host = await UiTestHost.CreateAsync(temp: temp))
        {
            host.ViewModel.DetailedReview.Should().BeFalse();
            await host.ViewModel.SetDetailedReviewAsync(true);
            host.ViewModel.DetailedReview.Should().BeTrue();
            await host.ViewModel.FlushPreferencesAsync();
            var saved = await new JsonDesktopPreferencesStore(host.PreferencesPath).LoadAsync();
            saved.DetailedReview.Should().BeTrue();
        }

        await using (var reopened = await UiTestHost.CreateAsync(temp: temp))
        {
            reopened.ViewModel.DetailedReview.Should().BeTrue();
            await reopened.ViewModel.SetDetailedReviewAsync(false);
            await reopened.ViewModel.FlushPreferencesAsync();
            var saved = await new JsonDesktopPreferencesStore(reopened.PreferencesPath).LoadAsync();
            saved.DetailedReview.Should().BeFalse();
        }
    }

    [AvaloniaFact]
    public async Task Provider_contributes_artwork_group_toolbar_overflow_and_matching_game_navigation()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var surface = new ModuleSurface("example.tools", "Tools",
        [
            new SurfaceSection("start", "Overview", [new SurfaceItem("intro", "Introduction")]),
            new SurfaceSection("games", "My games", [new SurfaceItem("notes", "About"),
                new SurfaceItem("target", "Open game", null, "eco:test")]),
        ])
        {
            Mounts =
            [
                new("open", SurfaceSlots.Sidebar) { Glyph = new SurfaceGlyph("Store") },
                new("quick", SurfaceSlots.AppBar) { SectionId = "games", Glyph = new SurfaceGlyph("Layers")
                {
                    Outline = "M12 2 L22 8 L12 14 L2 8 Z", Detail = "M2 13 L12 19 L22 13", Lift = 2, DetailRotation = 30,
                } },
                new("more", SurfaceSlots.AppBar) { Glyph = new SurfaceGlyph("NotKnown") },
                new("extra", SurfaceSlots.AppBar) { Title = "Extra" },
                new("shelf", SurfaceSlots.Group) { SectionId = "games" },
                new("game", SurfaceSlots.Game) { SectionId = "games" },
                new("unrelated", SurfaceSlots.Game) { SectionId = "start" },
            ],
        };
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card], surfaces: [surface]));
        await using var host = await UiTestHost.CreateAsync(api);
        await host.PumpUntilAsync(() => host.ViewModel.SurfaceScreens.Count == 1);
        var window = host.Window!;
        var rail = window.FindControl<StackPanel>("Destinations")!;
        rail.Children.OfType<NavigationItem>().Single(link => link.Content as string == "Tools").Icon.Should().Be(GlyphKind.Store);
        var tools = window.FindControl<StackPanel>("AppTools")!.Children.OfType<Button>()
            .Where(button => button.Classes.Contains("contribution")).ToArray();
        tools.Should().HaveCount(2);
        ((Glyph)tools[0].Content!).Artwork!.Lift.Should().Be(2);
        ((Glyph)tools[0].Content!).Artwork!.DetailRotation.Should().Be(30);
        window.Classes.Add("motion");
        var quick = (Glyph)tools[0].Content!;
        window.MouseMove(tools[0].TranslatePoint(new Rect(tools[0].Bounds.Size).Center, window)!.Value);
        await host.PumpUntilAsync(() => quick.Engagement > 0);
        var compact = rail.GetVisualDescendants().OfType<NavigationItem>().Single(link => link.Content as string == "My games");
        compact.IsEffectivelyVisible.Should().BeFalse();
        window.Width = 900;
        await host.PumpUntilAsync(() => compact.IsEffectivelyVisible);
        window.Width = 1280;
        await host.PumpUntilAsync(() => !compact.IsEffectivelyVisible);
        ((Glyph)tools[1].Content!).Kind.Should().Be(GlyphKind.Modules);
        window.LayoutEditor.Overflow.Should().ContainSingle().Which.Title.Should().Be("Extra");
        tools[0].Command!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.SelectedItem?.Id == "notes");
        var gameTools = window.FindControl<StackPanel>("GameTools")!;
        gameTools.Children.Should().BeEmpty();
        var game = rail.GetVisualDescendants().OfType<NavigationItem>().Single(link => link.Content as string == "Open game");
        game.Command!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        var workspaceLink = gameTools.Children.Should().ContainSingle().Which.Should().BeOfType<Button>().Which;
        workspaceLink.Command!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSurfaceActive && host.ViewModel.Surface.SelectedItem?.Id == "target");
        gameTools.Children.Should().BeEmpty();
    }
}
