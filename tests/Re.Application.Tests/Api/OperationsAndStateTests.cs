using System.Text.Json;
using FluentAssertions;
using Re.Application;
using Re.Application.Api;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class OperationsAndStateTests
{
    private static ApplicationRuntime NewRuntime() =>
        ApiFixtures.Runtime([new ApiFakeGame(ApiFixtures.Status())]);

    [Fact]
    public async Task Operation_events_are_monotonic_and_replay_exactly_from_a_sequence()
    {
        var runtime = NewRuntime();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync(
            "op-replay",
            "op-replay",
            "Replay test",
            "test",
            async (context, ct) =>
            {
                context.ReportProgress(new OperationProgress(
                    "op-replay", OperationStatus.Running, "prepare", "Preparing", 0.25, 1, 4, 0, 0));
                context.Log("info", "line one");
                await gate.Task.WaitAsync(ct);
                return OperationRunResult<int>.Success(42);
            });
        handle.OperationId.Should().StartWith("op_");
        gate.SetResult();
        var outcome = await handle.WaitAsync();

        outcome.IsSuccess.Should().BeTrue();
        outcome.Value.Should().Be(42);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        var all = ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        all.Select(evt => evt.Sequence).Should().Equal(1, 2, 3);
        all[0].Should().BeOfType<OperationProgressEvent>();
        all[1].Should().BeOfType<OperationLogEvent>()
            .Which.Message.Should().Be("line one");
        var finished = all[2].Should().BeOfType<OperationFinishedEvent>().Subject;
        finished.Status.Should().Be(OperationStatus.Succeeded);
        finished.ResultContract.Should().Be(OperationResultContracts.For(typeof(int)));

        var tail = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 2));
        tail.Should().ContainSingle().Which.Sequence.Should().Be(3);
    }

    [Fact]
    public async Task Operation_replay_older_than_history_returns_resync_required()
    {
        var runtime = NewRuntime();
        var coordinator = new OperationCoordinator(runtime.State, historyLimit: 3);
        var handle = await coordinator.StartAsync(
            "op-trim",
            "op-trim",
            "Trimmed",
            "test",
            (context, ct) =>
            {
                for (var i = 0; i < 10; i++)
                {
                    context.ReportProgress(new OperationProgress(
                        "op-trim", OperationStatus.Running, "stage", "Stage", i / 10.0, i, 10, 0, 0));
                }
                return Task.FromResult(OperationRunResult<int>.Success(1));
            });
        await handle.WaitAsync();

        await using var watcher = coordinator
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();
        var error = (await FluentActions.Awaiting(() => watcher.MoveNextAsync().AsTask())
            .Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
        error.Details!["earliestSequence"].Should().NotBeNullOrWhiteSpace();

        var tail = ApiFixtures.CollectSync(
            coordinator.WatchOperationAsync(handle.OperationId, 9));
        tail.Select(item => item.Sequence).Should().Equal(10, 11);
    }

    [Fact]
    public async Task Detaching_a_watcher_does_not_cancel_work_and_live_replay_tails()
    {
        var runtime = NewRuntime();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync(
            "op-detach",
            "op-detach",
            "Detach",
            "test",
            async (context, ct) =>
            {
                context.ReportProgress(new OperationProgress(
                    "op-detach", OperationStatus.Running, "s1", "One", 0.1, 0, 1, 0, 0));
                await gate.Task.WaitAsync(ct);
                context.ReportProgress(new OperationProgress(
                    "op-detach", OperationStatus.Running, "s2", "Two", 0.9, 0, 1, 0, 0));
                return OperationRunResult<string>.Success("done");
            });

        using var detach = new CancellationTokenSource();
        await using (var enumerator = runtime.Api
            .WatchOperationAsync(handle.OperationId, 0, detach.Token)
            .GetAsyncEnumerator())
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            detach.Cancel();
        }
        gate.SetResult();
        var outcome = await handle.WaitAsync();
        outcome.Value.Should().Be("done");
        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        events.OfType<OperationProgressEvent>().Should().HaveCount(2);
        events[^1].Should().BeOfType<OperationFinishedEvent>();
    }

    [Fact]
    public async Task Cancel_is_cooperative_and_reports_unknown_or_finished_operations()
    {
        var runtime = NewRuntime();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync(
            "op-cancel",
            "op-cancel",
            "Cancel",
            "test",
            async (context, ct) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return OperationRunResult<int>.Success(1);
            });
        await started.Task;

        var accepted = await runtime.Api.CancelOperationAsync(handle.OperationId);
        accepted.Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync();
        outcome.Status.Should().Be(OperationStatus.Canceled);
        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        events[^1].Should().BeOfType<OperationFinishedEvent>()
            .Which.Status.Should().Be(OperationStatus.Canceled);

        var known = await runtime.Api.GetOperationAsync(handle.OperationId);
        known!.Status.Should().Be(OperationStatus.Canceled);
        var cancelAgain = await runtime.Api.CancelOperationAsync(handle.OperationId);
        cancelAgain.Accepted.Should().BeFalse();
        cancelAgain.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var unknown = () => runtime.Api.CancelOperationAsync("missing");
        (await unknown.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
        (await runtime.Api.GetOperationAsync("missing")).Should().BeNull();
    }

    [Fact]
    public async Task Prompt_answers_validate_ids_kinds_and_secret_values_are_not_retained()
    {
        var runtime = NewRuntime();
        var handle = await runtime.Operations.StartAsync(
            "op-prompt",
            "op-prompt",
            "Prompt",
            "test",
            async (context, ct) =>
            {
                var confirm = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true), ct);
                var secret = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Secret, "Token", RequiresAnswer: true), ct);
                return OperationRunResult<string>.Success(
                    $"{confirm.Confirmed}:{secret.Text!.Length}");
            });

        await using var watcher = runtime.Api
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();
        async Task<OperationPromptEvent> NextPromptAsync()
        {
            while (await watcher.MoveNextAsync())
            {
                if (watcher.Current is OperationPromptEvent prompt)
                    return prompt;
            }
            throw new InvalidOperationException("No prompt.");
        }

        var confirmPrompt = await NextPromptAsync();
        var wrong = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer("nope", Confirmed: true));
        (await wrong.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptNotFound);
        var invalid = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(confirmPrompt.Prompt.PromptId, Text: "yes"));
        (await invalid.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptInvalidAnswer);

        (await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(confirmPrompt.Prompt.PromptId, Confirmed: true))).Accepted.Should().BeTrue();
        var stale = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(confirmPrompt.Prompt.PromptId, Confirmed: false));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptStale);

        var secretPrompt = await NextPromptAsync();
        secretPrompt.Prompt.Kind.Should().Be(PromptKind.Secret);
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(secretPrompt.Prompt.PromptId, Text: "super-secret-value"));
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is OperationFinishedEvent)
                break;
        }
        var outcome = await handle.WaitAsync();
        outcome.Value.Should().Be("True:18");

        static string SerializeEvent(OperationEvent evt) => evt switch
        {
            OperationPromptEvent prompt => JsonSerializer.Serialize(
                prompt, ApplicationApiJsonContext.Default.OperationPromptEvent),
            OperationProgressEvent progress => JsonSerializer.Serialize(
                progress, ApplicationApiJsonContext.Default.OperationProgressEvent),
            OperationLogEvent log => JsonSerializer.Serialize(
                log, ApplicationApiJsonContext.Default.OperationLogEvent),
            OperationFinishedEvent finished => JsonSerializer.Serialize(
                finished, ApplicationApiJsonContext.Default.OperationFinishedEvent),
            _ => string.Empty,
        };
        var history = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        history.Select(SerializeEvent)
            .Should().NotContain(json => json.Contains("super-secret-value", StringComparison.Ordinal));

        var finished = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(secretPrompt.Prompt.PromptId, Text: "late"));
        (await finished.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);
    }

    [Fact]
    public async Task A_stalled_operation_watcher_sees_a_sequence_gap_and_the_terminal_event_survives()
    {
        var runtime = NewRuntime();
        var coordinator = new OperationCoordinator(runtime.State, subscriberLimit: 4);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await coordinator.StartAsync(
            "op-gap",
            "op-gap",
            "Gap",
            "test",
            async (context, ct) =>
            {
                context.Log("info", "first");
                ready.SetResult();
                await gate.Task.WaitAsync(ct);
                for (var i = 0; i < 30; i++)
                    context.Log("info", $"line-{i}");
                return OperationRunResult<int>.Success(7);
            });
        await using var watcher = coordinator
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();
        (await watcher.MoveNextAsync()).Should().BeTrue();
        watcher.Current.Should().BeOfType<OperationLogEvent>()
            .Which.Message.Should().Be("first");
        var seen = new List<OperationEvent> { watcher.Current };
        await ready.Task;
        gate.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Value.Should().Be(7);
        while (await watcher.MoveNextAsync())
            seen.Add(watcher.Current);
        seen.Should().Contain(evt => evt is OperationFinishedEvent);
        seen[^1].Should().BeOfType<OperationFinishedEvent>()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
        seen.Zip(seen.Skip(1), (earlier, later) => later.Sequence - earlier.Sequence)
            .Should().Contain(gap => gap > 1, "a lagging subscriber observes dropped frames as gaps");
    }

    [Fact]
    public async Task Watching_an_unknown_operation_throws_a_typed_not_found()
    {
        var runtime = NewRuntime();
        var action = () => runtime.Api.WatchOperationAsync("missing", 0);
        action.Should().Throw<ApiException>()
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
        var awaitable = async () =>
        {
            await foreach (var _ in runtime.Api.WatchOperationAsync("missing", 0))
            {
            }
        };
        (await awaitable.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Operations_query_filters_pages_and_binds_cursors()
    {
        var runtime = NewRuntime();
        var handles = new List<OperationHandle<int>>();
        foreach (var index in new[] { 1, 2 })
        {
            var handle = await runtime.Operations.StartAsync(
                $"op-{index}",
                $"op-{index}",
                $"Operation {index}",
                "test",
                (ctx, ct) => Task.FromResult(OperationRunResult<int>.Success(index)),
                gameId: index == 1 ? "eco:test" : "eco:other");
            await handle.WaitAsync();
            handles.Add(handle);
        }

        var all = await runtime.Api.QueryOperationsAsync(new OperationsQuery());
        all.Items.Should().HaveCount(2);
        all.Generation.Should().Be("gen-1");
        all.DaemonEpoch.Should().Be(runtime.State.DaemonEpoch);

        var filtered = await runtime.Api.QueryOperationsAsync(
            new OperationsQuery(GameId: "eco:test"));
        filtered.Items.Should().ContainSingle(item => item.OperationId == handles[0].OperationId);

        var page = await runtime.Api.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(1)));
        page.Items.Should().ContainSingle();
        page.NextCursor.Should().NotBeNull();
        var second = await runtime.Api.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(1, page.NextCursor)));
        second.Items.Should().ContainSingle();
        second.Items[0].OperationId.Should().NotBe(page.Items[0].OperationId);

        runtime.NotifyCatalogChanged("gen-2", "d", "permissive", "4");
        var stale = () => runtime.Api.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(1, page.NextCursor)));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
    }

    [Fact]
    public async Task State_stream_emits_domain_events_filtered_and_resyncs_on_generation_change()
    {
        var runtime = NewRuntime();
        var initial = runtime.State.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = runtime.Api.WatchStateAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                new StateQuery(Domains: ["targets"]),
                cts.Token)
            .GetAsyncEnumerator();

        runtime.State.PublishDomain("content", gameId: "eco:test");
        runtime.State.PublishDomain("targets", gameId: "eco:test", targetId: "main");
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var domain = watcher.Current.Should().BeOfType<DomainChangedEvent>().Subject;
        domain.Domain.Should().Be("targets");
        domain.GameId.Should().Be("eco:test");
        domain.TargetId.Should().Be("main");
        domain.Revision.Should().Be(2);
        domain.DaemonEpoch.Should().Be(initial.DaemonEpoch);

        var current = runtime.State.Snapshot();
        runtime.NotifyCatalogChanged("gen-2", "digest-2", "pinned", "4", ["eco:test"]);
        await using var resyncWatcher = runtime.Api
            .WatchStateAsync(
                new StateCursor(current.Revision, current.CatalogGeneration, current.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();
        (await resyncWatcher.MoveNextAsync()).Should().BeTrue();
        var resync = resyncWatcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be("catalog.changed");
        resync.CatalogGeneration.Should().Be("gen-2");
        resync.DaemonEpoch.Should().Be(initial.DaemonEpoch);
        resync.Revision.Should().Be(3);
    }

    [Fact]
    public async Task State_hub_reports_trimmed_history_and_out_of_range_cursors()
    {
        var hub = new StateHub("gen-1", "digest-1", "permissive", "4", historyLimit: 2);
        for (var i = 0; i < 5; i++)
            hub.PublishDomain("content");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await using (var trimmed = hub.WatchAsync(
            new StateCursor(0, "gen-1", hub.DaemonEpoch), null, cts.Token)
            .GetAsyncEnumerator())
        {
            (await trimmed.MoveNextAsync()).Should().BeTrue();
            trimmed.Current.Should().BeOfType<ResyncRequiredEvent>()
                .Which.Reason.Should().Be("history.trimmed");
        }
        await using (var ahead = hub.WatchAsync(
            new StateCursor(99, "gen-1", hub.DaemonEpoch), null, cts.Token)
            .GetAsyncEnumerator())
        {
            (await ahead.MoveNextAsync()).Should().BeTrue();
            ahead.Current.Should().BeOfType<ResyncRequiredEvent>()
                .Which.Reason.Should().Be("cursor.out-of-range");
        }
    }

    [Fact]
    public async Task Prompt_cancellation_completes_the_operation_and_rejects_late_answers()
    {
        var runtime = NewRuntime();
        var handle = await runtime.Operations.StartAsync(
            "op-prompt-cancel",
            "op-prompt-cancel",
            "Prompt cancel",
            "test",
            async (context, ct) =>
            {
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true), ct);
                return OperationRunResult<string>.Success(answer.Confirmed?.ToString() ?? "none");
            });
        await using var watcher = runtime.Api
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();
        OperationPromptEvent? prompt = null;
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is OperationPromptEvent item)
            {
                prompt = item;
                break;
            }
        }
        prompt.Should().NotBeNull();

        (await runtime.Api.CancelOperationAsync(handle.OperationId)).Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        var late = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt!.Prompt.PromptId, Confirmed: true));
        (await late.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var replay = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        replay.Select(item => item.Sequence).Should().Equal(1, 2);
        replay[0].Should().BeOfType<OperationPromptEvent>();
        replay[1].Should().BeOfType<OperationFinishedEvent>()
            .Which.Status.Should().Be(OperationStatus.Canceled);
    }

    [Fact]
    public async Task Finished_event_carries_the_result_contract_and_typed_outcome_replays()
    {
        var runtime = NewRuntime();
        var target = ApiFixtures.Status().Targets[0];
        var handle = await runtime.Operations.StartAsync(
            "op-value",
            "op-value",
            "Typed value",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<GameTarget>.Success(target)));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Value.Should().BeEquivalentTo(target);

        var finished = ApiFixtures.CollectSync(
                runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Single();
        finished.ResultContract.Should().Be(
            OperationResultContracts.For(typeof(GameTarget)));
        typeof(OperationFinishedEvent).GetProperty("Value").Should().BeNull(
            "terminal events carry a result contract, never a JSON blob");
        var replayed = await runtime.Core.Operations
            .GetOperationOutcomeAsync<GameTarget>(handle.OperationId);
        replayed.Should().NotBeNull();
        replayed!.IsSuccess.Should().BeTrue();
        replayed.Value.Should().BeEquivalentTo(target);
    }

    [Fact]
    public async Task Duplicate_idempotency_key_with_different_request_is_refused_not_reused()
    {
        var runtime = NewRuntime();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = await runtime.Operations.StartAsync(
            "op-duplicate",
            "request-a",
            "First",
            "test",
            async (context, ct) =>
            {
                ready.SetResult();
                await release.Task.WaitAsync(ct);
                return OperationRunResult<int>.Success(1);
            });
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var same = await runtime.Operations.StartAsync(
            "op-duplicate",
            "request-a",
            "First",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(2)));
        same.AlreadyRunning.Should().BeTrue();
        same.OperationId.Should().Be(first.OperationId);

        var different = () => runtime.Operations.StartAsync(
            "op-duplicate",
            "request-b",
            "Second",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(3)));
        (await different.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        release.SetResult();
        (await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(1);
    }

    [Fact]
    public async Task Operation_history_is_ephemeral_by_default_and_a_new_runtime_starts_empty()
    {
        var first = NewRuntime();
        var handle = await first.Operations.StartAsync(
            "op-session",
            "op-session",
            "Session scoped",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
        await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var restarted = NewRuntime();
        (await restarted.Api.GetOperationAsync(handle.OperationId)).Should().BeNull();
        var watch = async () =>
        {
            await foreach (var _ in restarted.Api.WatchOperationAsync(handle.OperationId, 0))
            {
            }
        };
        (await watch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Operations_page_cursor_is_invalidated_when_another_operation_starts()
    {
        var runtime = NewRuntime();
        async Task RunAsync(string id)
        {
            var handle = await runtime.Operations.StartAsync(
                id,
                id,
                id,
                "test",
                (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
            await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        await RunAsync("op-1");
        await RunAsync("op-2");
        var first = await runtime.Api.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(1)));
        first.NextCursor.Should().NotBeNull();
        first.StateRevision.Should().Be(runtime.State.Snapshot().Revision);
        await RunAsync("op-3");

        var stale = () => runtime.Api.QueryOperationsAsync(
            new OperationsQuery(Page: new PageRequest(1, first.NextCursor)));
        (await stale.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
    }

    [Fact]
    public async Task State_stream_reports_overflow_with_a_resync_and_keeps_tailing_live()
    {
        var hub = new StateHub(
            "gen-1", "digest-1", "permissive", "4", subscriberLimit: 2);
        var initial = hub.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = hub
            .WatchAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();
        var pending = watcher.MoveNextAsync().AsTask();
        for (var i = 1; i <= 10; i++)
            hub.PublishDomain("content", instanceId: $"i{i}");

        var seen = new List<StateEvent>();
        while (seen.All(item => item is not ResyncRequiredEvent))
        {
            var moved = seen.Count == 0 ? await pending : await watcher.MoveNextAsync();
            moved.Should().BeTrue();
            seen.Add(watcher.Current);
        }
        var resync = seen.OfType<ResyncRequiredEvent>().Single();
        resync.Reason.Should().Be("stream.overflow");
        resync.Revision.Should().BeInRange(1, 10);
        resync.CatalogGeneration.Should().Be("gen-1");
        resync.DaemonEpoch.Should().Be(initial.DaemonEpoch);

        var sawLatest = resync.Revision == 10;
        while (!sawLatest && await watcher.MoveNextAsync())
        {
            sawLatest = watcher.Current.Revision == 10;
        }
        sawLatest.Should().BeTrue("events queued after the resync still tail live to the latest revision");

        hub.PublishDomain("content", instanceId: "after");
        var live = false;
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is DomainChangedEvent domain && domain.InstanceId == "after")
            {
                domain.Revision.Should().Be(11);
                live = true;
                break;
            }
        }
        live.Should().BeTrue();
    }

    [Fact]
    public async Task Failed_operation_events_and_outcome_redact_secrets()
    {
        var runtime = NewRuntime();
        var handle = await runtime.Operations.StartAsync(
            "op-secret",
            "op-secret",
            "Secret failure",
            "test",
            (context, ct) =>
            {
                context.Log("info", "request password=log-secret");
                return Task.FromResult(OperationRunResult<int>.Failure(new ApiError(
                    "test.failed",
                    "token: error-secret",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = "detail-secret",
                    })));
            });
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeFalse();
        outcome.Error!.Message.Should().NotContain("error-secret");
        outcome.Error.Details!["password"].Should().Be("***");

        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        var log = events.OfType<OperationLogEvent>().Single();
        log.Message.Should().NotContain("log-secret");
        var finished = events.OfType<OperationFinishedEvent>().Single();
        var json = JsonSerializer.Serialize(
            finished, ApplicationApiJsonContext.Default.OperationFinishedEvent);
        json.Should().NotContain("error-secret")
            .And.NotContain("detail-secret")
            .And.NotContain("log-secret");
    }

    [Fact]
    public async Task Informational_prompts_never_require_answers_or_hang_the_operation()
    {
        var runtime = NewRuntime();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync(
            "op-info",
            "op-info",
            "Info",
            "test",
            async (context, ct) =>
            {
                var show = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Show,
                        "Information",
                        Lines: ["hello"],
                        RequiresAnswer: true),
                    ct);
                var open = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.OpenUrl,
                        "Open",
                        DefaultText: "https://example.invalid",
                        RequiresAnswer: true),
                    ct);
                await release.Task.WaitAsync(ct);
                return OperationRunResult<string>.Success($"{show.PromptId}|{open.PromptId}");
            });
        await using var watcher = runtime.Api
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator();
        var prompts = new List<OperationPromptEvent>();
        while (prompts.Count < 2)
        {
            (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().BeTrue();
            if (watcher.Current is OperationPromptEvent prompt)
                prompts.Add(prompt);
        }

        prompts.Should().OnlyContain(prompt => !prompt.Prompt.RequiresAnswer);
        prompts.Select(prompt => prompt.Prompt.Kind)
            .Should().Equal(PromptKind.Show, PromptKind.OpenUrl);
        var answer = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompts[0].Prompt.PromptId, Text: "ignored"));
        (await answer.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.PromptNotFound);

        release.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value.Should().Be(
            $"{prompts[0].Prompt.PromptId}|{prompts[1].Prompt.PromptId}");
    }

    [Fact]
    public async Task Terminal_retention_evicts_the_oldest_finished_operation()
    {
        var runtime = NewRuntime();
        var coordinator = new OperationCoordinator(runtime.State, retention: 2);
        var handles = new List<OperationHandle<int>>();
        foreach (var id in new[] { "op-retain-1", "op-retain-2", "op-retain-3" })
        {
            var handle = await coordinator.StartAsync(
                id,
                id,
                id,
                "test",
                (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
            await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            handles.Add(handle);
        }

        (await coordinator.GetOperationAsync(handles[0].OperationId)).Should().BeNull();
        (await coordinator.GetOperationAsync(handles[1].OperationId)).Should().NotBeNull();
        (await coordinator.GetOperationAsync(handles[2].OperationId)).Should().NotBeNull();
        var watch = async () =>
        {
            await foreach (var _ in coordinator.WatchOperationAsync(handles[0].OperationId, 0))
            {
            }
        };
        (await watch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    private sealed record UnserializableTestResult(string Value);

    [Fact]
    public async Task Unregistered_terminal_result_is_rejected_before_work_starts()
    {
        var runtime = NewRuntime();
        var workRan = false;
        var start = () => runtime.Operations.StartAsync<UnserializableTestResult>(
            "op-unserializable",
            "op-unserializable",
            "Unserializable",
            "test",
            (context, ct) =>
            {
                workRan = true;
                return Task.FromResult(
                    OperationRunResult<UnserializableTestResult>.Success(
                        new UnserializableTestResult("value")));
            });
        var error = (await start.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        error.Details!["resultType"].Should().Be(nameof(UnserializableTestResult));
        workRan.Should().BeFalse();
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
        (await runtime.Api.GetOperationAsync("op-unserializable")).Should().BeNull();
    }

    [Fact]
    public async Task Progress_events_and_summary_stage_redact_secret_fields()
    {
        var runtime = NewRuntime();
        var handle = await runtime.Operations.StartAsync(
            "op-progress",
            "op-progress",
            "Progress",
            "test",
            (context, ct) =>
            {
                context.ReportProgress(new OperationProgress(
                    "op-progress",
                    OperationStatus.Running,
                    "stage token: stage-key-secret",
                    "Stage password=stage-secret",
                    0.5,
                    1,
                    2,
                    0,
                    0,
                    CurrentItem: "item token: item-secret",
                    Summary: "summary password=\"summary secret\""));
                return Task.FromResult(OperationRunResult<int>.Success(1));
            });
        await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var progress = ApiFixtures.CollectSync(
                runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationProgressEvent>()
            .Single();
        var json = JsonSerializer.Serialize(
            progress, ApplicationApiJsonContext.Default.OperationProgressEvent);
        json.Should().NotContain("stage-key-secret")
            .And.NotContain("stage-secret")
            .And.NotContain("item-secret")
            .And.NotContain("summary secret");
        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary!.Stage.Should().NotContain("stage-secret");
    }

    [Fact]
    public async Task State_hub_concurrent_overflow_stays_bounded_and_monotonic()
    {
        const int producerCount = 4;
        const int perProducer = 100;
        var totalProduced = producerCount * perProducer;
        var hub = new StateHub(
            "gen-1", "digest-1", "permissive", "4", subscriberLimit: 4);
        var initial = hub.Snapshot();
        hub.PublishDomain("content", instanceId: "seed");
        var totalRevision = hub.Snapshot().Revision + totalProduced;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var consumerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var halfPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var published = 0;

        var consumer = Task.Run(async () =>
        {
            var seen = new List<StateEvent>();
            await using var enumerator = hub
                .WatchAsync(
                    new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                    null,
                    cts.Token)
                .GetAsyncEnumerator(cts.Token);
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            seen.Add(enumerator.Current);
            consumerReady.SetResult();
            await halfPublished.Task.WaitAsync(cts.Token);
            while (await enumerator.MoveNextAsync())
            {
                seen.Add(enumerator.Current);
                if (enumerator.Current.Revision >= totalRevision)
                    break;
            }
            return seen;
        });

        await consumerReady.Task.WaitAsync(cts.Token);
        var producers = Enumerable.Range(0, producerCount)
            .Select(producer => Task.Run(() =>
            {
                for (var index = 0; index < perProducer; index++)
                {
                    hub.PublishDomain("content", instanceId: $"p{producer}-{index}");
                    if (Interlocked.Increment(ref published) == totalProduced / 2)
                        halfPublished.TrySetResult();
                }
            }))
            .ToArray();
        await Task.WhenAll(producers).WaitAsync(TimeSpan.FromSeconds(10));
        var seen = await consumer.WaitAsync(TimeSpan.FromSeconds(10));

        var revisions = seen.Select(item => item.Revision).ToArray();
        revisions.Should().BeInAscendingOrder();
        revisions.Should().OnlyHaveUniqueItems();
        revisions[^1].Should().Be(totalRevision);
        seen.OfType<ResyncRequiredEvent>().Should().Contain(resync =>
            resync.Reason == "stream.overflow" && resync.CatalogGeneration == "gen-1");
    }
}
