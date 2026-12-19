using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Actions;

public sealed class SingleStepActionViewModelTests
{
    [Fact]
    public async Task Single_step_operation_requires_exact_consent_and_tracks_terminal_outcome()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var startCalls = 0;
        ConsentGrant? capturedGrant = null;
        string? capturedKey = null;
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Create target", "target.create"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<GameTarget>(
                id,
                OperationStatus.Succeeded,
                WorkspaceTestData.Target("eco:test", "created"),
                null,
                []));

        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, key, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                startCalls++;
                capturedGrant = grant;
                capturedKey = key;
                return Task.FromResult(ActionTestSupport.Handle<GameTarget>(
                    "op-step",
                    (after, token) => feed.Watch("op-step", after, token)));
            });

        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.NeedsConsent.Should().BeTrue();
        action.CanApprove.Should().BeTrue();
        action.RequiredGrants.Should().Equal(EffectKind.Write);
        action.HostEnforcesConsent.Should().BeTrue();
        action.IsBusy.Should().BeFalse();

        var unconfirmed = await action.ApproveAsync(PlanApproval.NotApproved);
        unconfirmed.Should().BeNull();
        startCalls.Should().Be(0);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.CanApprove.Should().BeTrue();

        var missing = await action.ApproveAsync(new PlanApproval(true, []));
        missing.Should().BeNull();
        startCalls.Should().Be(0);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Error.Details["missing"].Should().Be("write");

        var session = await action.ApproveAsync(
            new PlanApproval(true, [EffectKind.Network, EffectKind.Write]));

        session.Should().NotBeNull();
        startCalls.Should().Be(1);
        capturedKey.Should().Be(action.IdempotencyKey);
        capturedKey.Should().NotBeNullOrWhiteSpace();
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().BeNull();
        capturedGrant.PlanHash.Should().BeNull();
        capturedGrant.Granted.Should().Equal(EffectKind.Write);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.IsOperationRunning.Should().BeTrue();
        action.OperationId.Should().Be("op-step");
        action.CanApprove.Should().BeFalse();
        action.CanCancel.Should().BeTrue();
        action.Error.Should().BeNull();

        feed.Emit(new OperationProgressEvent(
            "op-step",
            1,
            ActionTestSupport.At,
            new OperationProgress(
                "op-step",
                OperationStatus.Running,
                "create",
                "Creating",
                0.75,
                3,
                4,
                3,
                4)));
        feed.Emit(new OperationLogEvent("op-step", 2, ActionTestSupport.At, "info", "created"));
        await AsyncWait.UntilAsync(
            () => action.Fraction == 0.75 && action.Logs.Count == 1,
            because: "the action should expose progress and logs");
        action.Stage.Should().Be("Creating");
        action.Logs.Should().ContainSingle().Which.Message.Should().Be("created");

        feed.Emit(new OperationFinishedEvent(
            "op-step",
            3,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome!.Status.Should().Be(OperationStatus.Succeeded);
        action.Outcome.Value!.Id.Should().Be("created");
        action.OperationStatus.Should().Be(OperationStatus.Succeeded);
        action.Error.Should().BeNull();

        var again = await action.ApproveAsync(new PlanApproval(true, [EffectKind.Write]));
        again.Should().BeNull();
        startCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.ActionNotReady);
    }

    [Fact]
    public async Task Single_step_operation_refusals_and_cancellation_are_explicit()
    {
        var api = new ScriptedApplicationApi();
        var startCalls = 0;
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Create target", "target.create"));
        api.WatchOperation = (_, _, ct) => ActionTestSupport.IdleEvents(ct);
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());

        using var consentRefused = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (_, _, _) =>
            {
                startCalls++;
                throw new ApiException(new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "mismatch"));
            });

        var refused = await consentRefused.ApproveAsync(
            new PlanApproval(true, [EffectKind.Write]));
        refused.Should().BeNull();
        startCalls.Should().Be(1);
        consentRefused.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        consentRefused.Error!.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        consentRefused.CanApprove.Should().BeTrue();

        using var failed = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Delete],
            hostEnforcesConsent: true,
            (_, _, _) =>
            {
                startCalls++;
                throw new ApiException(new ApiError("target.in-use", "in use"));
            });
        failed.RequiredGrants.Should().Equal(EffectKind.Delete);
        var failure = await failed.ApproveAsync(
            new PlanApproval(true, [EffectKind.Delete]));
        failure.Should().BeNull();
        startCalls.Should().Be(2);
        failed.Phase.Should().Be(DesktopActionPhase.Failed);
        failed.Error!.Code.Should().Be("target.in-use");
        failed.CanApprove.Should().BeFalse();
        (await failed.ApproveAsync(new PlanApproval(true, [EffectKind.Delete]))).Should().BeNull();
        startCalls.Should().Be(2);
        failed.Error!.Code.Should().Be(DesktopErrorCodes.ActionNotReady);

        using var canceled = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (_, _, _) =>
            {
                startCalls++;
                return Task.FromResult(ActionTestSupport.Handle<GameTarget>(
                    "op-never",
                    (_, ct) => ActionTestSupport.IdleEvents(ct)));
            });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await FluentActions.Awaiting(() => canceled.ApproveAsync(
                new PlanApproval(true, [EffectKind.Write]), cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        canceled.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        canceled.Error.Should().BeNull();
        startCalls.Should().Be(2);
    }

    [Fact]
    public async Task Single_step_operation_inflight_cancellation_returns_to_consent()
    {
        var api = new ScriptedApplicationApi();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: false,
            async (_, _, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                throw new InvalidOperationException("unreachable");
            });

        using var cts = new CancellationTokenSource();
        var task = action.ApproveAsync(new PlanApproval(true, [EffectKind.Write]), cts.Token);
        await started.Task.TimeoutAsync();
        cts.Cancel();

        await FluentActions.Awaiting(() => task).Should().ThrowAsync<OperationCanceledException>();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error.Should().BeNull();
        action.CanApprove.Should().BeTrue();
    }

    [Fact]
    public async Task Disposing_single_step_operation_never_cancels_host_work()
    {
        var api = new ScriptedApplicationApi();
        var cancelCalls = 0;
        var feed = new OperationFeed();
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.CancelOperation = (_, _) =>
        {
            cancelCalls++;
            return Task.FromResult(new CancelResult(true));
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: false,
            (_, _, _) => Task.FromResult(ActionTestSupport.Handle<GameTarget>(
                "op-dispose-step",
                (after, ct) => feed.Watch("op-dispose-step", after, ct))));

        var session = await action.ApproveAsync(new PlanApproval(true, [EffectKind.Write]));
        session.Should().NotBeNull();
        action.Dispose();

        cancelCalls.Should().Be(0);
        session!.IsLive.Should().BeTrue();
        board.GetSession("op-dispose-step").Should().BeSameAs(session);

        feed.Emit(new OperationFinishedEvent(
            "op-dispose-step",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        (await session.WaitForTerminalAsync().TimeoutAsync()).Finished.Should().BeTrue();
        cancelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Single_step_value_action_validates_consent_redacts_failure_and_returns_result()
    {
        var executeCalls = 0;
        ConsentGrant? capturedGrant = null;
        var setting = new SettingView(
            ProductSettingKeys.UpdateChannel,
            "beta",
            "store",
            "stable",
            "Update channel",
            ["stable", "beta"],
            "enum");
        var action = new SingleStepValueActionViewModel<SettingView>(
            [EffectKind.Write],
            hostEnforcesConsent: false,
            (grant, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                executeCalls++;
                capturedGrant = grant;
                return Task.FromResult(setting);
            });

        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.NeedsConsent.Should().BeTrue();
        action.CanApprove.Should().BeTrue();
        action.RequiredGrants.Should().Equal(EffectKind.Write);
        action.HostEnforcesConsent.Should().BeFalse();

        var invalid = await action.ApproveAsync(new PlanApproval(true, []));
        invalid.Should().BeNull();
        executeCalls.Should().Be(0);
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);

        var result = await action.ApproveAsync(
            new PlanApproval(true, [EffectKind.Write, EffectKind.Network]));

        result.Should().Be(setting);
        executeCalls.Should().Be(1);
        capturedGrant.Should().NotBeNull();
        capturedGrant!.PlanId.Should().BeNull();
        capturedGrant.PlanHash.Should().BeNull();
        capturedGrant.Granted.Should().Equal(EffectKind.Write);
        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Result.Should().Be(setting);
        action.Error.Should().BeNull();
        action.CanApprove.Should().BeFalse();

        (await action.ApproveAsync(PlanApproval.Confirm([EffectKind.Write]))).Should().BeNull();
        executeCalls.Should().Be(1);
        action.Error!.Code.Should().Be(DesktopErrorCodes.ActionNotReady);

        var failedCalls = 0;
        var failing = new SingleStepValueActionViewModel<SettingView>(
            [EffectKind.Write],
            hostEnforcesConsent: false,
            (_, _) =>
            {
                failedCalls++;
                throw new ApiException(new ApiError(
                    "settings.failed",
                    "failed",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = "hunter2",
                    }));
            });
        var failedResult = await failing.ApproveAsync(PlanApproval.Confirm([EffectKind.Write]));
        failedResult.Should().BeNull();
        failedCalls.Should().Be(1);
        failing.Phase.Should().Be(DesktopActionPhase.Failed);
        failing.Error!.Code.Should().Be("settings.failed");
        failing.Error.Details["password"].Should().Be("***");
        failing.Result.Should().BeNull();

        var refusedCalls = 0;
        var refused = new SingleStepValueActionViewModel<SettingView>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (_, _) =>
            {
                refusedCalls++;
                if (refusedCalls == 1)
                    throw new ApiException(new ApiError(
                        ApiErrorCodes.ConsentRequired,
                        "needs consent"));
                return Task.FromResult(setting);
            });
        (await refused.ApproveAsync(PlanApproval.Confirm([EffectKind.Write]))).Should().BeNull();
        refused.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        refused.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);
        refused.CanApprove.Should().BeTrue();

        var retried = await refused.ApproveAsync(PlanApproval.Confirm([EffectKind.Write]));
        retried.Should().Be(setting);
        refusedCalls.Should().Be(2);
        refused.Phase.Should().Be(DesktopActionPhase.Succeeded);
        refused.Error.Should().BeNull();

        var canceledCalls = 0;
        var canceled = new SingleStepValueActionViewModel<SettingView>(
            [EffectKind.Write],
            hostEnforcesConsent: false,
            (_, _) =>
            {
                canceledCalls++;
                return Task.FromResult(setting);
            });
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await FluentActions.Awaiting(() => canceled.ApproveAsync(
                PlanApproval.Confirm([EffectKind.Write]), cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        canceledCalls.Should().Be(0);
        canceled.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        canceled.Error.Should().BeNull();
    }

    [Fact]
    public async Task Single_step_operation_enforces_live_limit_before_host_start_and_recovers()
    {
        var api = new ScriptedApplicationApi();
        var firstFeed = new OperationFeed();
        var startFeed = new OperationFeed();
        var firstSummary = ActionTestSupport.Summary("op-first-step", "First", "first");
        var startCalls = 0;
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Create target", "target.create"));
        api.WatchOperation = (id, after, ct) =>
            id == "op-first-step"
                ? firstFeed.Watch(id, after, ct)
                : startFeed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<GameTarget>(
                id,
                OperationStatus.Succeeded,
                WorkspaceTestData.Target("eco:test", "created"),
                null,
                []));
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions(maxLive: 1));
        var first = await board.AttachExistingAsync(firstSummary);
        first.IsLive.Should().BeTrue();
        using var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (_, _, _) =>
            {
                startCalls++;
                return Task.FromResult(ActionTestSupport.Handle<GameTarget>(
                    "op-step-after-limit",
                    (after, ct) => startFeed.Watch("op-step-after-limit", after, ct)));
            });
        var approval = PlanApproval.Confirm(action.RequiredGrants);

        var rejected = await action.ApproveAsync(approval);

        rejected.Should().BeNull();
        startCalls.Should().Be(0);
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.Error!.Code.Should().Be(DesktopErrorCodes.OperationTrackLimit);
        action.Operation.Should().BeNull();
        action.OperationId.Should().BeNull();
        action.IsOperationRunning.Should().BeFalse();
        action.CanApprove.Should().BeTrue();
        board.LiveCount.Should().Be(1);

        firstFeed.Emit(new OperationFinishedEvent(
            "op-first-step",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await first.WaitForTerminalAsync().TimeoutAsync();
        board.LiveCount.Should().Be(0);

        var session = await action.ApproveAsync(approval);

        session.Should().NotBeNull();
        startCalls.Should().Be(1);
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.Error.Should().BeNull();
        action.OperationId.Should().Be("op-step-after-limit");
        board.LiveCount.Should().Be(1);
    }

    [Fact]
    public async Task Single_step_transport_timeout_retry_reuses_key_without_duplicate_start()
    {
        var api = new ScriptedApplicationApi();
        var feed = new OperationFeed();
        var keys = new List<string>();
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        var starts = 0;
        api.GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
            ActionTestSupport.Summary(id, "Create target", "target.create"));
        api.WatchOperation = (id, after, ct) => feed.Watch(id, after, ct);
        api.GetOutcome = (id, _) => Task.FromResult<object?>(
            new OperationOutcome<GameTarget>(
                id,
                OperationStatus.Succeeded,
                WorkspaceTestData.Target("eco:test", "created"),
                null,
                []));
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (_, key, _) =>
            {
                keys.Add(key);
                if (operations.TryGetValue(key, out var existing))
                {
                    return Task.FromResult(ActionTestSupport.Handle<GameTarget>(
                        existing,
                        (after, ct) => feed.Watch(existing, after, ct),
                        alreadyRunning: true));
                }
                starts++;
                var operationId = $"op-step-timeout-{starts}";
                operations[key] = operationId;
                throw new ApiException(new ApiError(
                    DaemonErrorCodes.ConnectionClosed,
                    "transport timed out"));
            });
        var key = action.IdempotencyKey;

        var first = await action.ApproveAsync(PlanApproval.Confirm(action.RequiredGrants));

        first.Should().BeNull();
        starts.Should().Be(1);
        keys.Should().ContainSingle().Which.Should().Be(key);
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        action.OperationId.Should().BeNull();
        action.CanApprove.Should().BeFalse();
        action.CanRetry.Should().BeTrue();
        board.LiveCount.Should().Be(0);

        var session = await action.RetryAsync();

        session.Should().NotBeNull();
        starts.Should().Be(1, "the retry must reuse the idempotency key and join the operation");
        keys.Should().HaveCount(2);
        keys.Distinct(StringComparer.Ordinal).Should().ContainSingle().Which.Should().Be(key);
        action.IdempotencyKey.Should().Be(key);
        action.OperationId.Should().Be("op-step-timeout-1");
        action.Phase.Should().Be(DesktopActionPhase.Running);
        action.Error.Should().BeNull();
        session!.AlreadyRunning.Should().BeTrue();
        board.LiveCount.Should().Be(1);

        feed.Emit(new OperationFinishedEvent(
            "op-step-timeout-1",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Outcome!.Value!.Id.Should().Be("created");
    }

    [Fact]
    public async Task Single_step_tracking_failure_surfaces_operation_id_without_running()
    {
        var api = new ScriptedApplicationApi();
        var cancelCalls = 0;
        api.CancelOperation = (id, _) =>
        {
            cancelCalls++;
            id.Should().Be("op-step-orphan");
            return Task.FromResult(new CancelResult(true));
        };
        var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        var startCalls = 0;
        using var action = new SingleStepOperationActionViewModel<GameTarget>(
            board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            async (_, _, _) =>
            {
                startCalls++;
                await board.DisposeAsync().ConfigureAwait(false);
                return ActionTestSupport.Handle<GameTarget>(
                    "op-step-orphan",
                    (_, ct) => ActionTestSupport.IdleEvents(ct));
            });

        var result = await action.ApproveAsync(PlanApproval.Confirm(action.RequiredGrants));

        result.Should().BeNull();
        startCalls.Should().Be(1);
        action.Phase.Should().Be(DesktopActionPhase.Failed);
        action.Error!.Code.Should().Be(DesktopErrorCodes.ActionTrackingFailed);
        action.Error.Details!["operationId"].Should().Be("op-step-orphan");
        action.OperationId.Should().Be("op-step-orphan");
        action.Operation.Should().BeNull();
        action.IsOperationRunning.Should().BeFalse();
        action.CanRetry.Should().BeTrue();
        action.CanCancel.Should().BeTrue();
        var cancel = await action.CancelOperationAsync();
        cancel.Should().NotBeNull();
        cancel!.Accepted.Should().BeTrue();
        cancelCalls.Should().Be(1);
        action.LastCancelResult.Should().Be(cancel);
        action.CanCancel.Should().BeFalse();
        await board.DisposeAsync();
    }
}
