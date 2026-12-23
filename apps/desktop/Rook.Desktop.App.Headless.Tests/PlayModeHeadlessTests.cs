using Avalonia.Headless.XUnit;
using FluentAssertions;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class PlayModeHeadlessTests
{
    [AvaloniaFact]
    public async Task Mode_toggle_preserves_route_parent_selection_query_and_history()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsLibraryActive && host.ViewModel.Library.HasLoaded);

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.PlayModel().HasGame);
        var play = host.PlayModel();
        var selected = play.Current;
        selected.Should().NotBeNull();
        play.Search("Test");
        play.Searching.Should().BeTrue();
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.ViewModel.CanGoBack.Should().BeFalse();

        selected!.OpenCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.ParentShelf.Should().Be("Play");
        host.ViewModel.CanGoBack.Should().BeTrue();
        host.ViewModel.CanGoForward.Should().BeFalse();

        await host.ViewModel.SetPresentationModeAsync(ShellPresentationModes.Desktop);
        host.ViewModel.PresentationMode.Should().Be(ShellPresentationModes.Desktop);
        host.ViewModel.IsPlayMode.Should().BeFalse();
        host.ViewModel.IsDesktopMode.Should().BeTrue();
        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.IsGameActive.Should().BeTrue();
        host.ViewModel.ParentShelf.Should().Be("Play");
        host.ViewModel.CanGoBack.Should().BeTrue();
        host.ViewModel.CanGoForward.Should().BeFalse();
        play.Current!.Key.Should().Be(selected.Key);
        play.Searching.Should().BeTrue();

        await host.ViewModel.SetPresentationModeAsync(ShellPresentationModes.Play);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.ParentShelf.Should().Be("Play");

        host.ViewModel.ReturnToShelfCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive && host.ViewModel.IsPlayMode);
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.PlayModel().Current!.Key.Should().Be(selected.Key);
        host.PlayModel().Searching.Should().BeTrue();

        host.ViewModel.NavigateSettingsCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastSettingsActivation,
            () => host.ViewModel.IsSettingsActive && host.ViewModel.Settings.HasLoaded);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.ViewModel.IsPlayActive.Should().BeFalse();
        var backBefore = host.ViewModel.CanGoBack;
        var forwardBefore = host.ViewModel.CanGoForward;
        await host.ViewModel.TogglePresentationModeAsync();
        host.ViewModel.IsDesktopMode.Should().BeTrue();
        host.ViewModel.IsSettingsActive.Should().BeTrue();
        host.ViewModel.CanGoBack.Should().Be(backBefore);
        host.ViewModel.CanGoForward.Should().Be(forwardBefore);
        host.PlayModel().Current!.Key.Should().Be(selected.Key);

        await host.ViewModel.TogglePresentationModeAsync();
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.ViewModel.IsSettingsActive.Should().BeTrue();
        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastLibraryActivation,
            () => host.ViewModel.IsPlayActive);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.PlayModel().Current!.Key.Should().Be(selected.Key);
        host.PlayModel().Searching.Should().BeTrue();

        host.ViewModel.NavigateLibraryCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsLibraryActive && !host.ViewModel.IsPlayActive);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.PlayModel().Current!.Key.Should().Be(selected.Key);

        host.ViewModel.NavigatePlayCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsPlayActive);
        host.ViewModel.IsPlayMode.Should().BeTrue();
        host.PlayModel().Current!.Key.Should().Be(selected.Key);
        host.PlayModel().Searching.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Legacy_play_route_pref_migrates_to_play_shelf_and_presentation_mode_round_trips()
    {
        using var temp = new TempDirectory();
        var path = temp.File("desktop.json");
        await File.WriteAllTextAsync(path, "{\"lastRoute\":\"play\"}");
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");

        await using (var host = await UiTestHost.CreateAsync(
            api,
            temp: temp,
            preferencesPath: path))
        {
            await host.AwaitProjectedAsync(
                host.Shell.LastLibraryActivation,
                () => host.ViewModel.IsPlayMode
                    && host.ViewModel.IsPlayActive
                    && host.PlayModel().HasGame);
            host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
            host.Shell.ErrorBanner.Should().BeNull("legacy play must migrate without route-invalid");
            host.ViewModel.PresentationMode.Should().Be(ShellPresentationModes.Play);
            host.ViewModel.IsDesktopMode.Should().BeFalse();
            var saved = await new JsonDesktopPreferencesStore(path).LoadAsync();
            saved.LastRoute.Should().Be("library");
            saved.PresentationMode.Should().Be(ShellPresentationModes.Play);

            await host.ViewModel.SetPresentationModeAsync(ShellPresentationModes.Desktop);
            await host.ViewModel.FlushPreferencesAsync();
            host.ViewModel.IsDesktopMode.Should().BeTrue();
            host.ViewModel.IsPlayActive.Should().BeFalse();
            host.ViewModel.IsLibraryActive.Should().BeTrue();
            host.ViewModel.IsLibraryRouteActive.Should().BeTrue();
            saved = await new JsonDesktopPreferencesStore(path).LoadAsync();
            saved.PresentationMode.Should().Be(ShellPresentationModes.Desktop);
        }

        var api2 = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api2, "eco:test");
        await using var reopened = await UiTestHost.CreateAsync(
            api2,
            temp: temp,
            preferencesPath: path);
        await reopened.AwaitProjectedAsync(
            reopened.Shell.LastLibraryActivation,
            () => reopened.ViewModel.Library.HasLoaded
                && reopened.ViewModel.IsLibraryActive
                && reopened.ViewModel.IsLibraryRouteActive);
        reopened.ViewModel.IsDesktopMode.Should().BeTrue();
        reopened.ViewModel.IsPlayMode.Should().BeFalse();
        reopened.ViewModel.IsPlayActive.Should().BeFalse();
        reopened.Shell.CurrentRoute.Should().Be(new LibraryRoute());
    }
}
