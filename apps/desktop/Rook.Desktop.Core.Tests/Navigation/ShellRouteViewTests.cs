using FluentAssertions;
using Re.Application;
using Re.Application.Doctor;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class ShellRouteViewTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly StateStamp Stamp = new("gen-1", 0, "epoch-1");

    private static OperationSummary OperationSummary(string id) =>
        new(id, "Operation " + id, "probe.operation", OperationStatus.Running, 0, null, At, null, 0);

    private static SettingView Setting(string key, string value) =>
        new(key, value, "default", "default", null, [], "string");

    private static SettingsSnapshot SettingsSnapshot() =>
        new([Setting("theme", "dark")], Stamp.CatalogGeneration, Stamp.Revision)
        {
            DaemonEpoch = Stamp.DaemonEpoch,
        };

    private static LocalIdentity Identity() =>
        new("local-1", "Player", At, At);

    private static OverviewSnapshot OverviewSnapshot() =>
        WorkspaceTestData.SnapshotAt([], Stamp);

    private static async IAsyncEnumerable<OperationEvent> NoOperationEvents()
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield break;
    }

    [Fact]
    public async Task Route_activation_ensures_operations_and_settings_and_refreshes_doctor()
    {
        var feed = new OperationFeed();
        var overviewCalls = 0;
        var operationCalls = 0;
        var settingsCalls = 0;
        var identityCalls = 0;
        var doctorCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref overviewCalls);
                return Task.FromResult(OverviewSnapshot());
            },
            QueryOperations = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref operationCalls);
                return Task.FromResult(new Page<OperationSummary>(
                    [OperationSummary("op-route")],
                    null,
                    Stamp.CatalogGeneration,
                    Stamp.Revision,
                    Stamp.DaemonEpoch));
            },
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetSettings = ct =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref settingsCalls);
                return Task.FromResult(SettingsSnapshot());
            },
            GetLocalIdentity = ct =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref identityCalls);
                return Task.FromResult<LocalIdentity?>(Identity());
            },
            GetDoctorReport = ct =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref doctorCalls);
                return Task.FromResult(new DoctorReport([], false));
            },
        };
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        overviewCalls.Should().Be(1);
        shell.IsOverviewRouteActive.Should().BeTrue();

        shell.NavigateTo(new OperationsRoute());

        shell.IsOperationsRouteActive.Should().BeTrue();
        shell.IsSettingsRouteActive.Should().BeFalse();
        shell.IsDiagnosticsRouteActive.Should().BeFalse();
        await shell.LastOperationsActivation.TimeoutAsync();
        operationCalls.Should().Be(1);
        shell.OperationsList.HasLoaded.Should().BeTrue();
        shell.OperationsList.Operations.Select(operation => operation.OperationId)
            .Should().Equal("op-route");
        await shell.OperationsList.LastAttach.TimeoutAsync();
        shell.OperationsList.Sessions.Should().ContainSingle(sessionItem =>
            sessionItem.OperationId == "op-route");

        shell.NavigateTo(new SettingsRoute());

        shell.IsOperationsRouteActive.Should().BeFalse();
        shell.IsSettingsRouteActive.Should().BeTrue();
        await shell.LastSettingsActivation.TimeoutAsync();
        settingsCalls.Should().Be(1);
        identityCalls.Should().Be(1);
        shell.Settings.HasLoaded.Should().BeTrue();
        shell.Settings.Identity.Should().Be(Identity());
        shell.Settings.FindSetting("theme")!.Value.Should().Be("dark");

        shell.NavigateTo(new DiagnosticsRoute());

        shell.IsSettingsRouteActive.Should().BeFalse();
        shell.IsDiagnosticsRouteActive.Should().BeTrue();
        await shell.LastDiagnosticsActivation.TimeoutAsync();
        doctorCalls.Should().Be(1);
        shell.Doctor.HasLoaded.Should().BeTrue();
        shell.Doctor.Report.Should().NotBeNull();

        await shell.RefreshCurrentRouteAsync();
        doctorCalls.Should().Be(2);

        shell.NavigateTo(new OperationsRoute());
        await shell.LastOperationsActivation.TimeoutAsync();
        operationCalls.Should().Be(1, "revisiting an already loaded route does not duplicate its load");
        await shell.RefreshCurrentRouteAsync();
        operationCalls.Should().Be(2);
        shell.IsOperationsRouteActive.Should().BeTrue();

        shell.NavigateTo(new SettingsRoute());
        await shell.LastSettingsActivation.TimeoutAsync();
        settingsCalls.Should().Be(1);
        await shell.RefreshCurrentRouteAsync();
        settingsCalls.Should().Be(2);
        identityCalls.Should().Be(2);
    }

    [Fact]
    public async Task Session_ready_retries_the_active_route_that_failed_before_start()
    {
        var operationCalls = 0;
        var failOperations = false;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(OverviewSnapshot());
            },
            QueryOperations = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (Interlocked.Increment(ref operationCalls) == 1 || failOperations)
                    throw new ApiException(new ApiError("daemon.unavailable", "daemon not running"));
                return Task.FromResult(new Page<OperationSummary>(
                    [OperationSummary("op-retry")],
                    null,
                    Stamp.CatalogGeneration,
                    Stamp.Revision,
                    Stamp.DaemonEpoch));
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
        };
        await using var board = new OperationBoard(api);
        var control = new FakeDaemonControl();
        var session = new DaemonSessionCoordinator(api, control);
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.NavigateTo(new OperationsRoute());
        await shell.LastOperationsActivation.TimeoutAsync();
        shell.OperationsList.HasLoaded.Should().BeFalse();
        shell.OperationsList.Error.Should().NotBeNull();
        operationCalls.Should().Be(1);

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var state = await session.ProbeAsync().TimeoutAsync();

        state.Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() =>
            shell.OperationsList.HasLoaded && operationCalls == 2);
        shell.OperationsList.Error.Should().BeNull();
        shell.OperationsList.Operations.Select(operation => operation.OperationId)
            .Should().Equal("op-retry");
        await shell.LastRouteRefresh.TimeoutAsync();
        shell.IsOperationsRouteActive.Should().BeTrue();
    }

    [Fact]
    public async Task Session_transition_joins_an_in_flight_route_load_without_a_duplicate_query()
    {
        var operationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operationGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operationCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(OverviewSnapshot());
            },
            QueryOperations = async (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref operationCalls);
                operationStarted.TrySetResult();
                await operationGate.Task.WaitAsync(ct);
                return new Page<OperationSummary>(
                    [OperationSummary("op-inflight")],
                    null,
                    Stamp.CatalogGeneration,
                    Stamp.Revision,
                    Stamp.DaemonEpoch);
            },
            WatchOperation = (_, _, _) => NoOperationEvents(),
        };
        await using var board = new OperationBoard(api);
        var control = new FakeDaemonControl();
        var session = new DaemonSessionCoordinator(api, control);
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.NavigateTo(new OperationsRoute());
        await operationStarted.Task.TimeoutAsync();
        operationCalls.Should().Be(1);
        shell.OperationsList.IsLoading.Should().BeTrue();
        var activation = shell.LastOperationsActivation;

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var state = await session.ProbeAsync().TimeoutAsync();

        state.Should().Be(DaemonConnectionState.Ready);
        shell.LastRouteRefresh.Should().BeSameAs(
            activation,
            "a ready transition joins the active route work already in flight");
        operationCalls.Should().Be(1);

        operationGate.TrySetResult();
        await activation.TimeoutAsync();
        await shell.LastRouteRefresh.TimeoutAsync();
        operationCalls.Should().Be(1);
        shell.OperationsList.HasLoaded.Should().BeTrue();
        shell.OperationsList.Operations.Select(operation => operation.OperationId)
            .Should().Equal("op-inflight");
    }

    [Fact]
    public async Task Ready_and_draining_transitions_refresh_the_active_route_but_unavailable_does_not()
    {
        var overviewCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref overviewCalls);
                return Task.FromResult(OverviewSnapshot());
            },
        };
        await using var board = new OperationBoard(api);
        var control = new FakeDaemonControl();
        var session = new DaemonSessionCoordinator(api, control);
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();
        overviewCalls.Should().Be(1);
        shell.IsOverviewRouteActive.Should().BeTrue();

        var unavailable = await session.ProbeAsync().TimeoutAsync();
        unavailable.Should().Be(DaemonConnectionState.Unavailable);
        overviewCalls.Should().Be(1, "an unavailable session does not trigger a route refresh");

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var ready = await session.ProbeAsync().TimeoutAsync();
        ready.Should().Be(DaemonConnectionState.Ready);
        await AsyncWait.UntilAsync(() => overviewCalls == 2);
        await shell.LastRouteRefresh.TimeoutAsync();
        shell.Overview.HasLoaded.Should().BeTrue();

        control.GetStatus = _ => Task.FromResult(TestStatus.Running(draining: true));
        var draining = await session.ProbeAsync().TimeoutAsync();
        draining.Should().Be(DaemonConnectionState.Draining);
        await AsyncWait.UntilAsync(() => overviewCalls == 3);
        await shell.LastRouteRefresh.TimeoutAsync();
        overviewCalls.Should().Be(3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ready_or_draining_transition_is_published_after_state_initialization_and_refreshes_without_premature_error(
        bool draining)
    {
        ApplicationStateCoordinator? stateCoordinator = null;
        var overviewCalls = 0;
        var routeLoadStamps = new List<StateStamp?>();
        var api = new ScriptedApplicationApi();
        var stateEvents = new StateFeed();
        api.WatchState = (_, _, ct) => stateEvents.Watch(ct);
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            lock (routeLoadStamps)
                routeLoadStamps.Add(stateCoordinator!.CurrentStamp);
            return Task.FromResult(OverviewSnapshot());
        };
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(TestStatus.Running(draining: draining)),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control,
            new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 2,
            });
        stateCoordinator = state;
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var observedTransitions = new List<DaemonConnectionState>();
        var transitionStamps = new List<StateStamp?>();
        session.StateChanged += transition =>
        {
            if (transition is not (DaemonConnectionState.Ready or DaemonConnectionState.Draining))
                return;
            observedTransitions.Add(transition);
            transitionStamps.Add(state.CurrentStamp);
        };
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(),
            state: state);

        await shell.LastOverviewActivation.TimeoutAsync();
        state.CurrentStamp.Should().BeNull();
        overviewCalls.Should().Be(0, "no cached route load can run before the state cursor exists");
        shell.Overview.HasLoaded.Should().BeFalse();
        shell.Overview.Error.Should().NotBeNull();

        var transition = await session.ProbeAsync().TimeoutAsync();

        transition.Should().Be(draining ? DaemonConnectionState.Draining : DaemonConnectionState.Ready);
        observedTransitions.Should().Equal(transition);
        transitionStamps.Should().ContainSingle().Which.Should().Be(Stamp);
        state.CurrentStamp.Should().Be(Stamp);
        await shell.LastRouteRefresh.TimeoutAsync();
        shell.Overview.HasLoaded.Should().BeTrue();
        shell.Overview.Error.Should().BeNull("the post-connect route refresh runs after state initialization");
        overviewCalls.Should().Be(1);
        lock (routeLoadStamps)
            routeLoadStamps.Should().Equal(Stamp);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unavailable_or_restart_required_shell_skips_route_loads_until_ready(bool restartRequired)
    {
        ApplicationStateCoordinator? stateCoordinator = null;
        var overviewCalls = 0;
        var operationCalls = 0;
        var settingsCalls = 0;
        var identityCalls = 0;
        var doctorCalls = 0;
        var routeLoadStamps = new List<StateStamp?>();
        var api = new ScriptedApplicationApi();
        var stateEvents = new StateFeed();
        api.WatchState = (_, _, ct) => stateEvents.Watch(ct);
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            lock (routeLoadStamps)
                routeLoadStamps.Add(stateCoordinator!.CurrentStamp);
            return Task.FromResult(OverviewSnapshot());
        };
        api.QueryOperations = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref operationCalls);
            return Task.FromResult(new Page<OperationSummary>(
                [OperationSummary("op-route")],
                null,
                Stamp.CatalogGeneration,
                Stamp.Revision,
                Stamp.DaemonEpoch));
        };
        api.WatchOperation = (_, _, _) => NoOperationEvents();
        api.GetSettings = ct =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref settingsCalls);
            return Task.FromResult(SettingsSnapshot());
        };
        api.GetLocalIdentity = ct =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref identityCalls);
            return Task.FromResult<LocalIdentity?>(Identity());
        };
        api.GetDoctorReport = ct =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref doctorCalls);
            return Task.FromResult(new DoctorReport([], false));
        };
        var initialStatus = restartRequired
            ? new DaemonClientStatus(
                true,
                1,
                true,
                "/tmp/sock",
                Snapshot: null,
                IncompatibleReason: DaemonErrorCodes.ProtocolMismatch)
            : new DaemonClientStatus(false, null, false, "/tmp/absent.sock");
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(initialStatus),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control,
            new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 2,
            });
        stateCoordinator = state;
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var initial = await session.ProbeAsync().TimeoutAsync();
        initial.Should().Be(restartRequired
            ? DaemonConnectionState.RestartRequired
            : DaemonConnectionState.Unavailable);
        state.CurrentStamp.Should().BeNull();
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator(preferences: null);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(),
            state: state);

        shell.LastOverviewActivation.IsCompleted.Should().BeTrue(
            "no route work may start while the session is unavailable or restart-required");
        overviewCalls.Should().Be(0);
        shell.Overview.HasLoaded.Should().BeFalse();
        shell.Overview.Error.Should().BeNull();
        shell.ErrorBanner.Should().BeNull();

        shell.NavigateTo(new OperationsRoute());
        shell.CurrentRoute.Should().Be(new OperationsRoute());
        shell.IsOperationsRouteActive.Should().BeTrue();
        shell.IsOverviewRouteActive.Should().BeFalse();
        operationCalls.Should().Be(0);
        shell.OperationsList.HasLoaded.Should().BeFalse();
        shell.OperationsList.Error.Should().BeNull();
        shell.ErrorBanner.Should().BeNull();

        await shell.RefreshCurrentRouteAsync();
        operationCalls.Should().Be(0, "explicit refresh must also respect the unavailable session gate");
        shell.ErrorBanner.Should().BeNull();

        shell.NavigateTo(new SettingsRoute());
        shell.CurrentRoute.Should().Be(new SettingsRoute());
        shell.IsSettingsRouteActive.Should().BeTrue();
        shell.IsOperationsRouteActive.Should().BeFalse();
        settingsCalls.Should().Be(0);
        identityCalls.Should().Be(0);
        shell.Settings.HasLoaded.Should().BeFalse();
        shell.Settings.Error.Should().BeNull();

        shell.NavigateTo(new DiagnosticsRoute());
        shell.CurrentRoute.Should().Be(new DiagnosticsRoute());
        shell.IsDiagnosticsRouteActive.Should().BeTrue();
        doctorCalls.Should().Be(0);
        shell.Doctor.HasLoaded.Should().BeFalse();
        shell.Doctor.Error.Should().BeNull();

        shell.NavigateTo(new OverviewRoute());
        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.IsOverviewRouteActive.Should().BeTrue();
        shell.IsDiagnosticsRouteActive.Should().BeFalse();
        overviewCalls.Should().Be(0);
        shell.Overview.HasLoaded.Should().BeFalse();
        shell.Overview.Error.Should().BeNull();
        shell.ErrorBanner.Should().BeNull();

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var ready = await session.ProbeAsync().TimeoutAsync();

        ready.Should().Be(DaemonConnectionState.Ready);
        state.CurrentStamp.Should().Be(Stamp);
        await shell.LastRouteRefresh.TimeoutAsync();
        await AsyncWait.UntilAsync(() => shell.Overview.HasLoaded);
        overviewCalls.Should().Be(1, "the transition to Ready loads the active route exactly once");
        lock (routeLoadStamps)
            routeLoadStamps.Should().Equal(Stamp);
        operationCalls.Should().Be(0);
        settingsCalls.Should().Be(0);
        identityCalls.Should().Be(0);
        doctorCalls.Should().Be(0);
        shell.Overview.Error.Should().BeNull();
        shell.ErrorBanner.Should().BeNull();
    }
}
