using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class PlannedActionViewModelTests
{
    private static LaunchOutcome LaunchOutcome(bool detached = true) =>
        new(
            Approved: true,
            Started: true,
            Successful: true,
            ExitCode: null,
            Error: null,
            Consent: null,
            Caveat: null,
            Recovered: [],
            Refusal: null,
            RecoveryRequired: false,
            Diagnostics: [],
            SessionId: "session-1",
            Detached: detached);

    [Fact]
    public async Task Plan_review_apply_progress_prompt_and_terminal_outcome()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var feed = new OperationFeed();
        var planCalls = 0;
        var launchCalls = 0;
        LaunchCommand? plannedCommand = null;
        LaunchCommand? launchedCommand = null;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        api.PreviewLaunch = (request, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            planCalls++;
            plannedCommand = request;
            return Task.FromResult(plan);
        };
        api.Launch = (request, grant, key, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            launchCalls++;
            launchedCommand = request;
            capturedGrant = grant;
            capturedKey = key;
            return Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
                "op-launch",
                (after, token) => feed.Watch("op-launch", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.AnswerPrompt = (_, _, _) => Task.FromResult(new PromptAnswerResult(true));
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var changes = 0;
        action.Changed += () => changes++;

        action.Phase.Should().Be(DesktopActionPhase.Idle);
        action.State.Should().Be(DesktopActionState.From(DesktopActionPhase.Idle, null));
        action.CanPlan.Should().BeTrue();
        action.CanApply.Should().BeFalse();
        action.IsBusy.Should().BeFalse();
        action.IsBlocked.Should().BeFalse();
        action.NeedsConsent.Should().BeFalse();
        action.IsOperationRunning.Should().BeFalse();

        var review = await action.PlanAsync();

        review.Should().NotBeNull();
        planCalls.Should().Be(1);
        plannedCommand.Should().Be(command);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.NeedsConsent.Should().BeTrue();
        action.CanApply.Should().BeTrue();
        action.Plan.Should().BeSameAs(plan);
        action.Effects.Should().Contain(effect => effect.Kind == EffectKind.Process);
        action.RequiredGrants.Should().Equal(EffectKind.Process);
        action.PlanDiagnostics.Should().BeEmpty();
        action.PlanStamp.Should().NotBeNull();
        changes.Should().BeGreaterThan(0);

        var invalid = await action.ApplyAsync(new PlanApproval(true, []));

        invalid.Should().BeNull();
        launchCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.CanApply.Should().BeTrue();

        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        session.Should().NotBeNull();
        launchCalls.Should().Be(1);
        launchedCommand.Should().Be(command);
        capturedKey.Should().Be(action.IdempotencyKey);
        capturedKey.Should().NotBe(review.IdempotencyKey);
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().Be(plan.PlanId);
        capturedGrant.PlanHash.Should().Be(plan.PlanHash);
        capturedGrant.Granted.Should().Equal(EffectKind.Process);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.IsOperationRunning.Should().BeTrue();
        action.OperationId.Should().Be("op-launch");
        action.Operation.Should().BeSameAs(session);
        action.CanCancel.Should().BeTrue();
        action.CanApply.Should().BeFalse();
        action.Outcome.Should().BeNull();
        action.Error.Should().BeNull();

        feed.Emit(new OperationPromptEvent(
            "op-launch",
            1,
            ActionTestSupport.At,
            new OperationPrompt("p-confirm", PromptKind.Confirm, "Start?", RequiresAnswer: true)));
        await AsyncWait.UntilAsync(
            () => board.PromptQueue.Count == 1,
            because: "the operation prompt should flow through the shared queue");
        board.PromptQueue.Current!.OperationId.Should().Be("op-launch");
        board.PromptQueue.Current.Prompt.PromptId.Should().Be("p-confirm");

        feed.Emit(new OperationProgressEvent(
            "op-launch",
            2,
            ActionTestSupport.At,
            new OperationProgress(
                "op-launch",
                OperationStatus.Running,
                "download",
                "Downloading",
                0.5,
                1,
                2,
                1,
                2)));
        feed.Emit(new OperationLogEvent("op-launch", 3, ActionTestSupport.At, "info", "working"));
        await AsyncWait.UntilAsync(
            () => action.Fraction == 0.5 && action.Stage == "Downloading" && action.Logs.Count == 1,
            because: "the action should expose operation progress and logs");
        action.PendingPrompts.Should().ContainSingle()
            .Which.PromptId.Should().Be("p-confirm");
        action.Logs.Should().ContainSingle().Which.Message.Should().Be("working");

        await board.AnswerPromptAsync(
            "op-launch",
            "p-confirm",
            new PromptAnswer("p-confirm", Confirmed: true));
        board.PromptQueue.Count.Should().Be(0);

        feed.Emit(new OperationFinishedEvent(
            "op-launch",
            4,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.IsOperationRunning.Should().BeFalse();
        action.Error.Should().BeNull();
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Status.Should().Be(OperationStatus.Succeeded);
        action.Outcome.Value!.Detached.Should().BeTrue();
        action.OperationStatus.Should().Be(OperationStatus.Succeeded);
        action.TerminalState.Should().NotBeNull();
        board.PromptQueue.Count.Should().Be(0);

        var secondApply = await action.ApplyAsync(PlanApproval.Confirm(review.Plan));
        secondApply.Should().BeNull();
        launchCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanAlreadyApplied);
        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
    }

    [Fact]
    public async Task State_change_marks_plan_stale_and_rejects_apply_until_replan()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var feed = new OperationFeed();
        var launchCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = (_, _, _, _) =>
        {
            launchCalls++;
            return Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
                "op-after-replan",
                (after, token) => feed.Watch("op-after-replan", after, token)));
        };
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        review.Should().NotBeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        await rig.EmitAndWaitAsync(Stamps.Domain(1, "targets", gameId: "eco:test"));
        await AsyncWait.UntilAsync(
            () => action.IsStale,
            because: "state events must invalidate a reviewed plan");

        action.Phase.Should().Be(DesktopActionPhase.Stale);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);
        action.StaleReason.Should().Be("state.changed");
        action.CanApply.Should().BeFalse();
        action.CanPlan.Should().BeTrue();

        var rejected = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));
        rejected.Should().BeNull();
        launchCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.Stale);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);

        var replanned = await action.PlanAsync();
        replanned.Should().NotBeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error.Should().BeNull();
        action.IsStale.Should().BeFalse();
        action.CanApply.Should().BeTrue();

        var session = await action.ApplyAsync(PlanApproval.Confirm(replanned!.Plan));
        session.Should().NotBeNull();
        launchCalls.Should().Be(1);
    }

    [Fact]
    public async Task Resync_marks_plan_stale_and_new_plan_recovers()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(new LaunchCommand("eco:test", "main"), ct),
            (_, grant, key, ct) => api.LaunchAsync(
                new LaunchCommand("eco:test", "main"),
                grant,
                key,
                ct));

        await action.PlanAsync();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        await rig.EmitAndWaitAsync(Stamps.Resync(1, StateResyncReasons.EpochChanged));
        await AsyncWait.UntilAsync(() => action.IsStale);
        action.StaleReason.Should().Be("resync.required");
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);

        var review = await action.PlanAsync();
        review.Should().NotBeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error.Should().BeNull();
    }

    [Theory]
    [InlineData(ApiErrorCodes.ConsentRequired)]
    [InlineData(ApiErrorCodes.ConsentPlanMismatch)]
    [InlineData(ApiErrorCodes.PlanNotApplicable)]
    public async Task Host_consent_or_plan_refusal_marks_stale_without_automatic_retry(string code)
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var launchCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = (_, _, _, _) =>
        {
            launchCalls++;
            throw new ApiException(new ApiError(code, "refused"));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        var result = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        result.Should().BeNull();
        launchCalls.Should().Be(1, "apply must not be retried automatically");
        action.Phase.Should().Be(DesktopActionPhase.Stale);
        action.Error!.Code.Should().Be(code);
        action.Review!.Phase.Should().Be(PlanConsentPhase.Stale);
        action.CanApply.Should().BeFalse();
        action.OperationId.Should().BeNull();

        var second = await action.ApplyAsync(PlanApproval.Confirm(review.Plan));
        second.Should().BeNull();
        launchCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.PlanStale);
    }

    [Fact]
    public async Task Cannot_apply_plan_is_blocked_and_refuses_apply()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var diagnostic = new ApiDiagnostic("game.not-ready", ApiSeverity.Error, "not ready");
        var plan = WorkspaceTestData.LaunchPlan(canApply: false, diagnostics: [diagnostic]);
        var launchCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.Launch = (_, _, _, _) =>
        {
            launchCalls++;
            throw new InvalidOperationException("must not apply");
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();

        review!.Phase.Should().Be(PlanConsentPhase.CannotApply);
        action.Phase.Should().Be(DesktopActionPhase.Blocked);
        action.IsBlocked.Should().BeTrue();
        action.NeedsConsent.Should().BeFalse();
        action.Error.Should().BeNull();
        action.CanApply.Should().BeFalse();
        action.PlanDiagnostics.Should().ContainSingle().Which.Should().Be(diagnostic);

        var result = await action.ApplyAsync(new PlanApproval(true, [EffectKind.Process]));

        result.Should().BeNull();
        launchCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.Blocked);
        action.Error!.Code.Should().Be(ApiErrorCodes.PlanNotApplicable);
        action.Error.Diagnostics.Should().ContainSingle().Which.Code.Should().Be(diagnostic.Code);
    }

    [Fact]
    public async Task Operation_watch_reconnect_keeps_action_running_and_completes()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var feed = new OperationFeed();
        var watchCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-reconnect",
            (after, ct) => feed.Watch("op-reconnect", after, ct)));
        api.WatchOperation = (id, after, ct) =>
            Interlocked.Increment(ref watchCalls) == 1
                ? OperationFeed.Failing(
                    new ApiError(DaemonErrorCodes.ConnectionClosed, "connection dropped"),
                    ct)
                : feed.Watch(id, after, ct);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));
        await AsyncWait.UntilAsync(
            () => watchCalls >= 2,
            because: "the board should reopen the dropped operation stream");
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.IsOperationRunning.Should().BeTrue();
        action.Error.Should().BeNull();

        feed.Emit(new OperationProgressEvent(
            "op-reconnect",
            1,
            ActionTestSupport.At,
            new OperationProgress(
                "op-reconnect",
                OperationStatus.Running,
                "stage",
                "Stage",
                0.25,
                1,
                4,
                1,
                4)));
        feed.Emit(new OperationFinishedEvent(
            "op-reconnect",
            2,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome!.Value!.Successful.Should().BeTrue();
        board.GetSession("op-reconnect").Should().NotBeNull();
    }

    [Fact]
    public async Task Explicit_cancel_reaches_canceled_terminal_state()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var feed = new OperationFeed();
        var cancelCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-cancel",
            (after, ct) => feed.Watch("op-cancel", after, ct)));
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.CancelOperation = (_, _) =>
        {
            cancelCalls++;
            return Task.FromResult(new CancelResult(true));
        };
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Canceled,
                null,
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));
        session.Should().NotBeNull();
        action.CanCancel.Should().BeTrue();

        var result = await action.CancelOperationAsync();

        result.Should().NotBeNull();
        result!.Accepted.Should().BeTrue();
        cancelCalls.Should().Be(1);
        action.LastCancelResult.Should().Be(result);
        action.CancelRequested.Should().BeTrue();
        action.CanCancel.Should().BeFalse();

        feed.Emit(new OperationFinishedEvent(
            "op-cancel",
            1,
            ActionTestSupport.At,
            OperationStatus.Canceled,
            null,
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(
            DesktopActionPhase.Canceled,
            $"error={action.Error?.Code}:{action.Error?.Message}; status={action.OperationStatus}; "
            + $"sessionStatus={session!.Status}; faulted={session.IsFaulted}; "
            + $"fault={session.FaultError?.Code}:{session.FaultError?.Message}; "
            + $"operationError={action.OperationError?.Code}:{action.OperationError?.Message}");
        action.OperationStatus.Should().Be(OperationStatus.Canceled);
        action.CancelRequested.Should().BeFalse();
        action.Error.Should().BeNull();
    }

    [Fact]
    public async Task Apply_cancellation_restores_consent_state_and_propagates_cancellation()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = async (_, _, _, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            throw new InvalidOperationException("unreachable");
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        using var cts = new CancellationTokenSource();
        var apply = action.ApplyAsync(PlanApproval.Confirm(review!.Plan), cts.Token);
        await started.Task.TimeoutAsync();
        cts.Cancel();

        await FluentActions.Awaiting(() => apply)
            .Should().ThrowAsync<OperationCanceledException>();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error.Should().BeNull();
        action.CanApply.Should().BeTrue();
        action.Review!.Phase.Should().Be(PlanConsentPhase.ReadyForConsent);
    }

    [Fact]
    public async Task Disposing_running_action_never_cancels_host_operation()
    {
        await using var rig = await StateRig.CreateAsync();
        var api = rig.Api;
        var command = new LaunchCommand("eco:test", "main");
        var feed = new OperationFeed();
        var cancelCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(WorkspaceTestData.LaunchPlan());
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-dispose",
            (after, ct) => feed.Watch("op-dispose", after, ct)));
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.CancelOperation = (_, _) =>
        {
            cancelCalls++;
            return Task.FromResult(new CancelResult(true));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(rig.State),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var review = await action.PlanAsync();
        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));
        session.Should().NotBeNull();
        action.Dispose();

        cancelCalls.Should().Be(0);
        action.IsDisposed.Should().BeTrue();
        session!.IsLive.Should().BeTrue();
        board.GetSession("op-dispose").Should().BeSameAs(session);
        await FluentActions.Awaiting(() => action.PlanAsync())
            .Should().ThrowAsync<ObjectDisposedException>();

        feed.Emit(new OperationFinishedEvent(
            "op-dispose",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue(
            $"status={session.Status}; faulted={session.IsFaulted}; fault={session.FaultError?.Code}");
        cancelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Internal_plan_cancellation_transitions_to_failed_and_can_replan()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        api.PreviewLaunch = (_, _) => Task.FromException<LaunchPlanView>(
            new OperationCanceledException());
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));

        var failed = await action.PlanAsync();

        failed.Should().BeNull();
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(DaemonErrorCodes.Cancelled);
        action.IsBusy.Should().BeFalse();
        action.CanPlan.Should().BeTrue();

        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        var replanned = await action.PlanAsync();

        replanned.Should().NotBeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error.Should().BeNull();
        action.CanApply.Should().BeTrue();
    }

    [Fact]
    public async Task Apply_at_live_session_limit_refuses_before_host_start_and_recovers()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var firstFeed = new OperationFeed();
        var launchFeed = new OperationFeed();
        var launchCalls = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) =>
            id == "op-first"
                ? firstFeed.Watch(id, after, ct)
                : launchFeed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));
        api.Launch = (_, _, _, _) =>
        {
            launchCalls++;
            return Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
                "op-launch-after-limit",
                (after, ct) => launchFeed.Watch("op-launch-after-limit", after, ct)));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions(maxLive: 1));
        var first = await board.AttachExistingAsync(
            ActionTestSupport.Summary("op-first", "First", "first"));
        first.IsLive.Should().BeTrue();
        board.LiveCount.Should().Be(1);
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var review = await action.PlanAsync();

        var rejected = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        rejected.Should().BeNull();
        launchCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error!.Code.Should().Be(DesktopErrorCodes.OperationTrackLimit);
        action.OperationId.Should().BeNull();
        action.Operation.Should().BeNull();
        action.IsOperationRunning.Should().BeFalse();
        action.CanApply.Should().BeTrue();
        board.LiveCount.Should().Be(1);

        firstFeed.Emit(new OperationFinishedEvent(
            "op-first",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await first.WaitForTerminalAsync().TimeoutAsync();
        board.LiveCount.Should().Be(0);

        var session = await action.ApplyAsync(PlanApproval.Confirm(review.Plan));

        session.Should().NotBeNull();
        launchCalls.Should().Be(1);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.Error.Should().BeNull();
        board.LiveCount.Should().Be(1);
        action.OperationId.Should().Be("op-launch-after-limit");
    }

    [Fact]
    public async Task Transport_timeout_then_replan_reuses_idempotency_key_without_duplicate_start()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var feed = new OperationFeed();
        var keys = new List<string>();
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        var starts = 0;
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));
        api.Launch = (_, _, key, _) =>
        {
            var operationKey = key
                ?? throw new InvalidOperationException("The planned action must supply its key.");
            keys.Add(operationKey);
            if (operations.TryGetValue(operationKey, out var existing))
            {
                return Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
                    existing,
                    (after, ct) => feed.Watch(existing, after, ct),
                    alreadyRunning: true));
            }
            starts++;
            var operationId = $"op-timeout-{starts}";
            operations[operationKey] = operationId;
            throw new ApiException(new ApiError(
                DaemonErrorCodes.ConnectionClosed,
                "transport timed out"));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var key = action.IdempotencyKey;

        var review = await action.PlanAsync();
        var first = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        first.Should().BeNull();
        starts.Should().Be(1);
        keys.Should().ContainSingle().Which.Should().Be(key);
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        action.OperationId.Should().BeNull();
        action.CanPlan.Should().BeTrue();
        board.LiveCount.Should().Be(0);

        var replanned = await action.PlanAsync();
        var session = await action.ApplyAsync(PlanApproval.Confirm(replanned!.Plan));

        session.Should().NotBeNull();
        starts.Should().Be(1, "the retry must join the operation started by the ambiguous call");
        keys.Should().HaveCount(2);
        keys.Distinct(StringComparer.Ordinal).Should().ContainSingle().Which.Should().Be(key);
        action.IdempotencyKey.Should().Be(key);
        action.OperationId.Should().Be("op-timeout-1");
        action.Phase.Should().Be(DesktopActionPhase.Running);
        session!.AlreadyRunning.Should().BeTrue();
        board.LiveCount.Should().Be(1);

        feed.Emit(new OperationFinishedEvent(
            "op-timeout-1",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome!.Value!.Started.Should().BeTrue();
    }

    [Fact]
    public async Task Tracking_failure_surfaces_operation_id_without_running()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        var cancelCalls = 0;
        api.CancelOperation = (id, _) =>
        {
            cancelCalls++;
            id.Should().Be("op-orphan");
            return Task.FromResult(new CancelResult(true));
        };
        var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        api.Launch = async (_, _, _, _) =>
        {
            await board.DisposeAsync().ConfigureAwait(false);
            return ActionTestSupport.Handle<LaunchOutcome>(
                "op-orphan",
                (_, ct) => ActionTestSupport.IdleEvents(ct));
        };
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var review = await action.PlanAsync();

        var result = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        result.Should().BeNull();
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(DesktopErrorCodes.ActionTrackingFailed);
        action.Error.Details!["operationId"].Should().Be("op-orphan");
        action.OperationId.Should().Be("op-orphan");
        action.Operation.Should().BeNull();
        action.IsOperationRunning.Should().BeFalse();
        action.CanCancel.Should().BeTrue();
        var cancel = await action.CancelOperationAsync();
        cancel.Should().NotBeNull();
        cancel!.Accepted.Should().BeTrue();
        cancelCalls.Should().Be(1);
        action.LastCancelResult.Should().Be(cancel);
        action.CanCancel.Should().BeFalse();
        await board.DisposeAsync();
    }

    [Fact]
    public async Task Summary_first_board_attach_upgrades_typed_outcome_reader()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var feed = new OperationFeed();
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Launch game", "launch"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-summary-first",
            (after, ct) => feed.Watch("op-summary-first", after, ct),
            alreadyRunning: true));
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var existing = await board.AttachExistingAsync(
            ActionTestSupport.Summary("op-summary-first", "Launch game", "launch"));
        existing.TypedOutcome.Should().BeNull();
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var review = await action.PlanAsync();

        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        session.Should().BeSameAs(existing);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.OperationId.Should().Be("op-summary-first");
        board.LiveCount.Should().Be(1);
        feed.Emit(new OperationFinishedEvent(
            "op-summary-first",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Value!.Started.Should().BeTrue();
        existing.TypedOutcome.Should().BeOfType<OperationOutcome<LaunchOutcome>>();
        action.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationOutcomeUnavailable);
        board.LiveCount.Should().Be(0);
    }

    [Fact]
    public async Task Already_terminal_summary_attach_uses_action_outcome_fallback()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-terminal-first",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(
                id,
                "Launch game",
                "launch",
                OperationStatus.Succeeded,
                lastSequence: 1));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<LaunchOutcome>(
                id,
                OperationStatus.Succeeded,
                LaunchOutcome(),
                null,
                []));
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-terminal-first",
            (after, ct) => feed.Watch("op-terminal-first", after, ct),
            alreadyRunning: true));
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var existing = await board.AttachExistingAsync(
            ActionTestSupport.Summary(
                "op-terminal-first",
                "Launch game",
                "launch",
                OperationStatus.Succeeded,
                lastSequence: 1));
        await AsyncWait.UntilAsync(
            () => existing.Finished,
            because: "the summary-first session should replay the terminal event");
        existing.TypedOutcome.Should().BeNull();
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var review = await action.PlanAsync();

        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        session.Should().BeSameAs(existing);
        await action.Completion.TimeoutAsync();
        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Value!.Started.Should().BeTrue();
        action.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationOutcomeUnavailable);
    }

    [Fact]
    public async Task Terminal_outcome_fallback_records_explicit_warning_when_unavailable()
    {
        var api = new ScriptedApplicationApi();
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-no-outcome",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        api.PreviewLaunch = (_, _) => Task.FromResult(plan);
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(
                id,
                "Launch game",
                "launch",
                OperationStatus.Succeeded,
                lastSequence: 1));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.Launch = (_, _, _, _) => Task.FromResult(ActionTestSupport.Handle<LaunchOutcome>(
            "op-no-outcome",
            (after, ct) => feed.Watch("op-no-outcome", after, ct),
            alreadyRunning: true));
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        await board.AttachExistingAsync(
            ActionTestSupport.Summary(
                "op-no-outcome",
                "Launch game",
                "launch",
                OperationStatus.Succeeded,
                lastSequence: 1));
        using var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            new PlanConsentCoordinator(),
            board,
            ct => api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
        var review = await action.PlanAsync();

        await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome.Should().BeNull();
        action.Error.Should().BeNull();
        var warning = action.Diagnostics.Should()
            .ContainSingle(item => item.Code == DesktopErrorCodes.OperationOutcomeUnavailable)
            .Which;
        warning.Severity.Should().Be(ApiSeverity.Warning);
        warning.Details!["operationId"].Should().Be("op-no-outcome");
    }

    [Fact]
    public async Task Concurrent_dispose_and_plan_cancellation_never_throws_or_wedges()
    {
        var command = new LaunchCommand("eco:test", "main");
        var plan = WorkspaceTestData.LaunchPlan();
        for (var round = 0; round < 40; round++)
        {
            var api = new ScriptedApplicationApi
            {
                PreviewLaunch = async (_, ct) =>
                {
                    await Task.Yield();
                    ct.ThrowIfCancellationRequested();
                    return plan;
                },
            };
            await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
            var action = new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
                new PlanConsentCoordinator(),
                board,
                ct => api.PreviewLaunchAsync(command, ct),
                (_, grant, key, ct) => api.LaunchAsync(command, grant, key, ct));
            var planTask = action.PlanAsync();
            var disposeTask = Task.Run(action.Dispose);

            await Task.WhenAll(planTask, disposeTask).WaitAsync(TimeSpan.FromSeconds(5));

            action.IsDisposed.Should().BeTrue();
        }
    }
}
