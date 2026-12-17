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
        defaults.OperationDockOpen.Should().BeTrue();

        var preferences = new DesktopPreferences
        {
            WindowWidth = 1600,
            WindowHeight = 900,
            WindowState = "maximized",
            LastRoute = "game:eco%3Atest",
            SidebarWidth = 321.5,
            SidebarCollapsed = true,
            OperationDockOpen = false,
            ThemeId = "dark",
            Locale = "en",
        };
        await store.SaveAsync(preferences);
        File.Exists(path).Should().BeTrue();
        var loaded = await store.LoadAsync();
        loaded.Should().Be(preferences);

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
