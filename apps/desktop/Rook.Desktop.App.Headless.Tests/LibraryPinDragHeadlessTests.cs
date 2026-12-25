using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;
using Rook.Desktop.Library;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class LibraryPinDragHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");
    private const string SurfaceId = "library.catalog";
    private const string OneKey = "game:eco:one";
    private const string TwoKey = "game:eco:two";
    private const string ThreeKey = "game:eco:three";

    private static void ConfigureLibrary(
        ScriptedApplicationApi api,
        IReadOnlyList<GameCard> cards,
        MutableSurfaceCatalog mutable)
    {
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.SnapshotAt(
            cards,
            Stamp,
            surfaces: [mutable.Current]));
        api.EditSurface = (edit, ct) => mutable.EditAsync(edit, ct);
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(
            [],
            null,
            Stamp.CatalogGeneration,
            Stamp.Revision,
            Stamp.DaemonEpoch,
            "permissive",
            "/tmp/modules",
            [],
            new ModuleAuditSummary(true, [], [], "none", "test", "/tmp/trust", 0),
            [],
            [],
            true,
            WorkspaceTestData.At));
        api.QueryModuleRegistry = (_, _) => Task.FromResult(new ModuleRegistryPage(
            [],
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
        api.QueryTargets = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, Stamp));
    }

    private static async Task<UiTestHost> OpenLibraryAsync(
        ScriptedApplicationApi api,
        TempDirectory? temp = null,
        string? preferencesPath = null)
    {
        var host = await UiTestHost.CreateAsync(api, temp: temp, preferencesPath: preferencesPath);
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);
        await host.PumpAsync();
        return host;
    }

    private static GameCard Card(string id, string name) =>
        WorkspaceTestData.Card(id, displayName: name);

    private static MutableSurfaceCatalog Surface(params string[] ids) =>
        new(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            ids.Select(id => SurfaceTestData.Game(id, "eco:" + id, char.ToUpperInvariant(id[0]).ToString() + id[1..])).ToArray()));

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static StackPanel PinGroup(Window window) =>
        window.GetVisualDescendants().OfType<StackPanel>().Single(panel => panel.Classes.Contains("pinGroup"));

    private static Border PinSlot(Window window) =>
        window.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("pinSlot"));

    private static Button[] PinButtons(Window window) =>
        window.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("pin")
                && button.DataContext is LibraryRowViewModel)
            .Select(button => (Button: button, Y: button.TranslatePoint(default, window)!.Value.Y))
            .OrderBy(item => item.Y)
            .Select(item => item.Button)
            .ToArray();

    private static Button PinButton(Window window, string key) =>
        PinButtons(window).Single(button => ((LibraryRowViewModel)button.DataContext!).Key == key);

    private static Button GameButton(Window window, string key) =>
        window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("game")
                && button.DataContext is LibraryRowViewModel row && row.Key == key);

    private static NavigationItem LibraryLink(Window window) =>
        window.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => item.IsEffectivelyVisible && item.Tag as string == "library");

    private static Point Center(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
        ?? throw new InvalidOperationException("The control is not connected to the window.");

    private static Point RowPoint(Button row, Window window, double fraction)
    {
        var origin = row.TranslatePoint(default, window)
            ?? throw new InvalidOperationException("The pin row is not connected to the window.");
        return new Point(origin.X + row.Bounds.Width / 2, origin.Y + row.Bounds.Height * fraction);
    }

    private static async Task StartDragAsync(UiTestHost host, Point from, Point to)
    {
        var window = host.Window!;
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        window.MouseMove(new Point(from.X + 10, from.Y), RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        window.MouseMove(to, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
    }

    private static async Task ReleaseDragAsync(UiTestHost host, Point point)
    {
        host.Window!.MouseUp(point, MouseButton.Left);
        await host.PumpAsync();
    }

    private static async Task ClickAsync(UiTestHost host, Control control)
    {
        var window = host.Window!;
        var point = Center(control, window);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        window.MouseUp(point, MouseButton.Left);
        await host.PumpAsync();
    }

    private static async Task PinAllAsync(UiTestHost host, params string[] keys)
    {
        foreach (var key in keys)
            _ = host.ViewModel.Library.PlacePin(key, null);
        await host.PumpAsync();
    }

    private static string[] PinKeys(UiTestHost host) =>
        host.ViewModel.Library.Pins.Select(row => row.Key).ToArray();

    [AvaloniaFact]
    public async Task Shelf_drag_inserts_before_and_after_pin_midpoints_and_cleans_up()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")],
            Surface("one", "two", "three"));
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        await PinAllAsync(host, TwoKey);

        var rowTwo = PinButton(window, TwoKey);
        var from = Center(GameButton(window, OneKey), window);
        var target = RowPoint(rowTwo, window, 0.25);
        await StartDragAsync(host, from, target);

        var shell = Named<Grid>(window, "ShellGrid");
        var marker = Named<Border>(window, "PinMarker");
        var badge = Named<Border>(window, "DragBadge");
        var hint = Named<TextBlock>(window, "DropHint");
        shell.Classes.Contains("offerPin").Should().BeTrue();
        shell.Classes.Contains("fromPin").Should().BeFalse();
        badge.IsVisible.Should().BeTrue();
        hint.Text.Should().Be("Pin here");
        marker.IsVisible.Should().BeTrue();
        marker.Width.Should().BeApproximately(rowTwo.Bounds.Width, 0.5);
        var origin = rowTwo.TranslatePoint(default, window)!.Value;
        Canvas.GetLeft(marker).Should().BeApproximately(origin.X, 0.5);
        Canvas.GetTop(marker).Should().BeApproximately(origin.Y - marker.Height / 2, 0.5);
        PinGroup(window).Classes.Contains("drop").Should().BeTrue();

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(OneKey, TwoKey);
        marker.IsVisible.Should().BeFalse();
        badge.IsVisible.Should().BeFalse();
        shell.Classes.Contains("offerPin").Should().BeFalse();
        shell.Classes.Contains("fromPin").Should().BeFalse();
        shell.Classes.Contains("overLibrary").Should().BeFalse();
        PinGroup(window).Classes.Contains("drop").Should().BeFalse();

        rowTwo = PinButton(window, TwoKey);
        from = Center(GameButton(window, ThreeKey), window);
        target = RowPoint(rowTwo, window, 0.75);
        await StartDragAsync(host, from, target);
        marker.IsVisible.Should().BeTrue();
        hint.Text.Should().Be("Pin here");
        origin = rowTwo.TranslatePoint(default, window)!.Value;
        Canvas.GetTop(marker)
            .Should().BeApproximately(origin.Y + rowTwo.Bounds.Height - marker.Height / 2, 0.5);

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(OneKey, TwoKey, ThreeKey);
        host.ViewModel.IsLibraryActive.Should().BeTrue();
        host.ViewModel.IsGameActive.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Pinned_drag_reorders_by_midpoint_on_another_page()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")],
            Surface("one", "two", "three"));
        await using var host = await OpenLibraryAsync(api, temp);
        await PinAllAsync(host, OneKey, TwoKey, ThreeKey);
        host.ViewModel.NavigateSettingsCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSettingsActive && !host.ViewModel.IsLibraryActive);
        await host.PumpAsync();

        var window = host.Window!;
        var rowOne = PinButton(window, OneKey);
        var rowThree = PinButton(window, ThreeKey);
        var from = Center(rowThree, window);
        var target = RowPoint(rowOne, window, 0.25);
        await StartDragAsync(host, from, target);

        var shell = Named<Grid>(window, "ShellGrid");
        shell.Classes.Contains("fromPin").Should().BeTrue();
        shell.Classes.Contains("offerPin").Should().BeFalse();
        PinButton(window, ThreeKey).Classes.Contains("dragSource").Should().BeTrue();
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Move here");
        Named<Border>(window, "PinMarker").IsVisible.Should().BeTrue();
        PinGroup(window).Classes.Contains("drop").Should().BeTrue();

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(ThreeKey, OneKey, TwoKey);
        host.ViewModel.IsSettingsActive.Should().BeTrue();
        host.ViewModel.IsLibraryActive.Should().BeFalse();
        shell.Classes.Contains("fromPin").Should().BeFalse();
        PinButton(window, ThreeKey).Classes.Contains("dragSource").Should().BeFalse();
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Pinned_drag_dropped_on_library_content_unpins_and_undo_restores_position()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")],
            Surface("one", "two", "three"));
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        await PinAllAsync(host, OneKey, TwoKey, ThreeKey);

        var from = Center(PinButton(window, TwoKey), window);
        var target = Center(GameButton(window, OneKey), window);
        await StartDragAsync(host, from, target);

        var shell = Named<Grid>(window, "ShellGrid");
        shell.Classes.Contains("fromPin").Should().BeTrue();
        shell.Classes.Contains("overLibrary").Should().BeTrue();
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Unpin from sidebar");
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();
        PinGroup(window).Classes.Contains("drop").Should().BeFalse();

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(OneKey, ThreeKey);
        shell.Classes.Contains("overLibrary").Should().BeFalse();
        Named<Border>(window, "Notice").IsVisible.Should().BeTrue();

        var undo = window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Content as string == "Undo");
        await ClickAsync(host, undo);
        await host.PumpUntilAsync(() => PinKeys(host).SequenceEqual([OneKey, TwoKey, ThreeKey]));
    }

    [AvaloniaFact]
    public async Task Pinned_drag_ignores_other_pages_and_unpins_on_library_link_without_navigation()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], Surface("one", "two"));
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        await PinAllAsync(host, OneKey, TwoKey);
        host.ViewModel.NavigateSettingsCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsSettingsActive && !host.ViewModel.IsLibraryActive);
        await host.PumpAsync();

        var shell = Named<Grid>(window, "ShellGrid");
        var from = Center(PinButton(window, TwoKey), window);
        var other = new Point(window.Bounds.Width * 0.6, window.Bounds.Height * 0.55);
        await StartDragAsync(host, from, other);
        shell.Classes.Contains("fromPin").Should().BeTrue();
        shell.Classes.Contains("overLibrary").Should().BeFalse();
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();
        Named<TextBlock>(window, "DropHint").Text.Should().Contain("Drag to library");

        await ReleaseDragAsync(host, other);
        PinKeys(host).Should().Equal(OneKey, TwoKey);
        host.ViewModel.IsSettingsActive.Should().BeTrue();

        var link = LibraryLink(window);
        from = Center(PinButton(window, TwoKey), window);
        var target = Center(link, window);
        await StartDragAsync(host, from, target);
        shell.Classes.Contains("overLibrary").Should().BeTrue();
        link.Classes.Contains("drop").Should().BeTrue();
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Unpin from sidebar");
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(OneKey);
        link.Classes.Contains("drop").Should().BeFalse();
        host.ViewModel.IsSettingsActive.Should().BeTrue();
        host.ViewModel.IsLibraryActive.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Empty_pin_slot_pins_games_and_compact_rail_still_reorders_pins()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], Surface("one", "two"));
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        var shell = Named<Grid>(window, "ShellGrid");
        PinSlot(window).IsEffectivelyVisible.Should().BeFalse();

        var from = Center(GameButton(window, OneKey), window);
        await StartDragAsync(host, from, from);
        var slot = PinSlot(window);
        slot.IsEffectivelyVisible.Should().BeTrue();
        shell.Classes.Contains("offerPin").Should().BeTrue();
        var slotPoint = Center(slot, window);
        window.MouseMove(slotPoint, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Pin here");
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();
        slot.Classes.Contains("drop").Should().BeTrue();

        await ReleaseDragAsync(host, slotPoint);
        PinKeys(host).Should().Equal(OneKey);
        slot.IsEffectivelyVisible.Should().BeFalse();

        from = Center(GameButton(window, TwoKey), window);
        await StartDragAsync(host, from, from);
        slotPoint = Center(PinSlot(window), window);
        window.MouseMove(slotPoint, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        await ReleaseDragAsync(host, slotPoint);
        PinKeys(host).Should().Equal(OneKey, TwoKey);

        window.Classes.Remove("motion");
        var collapse = window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && ToolTip.GetTip(button) as string == "Collapse sidebar");
        await ClickAsync(host, collapse);
        await host.PumpUntilAsync(() => shell.Classes.Contains("compact"));

        var rowTwo = PinButton(window, TwoKey);
        rowTwo.Bounds.Width.Should().BeLessThan(80);
        var rowOne = PinButton(window, OneKey);
        from = Center(rowTwo, window);
        var target = RowPoint(rowOne, window, 0.25);
        await StartDragAsync(host, from, target);
        var marker = Named<Border>(window, "PinMarker");
        marker.IsVisible.Should().BeTrue();
        marker.Width.Should().BeApproximately(rowTwo.Bounds.Width, 0.5);

        await ReleaseDragAsync(host, target);
        PinKeys(host).Should().Equal(TwoKey, OneKey);
        shell.Classes.Contains("compact").Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Escape_cancels_drag_without_commit_or_click()
    {
        using var temp = new TempDirectory();
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], Surface("one", "two"));
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        await PinAllAsync(host, TwoKey);

        var from = Center(GameButton(window, OneKey), window);
        var target = RowPoint(PinButton(window, TwoKey), window, 0.25);
        await StartDragAsync(host, from, target);
        Named<Border>(window, "DragBadge").IsVisible.Should().BeTrue();
        Named<Border>(window, "PinMarker").IsVisible.Should().BeTrue();

        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        await host.PumpAsync();
        Named<Border>(window, "DragBadge").IsVisible.Should().BeFalse();
        Named<Border>(window, "PinMarker").IsVisible.Should().BeFalse();
        var shell = Named<Grid>(window, "ShellGrid");
        shell.Classes.Contains("offerPin").Should().BeFalse();
        shell.Classes.Contains("fromPin").Should().BeFalse();
        shell.Classes.Contains("overLibrary").Should().BeFalse();
        PinGroup(window).Classes.Contains("drop").Should().BeFalse();

        window.MouseUp(target, MouseButton.Left);
        await host.PumpAsync();
        PinKeys(host).Should().Equal(TwoKey);
        host.ViewModel.IsLibraryActive.Should().BeTrue();
        host.ViewModel.IsGameActive.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Small_pointer_motion_below_threshold_still_clicks_the_game()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await OpenLibraryAsync(api);
        var window = host.Window!;
        var card = window.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("game")
                && button.DataContext is LibraryRowViewModel);
        var point = Center(card, window);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        var near = new Point(point.X + 3, point.Y);
        window.MouseMove(near, RawInputModifiers.LeftMouseButton);
        await host.PumpAsync();
        Named<Border>(window, "DragBadge").IsVisible.Should().BeFalse();

        window.MouseUp(near, MouseButton.Left);
        await host.PumpUntilAsync(() => host.ViewModel.IsGameActive);
        host.ViewModel.IsLibraryActive.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Pinned_drag_to_collection_or_favorite_stays_pinned()
    {
        using var temp = new TempDirectory();
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("one", "eco:one", "One"),
                SurfaceTestData.Game("two", "eco:two", "Two"),
            ],
            [SurfaceTestData.Collection("Weekend")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], mutable);
        await using var host = await OpenLibraryAsync(api, temp);
        var window = host.Window!;
        var library = host.ViewModel.Library;
        var favoritePart = window.LayoutEditor.For(SurfaceSlots.Sidebar)
            .Single(part => part.Mount.Id == "FavoriteLink");
        window.LayoutEditor.Toggle(favoritePart);
        await host.PumpAsync();
        await PinAllAsync(host, OneKey, TwoKey);

        var collectionItem = window.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => item.IsEffectivelyVisible && item.DataContext is LibraryCollection collection
                && collection.Name == "Weekend");
        var from = Center(PinButton(window, TwoKey), window);
        var target = Center(collectionItem, window);
        await StartDragAsync(host, from, target);
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Add to Weekend");
        collectionItem.Classes.Contains("drop").Should().BeTrue();
        Named<Grid>(window, "ShellGrid").Classes.Contains("overLibrary").Should().BeFalse();

        await ReleaseDragAsync(host, target);
        await host.PumpUntilAsync(() => library.Contains("Weekend", TwoKey));
        PinKeys(host).Should().Equal(OneKey, TwoKey);
        mutable.Current.Catalog!.Collections.Single(collection => collection.Name == "Weekend")
            .Members.Should().Contain("two");

        var favoriteItem = window.GetVisualDescendants().OfType<NavigationItem>()
            .Single(item => item.IsEffectivelyVisible && item.Tag as string == "favorites");
        from = Center(PinButton(window, TwoKey), window);
        target = Center(favoriteItem, window);
        await StartDragAsync(host, from, target);
        Named<TextBlock>(window, "DropHint").Text.Should().Be("Add to favorites");
        favoriteItem.Classes.Contains("drop").Should().BeTrue();

        await ReleaseDragAsync(host, target);
        await host.PumpUntilAsync(() => library.InstalledGames.Single(row => row.Key == TwoKey).IsFavorite);
        PinKeys(host).Should().Equal(OneKey, TwoKey);
        library.Pins.Single(row => row.Key == TwoKey).IsPinned.Should().BeTrue();
        mutable.Current.Catalog!.Games.Single(game => game.Id == "two").Favorite.Should().BeTrue();
        mutable.Edits.Should().Contain(edit =>
            edit.Kind == SurfaceEditKinds.SetMember && edit.Collection == "Weekend"
            && edit.ItemId == "two" && edit.Value == true);
        mutable.Edits.Should().Contain(edit =>
            edit.Kind == SurfaceEditKinds.SetFavorite && edit.ItemId == "two" && edit.Value == true);
    }
}
