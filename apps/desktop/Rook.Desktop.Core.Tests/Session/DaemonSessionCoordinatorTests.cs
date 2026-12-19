using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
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
            api, control, FastStateOptions());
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
            api, control, FastStateOptions());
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
        await AsyncWait.UntilAsync(() =>
            state.Status == StateWatchStatus.Connected
            && state.CurrentStamp == new StateStamp("gen-1", 1, "epoch-2"));
        state.CurrentStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-2"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_publishes_ready_or_draining_only_after_state_cursor_is_initialized(bool draining)
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(draining: draining)),
        };
        await using var state = new ApplicationStateCoordinator(
            api, control, FastStateOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var transitionStamps = new List<StateStamp?>();
        session.StateChanged += transition =>
        {
            if (transition is DaemonConnectionState.Ready or DaemonConnectionState.Draining)
                transitionStamps.Add(state.CurrentStamp);
        };

        var result = await session.ProbeAsync();

        result.Should().Be(draining ? DaemonConnectionState.Draining : DaemonConnectionState.Ready);
        transitionStamps.Should().ContainSingle()
            .Which.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        state.CurrentStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
    }

    [Fact]
    public async Task State_initialization_failure_reports_unavailable_without_publishing_ready()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var statusCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ =>
            {
                var call = Interlocked.Increment(ref statusCalls);
                return call == 1
                    ? Task.FromResult(TestStatus.Running())
                    : Task.FromException<DaemonClientStatus>(
                        new ApiException(new ApiError("state.start.failed", "state failed")));
            },
        };
        await using var state = new ApplicationStateCoordinator(
            api, control, FastStateOptions());
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.ProbeAsync();

        result.Should().Be(DaemonConnectionState.Unavailable);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.Unavailable);
        transitions.Should().NotContain(DaemonConnectionState.Ready);
        session.Error.Should().NotBeNull();
        state.CurrentStamp.Should().BeNull();
    }

    [Fact]
    public async Task Restart_explicitly_stops_gracefully_starts_and_reprobes()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var stopGrace = -1;
        var stopCancelActive = true;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(
                epoch: "epoch-2", generation: "gen-2", revision: 0)),
            Stop = (grace, cancelActive, _) =>
            {
                stopCalls++;
                stopGrace = grace;
                stopCancelActive = cancelActive;
                return Task.FromResult(DaemonLifecycle.Stopped);
            },
            Start = _ => Task.FromResult(DaemonLifecycle.Started),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.Ready);
        session.State.Should().Be(DaemonConnectionState.Ready);
        session.Error.Should().BeNull();
        session.Status!.Running.Should().BeTrue();
        stopCalls.Should().Be(1);
        stopGrace.Should().Be(10);
        stopCancelActive.Should().BeFalse("an explicit restart must stop gracefully without cancelling active work");
        control.StartCalls.Should().Be(1);
        control.StatusCalls.Should().Be(1);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.Ready);
    }

    [Fact]
    public async Task Restart_stop_failure_does_not_start_and_presents_typed_error()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) =>
            {
                stopCalls++;
                return Task.FromResult(DaemonLifecycle.StalePid);
            },
            Start = _ => throw new InvalidOperationException("start must not run after stop failure"),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error.Should().NotBeNull();
        session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        session.Error.Details["reason"].Should().Be("stop-failed");
        session.Error.Details["lifecycle"].Should().Be("stale-pid");
        stopCalls.Should().Be(1);
        control.StartCalls.Should().Be(0);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.Unavailable);
    }

    [Fact]
    public async Task Restart_stop_exception_does_not_start_and_redacts_presented_error()
    {
        var api = new ScriptedApplicationApi();
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) => Task.FromException<DaemonLifecycle>(
                new ApiException(new ApiError(
                    DaemonErrorCodes.RestartRequired,
                    "stop refused password=stop-message-secret",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["secretToken"] = "stop-detail-secret",
                    }))),
            Start = _ => throw new InvalidOperationException("start must not run after stop failure"),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.RestartRequired);
        session.State.Should().Be(DaemonConnectionState.RestartRequired);
        session.Error!.Code.Should().Be(DaemonErrorCodes.RestartRequired);
        session.Error.Message.Should().NotContain("stop-message-secret");
        session.Error.Details["secretToken"].Should().Be("***");
        session.Error.SuggestedActions.Should().Contain(action =>
            action.Kind == PresentedActionKinds.RestartDaemon);
        control.StartCalls.Should().Be(0);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.RestartRequired);
    }

    [Fact]
    public async Task Restart_start_failure_presents_typed_error_and_does_not_retry()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) =>
            {
                stopCalls++;
                return Task.FromResult(DaemonLifecycle.Stopped);
            },
            Start = _ => Task.FromResult(DaemonLifecycle.StartTimedOut),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        session.Error.Message.Should().Contain("did not become ready");
        session.Error.Details["reason"].Should().Be("start-timeout");
        stopCalls.Should().Be(1);
        control.StartCalls.Should().Be(1);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.Unavailable);
    }

    [Fact]
    public async Task Restart_without_launcher_reports_typed_error_instead_of_throwing()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) =>
            {
                stopCalls++;
                return Task.FromResult(DaemonLifecycle.Stopped);
            },
            Start = _ => Task.FromException<DaemonLifecycle>(
                new InvalidOperationException("No daemon process launcher is configured. password=launcher-secret")),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.Unavailable);
        session.State.Should().Be(DaemonConnectionState.Unavailable);
        session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        session.Error.Details["reason"].Should()
            .Contain("No daemon process launcher is configured.")
            .And.NotContain("launcher-secret");
        session.Error.SuggestedActions.Should().NotBeEmpty();
        stopCalls.Should().Be(1);
        control.StartCalls.Should().Be(1);
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.Unavailable);
    }

    [Fact]
    public async Task Restart_required_remains_without_implicit_retry()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) =>
            {
                stopCalls++;
                return Task.FromResult(DaemonLifecycle.Stopped);
            },
            Start = _ => Task.FromResult(DaemonLifecycle.RestartRequired),
        };
        var session = new DaemonSessionCoordinator(api, control);
        var transitions = new List<DaemonConnectionState>();
        session.StateChanged += transition => transitions.Add(transition);

        var result = await session.RestartAsync();

        result.Should().Be(DaemonConnectionState.RestartRequired);
        session.State.Should().Be(DaemonConnectionState.RestartRequired);
        session.Error!.Code.Should().Be(DaemonErrorCodes.RestartRequired);
        session.Error.SuggestedActions.Should().Contain(action =>
            action.Kind == PresentedActionKinds.RestartDaemon);
        stopCalls.Should().Be(1);
        control.StartCalls.Should().Be(1, "restart-required is reported without automatic retries");
        transitions.Should().Equal(
            DaemonConnectionState.Connecting,
            DaemonConnectionState.RestartRequired);
    }

    [Fact]
    public async Task Explicit_start_and_ensure_never_stop_or_restart_an_existing_daemon()
    {
        var api = new ScriptedApplicationApi();
        var stopCalls = 0;
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running()),
            Stop = (_, _, _) =>
            {
                stopCalls++;
                return Task.FromResult(DaemonLifecycle.Stopped);
            },
            Start = _ => Task.FromResult(DaemonLifecycle.RestartRequired),
            EnsureRunning = _ => Task.FromResult(DaemonLifecycle.RestartRequired),
        };
        var session = new DaemonSessionCoordinator(api, control);

        (await session.StartAsync()).Should().Be(DaemonConnectionState.RestartRequired);
        stopCalls.Should().Be(0, "explicit Start must not stop/restart an incompatible daemon");
        control.StartCalls.Should().Be(1);

        (await session.EnsureRunningAsync()).Should().Be(DaemonConnectionState.RestartRequired);
        stopCalls.Should().Be(0, "EnsureRunning must not stop/restart an incompatible daemon");
        control.EnsureCalls.Should().Be(1);
    }
}
