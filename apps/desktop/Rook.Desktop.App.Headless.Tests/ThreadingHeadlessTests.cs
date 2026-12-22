using System.ComponentModel;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.App.ViewModels;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class ThreadingHeadlessTests
{
    [AvaloniaFact]
    public async Task Background_core_notifications_are_projected_only_on_the_ui_thread()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var feed = new OperationFeed();
        var summary = new OperationSummary(
            "op-thread", "Thread operation", "account.login", OperationStatus.Running, 0, null,
            WorkspaceTestData.At, null, 0);
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (_, _) => Task.FromResult(WorkspaceTestData.Page([summary], null, stamp)),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                string.Equals(id, "op-thread", StringComparison.Ordinal) ? summary : null),
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
        };
        var host = await UiTestHost.CreateAsync(api);
        try
        {
            await host.AwaitProjectedAsync(host.Shell.LastLibraryActivation);
            host.ConfigureShellRoutes();
            host.ViewModel.NavigateOverviewCommand.Execute(null);
            await host.AwaitProjectedAsync(
                host.Shell.LastOverviewActivation,
                () => host.ViewModel.Overview.HasLoaded);
            var overviewReload = 0;
            api.GetOverview = async (_, _) =>
            {
                await Task.Yield();
                Interlocked.Increment(ref overviewReload);
                return WorkspaceTestData.Snapshot(
                    [WorkspaceTestData.Card("eco:test")],
                    epoch: stamp.DaemonEpoch);
            };
            host.ViewModel.NavigateOperationsCommand.Execute(null);
            await host.AwaitProjectedAsync(
                host.Shell.LastOperationsActivation,
                () => host.ViewModel.IsOperationsActive
                    && host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-thread"));

            var offThread = new List<string>();
            var uiThreadEvents = 0;
            void Observe(object? sender, PropertyChangedEventArgs args)
            {
                if (Dispatcher.UIThread.CheckAccess())
                    Interlocked.Increment(ref uiThreadEvents);
                else
                    lock (offThread)
                        offThread.Add(args.PropertyName ?? "<all>");
            }

            host.ViewModel.Overview.PropertyChanged += Observe;
            host.ViewModel.OperationDock.PropertyChanged += Observe;
            host.ViewModel.Workspace.PropertyChanged += Observe;
            host.ViewModel.PropertyChanged += Observe;
            try
            {
                var stampAdvanced = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                void OnStamp(StateStamp _) => stampAdvanced.TrySetResult();
                host.Composition.State.StampChanged += OnStamp;
                await Task.Run(() => host.Feed.Emit(new DomainChangedEvent(
                    1,
                    WorkspaceTestData.At,
                    "games",
                    "eco:test")
                {
                    DaemonEpoch = stamp.DaemonEpoch,
                }));
                await stampAdvanced.Task.WaitAsync(TimeSpan.FromSeconds(8));
                host.Composition.State.StampChanged -= OnStamp;
                await host.PumpUntilAsync(() =>
                    host.ViewModel.Overview.HasLoaded
                    && host.ViewModel.Overview.Games.Count == 1
                    && host.Composition.State.CurrentStamp?.Revision == 1);

                await Task.Run(() =>
                {
                    feed.Emit(new OperationProgressEvent(
                        "op-thread", 1, WorkspaceTestData.At,
                        new OperationProgress("op-thread", OperationStatus.Running, "work", "Working", 0.5, 1, 2, 0, 0)));
                    feed.Emit(new OperationPromptEvent(
                        "op-thread", 2, WorkspaceTestData.At,
                        new OperationPrompt("p-thread", PromptKind.Confirm, "Proceed?")));
                });
                await host.PumpUntilAsync(() =>
                    host.ViewModel.OperationDock.Items.Any(item =>
                        item.OperationId == "op-thread" && item.Fraction == 0.5)
                    && host.ViewModel.PromptDialog.IsOpen
                    && host.ViewModel.PromptDialog.PromptId == "p-thread");
            }
            finally
            {
                host.ViewModel.Overview.PropertyChanged -= Observe;
                host.ViewModel.OperationDock.PropertyChanged -= Observe;
                host.ViewModel.Workspace.PropertyChanged -= Observe;
                host.ViewModel.PropertyChanged -= Observe;
            }

            offThread.Should().BeEmpty("all App property mutations must happen on the Avalonia UI thread");
            uiThreadEvents.Should().BeGreaterThan(0);
            host.ViewModel.PromptDialog.Label.Should().Be("Proceed?");
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Composition_disposal_cleans_window_projections_on_ui_thread_after_preferences_flush()
    {
        var host = await UiTestHost.CreateAsync(showWindow: false);
        try
        {
            var dialog = host.ViewModel.PromptDialog;
            dialog.Update(new PendingPrompt(
                "op-ui-dispose",
                "UI dispose operation",
                new OperationPrompt("p-ui-dispose", PromptKind.Confirm, "Proceed?"),
                1));
            dialog.IsOpen.Should().BeTrue();
            bool? cleanupOnUiThread = null;
            dialog.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(PromptDialogViewModel.IsOpen) && !dialog.IsOpen)
                    cleanupOnUiThread = Dispatcher.UIThread.CheckAccess();
            };

            await host.ViewModel.UpdateWindowPreferencesAsync(1280, 800, "normal");
            var pendingSave = host.ViewModel.UpdateWindowPreferencesAsync(1111, 777, "maximized");
            pendingSave.IsCompleted.Should().BeFalse("the test requires an in-flight asynchronous preference flush");
            await host.Composition.DisposeAsync();
            cleanupOnUiThread.Should().BeTrue(
                "window view-model cleanup must run on the Avalonia UI thread even after an async preference flush");
            await pendingSave.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Blocking_ui_thread_on_disposal_with_pending_preference_flush_does_not_require_dispatcher()
    {
        var host = await UiTestHost.CreateAsync(showWindow: false);
        try
        {
            var dialog = host.ViewModel.PromptDialog;
            dialog.Update(new PendingPrompt(
                "op-blocking-dispose",
                "Blocking dispose operation",
                new OperationPrompt("p-blocking-dispose", PromptKind.Confirm, "Proceed?"),
                1));
            var cleanupOnUiThread = false;
            dialog.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(PromptDialogViewModel.IsOpen) && !dialog.IsOpen)
                    cleanupOnUiThread = Dispatcher.UIThread.CheckAccess();
            };
            await host.ViewModel.UpdateWindowPreferencesAsync(1280, 800, "normal");
            var pendingSave = host.ViewModel.UpdateWindowPreferencesAsync(1111, 777, "maximized");
            pendingSave.IsCompleted.Should().BeFalse("the test requires an in-flight asynchronous preference flush");

            var disposal = host.Composition.DisposeAsync().AsTask();
            disposal.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue(
                "shutdown must finish while Program.Main blocks the UI thread after the lifetime exits");
            cleanupOnUiThread.Should().BeTrue(
                "UI-bound cleanup must run synchronously on the UI thread before any off-thread wait");
            var repeated = host.Composition.DisposeAsync();
            repeated.IsCompletedSuccessfully.Should().BeTrue("composition disposal is idempotent");
            await pendingSave.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
