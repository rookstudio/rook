using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class OverviewAndNavigationHeadlessTests
{
    [AvaloniaFact]
    public async Task Overview_renders_cards_accounts_and_opens_workspace()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);

        host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Overview.HasLoaded
            && host.ViewModel.Overview.Games.Count == 1
            && host.ViewModel.Overview.Accounts.Count == 1);

        host.ViewModel.IsOverviewActive.Should().BeTrue();
        host.ViewModel.ErrorBanner.Should().BeNull();
        var card = host.ViewModel.Overview.Games[0];
        card.DisplayName.Should().Be("Test Game");
        card.Ready.Should().BeTrue();
        card.InstallState.Should().Be("installed");
        host.ViewModel.Overview.Accounts[0].Id.Should().Be("acct-1");
        host.ViewModel.Overview.Accounts[0].Selected.Should().BeTrue();
        host.ViewModel.Overview.SelectedAccountId.Should().Be("acct-1");

        card.OpenCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && host.ViewModel.Workspace.HasLoadedWorkspace
                && host.ViewModel.Workspace.Targets.Count == 1
                && host.ViewModel.Workspace.ContentProfiles.Count == 1);

        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        host.ViewModel.Workspace.GameTitle.Should().Be("Test Game");
        host.ViewModel.Workspace.Targets[0].Id.Should().Be("main");
        host.ViewModel.Workspace.Targets[0].IsSelected.Should().BeTrue();
        host.ViewModel.Workspace.ContentProfiles[0].InstanceId.Should().Be("default");
        host.ViewModel.Workspace.Checkpoints.Should().ContainSingle(item => item.Id == "ckpt-1");
        host.ViewModel.Workspace.CanLaunch.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Game_action_keeps_keyboard_focus_when_an_unrelated_error_arrives()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.AwaitProjectedAsync(host.Shell.LastOverviewActivation, () => host.ViewModel.Overview.HasLoaded);
        var open = host.Window!.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Command == host.ViewModel.Overview.Games.Single().OpenCommand);
        open.Focus().Should().BeTrue();

        host.Shell.ShowError(new ApiError("test.unavailable", "Unavailable"));
        await host.PumpUntilAsync(() => host.ViewModel.HasErrorBanner);
        open.IsFocused.Should().BeTrue();
        host.ViewModel.DismissErrorCommand.Execute(null);
        await host.PumpAsync();
        open.IsFocused.Should().BeTrue();
    }

    [AvaloniaFact]
    public async Task Restored_route_back_forward_and_invalid_token_diagnostic()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("desktop.json"));
        await store.SaveAsync(new DesktopPreferences { LastRoute = "game:eco%3Atest" });
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(
            api,
            temp: temp,
            preferencesPath: store.FilePath);

        host.Shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive && host.ViewModel.Workspace.HasLoadedWorkspace);
        host.ViewModel.Workspace.GameTitle.Should().Be("Test Game");

        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsOverviewActive);
        await host.AwaitProjectedAsync(
            host.Shell.LastOverviewActivation,
            () => host.ViewModel.Overview.HasLoaded);
        host.ViewModel.CanGoBack.Should().BeTrue();
        host.ViewModel.CanGoForward.Should().BeFalse();

        host.ViewModel.NavigateModulesCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsModulesActive);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.Modules.HasLoadedInstalled);
        host.ViewModel.CanGoBack.Should().BeTrue();

        host.ViewModel.BackCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastOverviewActivation,
            () => host.ViewModel.IsOverviewActive);
        host.Shell.CurrentRoute.Should().Be(new OverviewRoute());
        host.ViewModel.CanGoForward.Should().BeTrue();

        host.ViewModel.ForwardCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastModulesActivation,
            () => host.ViewModel.IsModulesActive);
        host.Shell.CurrentRoute.Should().Be(new ModulesRoute());

        await host.Shell.Navigation.LastPersistence.TimeoutAsync();
        var saved = await store.LoadAsync();
        saved.LastRoute.Should().Be("modules");

        // Invalid saved token falls back to overview with a typed diagnostic copied into the banner.
        using var temp2 = new TempDirectory();
        var invalidStore = new JsonDesktopPreferencesStore(temp2.File("desktop.json"));
        await invalidStore.SaveAsync(new DesktopPreferences { LastRoute = "bad-route-token" });
        var api2 = new ScriptedApplicationApi();
        await using var invalidHost = await UiTestHost.CreateAsync(
            api2,
            temp: temp2,
            preferencesPath: invalidStore.FilePath);
        invalidHost.Shell.CurrentRoute.Should().Be(new OverviewRoute());
        await invalidHost.PumpUntilAsync(() =>
            invalidHost.ViewModel.ErrorBanner is not null
            && invalidHost.ViewModel.Overview.HasLoaded);
        invalidHost.ViewModel.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteInvalid);
        invalidHost.Shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteInvalid);
        invalidHost.ViewModel.HasErrorBanner.Should().BeTrue();
        await invalidHost.Shell.Navigation.LastPersistence.TimeoutAsync();
        (await invalidStore.LoadAsync()).LastRoute.Should().Be("overview");
    }
}
