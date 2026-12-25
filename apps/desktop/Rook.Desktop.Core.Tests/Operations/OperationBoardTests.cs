using FluentAssertions;
using Re.Application;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Operations;

public sealed class OperationBoardTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    private static OperationBoardOptions FastOptions(
        int maxLive = 8,
        int maxRetained = 32) => new()
    {
        MaxLiveSessions = maxLive,
        MaxRetainedSessions = maxRetained,
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
        OutcomeReadTimeout = TimeSpan.FromSeconds(2),
    };

    private static OperationSummary Summary(
        string id,
        string title = "Launch",
        string kind = "launch",
        OperationStatus status = OperationStatus.Running,
        long lastSequence = 0,
        string? gameId = null,
        string? targetId = null) =>
        new(
            id,
            title,
            kind,
            status,
            0d,
            null,
            At,
            null,
            lastSequence,
            GameId: gameId,
            TargetId: targetId);

    [Fact]
    public async Task Start_watches_events_without_eager_wait_and_reads_typed_outcome_after_terminal()
    {
        var feed = new OperationFeed();
        var waitCalls = 0;
        var outcomeReads = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id, "Launch", "launch")),
            GetOutcome = (id, _) =>
            {
                Interlocked.Increment(ref outcomeReads);
                return Task.FromResult<object?>(
                    new OperationOutcome<int>(id, OperationStatus.Succeeded, 42, null, []));
            },
        };
        await using var board = new OperationBoard(api, FastOptions());
        var handle = new OperationHandle<int>(
            "op-1",
            alreadyRunning: false,
            ct =>
            {
                Interlocked.Increment(ref waitCalls);
                throw new InvalidOperationException("WaitAsync must stay lazy.");
            },
            (after, ct) => feed.Watch("op-1", after, ct));
        string? key = null;
        var session = await board.StartAsync(new OperationRequest<int>(
            (requestKey, _) =>
            {
                key = requestKey;
                return Task.FromResult(handle);
            }));

        key.Should().StartWith("act_");
        session.OperationId.Should().Be("op-1");
        session.Title.Should().Be("Launch");
        session.Kind.Should().Be("launch");
        session.AlreadyRunning.Should().BeFalse();
        await AsyncWait.UntilAsync(
            () => feed.WatchStarts.Count >= 1,
            because: "the session watch starts asynchronously after tracking");
        feed.WatchStarts.Should().Contain(0);
        waitCalls.Should().Be(0);
        outcomeReads.Should().Be(0);

        feed.Emit(new OperationProgressEvent(
            "op-1",
            1,
            At,
            new OperationProgress("op-1", OperationStatus.Running, "s", "Stage", 0.5, 0, 1, 0, 0)));
        feed.Emit(new OperationLogEvent("op-1", 2, At, "info", "hello"));
        feed.Emit(new OperationFinishedEvent(
            "op-1", 3, At, OperationStatus.Succeeded, "done", null, null, []));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue();
        final.Status.Should().Be(OperationStatus.Succeeded);
        session.Logs.Should().ContainSingle().Which.Message.Should().Be("hello");
        session.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(42);
        waitCalls.Should().Be(0, "the board reads the typed outcome after finish, never WaitAsync");
        outcomeReads.Should().Be(1);
        board.PromptQueue.Count.Should().Be(0);
    }

    [Fact]
    public async Task Unknown_outcome_reader_failure_completes_with_outcome_unavailable_diagnostic()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            GetOutcome = (_, _) => Task.FromException<object?>(
                new ObjectDisposedException("outcome-reader")),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.StartAsync(
            new OperationRequest<int>((_, _) => Task.FromResult(new OperationHandle<int>(
                "op-outcome",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-outcome", after, ct)))));

        feed.Emit(new OperationFinishedEvent(
            "op-outcome", 1, At, OperationStatus.Succeeded, "done", null, null, []));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue();
        final.Status.Should().Be(OperationStatus.Succeeded);
        session.TypedOutcome.Should().BeNull();
        session.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == DesktopErrorCodes.OperationOutcomeUnavailable
            && diagnostic.Message.Contains("could not be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Throwing_terminal_handler_still_completes_and_reads_typed_outcome()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<int>(id, OperationStatus.Succeeded, 7, null, [])),
        };
        await using var board = new OperationBoard(api, FastOptions());
        board.Terminal += _ => throw new InvalidOperationException("terminal subscriber");
        board.SessionChanged += _ => throw new InvalidOperationException("session subscriber");
        var session = await board.StartAsync(
            new OperationRequest<int>((_, _) => Task.FromResult(new OperationHandle<int>(
                "op-handler",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-handler", after, ct)))));
        session.Changed += () => throw new InvalidOperationException("changed subscriber");

        feed.Emit(new OperationFinishedEvent(
            "op-handler", 1, At, OperationStatus.Succeeded, "done", null, null, []));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue();
        session.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(7);
    }

    [Fact]
    public async Task Throwing_fault_handler_still_completes_terminal_wait()
    {
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (_, _, ct) => OperationFeed.Failing(
                new ApiError(ApiErrorCodes.OperationNotFound, "missing"),
                ct),
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(null),
        };
        await using var board = new OperationBoard(api, FastOptions());
        board.Faulted += _ => throw new InvalidOperationException("fault subscriber");
        var session = await board.AttachExistingAsync(Summary("op-fault-handler"));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeFalse();
        session.IsFaulted.Should().BeTrue();
        session.FaultError!.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Disposing_a_live_session_cancels_terminal_wait()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-live"));
        await AsyncWait.UntilAsync(
            () => feed.WatchStarts.Count == 1,
            because: "the live session should have started its watch stream");
        var terminal = session.WaitForTerminalAsync();

        await board.DisposeAsync();

        await FluentActions.Awaiting(() => terminal)
            .Should().ThrowAsync<OperationCanceledException>();
        session.Finished.Should().BeFalse();
        session.IsFaulted.Should().BeFalse();
    }

    [Fact]
    public async Task Typed_outcome_assignment_raises_change_notifications()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<int>(id, OperationStatus.Succeeded, 11, null, [])),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.StartAsync(
            new OperationRequest<int>((_, _) => Task.FromResult(new OperationHandle<int>(
                "op-notify",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-notify", after, ct)))));
        var propertyNotifications = 0;
        var changedNotifications = 0;
        session.PropertyChanged += (_, _) =>
        {
            if (session.TypedOutcome is not null)
                Interlocked.Increment(ref propertyNotifications);
        };
        session.Changed += () =>
        {
            if (session.TypedOutcome is not null)
                Interlocked.Increment(ref changedNotifications);
        };

        feed.Emit(new OperationFinishedEvent(
            "op-notify", 1, At, OperationStatus.Succeeded, "done", null, null, []));

        await session.WaitForTerminalAsync().TimeoutAsync();
        session.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(11);
        propertyNotifications.Should().BeGreaterThan(0);
        changedNotifications.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Attach_existing_typed_overload_reads_terminal_outcome()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-attach-typed", 1, At, OperationStatus.Succeeded, "done", null, null, []));
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                Summary(id, status: OperationStatus.Succeeded, lastSequence: 1)),
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<int>(id, OperationStatus.Succeeded, 23, null, [])),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync<int>(
            Summary("op-attach-typed", status: OperationStatus.Succeeded, lastSequence: 1));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue();
        session.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(23);
    }

    [Fact]
    public async Task Attach_existing_explicit_reader_uses_delegate_for_terminal_outcome()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-attach-delegate", 1, At, OperationStatus.Succeeded, "done", null, null, []));
        var reads = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                Summary(id, status: OperationStatus.Succeeded, lastSequence: 1)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(
            Summary("op-attach-delegate", status: OperationStatus.Succeeded, lastSequence: 1),
            _ =>
            {
                Interlocked.Increment(ref reads);
                return Task.FromResult<object?>("typed-outcome");
            });

        await session.WaitForTerminalAsync().TimeoutAsync();
        reads.Should().Be(1);
        session.TypedOutcome.Should().Be("typed-outcome");
    }

    [Fact]
    public async Task Terminal_summary_with_prior_sequence_marks_history_truncated_without_live_watch()
    {
        var watchStarts = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (_, _, ct) =>
            {
                Interlocked.Increment(ref watchStarts);
                return OperationFeed.Failing(
                    new ApiError(DesktopErrorCodes.OperationWatchFaulted, "unexpected watch"),
                    ct);
            },
        };
        await using var board = new OperationBoard(api, FastOptions(maxLive: 1));

        var noHistory = await board.AttachExistingAsync(
            Summary("op-terminal-zero", status: OperationStatus.Succeeded, lastSequence: 0));
        var priorHistory = await board.AttachExistingAsync(
            Summary("op-terminal-prior", status: OperationStatus.Succeeded, lastSequence: 7));

        noHistory.Finished.Should().BeTrue();
        noHistory.HistoryTruncated.Should().BeFalse();
        noHistory.Logs.Should().BeEmpty();
        noHistory.Diagnostics.Should().NotContain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);

        priorHistory.Finished.Should().BeTrue();
        priorHistory.HistoryTruncated.Should().BeTrue(
            "no event replay occurred for a retained terminal summary with prior sequence");
        priorHistory.State.LastSequence.Should().Be(7);
        priorHistory.Logs.Should().BeEmpty();
        priorHistory.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);

        noHistory.IsLive.Should().BeFalse();
        priorHistory.IsLive.Should().BeFalse();
        board.LiveCount.Should().Be(0);
        board.ActiveSessions.Should().BeEmpty();
        watchStarts.Should().Be(0, "terminal summaries must attach without opening a live watcher");
    }

    [Fact]
    public async Task Retry_of_the_same_request_reuses_the_idempotency_key()
    {
        var feed = new OperationFeed();
        var keys = new List<string>();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var request = new OperationRequest<int>((key, _) =>
        {
            keys.Add(key);
            if (keys.Count == 1)
            {
                throw new ApiException(new ApiError(DaemonErrorCodes.Unavailable, "temporary"));
            }
            return Task.FromResult(new OperationHandle<int>(
                "op-retry",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-retry", after, ct)));
        });

        await FluentActions.Awaiting(() => board.StartAsync(request))
            .Should().ThrowAsync<ApiException>();
        board.LiveCount.Should().Be(0);

        var session = await board.StartAsync(request);
        keys.Should().HaveCount(2);
        keys[0].Should().Be(keys[1]);
        session.IdempotencyKey.Should().Be(request.IdempotencyKey);
        session.OperationId.Should().Be("op-retry");
    }

    [Fact]
    public async Task Attach_existing_replays_from_zero_restores_prompt_and_reuses_existing_session()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationProgressEvent(
            "op-2",
            1,
            At,
            new OperationProgress("op-2", OperationStatus.Running, "s", "Stage", 0.2, 0, 1, 0, 0)));
        feed.Emit(new OperationPromptEvent(
            "op-2",
            2,
            At,
            new OperationPrompt("op-2:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id, "Login", "account.login", lastSequence: 2)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(
            Summary("op-2", "Login", "account.login", lastSequence: 2));
        session.Title.Should().Be("Login");
        session.Kind.Should().Be("account.login");
        session.AlreadyRunning.Should().BeTrue();
        await AsyncWait.UntilAsync(
            () => feed.WatchStarts.Count == 1 && board.PromptQueue.Count == 1,
            because: "the watcher should replay from sequence 0 and restore pending prompts");
        feed.WatchStarts.Should().Contain(0);
        var pending = board.PromptQueue.Current!;
        pending.OperationId.Should().Be("op-2");
        pending.OperationTitle.Should().Be("Login");
        pending.Prompt.PromptId.Should().Be("op-2:p1");
        session.PendingPrompts.Should().ContainSingle()
            .Which.PromptId.Should().Be("op-2:p1");

        var same = await board.TrackAsync(new OperationHandle<int>(
            "op-2",
            alreadyRunning: true,
            _ => throw new InvalidOperationException("lazy"),
            (after, ct) => feed.Watch("op-2", after, ct)));
        same.Should().BeSameAs(session);
        feed.WatchStarts.Should().ContainSingle();
    }

    [Fact]
    public async Task Trimmed_history_marks_truncated_tails_from_summary_and_finishes()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-3",
            11,
            At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        var watchCalls = 0;
        var afters = new List<long>();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
            {
                if (Interlocked.Increment(ref watchCalls) == 1)
                {
                    return OperationFeed.Failing(
                        new ApiError(
                            ApiErrorCodes.OperationResyncRequired,
                            "history trimmed",
                            new Dictionary<string, string>
                            {
                                ["earliestSequence"] = "5",
                                ["lastSequence"] = "10",
                            }),
                        ct);
                }
                lock (afters)
                    afters.Add(after);
                return feed.Watch(id, after, ct);
            },
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                Summary(id, "Login", "account.login", OperationStatus.Running, lastSequence: 10)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(
            Summary("op-3", "Login", "account.login", lastSequence: 10));

        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Status.Should().Be(OperationStatus.Succeeded);
        final.HistoryTruncated.Should().BeTrue();
        final.Diagnostics.Should().Contain(item =>
            item.Code == DesktopErrorCodes.OperationHistoryTruncated);
        watchCalls.Should().BeGreaterThanOrEqualTo(2);
        afters.Should().Contain(10);
    }

    [Fact]
    public async Task Operation_not_found_faults_the_session_without_throwing()
    {
        var faulted = new TaskCompletionSource<OperationSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (_, _, ct) => OperationFeed.Failing(
                new ApiError(ApiErrorCodes.OperationNotFound, "missing"),
                ct),
            GetOperation = (_, _) => Task.FromResult<OperationSummary?>(null),
        };
        await using var board = new OperationBoard(api, FastOptions());
        board.Faulted += session => faulted.TrySetResult(session);
        var attached = await board.AttachExistingAsync(Summary("op-missing"));

        var final = await attached.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeFalse();
        attached.IsFaulted.Should().BeTrue();
        attached.FaultError!.Code.Should().Be(ApiErrorCodes.OperationNotFound);
        (await faulted.Task.TimeoutAsync()).Should().BeSameAs(attached);
    }

    [Fact]
    public async Task Dropped_stream_reconnects_from_last_sequence()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationFinishedEvent(
            "op-4", 1, At, OperationStatus.Succeeded, "done", null, null, []));
        var calls = 0;
        var afters = new List<long>();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    return OperationFeed.Failing(
                        new ApiError(DaemonErrorCodes.ConnectionClosed, "dropped"),
                        ct);
                }
                lock (afters)
                    afters.Add(after);
                return feed.Watch(id, after, ct);
            },
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var handle = new OperationHandle<int>(
            "op-4",
            false,
            _ => throw new InvalidOperationException("lazy"),
            (after, ct) => feed.Watch("op-4", after, ct));
        var session = await board.TrackAsync(handle);
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Status.Should().Be(OperationStatus.Succeeded);
        calls.Should().BeGreaterThanOrEqualTo(2);
        afters.Should().Contain(0);
    }

    [Fact]
    public async Task Live_session_cap_is_enforced_before_start_and_dispose_never_cancels_host_work()
    {
        var feed = new OperationFeed();
        var startCalls = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        var board = new OperationBoard(api, FastOptions(maxLive: 1));
        var first = await board.StartAsync(new OperationRequest<int>((_, _) =>
        {
            Interlocked.Increment(ref startCalls);
            return Task.FromResult(new OperationHandle<int>(
                "op-a",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-a", after, ct)));
        }));
        board.LiveCount.Should().Be(1);

        var rejected = await FluentActions.Awaiting(() => board.StartAsync(
                new OperationRequest<int>((_, _) =>
                {
                    Interlocked.Increment(ref startCalls);
                    return Task.FromResult(new OperationHandle<int>(
                        "op-b",
                        false,
                        _ => throw new InvalidOperationException("lazy"),
                        (after, ct) => feed.Watch("op-b", after, ct)));
                })))
            .Should().ThrowAsync<ApiException>();
        rejected.Which.Error.Code.Should().Be(DesktopErrorCodes.OperationTrackLimit);
        startCalls.Should().Be(1);

        await board.DisposeAsync();
        first.Finished.Should().BeFalse();
        board.LiveCount.Should().Be(0);
    }

    [Fact]
    public async Task Start_async_tracks_operation_even_when_caller_token_cancels_after_handle()
    {
        var feed = new OperationFeed();
        using var cts = new CancellationTokenSource();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult<OperationSummary?>(Summary(id));
            },
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<int>(id, OperationStatus.Succeeded, 5, null, [])),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var request = new OperationRequest<int>((_, _) =>
        {
            cts.Cancel();
            return Task.FromResult(new OperationHandle<int>(
                "op-cancel-after-handle",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-cancel-after-handle", after, ct)));
        });

        var session = await board.StartAsync(request, cts.Token);

        session.OperationId.Should().Be("op-cancel-after-handle");
        board.GetSession("op-cancel-after-handle").Should().BeSameAs(session);
        board.LiveCount.Should().Be(1);
        feed.Emit(new OperationFinishedEvent(
            "op-cancel-after-handle",
            1,
            At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Status.Should().Be(OperationStatus.Succeeded);
        session.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(5);
        board.LiveCount.Should().Be(0);
    }

    [Fact]
    public async Task Track_async_upgrades_summary_first_session_typed_outcome_reader()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<int>(id, OperationStatus.Succeeded, 77, null, [])),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var attached = await board.AttachExistingAsync(Summary("op-upgrade"));
        await AsyncWait.UntilAsync(
            () => feed.WatchStarts.Count == 1,
            because: "the summary-first session should start its watch");
        attached.TypedOutcome.Should().BeNull();

        var tracked = await board.TrackAsync(new OperationHandle<int>(
            "op-upgrade",
            alreadyRunning: true,
            _ => throw new InvalidOperationException("lazy"),
            (after, ct) => feed.Watch("op-upgrade", after, ct)));

        tracked.Should().BeSameAs(attached);
        feed.WatchStarts.Should().ContainSingle();
        feed.Emit(new OperationFinishedEvent(
            "op-upgrade",
            1,
            At,
            OperationStatus.Succeeded,
            "done",
            null,
            null,
            []));
        await attached.WaitForTerminalAsync().TimeoutAsync();
        attached.TypedOutcome.Should().BeOfType<OperationOutcome<int>>()
            .Which.Value.Should().Be(77);
        board.LiveCount.Should().Be(0);
    }

    [Fact]
    public async Task Start_exposes_game_and_target_from_real_summary()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                Summary(id, gameId: "eco:alpha", targetId: "main")),
        };
        await using var board = new OperationBoard(api, FastOptions());

        var session = await board.StartAsync(new OperationRequest<int>((_, _) =>
            Task.FromResult(new OperationHandle<int>(
                "op-scoped-start",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-scoped-start", after, ct)))));

        session.Title.Should().Be("Launch");
        session.GameId.Should().Be("eco:alpha");
        session.TargetId.Should().Be("main");
    }

    [Fact]
    public async Task Attach_exposes_summary_identity_for_same_titled_games_and_unscoped_operation()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var page = new Page<OperationSummary>(
            [
                Summary("op-alpha", gameId: "eco:alpha", targetId: "main"),
                Summary("op-beta", gameId: "eco:beta", targetId: "friends"),
                Summary("op-global"),
                Summary(
                    "op-alpha-done",
                    status: OperationStatus.Succeeded,
                    lastSequence: 3,
                    gameId: "eco:alpha",
                    targetId: "main"),
            ],
            null,
            "gen-1",
            0,
            "epoch-1");

        var sessions = await board.AttachExistingAsync(page);

        sessions.Select(session => session.Title)
            .Should().Equal("Launch", "Launch", "Launch", "Launch");
        sessions[0].GameId.Should().Be("eco:alpha");
        sessions[0].TargetId.Should().Be("main");
        sessions[1].GameId.Should().Be("eco:beta");
        sessions[1].TargetId.Should().Be("friends");
        sessions[2].GameId.Should().BeNull();
        sessions[2].TargetId.Should().BeNull();
        sessions[3].Finished.Should().BeTrue();
        sessions[3].GameId.Should().Be("eco:alpha");
        sessions[3].TargetId.Should().Be("main");
    }

    [Fact]
    public async Task Attach_existing_adopts_late_summary_metadata_without_erasing_known_identity()
    {
        var feed = new OperationFeed();
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(Summary(id)),
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.AttachExistingAsync(Summary("op-adopt"));
        session.GameId.Should().BeNull();
        session.TargetId.Should().BeNull();
        var changes = 0;
        session.Changed += () => Interlocked.Increment(ref changes);

        var adopted = await board.AttachExistingAsync(
            Summary("op-adopt", gameId: "eco:late", targetId: "main"));

        adopted.Should().BeSameAs(session);
        session.GameId.Should().Be("eco:late");
        session.TargetId.Should().Be("main");
        changes.Should().Be(1, "late identity adoption notifies existing session subscribers");

        var reiterate = await board.AttachExistingAsync(Summary("op-adopt"));

        reiterate.Should().BeSameAs(session);
        session.GameId.Should().Be("eco:late");
        session.TargetId.Should().Be("main", "a summary without identity metadata must not erase known identity");
        changes.Should().Be(1);
    }

    [Fact]
    public async Task Reconnect_adopts_game_and_target_from_refreshed_summary()
    {
        var feed = new OperationFeed();
        var summaryCalls = 0;
        var watchCalls = 0;
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) =>
            {
                if (Interlocked.Increment(ref watchCalls) == 1)
                {
                    return OperationFeed.Failing(
                        new ApiError(
                            ApiErrorCodes.OperationResyncRequired,
                            "history trimmed",
                            new Dictionary<string, string>
                            {
                                ["earliestSequence"] = "1",
                                ["lastSequence"] = "0",
                            }),
                        ct);
                }
                return feed.Watch(id, after, ct);
            },
            GetOperation = (id, _) =>
            {
                var call = Interlocked.Increment(ref summaryCalls);
                return Task.FromResult<OperationSummary?>(call == 1
                    ? Summary(id)
                    : Summary(id, gameId: "eco:reconnect", targetId: "main"));
            },
        };
        await using var board = new OperationBoard(api, FastOptions());
        var session = await board.StartAsync(new OperationRequest<int>((_, _) =>
            Task.FromResult(new OperationHandle<int>(
                "op-reconnect-identity",
                false,
                _ => throw new InvalidOperationException("lazy"),
                (after, ct) => feed.Watch("op-reconnect-identity", after, ct)))));
        session.GameId.Should().BeNull();

        await AsyncWait.UntilAsync(
            () => session.GameId == "eco:reconnect" && session.TargetId == "main",
            because: "a refreshed summary after reconnect should populate existing session identity");
        session.GameId.Should().Be("eco:reconnect");
        session.TargetId.Should().Be("main");

        feed.Emit(new OperationFinishedEvent(
            "op-reconnect-identity", 1, At, OperationStatus.Succeeded, "done", null, null, []));
        var final = await session.WaitForTerminalAsync().TimeoutAsync();
        final.Finished.Should().BeTrue();
        session.GameId.Should().Be("eco:reconnect");
        session.TargetId.Should().Be("main");
    }
}
