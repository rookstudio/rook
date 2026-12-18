using System.Threading.Channels;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Session;

public sealed class DaemonSessionContinuityTests
{
    private static ApplicationStateCoordinatorOptions FastOptions() => new()
    {
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
    };

    [Fact]
    public async Task Status_epoch_change_resets_state_cache_and_acknowledges_new_cursor()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var watchCalls = 0;
        api.WatchState = (_, _, ct) =>
        {
            Interlocked.Increment(ref watchCalls);
            return feed.Watch(ct);
        };
        var epoch = "epoch-1";
        var generation = "gen-1";
        var revision = 0L;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: epoch,
                generation: generation,
                revision: revision)),
        };
        await using var state = new ApplicationStateCoordinator(api, control, FastOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);
        using var cache = new QueryCache(state);
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            [],
            AllDomains: true);
        var resyncs = Channel.CreateUnbounded<ResyncRequiredEvent>();
        state.ResyncRequired += evt => resyncs.Writer.TryWrite(evt);

        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() => watchCalls == 1);
        state.CurrentStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        (await cache.GetOrLoadAsync(descriptor, _ => Task.FromResult("epoch-1-value")))
            .Should().Be("epoch-1-value");
        cache.Count.Should().Be(1);

        epoch = "epoch-2";
        generation = "gen-2";
        revision = 0;
        control.RequiresResync = true;
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);

        await AsyncWait.UntilAsync(() =>
            state.CurrentStamp == new StateStamp("gen-2", 0, "epoch-2")
            && state.ResetVersion >= 1
            && cache.Count == 0
            && control.AcknowledgeCalls == 1
            && !control.RequiresResync
            && !state.ResyncAcknowledgementPending);
        var epochResync = await resyncs.Reader.ReadAsync().AsTask().TimeoutAsync();
        epochResync.Reason.Should().Be(StateResyncReasons.EpochChanged);
        epochResync.CatalogGeneration.Should().Be("gen-2");
        epochResync.DaemonEpoch.Should().Be("epoch-2");
        control.AcknowledgedCursors.Should().Equal(new StateCursor(0, "gen-2", "epoch-2"));
        await AsyncWait.UntilAsync(() => watchCalls >= 2);
        feed.Emit(Stamps.Domain(1, "content", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(() => state.Status == StateWatchStatus.Connected);
        state.CurrentStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-2"));

        // A late status response from the retired epoch cannot roll back state or re-acknowledge.
        epoch = "epoch-1";
        generation = "gen-1";
        revision = 9;
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        state.CurrentStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-2"));
        state.ResetVersion.Should().Be(1);
        control.AcknowledgeCalls.Should().Be(1);
    }

    [Fact]
    public async Task Acknowledgement_runs_off_lock_so_state_events_keep_flowing()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var stamps = Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        StateStamp? observedStamp = null;
        var observedPending = false;
        control.Acknowledge = async (cursor, _) =>
        {
            observedStamp = coordinator.CurrentStamp;
            observedPending = coordinator.ResyncAcknowledgementPending;
            feed.Emit(Stamps.Domain(2, "content", epoch: "epoch-2"));
            while (true)
            {
                var stamp = await stamps.Reader.ReadAsync().AsTask().ConfigureAwait(false);
                if (stamp.Revision == 2)
                    break;
            }
            return new AcknowledgeResyncReply(cursor);
        };

        await coordinator.StartAsync();
        control.RequiresResync = true;
        feed.Emit(new ResyncRequiredEvent(1, DateTimeOffset.UnixEpoch, StateResyncReasons.EpochChanged)
        {
            CatalogGeneration = "gen-1",
            DaemonEpoch = "epoch-2",
        });

        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1
            && !control.RequiresResync
            && !coordinator.ResyncAcknowledgementPending);
        observedStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-2"));
        observedPending.Should().BeTrue();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-1", 2, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);
        control.AcknowledgedCursors.Should().Equal(new StateCursor(1, "gen-1", "epoch-2"));
    }

    [Fact]
    public async Task Late_retired_epoch_status_is_rejected_without_status_or_watch_churn()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var watchCalls = 0;
        api.WatchState = (_, _, ct) =>
        {
            Interlocked.Increment(ref watchCalls);
            return feed.Watch(ct);
        };
        var epoch = "epoch-1";
        var generation = "gen-1";
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: epoch,
                generation: generation,
                revision: 0)),
        };
        await using var state = new ApplicationStateCoordinator(api, control, FastOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() => watchCalls == 1);

        epoch = "epoch-2";
        generation = "gen-2";
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() =>
            watchCalls >= 2
            && state.CurrentStamp == new StateStamp("gen-2", 0, "epoch-2"));

        var watchCallsBefore = watchCalls;
        var statusBefore = session.Status;
        var observedAtBefore = session.ObservedAt;
        var stampBefore = state.CurrentStamp;
        var resetBefore = state.ResetVersion;
        var changed = 0;
        var stateChanged = 0;
        session.Changed += () => changed++;
        session.StateChanged += _ => stateChanged++;

        // The daemon status lags from the retired epoch with an inflated revision.
        epoch = "epoch-1";
        generation = "gen-1";
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);

        changed.Should().Be(0);
        stateChanged.Should().Be(0);
        watchCalls.Should().Be(watchCallsBefore, "a stale status must not restart the watch");
        session.Status.Should().BeSameAs(statusBefore);
        session.ObservedAt.Should().Be(observedAtBefore);
        state.CurrentStamp.Should().Be(stampBefore);
        state.ResetVersion.Should().Be(resetBefore);
    }

    [Fact]
    public async Task Rejected_stale_status_preserves_stopped_and_unavailable_without_connecting_churn()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: "epoch-1",
                generation: "gen-1",
                revision: 9)),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        state.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-2"),
            "digest-2",
            "permissive",
            "4");
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var transitions = new List<DaemonConnectionState>();
        var changed = 0;
        session.StateChanged += transition => transitions.Add(transition);
        session.Changed += () => changed++;

        var stoppedProbe = await session.ProbeAsync();

        stoppedProbe.Should().Be(DaemonConnectionState.Stopped);
        session.State.Should().Be(DaemonConnectionState.Stopped);
        session.Error.Should().BeNull();
        session.Status.Should().BeNull();
        session.ObservedAt.Should().Be(default(DateTimeOffset));
        transitions.Should().BeEmpty("a rejected stale status emits no Connecting transition");
        changed.Should().Be(0);

        var connectSession = new DaemonSessionCoordinator(
            api,
            control,
            state: state,
            options: new DaemonSessionOptions { AutoStart = true });
        var connectTransitions = new List<DaemonConnectionState>();
        connectSession.StateChanged += transition => connectTransitions.Add(transition);
        var connectResult = await connectSession.ConnectAsync();
        connectResult.Should().Be(DaemonConnectionState.Stopped);
        connectSession.State.Should().Be(DaemonConnectionState.Stopped);
        connectTransitions.Should().BeEmpty();
        control.EnsureCalls.Should().Be(0);

        control.GetStatus = _ => Task.FromResult(
            new DaemonClientStatus(false, null, false, "/tmp/absent.sock"));
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Unavailable);
        var unavailableError = session.Error;
        var unavailableStatus = session.Status;
        var observedAt = session.ObservedAt;
        unavailableError.Should().NotBeNull();
        unavailableStatus.Should().NotBeNull();
        transitions.Clear();
        var changedBefore = changed;

        control.GetStatus = _ => Task.FromResult(TestStatus.Running(
            epoch: "epoch-1",
            generation: "gen-1",
            revision: 9));
        var unavailableProbe = await session.ProbeAsync();

        unavailableProbe.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error.Should().BeSameAs(unavailableError);
        session.Status.Should().BeSameAs(unavailableStatus);
        session.ObservedAt.Should().Be(observedAt);
        transitions.Should().BeEmpty("a rejected stale status must not emit Connecting");
        changed.Should().Be(changedBefore);
    }

    [Fact]
    public async Task Run_lifecycle_rejected_stale_status_restores_pre_start_outcome_without_churn()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: "epoch-1",
                generation: "gen-1",
                revision: 9)),
            Start = _ => Task.FromResult(DaemonLifecycle.Started),
            EnsureRunning = _ => Task.FromResult(DaemonLifecycle.Started),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        state.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-2"),
            "digest-2",
            "permissive",
            "4");
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var transitions = new List<DaemonConnectionState>();
        var changed = 0;
        session.StateChanged += transition => transitions.Add(transition);
        session.Changed += () => changed++;

        var startResult = await session.StartAsync();

        startResult.Should().Be(DaemonConnectionState.Stopped);
        session.State.Should().Be(DaemonConnectionState.Stopped);
        session.Error.Should().BeNull();
        session.Status.Should().BeNull();
        session.ObservedAt.Should().Be(default(DateTimeOffset));
        transitions.Should().BeEmpty("a stale post-start status emits no Connecting churn");
        changed.Should().Be(0);
        control.StartCalls.Should().Be(1);

        control.GetStatus = _ => Task.FromResult(
            new DaemonClientStatus(false, null, false, "/tmp/absent.sock"));
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Unavailable);
        var unavailableError = session.Error;
        var unavailableStatus = session.Status;
        var observedAt = session.ObservedAt;
        unavailableError.Should().NotBeNull();
        unavailableStatus.Should().NotBeNull();
        transitions.Clear();
        var changedBefore = changed;

        control.GetStatus = _ => Task.FromResult(TestStatus.Running(
            epoch: "epoch-1",
            generation: "gen-1",
            revision: 9));
        var ensureResult = await session.EnsureRunningAsync();

        ensureResult.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error.Should().BeSameAs(unavailableError);
        session.Status.Should().BeSameAs(unavailableStatus);
        session.ObservedAt.Should().Be(observedAt);
        transitions.Should().BeEmpty();
        changed.Should().Be(changedBefore);
        control.EnsureCalls.Should().Be(1);
    }
}
