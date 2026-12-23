using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Discover;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ErrorAndConnectionHeadlessTests
{
    [AvaloniaFact]
    public async Task Startup_unavailable_presents_clean_start_state_without_internal_error_banner()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(
                new DaemonClientStatus(false, null, false, "/tmp/rook-startup-unavailable.sock")),
        };
        var host = await UiTestHost.CreateAsync(api, control);
        try
        {
            host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
            host.ViewModel.NavigateOverviewCommand.Execute(null);
            await host.PumpAsync();
            await host.Shell.LastOverviewActivation.WaitAsync(TimeSpan.FromSeconds(5));
            await host.PumpAsync();

            host.ViewModel.ConnectionState.Should().Be(DaemonConnectionState.Unavailable);
            host.ViewModel.Online.Should().BeFalse();
            host.ViewModel.Presence.Should().Be("Offline");
            host.ViewModel.ConnectionText.Should().Be("Daemon unavailable");
            host.ViewModel.IsDaemonUnavailable.Should().BeTrue();
            host.ViewModel.ShowConnectionActions.Should().BeTrue();
            host.ViewModel.CanStartDaemon.Should().BeTrue();
            host.ViewModel.StartDaemonCommand.CanExecute(null).Should().BeTrue();
            host.ViewModel.ConnectionError!.Code.Should().Be(DaemonErrorCodes.Unavailable);
            host.ViewModel.ErrorBanner.Should().BeNull(
                "startup-unavailable must not surface an internal state-coordinator API error");
            host.ViewModel.HasErrorBanner.Should().BeFalse();
            host.Shell.ErrorBanner.Should().BeNull();
            host.ViewModel.Overview.HasError.Should().BeFalse();
            host.ViewModel.Overview.IsLoading.Should().BeFalse();
            host.Shell.Overview.Error.Should().BeNull();
            host.Shell.Overview.HasLoaded.Should().BeFalse();
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Unavailable_connection_shows_typed_start_retry_actions_and_start_recovers()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl();
        var running = false;
        var startCalls = 0;
        control.GetStatus = _ => Task.FromResult(
            running
                ? TestStatus.Running(moduleContractVersion: "5")
                : new DaemonClientStatus(false, null, false, "/tmp/rook-unavailable.sock"));
        control.Start = _ =>
        {
            Interlocked.Increment(ref startCalls);
            running = true;
            return Task.FromResult(DaemonLifecycle.Started);
        };
        var host = await UiTestHost.CreateAsync(api, control);
        try
        {
            host.Shell.CurrentRoute.Should().Be(new LibraryRoute());
            host.ViewModel.NavigateOverviewCommand.Execute(null);
            await host.PumpAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ConnectionState == DaemonConnectionState.Unavailable
                && host.ViewModel.ConnectionError is not null);
            host.ViewModel.ShowConnectionActions.Should().BeTrue();
            host.ViewModel.CanStartDaemon.Should().BeTrue();
            host.ViewModel.CanRetryConnection.Should().BeTrue();
            host.ViewModel.ConnectionError!.Code.Should().Be(DaemonErrorCodes.Unavailable);
            host.ViewModel.ConnectionError.Actions.Select(action => action.Kind)
                .Should().Contain(PresentedActionKinds.Retry)
                .And.Contain(PresentedActionKinds.StartDaemon);
            host.ViewModel.ConnectionError.Actions.Should().OnlyContain(action => action.Label.Length > 0);

            host.Shell.ShowError(new ApiError(DaemonErrorCodes.Unavailable, "daemon unreachable"));
            await host.PumpUntilAsync(() =>
                host.ViewModel.ErrorBanner is not null
                && host.ViewModel.ErrorBanner.Actions.Any(action => action.Kind == PresentedActionKinds.StartDaemon));
            var banner = host.ViewModel.ErrorBanner!;
            banner.Code.Should().Be(DaemonErrorCodes.Unavailable);
            banner.HasActions.Should().BeTrue();
            var startAction = banner.Actions.Single(action => action.Kind == PresentedActionKinds.StartDaemon);
            startAction.Command.Should().NotBeNull();
            await ((AsyncRelayCommand)startAction.Command!).ExecuteAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ConnectionState == DaemonConnectionState.Ready
                && host.Shell.Overview.HasLoaded);
            startCalls.Should().Be(1);
            host.ViewModel.ShowConnectionActions.Should().BeFalse();
            host.ViewModel.ConnectionError.Should().BeNull();
            host.Shell.ErrorBanner.Should().NotBeNull("the banner persists until the user dismisses it");

            host.ViewModel.DismissErrorCommand.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.ErrorBanner is null);
            host.ViewModel.HasErrorBanner.Should().BeFalse();
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Discover_retry_keeps_local_games_and_module_links_through_refusal_and_recovery()
    {
        var api = new ScriptedApplicationApi();
        var card = UiTestHost.ConfigureWorkspace(api, "eco:test");
        var tools = SurfaceTestData.Surface("gallery.tools", "Tools",
            [SurfaceTestData.Section("info", "Info", SurfaceTestData.Item("status", "Status"))]);
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([card], surfaces: [tools]));
        await using var host = await UiTestHost.CreateAsync(api);
        var shell = host.ViewModel;
        shell.NavigateDiscoverCommand.Execute(null);
        await host.PumpUntilAsync(() => shell.IsDiscoverActive && shell.Discover.HasLoaded);
        var success = api.QueryModuleRegistry!;
        var unavailable = new ApiException(new ApiError(ModuleErrorCodes.RegistryUnavailable, "Registry unavailable"));
        api.QueryModuleRegistry = (_, _) => Task.FromException<ModuleRegistryPage>(unavailable);
        await shell.Discover.RefreshCommand.ExecuteAsync();
        await host.PumpUntilAsync(() => shell.Discover.HasError);

        Task Retry()
        {
            var view = host.Window!.GetVisualDescendants().OfType<DiscoverView>().Single();
            var button = view.GetVisualDescendants().OfType<Button>()
                .Single(b => b.IsEffectivelyVisible && b.Content as string == "Retry");
            return ((AsyncRelayCommand)button.Command!).ExecuteAsync();
        }

        var pending = new TaskCompletionSource<ModuleRegistryPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryModuleRegistry = (query, ct) => query.Refresh
            ? pending.Task.WaitAsync(ct)
            : Task.FromException<ModuleRegistryPage>(unavailable);
        var retry = Retry();
        await host.PumpUntilAsync(() => shell.Discover.IsRefreshing);
        shell.Discover.IsInitialLoading.Should().BeFalse();
        shell.Library.Total.Should().Be(1);
        shell.SurfaceScreens.Should().ContainSingle(s => s.Id == tools.Id);
        host.Window!.GetVisualDescendants().OfType<DiscoverView>().Single()
            .GetVisualDescendants().OfType<TextBlock>().Should().NotContain(t => t.IsEffectivelyVisible && t.Text == "0");

        pending.SetException(unavailable);
        await retry.WaitAsync(TimeSpan.FromSeconds(5));
        await host.PumpUntilAsync(() => shell.Discover.HasError && !shell.Discover.IsRefreshing);
        shell.Library.Total.Should().Be(1);
        api.QueryModuleRegistry = success;
        await Retry().WaitAsync(TimeSpan.FromSeconds(5));
        await host.PumpUntilAsync(() => shell.Discover.IsEmpty && !shell.Discover.HasError);
        shell.Library.Total.Should().Be(1);
        shell.SurfaceScreens.Should().ContainSingle(s => s.Id == tools.Id);
    }

    [AvaloniaFact]
    public async Task Error_banner_actions_are_derived_from_semantic_kinds_only()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        await using var host = await UiTestHost.CreateAsync(api);
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.Overview.HasLoaded);

        host.Shell.ShowError(new ApiError(
            ApiErrorCodes.CapabilityUnavailable,
            "arbitrary prose that must not be parsed"));
        await host.PumpUntilAsync(() =>
            host.ViewModel.ErrorBanner is not null
            && host.ViewModel.ErrorBanner.Actions.Any(action => action.Kind == PresentedActionKinds.OpenDiagnostics));
        var banner = host.ViewModel.ErrorBanner!;
        banner.Actions.Should().OnlyContain(action => action.Kind == PresentedActionKinds.OpenDiagnostics);
        var openDiagnostics = banner.Actions.Single();
        openDiagnostics.Label.Should().Be("Open diagnostics");
        openDiagnostics.Command.Should().NotBeNull();
        openDiagnostics.Command!.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.IsDiagnosticsActive);

        host.Shell.ShowError(new ApiError(
            ApiErrorCodes.PromptStale,
            "stale",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["operationId"] = "op-1",
                ["promptId"] = "p-1",
            }));
        await host.PumpUntilAsync(() =>
            host.ViewModel.ErrorBanner is not null
            && host.ViewModel.ErrorBanner.Actions.Any(action =>
                action.Kind == PresentedActionKinds.DismissPrompt
                && action.OperationId == "op-1"
                && action.Parameters.TryGetValue("promptId", out var promptId)
                && promptId == "p-1"));
        host.ViewModel.ErrorBanner!.Actions.Single(action => action.Kind == PresentedActionKinds.DismissPrompt)
            .Command.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task Dismiss_prompt_action_requires_structured_operation_and_prompt_ids()
    {
        var host = await UiTestHost.CreateAsync();
        try
        {
            host.Shell.PromptQueue.Enqueue(new PendingPrompt(
                "op-1",
                "First",
                new OperationPrompt("p-1", PromptKind.Confirm, "First?"),
                1));
            host.Shell.PromptQueue.Enqueue(new PendingPrompt(
                "op-2",
                "Second",
                new OperationPrompt("p-2", PromptKind.Confirm, "Second?"),
                2));
            host.Shell.ShowError(new ApiError(
                ApiErrorCodes.PromptStale,
                "missing prompt id",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationId"] = "op-1",
                }));
            await host.PumpUntilAsync(() =>
                host.ViewModel.ErrorBanner is not null
                && host.ViewModel.ErrorBanner.Actions.Any(action => action.Kind == PresentedActionKinds.DismissPrompt));
            var incomplete = host.ViewModel.ErrorBanner!.Actions
                .Single(action => action.Kind == PresentedActionKinds.DismissPrompt);
            incomplete.Command.Should().BeNull("dismissal must not fall back to the current queue prompt");
            host.Shell.PromptQueue.Count.Should().Be(2);

            host.Shell.ShowError(new ApiError(
                ApiErrorCodes.PromptStale,
                "structured prompt identity",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["operationId"] = "op-2",
                    ["promptId"] = "p-2",
                }));
            await host.PumpUntilAsync(() =>
                host.ViewModel.ErrorBanner is not null
                && host.ViewModel.ErrorBanner.Actions.Any(action =>
                    action.Kind == PresentedActionKinds.DismissPrompt
                    && action.OperationId == "op-2"
                    && action.Parameters.TryGetValue("promptId", out var promptId)
                    && promptId == "p-2"));
            var dismiss = host.ViewModel.ErrorBanner!.Actions
                .Single(action => action.Kind == PresentedActionKinds.DismissPrompt);
            dismiss.Command.Should().NotBeNull();
            dismiss.Command!.Execute(null);
            await host.PumpAsync();
            host.Shell.PromptQueue.Items.Should().ContainSingle(item => item.OperationId == "op-1");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Restart_required_uses_explicit_restart_action_and_header_affordance()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl();
        var running = true;
        var moduleContractVersion = "4";
        var stopCalls = 0;
        var stopCancelActive = true;
        var startCalls = 0;
        control.GetStatus = _ => Task.FromResult(
            !running
                ? new DaemonClientStatus(false, null, false, "/tmp/rook-restart.sock")
                : moduleContractVersion == "5"
                    ? TestStatus.Running(moduleContractVersion: "5")
                    : new DaemonClientStatus(
                        true,
                        123,
                        true,
                        "/tmp/rook-restart.sock",
                        null,
                        DaemonErrorCodes.ModuleContractMismatch));
        control.Stop = (_, cancelActive, _) =>
        {
            Interlocked.Increment(ref stopCalls);
            stopCancelActive = cancelActive;
            running = false;
            return Task.FromResult(DaemonLifecycle.Stopped);
        };
        control.Start = _ =>
        {
            Interlocked.Increment(ref startCalls);
            running = true;
            moduleContractVersion = "5";
            return Task.FromResult(DaemonLifecycle.Started);
        };
        var host = await UiTestHost.CreateAsync(api, control);
        try
        {
            await host.PumpUntilAsync(() =>
                host.ViewModel.ConnectionState == DaemonConnectionState.RestartRequired
                && host.ViewModel.ConnectionError is not null);
            host.ViewModel.CanStartDaemon.Should().BeFalse();
            host.ViewModel.CanRestartDaemon.Should().BeTrue();
            host.ViewModel.StartDaemonCommand.CanExecute(null).Should().BeFalse();
            host.ViewModel.RestartDaemonCommand.CanExecute(null).Should().BeTrue();
            var restartAction = host.ViewModel.ConnectionError!.Actions
                .Single(action => action.Kind == PresentedActionKinds.RestartDaemon);
            restartAction.Command.Should().NotBeNull();

            await ((AsyncRelayCommand)restartAction.Command!).ExecuteAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ConnectionState == DaemonConnectionState.Ready
                && host.ViewModel.ConnectionError is null);
            stopCalls.Should().Be(1);
            stopCancelActive.Should().BeFalse("explicit restart must stop gracefully without cancelling active work");
            startCalls.Should().Be(1);
            host.ViewModel.CanRestartDaemon.Should().BeFalse();
            host.ViewModel.CanStartDaemon.Should().BeFalse();
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Resync_acknowledgement_event_clears_pending_indicator_without_stamp_advancement()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl();
        var ackReply = new TaskCompletionSource<AcknowledgeResyncReply>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        control.Acknowledge = (_, _) => ackReply.Task;
        var host = await UiTestHost.CreateAsync(api, control);
        try
        {
            var stampBefore = host.Composition.State.CurrentStamp!.Value;
            host.Feed.Emit(new ResyncRequiredEvent(
                0,
                DateTimeOffset.UnixEpoch,
                StateResyncReasons.ExternalWrite)
            {
                CatalogGeneration = stampBefore.CatalogGeneration,
                DaemonEpoch = stampBefore.DaemonEpoch,
            });
            await host.PumpUntilAsync(() =>
                host.Composition.State.ResyncAcknowledgementPending
                && host.ViewModel.ResyncPending);

            ackReply.SetResult(new AcknowledgeResyncReply(host.Composition.State.Cursor!));
            await host.PumpUntilAsync(() =>
                !host.Composition.State.ResyncAcknowledgementPending
                && !host.ViewModel.ResyncPending);
            host.Composition.State.CurrentStamp.Should().Be(stampBefore);
        }
        finally
        {
            ackReply.TrySetCanceled();
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Retry_while_already_connected_refreshes_route_once_without_transition()
    {
        var api = new ScriptedApplicationApi();
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        var overviewCalls = 0;
        api.GetOverview = (_, _) =>
        {
            Interlocked.Increment(ref overviewCalls);
            return Task.FromResult(WorkspaceTestData.Snapshot([WorkspaceTestData.Card("eco:test")]));
        };
        var host = await UiTestHost.CreateAsync(api);
        try
        {
            await host.AwaitProjectedAsync(host.Shell.LastLibraryActivation);
            host.ViewModel.NavigateOverviewCommand.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.Overview.HasLoaded);
            await host.PumpAsync();
            var before = Volatile.Read(ref overviewCalls);
            await host.ViewModel.RetryConnectionAsync();
            await host.PumpUntilAsync(() => Volatile.Read(ref overviewCalls) > before);
            await host.PumpAsync();
            overviewCalls.Should().Be(before + 1);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
