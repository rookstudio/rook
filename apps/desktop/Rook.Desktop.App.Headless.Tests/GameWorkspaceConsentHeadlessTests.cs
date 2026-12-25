using Avalonia.Headless.XUnit;
using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class GameWorkspaceConsentHeadlessTests
{
    private static LaunchPlanView Plan(
        string id = "plan-1",
        string hash = "hash-1",
        bool canApply = true,
        IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            id,
            hash,
            canApply,
            [new Effect(EffectKind.Write, "game:eco:test"), new Effect(EffectKind.Network, "game:eco:test")],
            [EffectKind.Write, EffectKind.Network],
            diagnostics ?? [],
            "test.plugin",
            "instance",
            "main",
            "Allow launch",
            null);

    private static async Task<UiTestHost> OpenLaunchDialogAsync(
        ScriptedApplicationApi api,
        FakeDaemonControl? control = null,
        bool detailed = true)
    {
        if (api.GetOverview is null)
            UiTestHost.ConfigureWorkspace(api, "eco:test");
        var host = await UiTestHost.CreateAsync(api, control);
        if (detailed)
            await host.EnableDetailedReviewAsync();
        host.ViewModel.NavigateOverviewCommand.Execute(null);
        await host.PumpUntilAsync(() =>
            host.ViewModel.Overview.HasLoaded && host.ViewModel.Overview.Games.Count == 1);
        host.ViewModel.Overview.Games[0].OpenCommand.Execute(null);
        await host.AwaitProjectedAsync(
            host.Shell.LastGameActivation,
            () => host.ViewModel.IsGameActive
                && host.ViewModel.Workspace.HasLoadedWorkspace
                && host.ViewModel.Workspace.CanLaunch);
        await host.ViewModel.Workspace.LaunchAsync();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is not null);
        var dialog = host.ViewModel.ConsentDialog!;
        await dialog.PlanningTask.WaitAsync(TimeSpan.FromSeconds(8));
        await host.PumpUntilAsync(() => !dialog.IsBusy);
        return host;
    }

    [AvaloniaFact]
    public async Task Launch_plan_requires_explicit_exact_consent_and_hands_off_to_operation_dock()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        LaunchPlanView plan = Plan();
        LaunchCommand? capturedCommand = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        var launchCalls = 0;
        var cancelCalls = 0;
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: () => plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Launch Test Game", "launch", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.CancelOperation = (id, _) =>
        {
            Interlocked.Increment(ref cancelCalls);
            return Task.FromResult(new CancelResult(true));
        };
        api.Launch = (command, grant, key, ct) =>
        {
            Interlocked.Increment(ref launchCalls);
            capturedCommand = command;
            capturedGrant = grant;
            capturedKey = key;
            var handle = new OperationHandle<LaunchOutcome>(
                "op-launch-1",
                alreadyRunning: false,
                wait: _ => Task.FromResult(new OperationOutcome<LaunchOutcome>(
                    "op-launch-1",
                    OperationStatus.Succeeded,
                    new LaunchOutcome(true, true, true, 0, null, null, null, [], null, false, [], "session-1", false),
                    null,
                    [])),
                watch: (after, token) => feed.Watch("op-launch-1", after, token));
            return Task.FromResult(handle);
        };

        var host = await OpenLaunchDialogAsync(api);
        try
        {
            var dialog = host.ViewModel.ConsentDialog!;
            dialog.Effects.Should().HaveCount(2);
            dialog.Grants.Should().HaveCount(2);
            dialog.Grants.Select(item => item.KindToken).Should().BeEquivalentTo(["write", "network"]);
            dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
            dialog.PlanId.Should().Be("plan-1");
            dialog.PlanHash.Should().Be("hash-1");
            dialog.HasPlanIdentity.Should().BeTrue("the reviewed plan identity is visible while ready, not only while planning");
            dialog.CanApply.Should().BeFalse("no grant has been explicitly confirmed yet");
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();
            launchCalls.Should().Be(0);

            dialog.Grants[0].IsConfirmed = true;
            dialog.CanApply.Should().BeFalse("every required grant must be confirmed");
            dialog.Grants[1].IsConfirmed = true;
            dialog.CanApply.Should().BeTrue();
            dialog.ApplyCommand.CanExecute(null).Should().BeTrue();

            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() =>
                host.ViewModel.ConsentDialog is null
                && host.ViewModel.OperationDock.Items.Any(item => item.OperationId == "op-launch-1"));

            launchCalls.Should().Be(1);
            capturedCommand.Should().NotBeNull();
            capturedCommand!.GameId.Should().Be("eco:test");
            capturedCommand.TargetId.Should().Be("main");
            capturedKey.Should().NotBeNullOrWhiteSpace();
            capturedGrant.Should().NotBeNull();
            capturedGrant!.PlanId.Should().Be("plan-1");
            capturedGrant.PlanHash.Should().Be("hash-1");
            capturedGrant.Granted.Should().NotBeNull();
            capturedGrant.Granted!.OrderBy(kind => kind).Should().Equal(EffectKind.Write, EffectKind.Network);
            host.Shell.Operations.GetSession("op-launch-1").Should().NotBeNull();
            host.ViewModel.OperationDock.Items.Should().ContainSingle(item => item.OperationId == "op-launch-1");
            cancelCalls.Should().Be(0);
        }
        finally
        {
            await host.DisposeAsync();
        }
        cancelCalls.Should().Be(0, "closing the dialog and disposing composition never cancel host work");
    }

    [AvaloniaFact]
    public async Task Ordinary_one_click_launch_applies_exact_process_grant_without_consent_and_ignores_repeat_press_while_planning()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var plan = WorkspaceTestData.LaunchPlan(planId: "one-click-plan", planHash: "one-click-hash");
        var previewReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewCalls = 0;
        LaunchCommand? previewedCommand = null;
        LaunchCommand? capturedCommand = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        var launchCalls = 0;
        UiTestHost.ConfigureWorkspace(api, "eco:test");
        api.PreviewLaunch = async (command, ct) =>
        {
            previewedCommand = command;
            Interlocked.Increment(ref previewCalls);
            previewReached.TrySetResult();
            await previewGate.Task.WaitAsync(ct).ConfigureAwait(true);
            return plan;
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Launch Test Game", "launch", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.Launch = (command, grant, key, ct) =>
        {
            Interlocked.Increment(ref launchCalls);
            capturedCommand = command;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(new OperationHandle<LaunchOutcome>(
                "op-one-click-launch",
                alreadyRunning: false,
                wait: _ => Task.FromResult(new OperationOutcome<LaunchOutcome>(
                    "op-one-click-launch",
                    OperationStatus.Succeeded,
                    new LaunchOutcome(true, true, true, 0, null, null, null, [], null, false, [], "session-1", false),
                    null,
                    [])),
                watch: (after, token) => feed.Watch("op-one-click-launch", after, token)));
        };

        var host = await UiTestHost.CreateAsync(api);
        try
        {
            host.ViewModel.NavigateOverviewCommand.Execute(null);
            await host.PumpUntilAsync(() =>
                host.ViewModel.Overview.HasLoaded && host.ViewModel.Overview.Games.Count == 1);
            host.ViewModel.Overview.Games[0].OpenCommand.Execute(null);
            await host.AwaitProjectedAsync(
                host.Shell.LastGameActivation,
                () => host.ViewModel.IsGameActive
                    && host.ViewModel.Workspace.HasLoadedWorkspace
                    && host.ViewModel.Workspace.CanLaunch);
            host.ViewModel.Workspace.LaunchCommand.Execute(null);
            await previewReached.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await host.PumpAsync();
            previewCalls.Should().Be(1);
            launchCalls.Should().Be(0);
            host.ViewModel.ConsentDialog.Should().BeNull();

            host.ViewModel.Workspace.LaunchCommand.Execute(null);
            await host.PumpAsync();
            previewCalls.Should().Be(1, "a repeat press while preflight is pending must not plan again");
            launchCalls.Should().Be(0);
            host.ViewModel.ConsentDialog.Should().BeNull("an ordinary launch must not open a consent dialog");
            host.ViewModel.HasConsentDialog.Should().BeFalse();

            previewGate.TrySetResult();
            await host.PumpUntilAsync(() => !host.ViewModel.Workspace.IsStarting);
            await host.PumpAsync();

            previewCalls.Should().Be(1);
            launchCalls.Should().Be(1);
            host.ViewModel.ConsentDialog.Should().BeNull();
            host.ViewModel.HasConsentDialog.Should().BeFalse();
            capturedCommand.Should().Be(previewedCommand);
            capturedCommand!.GameId.Should().Be("eco:test");
            capturedCommand.TargetId.Should().Be("main");
            capturedKey.Should().NotBeNullOrWhiteSpace();
            capturedGrant.Should().NotBeNull();
            capturedGrant!.PlanId.Should().Be("one-click-plan");
            capturedGrant.PlanHash.Should().Be("one-click-hash");
            capturedGrant.Granted.Should().Equal(EffectKind.Process);
            host.Shell.Operations.GetSession("op-one-click-launch").Should().NotBeNull();
            host.ViewModel.OperationDock.Items.Should().ContainSingle(item => item.OperationId == "op-one-click-launch");
        }
        finally
        {
            previewGate.TrySetResult();
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Process_warning_needs_review_and_manual_review_never_starts_an_ordinary_launch()
    {
        var api = new ScriptedApplicationApi();
        var plans = 0;
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: () =>
            ++plans == 1 ? WorkspaceTestData.LaunchPlan(diagnostics:
                [new ApiDiagnostic("launch.warning", ApiSeverity.Warning, "Review game setup")])
                : WorkspaceTestData.LaunchPlan(planId: "manual"));
        await using var host = await OpenLaunchDialogAsync(api);
        var dialog = host.ViewModel.ConsentDialog!;
        dialog.Diagnostics.Single().Code.Should().Be("launch.warning");
        plans.Should().Be(1);
        dialog.CloseCommand.Execute(null);
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        host.ViewModel.ReviewLaunch();
        await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog?.NeedsConsent == true);
        var manual = host.ViewModel.ConsentDialog!;
        manual.PlanId.Should().Be("manual");
        manual.Grants.Single().IsConfirmed.Should().BeFalse();
        manual.CanApply.Should().BeFalse();
    }

    [AvaloniaFact]
    public async Task Launch_plan_with_can_apply_false_keeps_apply_disabled_and_shows_diagnostics()
    {
        var api = new ScriptedApplicationApi();
        var launchCalls = 0;
        var plan = Plan(
            canApply: false,
            diagnostics:
            [
                new ApiDiagnostic("launch.target-unavailable", ApiSeverity.Error, "Target is unavailable."),
            ]);
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: () => plan);
        api.Launch = (_, _, _, _) =>
        {
            Interlocked.Increment(ref launchCalls);
            throw new InvalidOperationException("Apply must not be called for a non-applicable plan.");
        };
        var host = await OpenLaunchDialogAsync(api);
        try
        {
            var dialog = host.ViewModel.ConsentDialog!;
            await host.PumpUntilAsync(() => dialog.IsBlocked && dialog.Diagnostics.Count == 1);
            dialog.IsStale.Should().BeFalse();
            dialog.PlanCannotApply.Should().BeTrue();
            dialog.IsLaunchBlocked.Should().BeTrue();
            dialog.LaunchBlockReason.Should().Be("Target is unavailable.");
            dialog.Diagnostics[0].Code.Should().Be("launch.target-unavailable");
            foreach (var grant in dialog.Grants)
                grant.IsConfirmed = true;
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();

            await dialog.ApplyCommand.ExecuteAsync();
            await host.PumpAsync();
            launchCalls.Should().Be(0);
            dialog.CanApply.Should().BeFalse();

            dialog.CloseCommand.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Stale_plan_blocks_apply_and_replan_uses_new_plan_and_new_grant()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var planNumber = 0;
        var previewCalls = 0;
        LaunchPlanView CurrentPlan()
        {
            planNumber++;
            return Plan($"plan-{planNumber}", $"hash-{planNumber}");
        }
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: CurrentPlan);
        api.PreviewLaunch = (_, _) =>
        {
            Interlocked.Increment(ref previewCalls);
            return Task.FromResult(CurrentPlan());
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Launch Test Game", "launch", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        ConsentGrant? capturedGrant = null;
        var launchCalls = 0;
        api.Launch = (_, grant, _, _) =>
        {
            Interlocked.Increment(ref launchCalls);
            capturedGrant = grant;
            return Task.FromResult(new OperationHandle<LaunchOutcome>(
                "op-launch-replan",
                alreadyRunning: false,
                wait: _ => Task.FromResult(new OperationOutcome<LaunchOutcome>(
                    "op-launch-replan",
                    OperationStatus.Succeeded,
                    null,
                    null,
                    [])),
                watch: (after, token) => feed.Watch("op-launch-replan", after, token)));
        };

        var host = await OpenLaunchDialogAsync(api);
        try
        {
            var dialog = host.ViewModel.ConsentDialog!;
            dialog.PlanId.Should().Be("plan-1");
            previewCalls.Should().Be(1, "the launch consent dialog plans once before the state change");

            await host.EmitStateAndPumpAsync(
                new DomainChangedEvent(1, WorkspaceTestData.At, "games", "eco:test")
                {
                    DaemonEpoch = "epoch-1",
                });
            await host.PumpUntilAsync(() => dialog.IsStale && dialog.StaleReason == "state.changed" && !dialog.CanApply);
            foreach (var grant in dialog.Grants)
                grant.IsConfirmed = true;
            dialog.CanApply.Should().BeFalse();
            dialog.ApplyCommand.CanExecute(null).Should().BeFalse();
            await dialog.ApplyCommand.ExecuteAsync();
            await host.PumpAsync();
            launchCalls.Should().Be(0);

            var previewsBeforeReplan = previewCalls;
            await dialog.PlanAsync();
            await host.PumpUntilAsync(() =>
                dialog.PlanId == "plan-2" && dialog.NeedsConsent && !dialog.IsBusy && !dialog.IsStale);
            previewCalls.Should().Be(previewsBeforeReplan + 1);
            dialog.Grants.Should().OnlyContain(item => !item.IsConfirmed);
            dialog.CanApply.Should().BeFalse();
            foreach (var grant in dialog.Grants)
                grant.IsConfirmed = true;
            dialog.CanApply.Should().BeTrue();
            await dialog.ApplyAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
            launchCalls.Should().Be(1);
            capturedGrant!.PlanId.Should().Be("plan-2");
            capturedGrant.PlanHash.Should().Be("hash-2");
            capturedGrant.Granted!.OrderBy(kind => kind).Should().Equal(EffectKind.Write, EffectKind.Network);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Simple_default_warning_confirms_plainly_once_and_applies_exact_reviewed_grant()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi();
        var plan = Plan(diagnostics:
            [new ApiDiagnostic("launch.warning", ApiSeverity.Warning, "Review game setup")]);
        LaunchCommand? capturedCommand = null;
        ConsentGrant? capturedGrant = null;
        var launchCalls = 0;
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: () => plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            new OperationSummary(id, "Launch Test Game", "launch", OperationStatus.Running, 0, null, WorkspaceTestData.At, null, 0));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.Launch = (command, grant, key, ct) =>
        {
            Interlocked.Increment(ref launchCalls);
            capturedCommand = command;
            capturedGrant = grant;
            return Task.FromResult(new OperationHandle<LaunchOutcome>(
                "op-simple-launch",
                alreadyRunning: false,
                wait: _ => Task.FromResult(new OperationOutcome<LaunchOutcome>(
                    "op-simple-launch",
                    OperationStatus.Succeeded,
                    new LaunchOutcome(true, true, true, 0, null, null, null, [], null, false, [], "session-1", false),
                    null,
                    [])),
                watch: (after, token) => feed.Watch("op-simple-launch", after, token)));
        };

        var host = await OpenLaunchDialogAsync(api, detailed: false);
        try
        {
            var dialog = host.ViewModel.ConsentDialog!;
            dialog.DetailedReview.Should().BeFalse();
            dialog.ShowSimpleConfirmation.Should().BeTrue();
            dialog.ShowSimpleError.Should().BeFalse();
            dialog.ShowSimpleProgress.Should().BeFalse();
            dialog.SimpleActionLabel.Should().Be("Launch anyway");
            dialog.SimpleMessage.Should().Contain("Review game setup");
            dialog.SimpleConfirmCommand.CanExecute(null).Should().BeTrue();
            launchCalls.Should().Be(0, "a warning is never silently authorized");

            await dialog.SimpleConfirmCommand.ExecuteAsync();
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
            launchCalls.Should().Be(1);
            capturedCommand.Should().NotBeNull();
            capturedCommand!.GameId.Should().Be("eco:test");
            capturedGrant.Should().NotBeNull();
            capturedGrant!.PlanId.Should().Be("plan-1");
            capturedGrant.PlanHash.Should().Be("hash-1");
            capturedGrant.Granted!.OrderBy(kind => kind).Should().Equal(EffectKind.Write, EffectKind.Network);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task Simple_default_blocked_launch_shows_friendly_error_without_applying()
    {
        var api = new ScriptedApplicationApi();
        var launchCalls = 0;
        var plan = Plan(
            canApply: false,
            diagnostics:
            [
                new ApiDiagnostic("launch.target-unavailable", ApiSeverity.Error, "Target is unavailable."),
            ]);
        UiTestHost.ConfigureWorkspace(api, "eco:test", launchPlan: () => plan);
        api.Launch = (_, _, _, _) =>
        {
            Interlocked.Increment(ref launchCalls);
            throw new InvalidOperationException("A blocked simple error must never apply.");
        };

        var host = await OpenLaunchDialogAsync(api, detailed: false);
        try
        {
            var dialog = host.ViewModel.ConsentDialog!;
            dialog.DetailedReview.Should().BeFalse();
            dialog.ShowSimpleError.Should().BeTrue();
            dialog.ShowSimpleConfirmation.Should().BeFalse();
            dialog.ShowSimpleProgress.Should().BeFalse();
            dialog.SimpleMessage.Should().Be("Target is unavailable.");
            dialog.SimpleConfirmCommand.CanExecute(null).Should().BeFalse();
            dialog.CloseCommand.CanExecute(null).Should().BeTrue();

            dialog.CloseCommand.Execute(null);
            await host.PumpUntilAsync(() => host.ViewModel.ConsentDialog is null);
            launchCalls.Should().Be(0);
        }
        finally
        {
            await host.DisposeAsync();
        }
    }
}
