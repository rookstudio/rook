using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Integration.Tests.Support;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Overview;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.App.Integration.Tests;

public sealed class RealDaemonIntegrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    private static DesktopComposition CreateComposition(RealDaemonFixture fixture, string preferencesPath) =>
        DesktopComposition.CreateDefault(
            ["--profile", fixture.Root],
            new DesktopCompositionOptions
            {
                PreferencesPath = preferencesPath,
                BundledLauncherPath = fixture.RlPath,
                AutoStart = false,
            });

    private static async Task<PendingPrompt> WaitForPromptAsync(
        PromptQueueViewModel queue,
        Func<PendingPrompt, bool> predicate,
        TimeSpan? timeout = null)
    {
        var matching = new TaskCompletionSource<PendingPrompt>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (queue.Current is { } current && predicate(current))
                matching.TrySetResult(current);
        }
        queue.Changed += Check;
        try
        {
            Check();
            return await matching.Task.WaitAsync(timeout ?? Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("The expected daemon prompt did not arrive.");
        }
        finally
        {
            queue.Changed -= Check;
        }
    }

    private static async Task WaitForQueueAsync(
        PromptQueueViewModel queue,
        Func<bool> predicate,
        string because,
        TimeSpan? timeout = null)
    {
        var satisfied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (predicate())
                satisfied.TrySetResult();
        }
        queue.Changed += Check;
        try
        {
            Check();
            await satisfied.Task.WaitAsync(timeout ?? Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(because);
        }
        finally
        {
            queue.Changed -= Check;
        }
    }

    private static async Task WaitForOverviewAsync(
        OverviewViewModel overview,
        Func<OverviewViewModel, bool> predicate,
        string because,
        TimeSpan? timeout = null)
    {
        var satisfied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (predicate(overview))
                satisfied.TrySetResult();
        }
        overview.Changed += Check;
        try
        {
            Check();
            await satisfied.Task.WaitAsync(timeout ?? Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(because);
        }
        finally
        {
            overview.Changed -= Check;
        }
    }

    private static async Task<StateStamp> WaitForStateStampAsync(
        ApplicationStateCoordinator state,
        Func<StateStamp, bool> predicate,
        string because,
        TimeSpan? timeout = null)
    {
        var matching = new TaskCompletionSource<StateStamp>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (state.CurrentStamp is { } stamp && predicate(stamp))
                matching.TrySetResult(stamp);
        }
        void OnStamp(StateStamp _) => Check();
        state.StampChanged += OnStamp;
        try
        {
            Check();
            return await matching.Task.WaitAsync(timeout ?? Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(because);
        }
        finally
        {
            state.StampChanged -= OnStamp;
        }
    }

    private static async Task<AcknowledgeResyncReply> WaitForResyncAcknowledgementAsync(
        ApplicationStateCoordinator state,
        Func<AcknowledgeResyncReply, bool> predicate,
        string because,
        TimeSpan? timeout = null)
    {
        var matching = new TaskCompletionSource<AcknowledgeResyncReply>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void OnAcknowledged(AcknowledgeResyncReply reply)
        {
            if (predicate(reply))
                matching.TrySetResult(reply);
        }
        state.ResyncAcknowledged += OnAcknowledged;
        try
        {
            if (state.LastResyncAcknowledgement is { } existing && predicate(existing))
                return existing;
            return await matching.Task.WaitAsync(timeout ?? Timeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException(because);
        }
        finally
        {
            state.ResyncAcknowledged -= OnAcknowledged;
        }
    }

    private static async Task StopDaemonBestEffortAsync(Re.Product.DaemonEndpointPathInfo endpoints)
    {
        try
        {
            await using var client = new DaemonClient(new DaemonClientOptions
            {
                Paths = endpoints,
                ClientId = "rook.desktop.integration.cleanup",
                ClientVersion = "0.0.0",
                ModuleContractVersion = "5",
                ConnectTimeout = TimeSpan.FromSeconds(1),
                HandshakeTimeout = TimeSpan.FromSeconds(1),
                CallTimeout = TimeSpan.FromSeconds(3),
                AutoStartTimeout = TimeSpan.FromSeconds(3),
            });
            await client.StopAsync(0, true, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    [Fact]
    public async Task Daemon_restart_reconnects_and_resynchronizes_state()
    {
        await using var fixture = RealDaemonFixture.Create();
        await fixture.StartAsync().WaitAsync(Timeout);
        using var temp = new TempDirectory();
        await using var composition = CreateComposition(fixture, temp.File("desktop.json"));
        await composition.InitializeAsync().WaitAsync(Timeout);
        composition.Shell!.NavigateTo(new OverviewRoute());
        await WaitForOverviewAsync(
            composition.Shell!.Overview,
            overview => overview.HasLoaded,
            "the overview did not initialize");
        await WaitForStateStampAsync(composition.State, _ => true, "the state stamp did not initialize");
        var initialEpoch = composition.State.CurrentStamp!.Value.DaemonEpoch;

        using (var login = composition.Shell.AccountActions.CreateLogin(
            new AccountLoginCommand("offline", Name: "alice")))
        {
            var loginSession = await login
                .ApproveAsync(PlanApproval.Confirm(login.RequiredGrants))
                .WaitAsync(Timeout);
            loginSession.Should().NotBeNull();
            var loginTerminal = await loginSession!.WaitForTerminalAsync().WaitAsync(Timeout);
            loginTerminal.Status.Should().Be(OperationStatus.Succeeded);
            await login.Completion.WaitAsync(Timeout);
            login.Phase.Should().Be(DesktopActionPhase.Succeeded);
        }
        await WaitForOverviewAsync(
            composition.Shell.Overview,
            overview => overview.HasLoaded
                && overview.Accounts.Any(account => account.Username == "alice"),
            "the durable account did not appear in the overview");

        await fixture.StopAsync().WaitAsync(Timeout);
        var unavailable = await composition.Session.ProbeAsync().WaitAsync(Timeout);
        unavailable.Should().Be(DaemonConnectionState.Unavailable);
        composition.Session.Error.Should().NotBeNull();
        composition.Session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);

        await fixture.StartAsync().WaitAsync(Timeout);
        var ready = await composition.Session.ConnectAsync().WaitAsync(Timeout);
        ready.Should().Be(DaemonConnectionState.Ready);
        var acknowledged = await WaitForResyncAcknowledgementAsync(
            composition.State,
            reply => !string.Equals(reply.Cursor.DaemonEpoch, initialEpoch, StringComparison.Ordinal),
            "the state watch did not reconnect and acknowledge resync after the daemon restart",
            TimeSpan.FromSeconds(30));
        acknowledged.Cursor.DaemonEpoch.Should().NotBe(initialEpoch);
        composition.State.ResyncAcknowledgementPending.Should().BeFalse();
        composition.State.CurrentStamp.Should().Be(new StateStamp(
            acknowledged.Cursor.CatalogGeneration,
            acknowledged.Cursor.Revision,
            acknowledged.Cursor.DaemonEpoch));
        await WaitForOverviewAsync(
            composition.Shell.Overview,
            overview => overview.HasLoaded
                && overview.Stamp is { } stamp
                && !string.Equals(stamp.DaemonEpoch, initialEpoch, StringComparison.Ordinal)
                && overview.Accounts.Any(account => account.Username == "alice"),
            "the overview did not reload with the new daemon epoch after resync",
            TimeSpan.FromSeconds(25));
        composition.Shell.Overview.Error.Should().BeNull();
        composition.Session.State.Should().Be(DaemonConnectionState.Ready);
    }

    [Fact]
    public async Task Unavailable_and_restart_required_are_typed_without_fake_or_implicit_restart()
    {
        using var temp = new TempDirectory();
        var endpoints = Re.Product.DaemonEndpointPaths.ResolveFromEnvironment(
            profileRoot: temp.Path,
            readEnvironment: _ => null);
        var missingLauncher = Path.Combine(temp.Path, "missing-rl");
        await using (var unavailable = DesktopComposition.CreateDefault(
            ["--profile", temp.Path],
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("unavailable.json"),
                BundledLauncherPath = missingLauncher,
                AutoStart = true,
            }))
        {
            await unavailable.InitializeAsync().WaitAsync(Timeout);
            unavailable.IsTestComposition.Should().BeFalse();
            unavailable.Client.Should().NotBeNull();
            unavailable.Session.State.Should().Be(DaemonConnectionState.Unavailable);
            unavailable.Session.Error.Should().NotBeNull();
            unavailable.Session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
            unavailable.Shell!.ConnectionState.Should().Be(DaemonConnectionState.Unavailable);
            unavailable.Shell.ConnectionError!.Code.Should().Be(DaemonErrorCodes.Unavailable);
            unavailable.ClientOptions!.Launcher.Should().BeNull();
            unavailable.ClientOptions.AutoStart.Should().BeFalse();
            File.Exists(endpoints.Endpoint).Should().BeFalse();
            (await unavailable.Session.StartAsync().WaitAsync(Timeout))
                .Should().Be(DaemonConnectionState.Unavailable);
            unavailable.Session.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        }

        await using var daemon = RealDaemonFixture.Create();
        await daemon.StartAsync().WaitAsync(Timeout);
        await using var mismatched = daemon.CreateClient(moduleContractVersion: "4");
        await using (var restartRequired = DesktopComposition.CreateForTests(
            mismatched,
            mismatched,
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("restart.json"),
                AutoStart = false,
            }))
        {
            restartRequired.Api.Should().BeSameAs(mismatched);
            restartRequired.Control.Should().BeSameAs(mismatched);
            await restartRequired.InitializeAsync().WaitAsync(Timeout);
            restartRequired.Session.State.Should().Be(DaemonConnectionState.RestartRequired);
            restartRequired.Session.Error.Should().NotBeNull();
            restartRequired.Session.Error!.Code.Should().Be(DaemonErrorCodes.ModuleContractMismatch);
            restartRequired.Shell!.ConnectionState.Should().Be(DaemonConnectionState.RestartRequired);
            restartRequired.Shell.ConnectionError!.Code.Should().Be(DaemonErrorCodes.ModuleContractMismatch);

            var lifecycle = await restartRequired.Session.StartAsync().WaitAsync(Timeout);
            lifecycle.Should().Be(DaemonConnectionState.RestartRequired);
            restartRequired.Session.Error!.Code.Should().Be(DaemonErrorCodes.RestartRequired);

            await using var probe = daemon.CreateClient();
            var status = await probe.GetStatusAsync().WaitAsync(Timeout);
            status.Running.Should().BeTrue("restart-required must never stop or restart the daemon implicitly");
            status.PidAlive.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Autostart_policy_launches_bundled_rl_only_when_enabled()
    {
        using var temp = new TempDirectory();
        var root = Path.Combine(temp.Path, "profile");
        Directory.CreateDirectory(root);
        var rlPath = RealDaemonFixture.LocateRlBinary();
        var endpoints = Re.Product.DaemonEndpointPaths.ResolveFromEnvironment(
            profileRoot: root,
            readEnvironment: _ => null);

        await using (var disabled = DesktopComposition.CreateDefault(
            ["--profile", root],
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("disabled.json"),
                BundledLauncherPath = rlPath,
                AutoStart = false,
            }))
        {
            disabled.ClientOptions!.Launcher.Should().NotBeNull();
            disabled.ClientOptions.AutoStart.Should().BeFalse();
            await disabled.InitializeAsync().WaitAsync(Timeout);
            disabled.Session.State.Should().Be(DaemonConnectionState.Unavailable);
            File.Exists(endpoints.Endpoint).Should().BeFalse();
        }

        var enabled = DesktopComposition.CreateDefault(
            ["--profile", root],
            new DesktopCompositionOptions
            {
                PreferencesPath = temp.File("enabled.json"),
                BundledLauncherPath = rlPath,
                AutoStart = true,
            });
        var previousInventorySetting = Environment.GetEnvironmentVariable(
            "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY");
        Environment.SetEnvironmentVariable(
            "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
            "1");
        try
        {
            enabled.ClientOptions!.Launcher.Should().NotBeNull();
            enabled.ClientOptions.AutoStart.Should().BeTrue();
            await enabled.InitializeAsync().WaitAsync(Timeout);
            var logPath = Path.Combine(endpoints.RuntimeRoot, "daemon.log");
            var daemonLog = File.Exists(logPath) ? File.ReadAllText(logPath) : "(no daemon log)";
            enabled.Session.State.Should().Be(
                DaemonConnectionState.Ready,
                $"error={enabled.Session.Error?.Code}/{enabled.Session.Error?.Message}; details={string.Join(",", enabled.Session.Error?.Details?.Select(pair => pair.Key + "=" + pair.Value) ?? [])}; log={daemonLog}");
            enabled.Shell!.ConnectionState.Should().Be(DaemonConnectionState.Ready);
            enabled.Session.Error.Should().BeNull();
            enabled.Shell!.NavigateTo(new OverviewRoute());
            await WaitForOverviewAsync(
                enabled.Shell.Overview,
                overview => overview.HasLoaded,
                "the autostarted daemon shell did not load the overview");
            File.Exists(endpoints.PidFile).Should().BeTrue("the detached daemon writes its verified pid file");
            File.Exists(Path.Combine(endpoints.RuntimeRoot, "daemon.log"))
                .Should().BeTrue("the launcher directs daemon output to the runtime log");
            var status = await enabled.Control.GetStatusAsync().WaitAsync(Timeout);
            status.Running.Should().BeTrue();
            status.PidAlive.Should().BeTrue();

            var stop = await enabled.Control.StopAsync(0, cancelActive: true).WaitAsync(Timeout);
            stop.Should().BeOneOf(DaemonLifecycle.Stopped, DaemonLifecycle.Signalled);
            var stoppedStatus = await enabled.Control.GetStatusAsync().WaitAsync(Timeout);
            stoppedStatus.Running.Should().BeFalse("the stop result must mean the endpoint is no longer running");
        }
        finally
        {
            await enabled.DisposeAsync();
            await StopDaemonBestEffortAsync(endpoints);
            Environment.SetEnvironmentVariable(
                "RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY",
                previousInventorySetting);
        }
    }

    [Fact]
    public async Task Real_daemon_content_update_delivers_progress_events_to_the_board()
    {
        await using var fixture = RealDaemonFixture.Create();
        await fixture.StartAsync().WaitAsync(Timeout);
        using var temp = new TempDirectory();
        await using var composition = CreateComposition(fixture, temp.File("desktop.json"));
        await composition.InitializeAsync().WaitAsync(Timeout);
        composition.Shell!.NavigateTo(new OverviewRoute());
        await WaitForOverviewAsync(
            composition.Shell!.Overview,
            overview => overview.HasLoaded
                && overview.Games.Any(game => game.GameId == "eco:fixture"),
            "the fixture game did not appear in the overview");

        using var check = composition.Shell.ContentActions.CreateCheckContentUpdate(
            new ContentUpdateCheckQuery("eco:fixture", "default"));
        var checkReview = await check.PlanAsync().WaitAsync(Timeout);
        checkReview.Should().NotBeNull();
        checkReview!.CanApply.Should().BeTrue();
        var checkSession = await check
            .ApplyAsync(PlanApproval.Confirm(checkReview.Plan))
            .WaitAsync(Timeout);
        checkSession.Should().NotBeNull();
        (await checkSession!.WaitForTerminalAsync().WaitAsync(Timeout))
            .Status.Should().Be(OperationStatus.Succeeded);
        await check.Completion.WaitAsync(Timeout);

        using var apply = composition.Shell.ContentActions.CreateApplyContentUpdate(
            new ContentUpdatePlanQuery("eco:fixture", "default"));
        var applyReview = await apply.PlanAsync().WaitAsync(Timeout);
        applyReview.Should().NotBeNull();
        applyReview!.CanApply.Should().BeTrue();
        var stages = new List<string>();
        var captureGate = new object();
        var observed = new List<(OperationSession Session, Action Handler)>();
        var downloadSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applySeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Record(OperationSession candidate)
        {
            var stage = candidate.State.Progress?.Stage;
            if (string.IsNullOrEmpty(stage))
                return;
            lock (captureGate)
            {
                if (!stages.Contains(stage!, StringComparer.Ordinal))
                    stages.Add(stage!);
            }
            if (stage == "download")
                downloadSeen.TrySetResult();
            else if (stage == "apply")
                applySeen.TrySetResult();
        }
        void Observe(OperationSession candidate)
        {
            Action handler = () => Record(candidate);
            lock (captureGate)
            {
                if (observed.Any(item => ReferenceEquals(item.Session, candidate)))
                    return;
                observed.Add((candidate, handler));
            }
            candidate.Changed += handler;
            Record(candidate);
        }
        void OnBoardSession(OperationSession changed)
        {
            if (string.Equals(changed.OperationId, checkSession!.OperationId, StringComparison.Ordinal))
                return;
            Observe(changed);
        }

        composition.Board.SessionChanged += OnBoardSession;
        try
        {
            var session = await apply
                .ApplyAsync(PlanApproval.Confirm(applyReview.Plan))
                .WaitAsync(Timeout);
            session.Should().NotBeNull();
            Observe(session!);
            await downloadSeen.Task.WaitAsync(Timeout);
            fixture.SignalFixture("release-apply");
            await applySeen.Task.WaitAsync(Timeout);
            fixture.SignalFixture("release-finish");
            var terminal = await session!.WaitForTerminalAsync().WaitAsync(Timeout);
            terminal.Status.Should().Be(OperationStatus.Succeeded);
            await apply.Completion.WaitAsync(Timeout);
            lock (captureGate)
            {
                stages.Should().Contain("download", "the subscription must capture progress emitted before ApplyAsync returns");
                stages.Should().Contain("apply");
            }
            terminal.Progress.Should().NotBeNull();
            terminal.Progress!.Fraction.Should().Be(1.0);
        }
        finally
        {
            composition.Board.SessionChanged -= OnBoardSession;
            foreach (var item in observed.ToArray())
                item.Session.Changed -= item.Handler;
        }
    }

    [Fact]
    public async Task Overview_state_invalidation_and_operation_prompt_answer_cancel_over_real_daemon()
    {
        await using var fixture = RealDaemonFixture.Create();
        await fixture.StartAsync().WaitAsync(Timeout);
        using var temp = new TempDirectory();
        await using var composition = CreateComposition(fixture, temp.File("desktop.json"));
        await composition.InitializeAsync().WaitAsync(Timeout);

        composition.IsTestComposition.Should().BeFalse();
        composition.Client.Should().NotBeNull();
        composition.Api.Should().BeSameAs(composition.Client);
        composition.Control.Should().BeSameAs(composition.Client);
        composition.Session.State.Should().Be(DaemonConnectionState.Ready);
        composition.Shell!.NavigateTo(new OverviewRoute());
        await WaitForOverviewAsync(
            composition.Shell!.Overview,
            overview => overview.HasLoaded,
            "the overview did not initialize");
        var initialStamp = await WaitForStateStampAsync(
            composition.State,
            _ => true,
            "the state stamp did not initialize");
        var initialRevision = initialStamp.Revision;
        composition.Shell.Overview.Accounts.Should().BeEmpty();

        using var loginAction = composition.Shell.AccountActions.CreateLogin(
            new AccountLoginCommand("desktop-fixture-provider", UsernameHint: "alice"));
        var session = await loginAction
            .ApproveAsync(PlanApproval.Confirm(loginAction.RequiredGrants))
            .WaitAsync(Timeout);
        session.Should().NotBeNull();
        var operation = session!;
        await WaitForPromptAsync(composition.Board.PromptQueue, _ => true);
        operation.IsLive.Should().BeTrue();
        operation.PendingPrompts.Should().NotBeEmpty("the operation prompt is tracked while awaiting an answer");

        var first = await WaitForPromptAsync(
            composition.Board.PromptQueue,
            prompt => prompt.Prompt.Kind == PromptKind.Text);
        first.OperationId.Should().Be(operation.OperationId);
        first.OperationTitle.Should().NotBeNullOrWhiteSpace();
        var firstAnswer = await composition.Board.AnswerPromptAsync(
            first.OperationId,
            first.Prompt.PromptId,
            new PromptAnswer(first.Prompt.PromptId, Text: "alice")).WaitAsync(Timeout);
        firstAnswer.Accepted.Should().BeTrue();
        var password = await WaitForPromptAsync(
            composition.Board.PromptQueue,
            prompt => prompt.Prompt.Kind == PromptKind.Secret);
        password.Prompt.Label.Should().NotBeNullOrWhiteSpace();
        password.Prompt.DefaultText.Should().BeNull();
        await composition.Board.AnswerPromptAsync(
            password.OperationId,
            password.Prompt.PromptId,
            new PromptAnswer(password.Prompt.PromptId, Text: "fixture-password-secret")).WaitAsync(Timeout);

        var confirmation = await WaitForPromptAsync(
            composition.Board.PromptQueue,
            prompt => prompt.Prompt.Kind == PromptKind.Secret);
        confirmation.Prompt.Label.Should().NotBeNullOrWhiteSpace();
        await composition.Board.AnswerPromptAsync(
            confirmation.OperationId,
            confirmation.Prompt.PromptId,
            new PromptAnswer(confirmation.Prompt.PromptId, Text: "fixture-confirmation-secret")).WaitAsync(Timeout);

        var terminal = await operation.WaitForTerminalAsync().WaitAsync(Timeout);
        terminal.Status.Should().Be(OperationStatus.Succeeded);
        await loginAction.Completion.WaitAsync(Timeout);
        loginAction.Phase.Should().Be(DesktopActionPhase.Succeeded);
        loginAction.Outcome.Should().BeOfType<OperationOutcome<AccountLoginOutcome>>()
            .Which.Value!.Account.Username.Should().Be("alice");
        operation.InformationalPrompts.Should().Contain(prompt =>
            prompt.Kind == PromptKind.Show && prompt.Label.Contains("Desktop Fixture Provider"));
        operation.Logs.Should().NotContain(log =>
            log.Message.Contains("fixture-password-secret", StringComparison.Ordinal)
            || log.Message.Contains("fixture-confirmation-secret", StringComparison.Ordinal));

        var advancedStamp = await WaitForStateStampAsync(
            composition.State,
            stamp => stamp.Revision > initialRevision,
            "the accounts domain event did not advance the state revision");
        await WaitForOverviewAsync(
            composition.Shell.Overview,
            overview => overview.HasLoaded
                && overview.StateRevision >= advancedStamp.Revision
                && overview.Accounts.Any(account => account.Username == "alice"),
            "the accounts domain event did not invalidate and reload the overview");

        using var cancelAction = composition.Shell.AccountActions.CreateLogin(
            new AccountLoginCommand("desktop-fixture-provider", UsernameHint: "bob"));
        var cancelSession = await cancelAction
            .ApproveAsync(PlanApproval.Confirm(cancelAction.RequiredGrants))
            .WaitAsync(Timeout);
        cancelSession.Should().NotBeNull();
        await WaitForPromptAsync(
            composition.Board.PromptQueue,
            prompt => prompt.OperationId == cancelSession!.OperationId && prompt.Prompt.Kind == PromptKind.Text);
        var cancel = await composition.Board.CancelAsync(cancelSession!.OperationId).WaitAsync(Timeout);
        cancel.Accepted.Should().BeTrue();
        var canceled = await cancelSession.WaitForTerminalAsync().WaitAsync(Timeout);
        canceled.Status.Should().Be(OperationStatus.Canceled);
        cancelSession.CancelRequested.Should().BeFalse();
        cancelSession.LastCancelResult!.Accepted.Should().BeTrue();
        await WaitForQueueAsync(
            composition.Board.PromptQueue,
            () => !composition.Board.PromptQueue.HasPending,
            "canceling the operation did not clear its pending prompts");

        await composition.DisposeAsync();
        await using var probe = fixture.CreateClient();
        var statusAfterDispose = await probe.GetStatusAsync().WaitAsync(Timeout);
        statusAfterDispose.Running.Should().BeTrue(
            "disposing the composition closes only the client connection and never stops the daemon");
    }
}
