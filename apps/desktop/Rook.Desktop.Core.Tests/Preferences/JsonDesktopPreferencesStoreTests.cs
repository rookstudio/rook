using System.Text.Json;
using FluentAssertions;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Preferences;

public sealed class JsonDesktopPreferencesStoreTests
{
    [Fact]
    public async Task Round_trip_uses_injected_path_creates_directory_and_leaves_no_temp_files()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "nested", "preferences.json");
        var store = new JsonDesktopPreferencesStore(path);
        store.FilePath.Should().Be(Path.GetFullPath(path));

        var defaults = await store.LoadAsync();
        defaults.WindowWidth.Should().Be(1280);
        defaults.ThemeId.Should().Be("system");

        var preferences = new DesktopPreferences
        {
            WindowWidth = 1600,
            WindowHeight = 900,
            WindowState = "maximized",
            LastRoute = "game:eco%3Atest",
            SidebarWidth = 321.5,
            SidebarCollapsed = true,
            ThemeId = "dark",
            Locale = "en",
        };
        await store.SaveAsync(preferences);
        File.Exists(path).Should().BeTrue();
        var loaded = await store.LoadAsync();
        loaded.DetailedReview.Should().BeFalse("ordinary simple review is the default");
        loaded.Should().Be(preferences);

        var detailed = preferences with { DetailedReview = true };
        await store.SaveAsync(detailed);
        var detailedLoaded = await store.LoadAsync();
        detailedLoaded.DetailedReview.Should().BeTrue();
        detailedLoaded.Should().Be(detailed);
        var json = await File.ReadAllTextAsync(path);
        json.Should().Contain("\"detailedReview\": true");

        Directory.GetFiles(Path.GetDirectoryName(path)!)
            .Select(Path.GetFileName)
            .Should().Equal("preferences.json");
    }

    [Fact]
    public async Task Corrupt_file_and_out_of_range_values_fall_back_to_sanitized_defaults()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(path, "{ not valid json");
        var corrupt = await store.LoadAsync();
        corrupt.Should().Be(new DesktopPreferences());

        await File.WriteAllTextAsync(
            path,
            """
            {
              "windowWidth": -50,
              "windowHeight": 0,
              "windowState": "bogus",
              "sidebarWidth": -10,
              "themeId": "",
              "locale": null,
              "lastRoute": null
            }
            """);
        var sanitized = await store.LoadAsync();
        sanitized.WindowWidth.Should().Be(1280);
        sanitized.WindowHeight.Should().Be(800);
        sanitized.WindowState.Should().Be("normal");
        sanitized.SidebarWidth.Should().Be(240);
        sanitized.ThemeId.Should().Be("system");
        sanitized.Locale.Should().Be("system");
        sanitized.LastRoute.Should().BeNull();
    }

    [Fact]
    public async Task Legacy_operation_dock_preference_is_ignored_on_load_and_save()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "operationDockOpen": false,
              "themeId": "dark",
              "windowWidth": 1440
            }
            """);

        var loaded = await store.LoadAsync();
        loaded.Should().Be(new DesktopPreferences { ThemeId = "dark", WindowWidth = 1440 });

        await store.SaveAsync(loaded);
        var json = await File.ReadAllTextAsync(path);
        json.Should().NotContain("operationDockOpen");
    }

    [Fact]
    public async Task Library_preferences_round_trip_local_layout_and_pins_without_writing_legacy_membership()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);

        var defaults = await store.LoadAsync();
        defaults.Library.Should().NotBeNull();
        defaults.Library.Layout.Should().Be("grid");
        defaults.Library.Dense.Should().BeFalse();
        defaults.Library.Favorites.Should().BeNull("favorites are owned by the module surface catalog");
        defaults.Library.Pins.Should().BeEmpty();
        defaults.Library.Collections.Should().BeNull("collections are owned by the module surface catalog");

        var preferences = new DesktopPreferences
        {
            Library = new LibraryPreferences
            {
                Layout = "portrait",
                Sort = "recent",
                Descending = true,
                Dense = true,
                CaptionsBelow = true,
                FlatGrid = true,
                PinsCollapsed = true,
                CollectionsCollapsed = true,
                Pins = ["game:c"],
            },
        };
        await store.SaveAsync(preferences);
        var loaded = await store.LoadAsync();
        loaded.Should().Be(preferences);
        loaded.Library.Pins.Should().Equal("game:c");
        var json = await File.ReadAllTextAsync(path);
        json.Should().NotContain("\"favorites\"").And.NotContain("\"collections\"");
    }

    [Fact]
    public async Task Missing_library_properties_keep_the_declared_defaults()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(path, """{ "library": { "layout": "list" } }""");
        var defaults = new LibraryPreferences();
        defaults.Sort.Should().Be("recent");
        defaults.Descending.Should().BeTrue();
        var loaded = await store.LoadAsync();
        loaded.Library.Layout.Should().Be("list");
        loaded.Library.Sort.Should().Be("recent");
        loaded.Library.Descending.Should().BeTrue();
    }

    [Fact]
    public async Task Legacy_library_preferences_are_sanitized_for_migration()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);

        await File.WriteAllTextAsync(path, """{ "library": null }""");
        var nullLibrary = await store.LoadAsync();
        nullLibrary.Library.Should().Be(new LibraryPreferences());

        await File.WriteAllTextAsync(
            path,
            """
            {
              "library": {
                "layout": "bogus",
                "sort": null,
                "descending": true,
                "dense": true,
                "favorites": ["game:a", null, "", "  ", "game:a", "Game:A"],
                "pins": null,
                "collections": {
                  "  Favorite RPG  ": ["game:b", null, "", "game:b", "game:c"],
                  "favorite rpg": ["game:x"],
                  "   ": ["game:y"],
                  "1234567890123456789012345678901234567890123456789": ["game:z"],
                  "Empty": null
                }
              }
            }
            """);
        var sanitized = await store.LoadAsync();
        var library = sanitized.Library;
        library.Layout.Should().Be("grid");
        library.Sort.Should().Be("name");
        library.Descending.Should().BeTrue();
        library.Dense.Should().BeTrue();
        library.Favorites!.Should().Equal("game:a", "Game:A");
        library.Pins.Should().BeEmpty();
        var collections = library.Collections!;
        collections.Keys.Should().Equal("Favorite RPG", "Empty");
        collections["Favorite RPG"].Should().Equal("game:b", "game:c");
        collections["Empty"].Should().BeEmpty();
    }

    [Fact]
    public async Task Cleared_legacy_membership_is_not_written_and_pins_and_layout_survive()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "library": {
                "layout": "list",
                "favorites": ["game:a"],
                "collections": { "Weekend": ["game:b"] },
                "pins": ["game:c"]
              }
            }
            """);
        var legacy = await store.LoadAsync();
        legacy.Library.Favorites!.Should().Equal("game:a");
        legacy.Library.Collections!["Weekend"].Should().Equal("game:b");

        var cleared = legacy with
        {
            Library = legacy.Library with { Favorites = null, Collections = null },
        };
        await store.SaveAsync(cleared);
        var loaded = await store.LoadAsync();
        loaded.Library.Favorites.Should().BeNull();
        loaded.Library.Collections.Should().BeNull();
        loaded.Library.Layout.Should().Be("list");
        loaded.Library.Pins.Should().Equal("game:c");
        var json = await File.ReadAllTextAsync(path);
        json.Should().NotContain("\"favorites\"").And.NotContain("\"collections\"");
    }

    [Fact]
    public async Task Legacy_library_layout_preferences_migrate_to_shell_layout_without_reserialization()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "library": {
                "layout": "table",
                "sort": "time",
                "dense": true,
                "pins": ["game:c"],
                "visibilityOverrides": ["surface:b", "surface:a", "surface:b", " "],
                "placementOrder": ["surface:b", "surface:a"],
                "foldedGroups": ["group:one", "group:one", ""]
              }
            }
            """);

        var loaded = await store.LoadAsync();
        loaded.Library.Layout.Should().Be("table");
        loaded.Library.Sort.Should().Be("time");
        loaded.Library.Dense.Should().BeTrue();
        loaded.Library.Pins.Should().Equal("game:c");
        loaded.Layout.VisibilityOverrides.Should().Equal("surface:b", "surface:a");
        loaded.Layout.PlacementOrder.Should().Equal("surface:b", "surface:a");
        loaded.Layout.FoldedGroups.Should().Equal("group:one");

        await store.SaveAsync(loaded);
        var json = await File.ReadAllTextAsync(path);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var layout = root.GetProperty("layout");
        layout.GetProperty("visibilityOverrides").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("surface:b", "surface:a");
        layout.GetProperty("placementOrder").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("surface:b", "surface:a");
        layout.GetProperty("foldedGroups").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("group:one");
        var library = root.GetProperty("library");
        library.TryGetProperty("visibilityOverrides", out _).Should().BeFalse();
        library.TryGetProperty("placementOrder", out _).Should().BeFalse();
        library.TryGetProperty("foldedGroups", out _).Should().BeFalse();
        library.GetProperty("layout").GetString().Should().Be("table");

        var roundTrip = await store.LoadAsync();
        roundTrip.Should().Be(loaded);
    }

    [Fact]
    public async Task Existing_shell_layout_and_legacy_library_layout_merge_without_losing_keys()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await File.WriteAllTextAsync(
            path,
            """
            {
              "layout": {
                "visibilityOverrides": ["surface:new"],
                "placementOrder": ["surface:new"],
                "foldedGroups": ["group:new"]
              },
              "library": {
                "visibilityOverrides": ["surface:legacy", "surface:new"],
                "placementOrder": ["surface:legacy"],
                "foldedGroups": ["group:legacy"]
              }
            }
            """);

        var loaded = await store.LoadAsync();
        loaded.Layout.VisibilityOverrides.Should().Equal("surface:new", "surface:legacy");
        loaded.Layout.PlacementOrder.Should().Equal("surface:new", "surface:legacy");
        loaded.Layout.FoldedGroups.Should().Equal("group:new", "group:legacy");

        await store.SaveAsync(loaded);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var library = document.RootElement.GetProperty("library");
        library.TryGetProperty("visibilityOverrides", out _).Should().BeFalse();
        library.TryGetProperty("placementOrder", out _).Should().BeFalse();
        library.TryGetProperty("foldedGroups", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Appearance_preferences_default_normalize_and_round_trip_outside_library()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);

        var defaults = await store.LoadAsync();
        defaults.SelectedGlyphStyle.Should().Be("regular");
        defaults.AnimateGlyphs.Should().BeTrue();
        defaults.SelectedAccent.Should().Be("ember");
        defaults.Layout.Should().Be(new LayoutPreferences());

        var preferences = defaults with
        {
            SelectedGlyphStyle = "duo",
            AnimateGlyphs = false,
            SelectedAccent = "iris",
        };
        await store.SaveAsync(preferences);
        (await store.LoadAsync()).Should().Be(preferences);
        using (var saved = JsonDocument.Parse(await File.ReadAllTextAsync(path)))
        {
            var library = saved.RootElement.GetProperty("library");
            library.TryGetProperty("selectedGlyphStyle", out _).Should().BeFalse();
            library.TryGetProperty("animateGlyphs", out _).Should().BeFalse();
            library.TryGetProperty("selectedAccent", out _).Should().BeFalse();
        }

        await File.WriteAllTextAsync(
            path,
            """{ "selectedGlyphStyle": " Duo ", "selectedAccent": "Lagoon", "animateGlyphs": false }""");
        var normalized = await store.LoadAsync();
        normalized.SelectedGlyphStyle.Should().Be("duo");
        normalized.SelectedAccent.Should().Be("lagoon");
        normalized.AnimateGlyphs.Should().BeFalse();

        await File.WriteAllTextAsync(
            path,
            """{ "selectedGlyphStyle": "bogus", "selectedAccent": "neon", "layout": null, "library": null }""");
        var fallback = await store.LoadAsync();
        fallback.SelectedGlyphStyle.Should().Be("regular");
        fallback.SelectedAccent.Should().Be("ember");
        fallback.AnimateGlyphs.Should().BeTrue();
        fallback.Layout.Should().Be(new LayoutPreferences());
        fallback.Library.Should().Be(new LibraryPreferences());
    }

    [Fact]
    public async Task Concurrent_saves_serialize_and_leave_a_valid_file()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(width =>
            store.SaveAsync(new DesktopPreferences { WindowWidth = 1000 + width })));

        var loaded = await store.LoadAsync();
        loaded.WindowWidth.Should().BeInRange(1000, 1019);
        Directory.GetFiles(temp.Path).Select(Path.GetFileName).Should().Equal("prefs.json");
    }

    [Fact]
    public async Task Concurrent_updates_merge_without_losing_fields()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await store.SaveAsync(new DesktopPreferences
        {
            ThemeId = "system",
            Locale = "system",
        });

        var updates = new List<Task<DesktopPreferences>>();
        for (var index = 0; index < 25; index++)
        {
            var value = index;
            updates.Add(store.UpdateAsync(preferences =>
                preferences with { WindowWidth = 1000 + value }));
            updates.Add(store.UpdateAsync(preferences =>
                preferences with { ThemeId = $"theme-{value}" }));
            updates.Add(store.UpdateAsync(preferences =>
                preferences with { LastRoute = $"route-{value}" }));
        }

        await Task.WhenAll(updates);
        var loaded = await store.LoadAsync();
        loaded.WindowWidth.Should().BeInRange(1000, 1024);
        loaded.ThemeId.Should().StartWith("theme-");
        loaded.LastRoute.Should().StartWith("route-");
        loaded.Locale.Should().Be("system");
        Directory.GetFiles(temp.Path).Select(Path.GetFileName).Should().Equal("prefs.json");
    }
}
