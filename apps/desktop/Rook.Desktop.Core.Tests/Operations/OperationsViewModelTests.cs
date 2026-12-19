using FluentAssertions;
using Re.Application;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Operations;

public sealed class OperationsViewModelTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private static OperationSummary Summary(
        string id,
        OperationStatus status = OperationStatus.Running,
        long lastSequence = 0,
        string? idempotencyKey = null) =>
        new(
            id,
            "Operation " + id,
            "probe.operation",
            status,
            0d,
            null,
            At,
            status is OperationStatus.Succeeded
                or OperationStatus.Failed
                or OperationStatus.Canceled
                or OperationStatus.RecoveryRequired
                ? At
                : null,
            lastSequence,
            IdempotencyKey: idempotencyKey);

    [Fact]
    public async Task Ensure_loads_first_page_pages_more_and_attaches_sessions_in_order()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var requests = new List<PageRequest>();
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                requests.Add(query.Page!);
                return Task.FromResult(query.Page!.Cursor is null
                    ? new Page<OperationSummary>(
                        [Summary("op-1"), Summary("op-2", OperationStatus.Succeeded)],
                        "cursor-2",
                        stamp.CatalogGeneration,
                        stamp.Revision,
                        stamp.DaemonEpoch)
                    : new Page<OperationSummary>(
                        [Summary("op-3")],
                        null,
                        stamp.CatalogGeneration,
                        stamp.Revision,
                        stamp.DaemonEpoch));
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
            CancelOperation = (_, _) => throw new InvalidOperationException("Cancel must stay explicit."),
        };
        await using var board = new OperationBoard(api);
        using var vm = new OperationsViewModel(api, board);
        var changed = 0;
        vm.Changed += () => changed++;

        vm.HasLoaded.Should().BeFalse();
        vm.HasMore.Should().BeFalse();
        vm.IsEmpty.Should().BeFalse();

        await vm.EnsureLoadedAsync();

        vm.HasLoaded.Should().BeTrue();
        vm.IsLoading.Should().BeFalse();
        vm.IsRefreshing.Should().BeFalse();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-1", "op-2");
        vm.HasMore.Should().BeTrue();
        vm.NextCursor.Should().Be("cursor-2");
        vm.Stamp.Should().Be(stamp);
        vm.Error.Should().BeNull();
        vm.IsEmpty.Should().BeFalse();
        changed.Should().BeGreaterThan(0);
        requests.Should().ContainSingle();
        requests[0].Cursor.Should().BeNull();
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-1").Should().NotBeNull();
        board.GetSession("op-2").Should().NotBeNull();
        vm.Sessions.Should().HaveCount(2);

        await vm.LoadMoreAsync();

        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-1", "op-2", "op-3");
        vm.HasMore.Should().BeFalse();
        vm.NextCursor.Should().BeNull();
        requests.Should().HaveCount(2);
        requests[1].Cursor.Should().Be("cursor-2");
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-3").Should().NotBeNull();
    }

    [Fact]
    public async Task Load_more_stale_cursor_reloads_first_page_without_presenting_an_error()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var requests = new List<PageRequest>();
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                requests.Add(query.Page!);
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult(new Page<OperationSummary>(
                        [Summary("op-old")],
                        "stale-cursor",
                        stamp.CatalogGeneration,
                        stamp.Revision,
                        stamp.DaemonEpoch));
                }
                if (calls == 2)
                    throw new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "cursor expired"));
                var newer = stamp with { Revision = 7 };
                return Task.FromResult(new Page<OperationSummary>(
                    [Summary("op-fresh")],
                    null,
                    newer.CatalogGeneration,
                    newer.Revision,
                    newer.DaemonEpoch));
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
        };
        await using var board = new OperationBoard(api);
        using var vm = new OperationsViewModel(api, board);
        await vm.EnsureLoadedAsync();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-old");

        await vm.LoadMoreAsync();

        vm.Error.Should().BeNull();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-fresh");
        vm.HasMore.Should().BeFalse();
        vm.Stamp.Should().Be(new StateStamp("gen-1", 7, "epoch-1"));
        requests.Should().HaveCount(3);
        requests[0].Cursor.Should().BeNull();
        requests[1].Cursor.Should().Be("stale-cursor");
        requests[2].Cursor.Should().BeNull();
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-fresh").Should().NotBeNull();
    }

    [Fact]
    public async Task Live_board_prompts_and_terminal_events_are_relayed_and_cancel_stays_explicit()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationPromptEvent(
            "op-live",
            1,
            At,
            new OperationPrompt("op-live:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        var cancelCalls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (_, _) => Task.FromResult(new Page<OperationSummary>(
                [Summary("op-live")],
                null,
                "gen-1",
                0,
                "epoch-1")),
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            CancelOperation = (_, _) =>
            {
                Interlocked.Increment(ref cancelCalls);
                throw new InvalidOperationException("No implicit cancel expected.");
            },
        };
        await using var board = new OperationBoard(api);
        using var vm = new OperationsViewModel(api, board);
        var prompts = new List<PendingPrompt>();
        var terminals = new List<OperationSession>();
        var sessionChanges = 0;
        vm.PromptAvailable += (_, prompt) => prompts.Add(prompt);
        vm.Terminal += session => terminals.Add(session);
        vm.SessionChanged += _ => sessionChanges++;

        await vm.EnsureLoadedAsync();
        await vm.LastAttach.TimeoutAsync();
        await AsyncWait.UntilAsync(() => vm.PromptQueue.Count == 1);
        vm.PromptQueue.Current!.Prompt.PromptId.Should().Be("op-live:p1");
        prompts.Should().Contain(prompt => prompt.Prompt.PromptId == "op-live:p1");
        sessionChanges.Should().BeGreaterThan(0);
        cancelCalls.Should().Be(0);

        feed.Emit(new OperationFinishedEvent(
            "op-live", 2, At, OperationStatus.Succeeded, "done", null, null, []));
        var session = vm.Sessions.Should().ContainSingle().Which;
        var terminalState = await session.WaitForTerminalAsync().TimeoutAsync();
        await AsyncWait.UntilAsync(() => terminals.Count == 1);
        terminals[0].OperationId.Should().Be("op-live");
        terminalState.Finished.Should().BeTrue();
        terminals[0].Finished.Should().BeTrue();
        session.OperationId.Should().Be("op-live");
        cancelCalls.Should().Be(0, "terminal completion is not a cancellation");
    }

    [Fact]
    public async Task Explicit_cancel_forwards_to_board_and_refresh_dispose_never_cancel_work()
    {
        var feed = new OperationFeed();
        var cancelCalls = 0;
        string? canceledId = null;
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (_, _) => Task.FromResult(new Page<OperationSummary>(
                [Summary("op-cancel")],
                null,
                "gen-1",
                0,
                "epoch-1")),
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            CancelOperation = (id, _) =>
            {
                Interlocked.Increment(ref cancelCalls);
                canceledId = id;
                return Task.FromResult(new CancelResult(true));
            },
        };
        await using var board = new OperationBoard(api);
        var vm = new OperationsViewModel(api, board);
        await vm.EnsureLoadedAsync();
        await vm.LastAttach.TimeoutAsync();

        await vm.RefreshAsync();
        cancelCalls.Should().Be(0, "refreshing the query list never cancels host operations");

        var result = await vm.CancelAsync("op-cancel");
        result.Accepted.Should().BeTrue();
        cancelCalls.Should().Be(1);
        canceledId.Should().Be("op-cancel");

        vm.Dispose();
        cancelCalls.Should().Be(1);
        Func<Task> refreshAfterDispose = () => vm.RefreshAsync();
        await refreshAfterDispose.Should().ThrowAsync<ObjectDisposedException>();
        board.GetSession("op-cancel").Should().NotBeNull(
            "disposing the list surface must leave board sessions and host work untouched");
    }

    [Fact]
    public async Task Refresh_replaces_committed_page_while_ensure_does_not_start_a_duplicate()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryOperations = async (query, ct) =>
            {
                var call = Interlocked.Increment(ref calls);
                ct.ThrowIfCancellationRequested();
                if (call == 1)
                {
                    return new Page<OperationSummary>(
                        [Summary("op-first")],
                        null,
                        stamp.CatalogGeneration,
                        stamp.Revision,
                        stamp.DaemonEpoch);
                }
                refreshStarted.TrySetResult();
                await refreshGate.Task.WaitAsync(ct);
                return new Page<OperationSummary>(
                    [Summary("op-refreshed")],
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision + 1,
                    stamp.DaemonEpoch);
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
        };
        await using var board = new OperationBoard(api);
        using var vm = new OperationsViewModel(api, board);
        await vm.EnsureLoadedAsync();
        await vm.LastAttach.TimeoutAsync();

        var refresh = vm.RefreshAsync();
        await refreshStarted.Task.TimeoutAsync();
        vm.IsRefreshing.Should().BeTrue();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-first");
        vm.Error.Should().BeNull();

        await vm.EnsureLoadedAsync();
        calls.Should().Be(2, "an already committed page must not trigger a duplicate first load");

        refreshGate.TrySetResult();
        await refresh.TimeoutAsync();
        vm.IsRefreshing.Should().BeFalse();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-refreshed");
        vm.Stamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-refreshed").Should().NotBeNull();
    }

    [Fact]
    public async Task Catalog_and_epoch_resets_refresh_an_already_requested_list_without_cancelling_operations()
    {
        var phase = 0;
        var calls = 0;
        var cancelCalls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref calls);
                var current = phase switch
                {
                    0 => new StateStamp("gen-1", 0, "epoch-1"),
                    1 => new StateStamp("gen-2", 1, "epoch-1"),
                    _ => new StateStamp("gen-2", 2, "epoch-2"),
                };
                var id = phase switch
                {
                    0 => "op-gen1",
                    1 => "op-gen2",
                    _ => "op-epoch2",
                };
                return Task.FromResult(new Page<OperationSummary>(
                    [Summary(id)],
                    null,
                    current.CatalogGeneration,
                    current.Revision,
                    current.DaemonEpoch));
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
            CancelOperation = (_, _) =>
            {
                Interlocked.Increment(ref cancelCalls);
                return Task.FromResult(new CancelResult(true));
            },
        };
        await using var rig = await StateRig.CreateAsync(api);
        await using var board = new OperationBoard(api);
        using var vm = new OperationsViewModel(api, board, rig.State);
        await vm.EnsureLoadedAsync();
        await vm.LastAttach.TimeoutAsync();
        vm.Operations.Select(operation => operation.OperationId).Should().Equal("op-gen1");
        calls.Should().Be(1);

        phase = 1;
        rig.Feed.Emit(Stamps.Catalog(1, "gen-2", "epoch-1"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.Stamp == new StateStamp("gen-2", 1, "epoch-1")
            && vm.Operations.Select(operation => operation.OperationId).SequenceEqual(["op-gen2"]));
        calls.Should().Be(2);
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-gen2").Should().NotBeNull();

        phase = 2;
        rig.Feed.Emit(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await rig.Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            vm.Stamp == new StateStamp("gen-2", 2, "epoch-2")
            && vm.Operations.Select(operation => operation.OperationId).SequenceEqual(["op-epoch2"]));
        calls.Should().Be(3);
        await vm.LastAttach.TimeoutAsync();
        board.GetSession("op-epoch2").Should().NotBeNull();
        cancelCalls.Should().Be(0);
        vm.Error.Should().BeNull();
    }

    [Fact]
    public async Task Retained_terminal_page_larger_than_live_limit_attaches_all_sessions_without_watchers()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var watchStarts = 0;
        var cancelCalls = 0;
        var statuses = new[]
        {
            OperationStatus.Succeeded,
            OperationStatus.Failed,
            OperationStatus.Canceled,
            OperationStatus.RecoveryRequired,
        };
        var summaries = Enumerable.Range(0, 10)
            .Select(index => Summary(
                $"op-retained-{index}",
                statuses[index % statuses.Length],
                lastSequence: index + 1))
            .ToArray();
        var api = new ScriptedApplicationApi
        {
            QueryOperations = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                query.Page!.Limit.Should().Be(50);
                return Task.FromResult(new Page<OperationSummary>(
                    summaries,
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision,
                    stamp.DaemonEpoch));
            },
            WatchOperation = (_, _, _) =>
            {
                Interlocked.Increment(ref watchStarts);
                return NoOperationEvents();
            },
            CancelOperation = (_, _) =>
            {
                Interlocked.Increment(ref cancelCalls);
                return Task.FromResult(new CancelResult(true));
            },
        };
        await using var board = new OperationBoard(
            api,
            new OperationBoardOptions
            {
                MaxLiveSessions = 2,
                MaxRetainedSessions = 32,
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
                OutcomeReadTimeout = TimeSpan.FromSeconds(2),
            });
        using var vm = new OperationsViewModel(api, board);

        await vm.EnsureLoadedAsync();
        await vm.LastAttach.TimeoutAsync();

        vm.Error.Should().BeNull();
        vm.AttachError.Should().BeNull();
        vm.Operations.Should().HaveCount(10);
        vm.Sessions.Should().HaveCount(10);
        vm.ActiveSessions.Should().BeEmpty();
        vm.LiveCount.Should().Be(0);
        watchStarts.Should().Be(0, "terminal retained summaries must not consume live watcher slots");
        cancelCalls.Should().Be(0);
        foreach (var summary in summaries)
        {
            var session = board.GetSession(summary.OperationId);
            session.Should().NotBeNull(summary.OperationId);
            session!.IsLive.Should().BeFalse();
            session.IsFaulted.Should().BeFalse();
            session.Finished.Should().BeTrue();
            session.Status.Should().Be(summary.Status);
            session.State.LastSequence.Should().Be(summary.LastSequence);
        }
    }

    private static async IAsyncEnumerable<OperationEvent> NoOperationEvents()
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }
}
