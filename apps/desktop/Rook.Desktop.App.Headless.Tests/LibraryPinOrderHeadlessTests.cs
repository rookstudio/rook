using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.State;
using Rook.Desktop.Library;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class LibraryPinOrderHeadlessTests
{
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");
    private const string SurfaceId = "library.catalog";

    private static void ConfigureLibrary(
        ScriptedApplicationApi api,
        IReadOnlyList<GameCard> cards,
        MutableSurfaceCatalog mutable)
    {
        IReadOnlyList<ModuleSurface> CurrentSurfaces() => [mutable.Current];
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.SnapshotAt(
            cards,
            Stamp,
            surfaces: CurrentSurfaces()));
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

    private static LibraryView FindLibraryView(UiTestHost host) =>
        host.Window!.GetVisualDescendants().OfType<LibraryView>().Single();

    private static GameCard Card(string id, string name) =>
        WorkspaceTestData.Card(id, displayName: name);

    private static MutableSurfaceCatalog Surface(params SurfaceGame[] games) =>
        new(SurfaceTestData.Catalog(SurfaceId, "Library", games));

    [AvaloniaFact]
    public async Task Place_pin_orders_at_edges_and_persists_across_reload()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        var mutable = Surface(
            SurfaceTestData.Game("one", "eco:one", "One"),
            SurfaceTestData.Game("two", "eco:two", "Two"),
            SurfaceTestData.Game("three", "eco:three", "Three"));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")], mutable);

        await using (var host = await OpenLibraryAsync(api, temp, preferencesPath))
        {
            var library = host.ViewModel.Library;
            var view = FindLibraryView(host);
            var changes = new List<(string Message, Action Undo)>();
            view.MembershipChanged += (message, undo) => changes.Add((message, undo));
            var one = library.InstalledGames.Single(row => row.Key == "game:eco:one");
            var two = library.InstalledGames.Single(row => row.Key == "game:eco:two");
            var three = library.InstalledGames.Single(row => row.Key == "game:eco:three");

            view.PlacePin(one, null);
            view.PlacePin(two, null);
            view.PlacePin(three, null);
            library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");
            changes.Select(change => change.Message).Should().Equal(
                "One pinned to sidebar", "Two pinned to sidebar", "Three pinned to sidebar");

            view.PlacePin(three, two.Key);
            library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:three", "game:eco:two");
            view.PlacePin(one, two.Key);
            library.Pins.Select(row => row.Key).Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
            view.PlacePin(two, three.Key);
            library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:three", "game:eco:one");
            view.PlacePin(two, null);
            library.Pins.Select(row => row.Key).Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
            changes.Should().HaveCount(7);
            changes[^1].Message.Should().Be("Two moved in Pinned");
            library.Pins.Should().OnlyContain(row => row.IsPinned);

            await host.ViewModel.FlushPreferencesAsync();
            var saved = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
            saved.Pins.Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
            saved.Pins.Should().OnlyHaveUniqueItems();
        }

        await using var reloaded = await OpenLibraryAsync(api, temp, preferencesPath);
        reloaded.ViewModel.Library.Pins.Select(row => row.Key)
            .Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
    }

    [AvaloniaFact]
    public async Task Place_pin_same_slot_self_and_stale_targets_are_safe_noops()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "layout": "list",
                "sort": "name",
                "descending": false,
                "pins": ["game:eco:one", "game:eco:two"]
              }
            }
            """);
        var mutable = Surface(
            SurfaceTestData.Game("one", "eco:one", "One"),
            SurfaceTestData.Game("two", "eco:two", "Two"));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two")], mutable);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        var view = FindLibraryView(host);
        var changes = new List<(string Message, Action Undo)>();
        view.MembershipChanged += (message, undo) => changes.Add((message, undo));
        var one = library.InstalledGames.Single(row => row.Key == "game:eco:one");
        var two = library.InstalledGames.Single(row => row.Key == "game:eco:two");
        var pins = library.Pins;
        pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");

        view.PlacePin(one, one.Key);
        view.PlacePin(two, two.Key);
        view.PlacePin(one, two.Key);
        view.PlacePin(two, null);
        view.PlacePin(two, "game:eco:unknown");
        library.PlacePin("game:eco:unknown", null).Should().BeNull();
        library.PlacePin("game:eco:three", null).Should().BeNull();

        changes.Should().BeEmpty();
        ReferenceEquals(library.Pins, pins).Should().BeTrue("no-op placements must not reproject pins");
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        library.LayoutPreferences.Layout.Should().Be("list");
        library.LayoutPreferences.Sort.Should().Be("name");
        library.LayoutPreferences.Descending.Should().BeFalse();

        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        saved.Pins.Should().Equal("game:eco:one", "game:eco:two");
        saved.Layout.Should().Be("list");
        saved.Sort.Should().Be("name");
        saved.Descending.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Place_pin_preserves_hidden_and_filtered_preferences_and_rejects_hidden_targets()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "pins": ["game:eco:hidden", "game:eco:one", "game:eco:two", "game:eco:gone"]
              }
            }
            """);
        var mutable = Surface(
            SurfaceTestData.Game("one", "eco:one", "One"),
            SurfaceTestData.Game("two", "eco:two", "Two"),
            SurfaceTestData.Game("hidden-entry", "eco:hidden", "Hidden", hidden: true));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:hidden", "Hidden"), Card("eco:two", "Two")], mutable);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        var view = FindLibraryView(host);
        var changes = new List<(string Message, Action Undo)>();
        view.MembershipChanged += (message, undo) => changes.Add((message, undo));
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        var one = library.InstalledGames.Single(row => row.Key == "game:eco:one");
        var two = library.InstalledGames.Single(row => row.Key == "game:eco:two");

        view.PlacePin(two, one.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");
        changes.Should().ContainSingle().Which.Message.Should().Be("Two moved in Pinned");

        view.PlacePin(one, "game:eco:hidden");
        view.PlacePin(one, "game:eco:gone");
        view.PlacePin(one, one.Key);
        changes.Should().ContainSingle();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");

        library.SearchText = "Two";
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:two");
        view.PlacePin(one, two.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        library.SearchText = string.Empty;
        library.InstalledGames.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");

        await host.ViewModel.FlushPreferencesAsync();
        var ordered = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        ordered.Pins.Should().Equal("game:eco:hidden", "game:eco:one", "game:eco:two", "game:eco:gone");

        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");
        await host.ViewModel.FlushPreferencesAsync();
        var restored = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        restored.Pins.Should().Equal("game:eco:hidden", "game:eco:two", "game:eco:one", "game:eco:gone");

        view.ChangePin(one);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two");
        changes[^1].Message.Should().Be("One unpinned");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");
        await host.ViewModel.FlushPreferencesAsync();
        var afterUnpin = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        afterUnpin.Pins.Should().Equal("game:eco:hidden", "game:eco:two", "game:eco:one", "game:eco:gone");
    }

    [AvaloniaFact]
    public async Task Unpin_reorder_re_pin_and_undo_restore_original_positions()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "pins": ["game:eco:one", "game:eco:two", "game:eco:three"]
              }
            }
            """);
        var mutable = Surface(
            SurfaceTestData.Game("one", "eco:one", "One"),
            SurfaceTestData.Game("two", "eco:two", "Two"),
            SurfaceTestData.Game("three", "eco:three", "Three"),
            SurfaceTestData.Game("four", "eco:four", "Four"));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api,
        [
            Card("eco:one", "One"), Card("eco:two", "Two"),
            Card("eco:three", "Three"), Card("eco:four", "Four"),
        ], mutable);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        var view = FindLibraryView(host);
        var changes = new List<(string Message, Action Undo)>();
        view.MembershipChanged += (message, undo) => changes.Add((message, undo));
        var one = library.InstalledGames.Single(row => row.Key == "game:eco:one");
        var two = library.InstalledGames.Single(row => row.Key == "game:eco:two");
        var three = library.InstalledGames.Single(row => row.Key == "game:eco:three");
        var four = library.InstalledGames.Single(row => row.Key == "game:eco:four");

        view.PlacePin(three, one.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
        changes[^1].Message.Should().Be("Three moved in Pinned");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");

        view.ChangePin(one);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:three");
        changes[^1].Message.Should().Be("One unpinned");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");

        view.ChangePin(two);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:three");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");

        view.ChangePin(three);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");

        view.ChangePin(two);
        var unpinUndo = changes[^1].Undo;
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:three");
        view.ChangePin(two);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:three", "game:eco:two");
        changes[^1].Message.Should().Be("Two pinned to sidebar");
        unpinUndo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");

        view.PlacePin(four, two.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:four", "game:eco:two", "game:eco:three");
        changes[^1].Message.Should().Be("Four pinned to sidebar");
        four.IsPinned.Should().BeTrue();
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");
        four.IsPinned.Should().BeFalse();

        view.ChangePin(four);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three", "game:eco:four");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one", "game:eco:two", "game:eco:three");
        four.IsPinned.Should().BeFalse();

        view.PlacePin(three, one.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
        await host.ViewModel.FlushPreferencesAsync();
        var saved = (await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync()).Library;
        saved.Pins.Should().Equal("game:eco:three", "game:eco:one", "game:eco:two");
        saved.Pins.Should().OnlyHaveUniqueItems();
    }

    [AvaloniaFact]
    public async Task Pin_ordering_leaves_favorites_collections_and_layout_unchanged()
    {
        using var temp = new TempDirectory();
        var preferencesPath = temp.File("desktop.json");
        await File.WriteAllTextAsync(preferencesPath,
            """
            {
              "library": {
                "layout": "list",
                "sort": "time",
                "descending": true,
                "dense": true,
                "captionsBelow": true,
                "pins": ["game:eco:one"]
              }
            }
            """);
        var mutable = new MutableSurfaceCatalog(SurfaceTestData.Catalog(
            SurfaceId,
            "Library",
            [
                SurfaceTestData.Game("one", "eco:one", "One", favorite: true),
                SurfaceTestData.Game("two", "eco:two", "Two"),
                SurfaceTestData.Game("three", "eco:three", "Three"),
            ],
            [SurfaceTestData.Collection("Mixed", "one", "two")]));
        var api = new ScriptedApplicationApi();
        ConfigureLibrary(api, [Card("eco:one", "One"), Card("eco:two", "Two"), Card("eco:three", "Three")], mutable);

        await using var host = await OpenLibraryAsync(api, temp, preferencesPath);
        var library = host.ViewModel.Library;
        var view = FindLibraryView(host);
        var changes = new List<(string Message, Action Undo)>();
        view.MembershipChanged += (message, undo) => changes.Add((message, undo));
        var one = library.InstalledGames.Single(row => row.Key == "game:eco:one");
        var two = library.InstalledGames.Single(row => row.Key == "game:eco:two");
        var favorites = library.InstalledGames.Select(row => (row.Key, row.IsFavorite)).ToArray();
        var collections = library.Collections.ToArray();
        var before = library.LayoutPreferences;
        var beforeLayout = host.ViewModel.LayoutPreferences;
        library.FavoriteCount.Should().Be(1);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:one");

        view.PlacePin(two, one.Key);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");
        view.ChangePin(one);
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two");
        changes[^1].Undo();
        library.Pins.Select(row => row.Key).Should().Equal("game:eco:two", "game:eco:one");

        library.FavoriteCount.Should().Be(1);
        library.InstalledGames.Select(row => (row.Key, row.IsFavorite)).Should().Equal(favorites);
        library.Collections.Should().Equal(collections);
        mutable.Edits.Should().BeEmpty("pins remain local shell preferences");
        var after = library.LayoutPreferences;
        after.Layout.Should().Be(before.Layout);
        after.Sort.Should().Be(before.Sort);
        after.Descending.Should().Be(before.Descending);
        after.Dense.Should().Be(before.Dense);
        after.CaptionsBelow.Should().Be(before.CaptionsBelow);
        after.FlatGrid.Should().Be(before.FlatGrid);
        host.ViewModel.LayoutPreferences.Should().Be(beforeLayout);
        host.ViewModel.LayoutPreferences.VisibilityOverrides.Should().Equal(beforeLayout.VisibilityOverrides);
        host.ViewModel.LayoutPreferences.PlacementOrder.Should().Equal(beforeLayout.PlacementOrder);
        host.ViewModel.LayoutPreferences.FoldedGroups.Should().Equal(beforeLayout.FoldedGroups);

        await host.ViewModel.FlushPreferencesAsync();
        var savedPreferences = await new JsonDesktopPreferencesStore(preferencesPath).LoadAsync();
        var saved = savedPreferences.Library;
        savedPreferences.Layout.Should().Be(beforeLayout);
        saved.Pins.Should().Equal("game:eco:two", "game:eco:one");
        saved.Favorites.Should().BeNull();
        saved.Collections.Should().BeNull();
        saved.Layout.Should().Be("list");
        saved.Sort.Should().Be("time");
        saved.Descending.Should().BeTrue();
        saved.Dense.Should().BeTrue();
        saved.CaptionsBelow.Should().BeTrue();
    }
}
