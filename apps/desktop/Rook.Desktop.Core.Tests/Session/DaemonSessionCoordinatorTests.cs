using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Session;

public sealed class DaemonSessionCoordinatorTests
{
    private static ApplicationStateCoordinatorOptions FastStateOptions() => new()
    {
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
    };

    [Fact]
    public async Task Probe_ready_map_ready_and_starts_state_watch_from_status_cursor()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var watchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.WatchState = (_, _, ct) =>
        {
            watchStarted.TrySetResult();
            return feed.Watch(ct);
        };
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: "epoch-9", generation: "gen-9", revision: 3)),
        };
        await using var state = new ApplicationStateCoordinator(
            api, control, resync: null, FastStateOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += stateChange => transitions.Add(stateChange);

        var result = await session.ProbeAsync();
        result.Should().Be(DaemonConnectionState.Ready);
        session.State.Should().Be(DaemonConnectionState.Ready);
        session.Error.Should().BeNull();
        session.Status!.Running.Should().BeTrue();
        transitions.Should().Contain(DaemonConnectionState.Connecting)
            .And.Contain(DaemonConnectionState.Ready);

        await watchStarted.Task.TimeoutAsync();
        state.Status.Should().Be(StateWatchStatus.Connecting);
        state.CurrentStamp.Should().Be(new StateStamp("gen-9", 3, "epoch-9"));
        feed.Emit(Stamps.Domain(4, "games", epoch: "epoch-9"));
        await AsyncWait.UntilAsync(() => state.Status == StateWatchStatus.Connected);
        state.CurrentStamp.Should().Be(new StateStamp("gen-9", 4, "epoch-9"));
        control.StatusCalls.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Unavailable_endpoint_reports_daemon_unavailable_instead_of_ready()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(new DaemonClientStatus(false, null, false, "/tmp/absent.sock")),
        };
        var session = new DaemonSessionCoordinator(api, control);

        var result = await session.ProbeAsync();
        result.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        session.Error.Details["endpoint"].Should().Be("/tmp/absent.sock");
        session.Status!.Running.Should().BeFalse();
        control.StartCalls.Should().Be(0);
        control.EnsureCalls.Should().Be(0);

        var connect = await new DaemonSessionCoordinator(api, control).ConnectAsync();
        connect.Should().Be(DaemonConnectionState.Unavailable);
        control.EnsureCalls.Should().Be(0);
    }

    [Fact]
    public async Task Incompatible_endpoint_maps_restart_required_without_spawning_or_stopping()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(new DaemonClientStatus(
                true,
                10,
                true,
                "/tmp/sock",
                Snapshot: null,
                IncompatibleReason: DaemonErrorCodes.ProtocolMismatch)),
        };
        var session = new DaemonSessionCoordinator(api, control);

        var result = await session.ProbeAsync();
        result.Should().Be(DaemonConnectionState.RestartRequired);
        session.Error!.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        control.StartCalls.Should().Be(0);
        control.EnsureCalls.Should().Be(0);

        var startControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Start = _ => Task.FromResult(DaemonLifecycle.RestartRequired),
        };
        var startSession = new DaemonSessionCoordinator(api, startControl);
        var startResult = await startSession.StartAsync();
        startResult.Should().Be(DaemonConnectionState.RestartRequired);
        startSession.Error!.Code.Should().Be(DaemonErrorCodes.RestartRequired);
        startControl.StartCalls.Should().Be(1);
    }

    [Fact]
    public async Task Explicit_start_maps_lifecycle_outcomes_to_explicit_states()
    {
        var api = new ScriptedApplicationApi();
        var readyControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Start = _ => Task.FromResult(DaemonLifecycle.Started),
        };
        var ready = await new DaemonSessionCoordinator(api, readyControl).StartAsync();
        ready.Should().Be(DaemonConnectionState.Ready);

        var timedOutControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Start = _ => Task.FromResult(DaemonLifecycle.StartTimedOut),
        };
        var timedOutSession = new DaemonSessionCoordinator(api, timedOutControl);
        (await timedOutSession.StartAsync()).Should().Be(DaemonConnectionState.Unavailable);
        timedOutSession.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        timedOutSession.Error.Details["reason"].Should().Be("start-timeout");

        var notRunningControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Start = _ => Task.FromResult(DaemonLifecycle.NotRunning),
        };
        var notRunningSession = new DaemonSessionCoordinator(api, notRunningControl);
        (await notRunningSession.StartAsync()).Should().Be(DaemonConnectionState.Unavailable);
        notRunningSession.Error!.Details["reason"].Should().Be("not-running");

        var throwingControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Start = _ => Task.FromException<DaemonLifecycle>(
                new InvalidOperationException("No daemon process launcher is configured.")),
        };
        var throwingSession = new DaemonSessionCoordinator(api, throwingControl);
        (await throwingSession.StartAsync()).Should().Be(DaemonConnectionState.Unavailable);
        throwingSession.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        throwingSession.Error.Details["reason"].Should().Be("No daemon process launcher is configured.");
    }

    [Fact]
    public async Task Connect_autostart_uses_ensure_running_only_when_policy_enables_it()
    {
        var api = new ScriptedApplicationApi();
        var noPolicyControl = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(new DaemonClientStatus(false, null, false, "/tmp/absent")),
            EnsureRunning = _ => Task.FromResult(DaemonLifecycle.Started),
        };
        var noPolicy = new DaemonSessionCoordinator(api, noPolicyControl);
        (await noPolicy.ConnectAsync()).Should().Be(DaemonConnectionState.Unavailable);
        noPolicyControl.EnsureCalls.Should().Be(0);

        var statusCalls = 0;
        var autoControl = new FakeDaemonControl
        {
            GetStatus = _ =>
            {
                var call = Interlocked.Increment(ref statusCalls);
                return Task.FromResult(call == 1
                    ? new DaemonClientStatus(false, null, false, "/tmp/absent")
                    : TestStatus.Running());
            },
            EnsureRunning = _ => Task.FromResult(DaemonLifecycle.Started),
        };
        var auto = new DaemonSessionCoordinator(
            api,
            autoControl,
            options: new DaemonSessionOptions { AutoStart = true });
        (await auto.ConnectAsync()).Should().Be(DaemonConnectionState.Ready);
        autoControl.EnsureCalls.Should().Be(1);
        auto.Error.Should().BeNull();
    }

    [Fact]
    public async Task Status_probe_exception_is_redacted_and_mapped_to_unavailable()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromException<DaemonClientStatus>(
                new InvalidOperationException("cannot open endpoint password=probe-secret")),
        };
        var session = new DaemonSessionCoordinator(api, control);
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Unavailable);
        session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        var detail = session.Error.Details["reason"];
        detail.Should().NotContain("probe-secret");
        detail.Should().Contain("***");
    }

    [Fact]
    public async Task State_subscription_restarts_after_daemon_epoch_change()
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
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(epoch: epoch, revision: 0)),
        };
        await using var state = new ApplicationStateCoordinator(
            api, control, resync: null, FastStateOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);

        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() => watchCalls == 1);
        state.Status.Should().Be(StateWatchStatus.Connecting);

        epoch = "epoch-2";
        (await session.ProbeAsync()).Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(
            () => watchCalls >= 2,
            because: "a new daemon epoch should restart the state-watch subscription");
        feed.Emit(Stamps.Domain(1, "games", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(() => state.Status == StateWatchStatus.Connected);
        state.CurrentStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-2"));
    }
}
