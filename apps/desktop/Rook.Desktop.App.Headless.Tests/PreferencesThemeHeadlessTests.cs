using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using FluentAssertions;
using Respect.Avalonia.UI;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PreferencesThemeHeadlessTests
{
    private static readonly string[] TokenKeys =
    [
        "RespectBackgroundBrush",
        "RespectSurfaceBrush",
        "RespectSurfaceAltBrush",
        "RespectBorderBrush",
        "RespectTextBrush",
        "RespectMutedTextBrush",
        "RespectAccentBrush",
        "RespectOnAccentBrush",
        "RespectPositiveBrush",
        "RespectWarningBrush",
        "RespectDangerBrush",
    ];

    private static void AssertThemeTokensResolve()
    {
        var application = Application.Current;
        application.Should().NotBeNull();
        foreach (var key in TokenKeys)
        {
            application!.TryFindResource(key, out var value).Should().BeTrue($"token {key} must resolve");
            value.Should().NotBeNull($"token {key} must have a value");
        }
    }

    [AvaloniaFact]
    public async Task Compact_navigation_keeps_the_current_route_when_expanded_and_after_back()
    {
        await using var host = await UiTestHost.CreateAsync();
        var window = host.Window!;
        var items = window.GetVisualDescendants().OfType<NavigationItem>().ToArray();
        var initial = items.Single(item => item.IsCurrent);
        var library = items.Single(item => item.Command == host.ViewModel.NavigateLibraryCommand);
        await host.ViewModel.UpdateWindowPreferencesAsync(900, 600, "normal");
        await host.PumpUntilAsync(() => library.IsCompact);
        var center = library.TranslatePoint(new Point(library.Bounds.Width / 2, library.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive);
        await host.ViewModel.UpdateWindowPreferencesAsync(1280, 800, "normal");
        await host.PumpUntilAsync(() => !library.IsCompact);
        items.Single(item => item.IsCurrent).Should().BeSameAs(library);
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        window.KeyReleaseQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await host.PumpUntilAsync(() => initial.IsCurrent);
        host.ViewModel.CanGoForward.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Theme_tokens_resolve_and_preferences_round_trip_across_reopen()
    {
        AssertThemeTokensResolve();
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("desktop.json"));
        await store.SaveAsync(new DesktopPreferences
        {
            ThemeId = "dark",
            WindowWidth = 1024,
            WindowHeight = 700,
            LastRoute = "game:eco%3Atest",
            OperationDockOpen = true,
        });

        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var host = await UiTestHost.CreateAsync(api, temp: temp, preferencesPath: store.FilePath);
        try
        {
            host.ViewModel.SelectedTheme.Should().Be("dark");
            Application.Current!.RequestedThemeVariant.Should().Be(ThemeVariant.Dark);
            host.ViewModel.WindowWidth.Should().Be(1024);
            host.ViewModel.WindowHeight.Should().Be(700);
            host.ViewModel.WindowStateToken.Should().Be("normal");
            host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
            await host.AwaitProjectedAsync(
                host.Shell.LastGameActivation,
                () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
            host.Window!.Width.Should().Be(1024);
            host.Window.Height.Should().Be(700);
            var darkBackground = host.Window.Background;
            darkBackground.Should().NotBeNull();

            await host.ViewModel.SetThemeAsync("light");
            Application.Current.RequestedThemeVariant.Should().Be(ThemeVariant.Light);
            host.ViewModel.SelectedTheme.Should().Be("light");
            await host.PumpAsync();
            host.Window.Background.Should().NotBeNull().And.NotBe(darkBackground);
            await host.ViewModel.UpdateWindowPreferencesAsync(900, 640, "normal");
            await host.ViewModel.SetOperationDockOpenAsync(false);
            host.Window.WindowState = WindowState.Maximized;
            await host.PumpAsync();
        }
        finally
        {
            await host.DisposeAsync();
        }

        var saved = await store.LoadAsync();
        saved.ThemeId.Should().Be("light");
        saved.WindowWidth.Should().Be(900);
        saved.WindowHeight.Should().Be(640);
        saved.WindowState.Should().Be("maximized");
        saved.OperationDockOpen.Should().BeFalse();
        saved.LastRoute.Should().Be("game:eco%3Atest");

        var api2 = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api2, "eco:test");
        var reopened = await UiTestHost.CreateAsync(api2, temp: temp, preferencesPath: store.FilePath);
        try
        {
            reopened.ViewModel.SelectedTheme.Should().Be("light");
            Application.Current!.RequestedThemeVariant.Should().Be(ThemeVariant.Light);
            reopened.ViewModel.WindowWidth.Should().Be(900);
            reopened.ViewModel.WindowHeight.Should().Be(640);
            reopened.ViewModel.WindowStateToken.Should().Be("maximized");
            reopened.ViewModel.IsOperationDockOpen.Should().BeFalse();
            reopened.ViewModel.OperationDock.IsOpen.Should().BeFalse();
            reopened.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
            reopened.Window!.Width.Should().Be(900);
            reopened.Window.Height.Should().Be(640);
            reopened.Window.WindowState.Should().Be(WindowState.Maximized);
            await reopened.AwaitProjectedAsync(
                reopened.Shell.LastGameActivation,
                () => reopened.ViewModel.IsGameActive && reopened.ViewModel.Workspace.HasLoadedWorkspace);

            await reopened.ViewModel.SetThemeAsync("system");
            Application.Current.RequestedThemeVariant.Should().Be(ThemeVariant.Default);
        }
        finally
        {
            await reopened.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Corrupt_preferences_fall_back_to_defaults_without_throwing()
    {
        using var temp = new TempDirectory();
        var path = temp.File("desktop.json");
        await File.WriteAllTextAsync(path, "{ this is not valid json");
        var host = await UiTestHost.CreateAsync(
            preferencesPath: path,
            temp: temp);
        try
        {
            host.ViewModel.SelectedTheme.Should().Be("system");
            Application.Current!.RequestedThemeVariant.Should().Be(ThemeVariant.Default);
            host.ViewModel.WindowWidth.Should().Be(1280);
            host.ViewModel.WindowHeight.Should().Be(800);
            host.ViewModel.WindowStateToken.Should().Be("normal");
            host.ViewModel.IsOperationDockOpen.Should().BeTrue();
            host.Shell.CurrentRoute.Should().Be(new OverviewRoute());
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
