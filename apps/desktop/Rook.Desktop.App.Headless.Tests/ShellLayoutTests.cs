using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;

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
