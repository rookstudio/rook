using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.State;

public sealed class StateCoordinatorTests
{
    private static ApplicationStateCoordinatorOptions FastOptions(int maxAttempts = 3) => new()
    {
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = maxAttempts,
    };

    [Fact]
    public async Task Start_resolves_cursor_from_status_and_processes_domain_catalog_and_resync()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: "epoch-a", generation: "gen-a", revision: 7)),
        };
        var observedCursor = new TaskCompletionSource<StateCursor>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.WatchState = (cursor, _, ct) =>
        {
            observedCursor.TrySetResult(cursor);
            return feed.Watch(ct);
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api, control, FastOptions(), filter: null);
        var stamps = System.Threading.Channels.Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        var domainEvents = System.Threading.Channels.Channel.CreateUnbounded<DomainChangedEvent>();
        coordinator.DomainInvalidated += evt => domainEvents.Writer.TryWrite(evt);
        var catalogEvents = System.Threading.Channels.Channel.CreateUnbounded<CatalogChangedEvent>();
        coordinator.CatalogChanged += evt => catalogEvents.Writer.TryWrite(evt);
        var resyncEvents = System.Threading.Channels.Channel.CreateUnbounded<ResyncRequiredEvent>();
        coordinator.ResyncRequired += evt => resyncEvents.Writer.TryWrite(evt);

        await coordinator.StartAsync();
        coordinator.Status.Should().Be(StateWatchStatus.Connecting);
        var cursor = await observedCursor.Task.TimeoutAsync();
        cursor.Should().Be(new StateCursor(7, "gen-a", "epoch-a"));
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-a", 7, "epoch-a"));

        feed.Emit(Stamps.Domain(8, "targets", epoch: "epoch-a", gameId: "eco:test"));
        var stamp1 = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        stamp1.Should().Be(new StateStamp("gen-a", 8, "epoch-a"));
        coordinator.Status.Should().Be(StateWatchStatus.Connected);
        var domain = await domainEvents.Reader.ReadAsync().AsTask().TimeoutAsync();
        domain.Domain.Should().Be("targets");
        domain.GameId.Should().Be("eco:test");
        coordinator.ResetVersion.Should().Be(0);

        feed.Emit(Stamps.Catalog(9, "gen-b", epoch: "epoch-a"));
        var stamp2 = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        stamp2.Should().Be(new StateStamp("gen-b", 9, "epoch-a"));
        (await catalogEvents.Reader.ReadAsync().AsTask().TimeoutAsync())
            .CatalogGeneration.Should().Be("gen-b");
        coordinator.ResetVersion.Should().Be(1);
        control.AcknowledgeCalls.Should().Be(0);
        control.RequiresResync = true;

        feed.Emit(Stamps.Resync(
            10, StateResyncReasons.ExternalWrite, generation: "gen-b", epoch: "epoch-a"));
        var stamp3 = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        stamp3.Should().Be(new StateStamp("gen-b", 10, "epoch-a"));
        (await resyncEvents.Reader.ReadAsync().AsTask().TimeoutAsync())
            .Reason.Should().Be(StateResyncReasons.ExternalWrite);
        coordinator.ResetVersion.Should().Be(2);
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1
            && !control.RequiresResync
            && !coordinator.ResyncAcknowledgementPending);
        control.AcknowledgedCursors.Should().Equal(new StateCursor(10, "gen-b", "epoch-a"));
        coordinator.Cursor.Should().Be(new StateCursor(10, "gen-b", "epoch-a"));
        coordinator.ResyncAcknowledgementError.Should().BeNull();
    }

    [Fact]
    public async Task Dropped_stream_resubscribes_from_last_cursor_with_bounded_backoff()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var calls = 0;
        var secondStart = new TaskCompletionSource<StateCursor>(TaskCreationOptions.RunContinuationsAsynchronously);
        api.WatchState = (cursor, _, ct) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
                return StateFeed.Failing(
                    new ApiError(DaemonErrorCodes.ConnectionClosed, "dropped"),
                    ct);
            secondStart.TrySetResult(cursor);
            return feed.Watch(ct);
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(maxAttempts: 3),
            initialCursor: new StateCursor(4, "gen-1", "epoch-1"));
        var statuses = System.Threading.Channels.Channel.CreateUnbounded<StateWatchStatus>();
        coordinator.StatusChanged += status => statuses.Writer.TryWrite(status);
        var stamps = System.Threading.Channels.Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);

        await coordinator.StartAsync();
        var cursorOnRetry = await secondStart.Task.TimeoutAsync();
        cursorOnRetry.Should().Be(new StateCursor(4, "gen-1", "epoch-1"));
        calls.Should().BeGreaterThanOrEqualTo(2);

        feed.Emit(Stamps.Domain(5, "games"));
        var stamp = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        stamp.Should().Be(new StateStamp("gen-1", 5, "epoch-1"));
        coordinator.Status.Should().Be(StateWatchStatus.Connected);

        var seen = new List<StateWatchStatus>();
        while (statuses.Reader.TryRead(out var status))
            seen.Add(status);
        seen.Should().Contain(StateWatchStatus.Connecting);
        seen.Should().Contain(StateWatchStatus.Reconnecting);
        seen.Last().Should().Be(StateWatchStatus.Connected);
    }

    [Fact]
    public async Task Failed_stream_never_reports_connected()
    {
        var api = new ScriptedApplicationApi
        {
            WatchState = (_, _, ct) => StateFeed.Failing(
                new ApiError(DaemonErrorCodes.ConnectionClosed, "never opens"),
                ct),
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(maxAttempts: 1),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var statuses = new List<StateWatchStatus>();
        coordinator.StatusChanged += status =>
        {
            lock (statuses)
                statuses.Add(status);
        };
        var faulted = new TaskCompletionSource<ApiError>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Faulted += error => faulted.TrySetResult(error);

        await coordinator.StartAsync();
        await faulted.Task.TimeoutAsync();
        coordinator.Status.Should().Be(StateWatchStatus.Faulted);
        await AsyncWait.UntilAsync(
            () =>
            {
                lock (statuses)
                    return statuses.Contains(StateWatchStatus.Faulted);
            },
            because: "the faulted status notification should complete the sequence");
        lock (statuses)
        {
            statuses.Should().Contain(StateWatchStatus.Connecting);
            statuses.Should().Contain(StateWatchStatus.Reconnecting);
            statuses.Should().NotContain(StateWatchStatus.Connected);
        }
    }

    [Fact]
    public async Task Stop_during_start_serializes_and_stops_the_started_watch()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var statusStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStatus = new TaskCompletionSource<DaemonClientStatus>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var control = new FakeDaemonControl
        {
            GetStatus = async _ =>
            {
                statusStarted.TrySetResult();
                return await releaseStatus.Task.ConfigureAwait(false);
            },
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            options: FastOptions(),
            initialCursor: null);

        var start = coordinator.StartAsync();
        await statusStarted.Task.TimeoutAsync();
        var stop = coordinator.StopAsync();
        stop.IsCompleted.Should().BeFalse(
            "Stop must wait behind Start while the initial cursor is being resolved");

        releaseStatus.SetResult(TestStatus.Running(
            epoch: "epoch-a", generation: "gen-a", revision: 1));
        await start.TimeoutAsync();
        await stop.TimeoutAsync();
        coordinator.Status.Should().Be(StateWatchStatus.Stopped);
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-a", 1, "epoch-a"));
    }

    [Fact]
    public async Task Watch_faults_after_bounded_attempts_and_exposes_typed_error()
    {
        var api = new ScriptedApplicationApi
        {
            WatchState = (_, _, ct) => StateFeed.Failing(
                new ApiError(DaemonErrorCodes.ConnectionClosed, "never returns"),
                ct),
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(maxAttempts: 0),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var faulted = new TaskCompletionSource<ApiError>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Faulted += error => faulted.TrySetResult(error);

        await coordinator.StartAsync();
        var error = await faulted.Task.TimeoutAsync();
        error.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        coordinator.Status.Should().Be(StateWatchStatus.Faulted);
        coordinator.LastFault.Should().BeEquivalentTo(error);
    }

    [Fact]
    public async Task Start_refuses_unavailable_or_incompatible_daemon_instead_of_inventing_cursor()
    {
        var api = new ScriptedApplicationApi();
        var unavailable = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(new DaemonClientStatus(false, null, false, "/tmp/absent")),
        };
        await using (var coordinator = new ApplicationStateCoordinator(api, unavailable, options: FastOptions()))
        {
            var failure = await FluentActions.Awaiting(() => coordinator.StartAsync())
                .Should().ThrowAsync<ApiException>();
            failure.Which.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
            coordinator.CurrentStamp.Should().BeNull();
            coordinator.Status.Should().Be(StateWatchStatus.Stopped);
        }

        var incompatible = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(new DaemonClientStatus(
                true, 7, true, "/tmp/sock", Snapshot: null, IncompatibleReason: DaemonErrorCodes.ProtocolMismatch)),
        };
        await using (var coordinator = new ApplicationStateCoordinator(
            api, incompatible, options: FastOptions()))
        {
            var failure = await FluentActions.Awaiting(() => coordinator.StartAsync())
                .Should().ThrowAsync<ApiException>();
            failure.Which.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        }
    }

    [Fact]
    public async Task Dispose_stops_watch_without_touching_daemon()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var control = new FakeDaemonControl();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            options: FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await coordinator.StartAsync();
        await coordinator.DisposeAsync();
        coordinator.Status.Should().Be(StateWatchStatus.Stopped);
        control.StartCalls.Should().Be(0);
        control.EnsureCalls.Should().Be(0);
    }
}
