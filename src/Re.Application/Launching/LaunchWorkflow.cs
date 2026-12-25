using System.Collections.Frozen;
using Re.Abi;
using Re.Application.Diagnostics;
using Re.Application.Reconciliation;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Application.Launching;

/// <summary>Session-stop facts handed to the optional supervised-launch diagnostics hook. The
/// hook never runs for detached launches and its failures never alter the launch result.</summary>
internal sealed record LaunchSessionStop(
    string GameId,
    string InstanceId,
    string? SessionId,
    int? ExitCode,
    DateTimeOffset EndedAt)
{
    /// <summary>Process-wide stop ordering ordinal assigned before background capture work;
    /// ties equal stop timestamps so an older capture cannot overwrite a newer snapshot.</summary>
    internal long CaptureOrdinal { get; init; }
}

/// <summary>Routes launchable subjects through explicit consent and kernel supervision.</summary>
public sealed class LaunchWorkflow : ILaunchWorkflow
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;
    private readonly ReconciliationWorkflow _reconciliation;
    private readonly LaunchSecretBroker _secrets;
    private readonly Func<string> _operationNonce;
    private readonly SubjectRouter _router;
    private readonly IPlayTracker? _playTracker;
    private readonly IManagedProcessHost? _managedHost;
    private readonly bool _defaultDetach;
    private readonly LaunchSessionOutputStore? _sessionOutputs;
    private readonly LaunchExtensionRegistry _extensions;
    private Action<ILaunchExtension, string>? _authorizeExtension;
    private Func<LaunchSessionStop, CancellationToken, Task>? _sessionStopObserver;
    private Func<long>? _sessionStopOrdinalProvider;
    private readonly object _sessionStopGate = new();
    private readonly List<SessionStopRun> _sessionStopRuns = [];
    private bool _sessionStopShutdown;

    /// <summary>Maximum time the launch path waits inline for a fast session-stop capture. A
    /// slower capture continues on its background task with a token owned for the task lifetime
    /// and is never cancelled or discarded at this wait bound.</summary>
    internal static readonly TimeSpan SessionStopHookTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>Bound on stop-time global ordinal reservation before falling back to the zero
    /// sentinel; filesystem stalls in the provider must never block launch or post-exit hooks.</summary>
    internal static readonly TimeSpan SessionStopOrdinalTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Bound on shutdown waiting inline for cancelled background captures before callers
    /// defer module/host disposal asynchronously until the observer task actually completes.</summary>
    internal static readonly TimeSpan SessionStopShutdownTimeout = TimeSpan.FromSeconds(2);

    private sealed class SessionStopRun
    {
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Task Task { get; set; } = Task.CompletedTask;
    }

    /// <summary>Creates a launch workflow over the host and kernel surroundings.</summary>
    /// <param name="host">The host whose plugins contribute ecosystems.</param>
    /// <param name="workspace">Where the journal and world live; null uses the default.</param>
    /// <param name="reconciliation">The shared reconciliation workflow; null creates one.</param>
    /// <param name="secrets">The launch secret broker; null creates one.</param>
    /// <param name="operationNonce">Produces the unique operation suffix; null uses a guid.</param>
    /// <param name="playTracker">Records play sessions at the launch boundary.</param>
    /// <param name="managedHost">Durable session host a detached launch starts through; without one
    /// a detached launch still starts but has no cross-process session id.</param>
    /// <param name="defaultDetach">Whether a launch detaches unless the caller asks otherwise. The
    /// daemon sets this so a submitted launch returns once the OS accepted the process; the CLI
    /// leaves it false so a plain <c>rl launch</c> keeps the supervised contract, hooks
    /// included.</param>
    /// <param name="sessionOutputs">Captures the bounded combined output and metadata of a
    /// completed supervised launch; null disables capture. Detached launches never capture.</param>
    /// <param name="extensions">The composition's launch extension registry; null starts with an
    /// empty registry. A module's extensions transform the description before preview and consent
    /// and run their approved preparation steps before any process starts.</param>
    public LaunchWorkflow(
        PluginHost host,
        KernelWorkspace? workspace = null,
        ReconciliationWorkflow? reconciliation = null,
        LaunchSecretBroker? secrets = null,
        Func<string>? operationNonce = null,
        IPlayTracker? playTracker = null,
        IManagedProcessHost? managedHost = null,
        bool defaultDetach = false,
        LaunchSessionOutputStore? sessionOutputs = null,
        LaunchExtensionRegistry? extensions = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _workspace = workspace ?? KernelWorkspace.Default();
        _reconciliation = reconciliation ?? new ReconciliationWorkflow(host, _workspace);
        _secrets = secrets ?? new LaunchSecretBroker();
        _operationNonce = operationNonce ?? (() => Guid.NewGuid().ToString("N"));
        _router = new SubjectRouter(_host);
        _playTracker = playTracker;
        _managedHost = managedHost;
        _defaultDetach = defaultDetach;
        _sessionOutputs = sessionOutputs;
        _extensions = extensions ?? new LaunchExtensionRegistry();
    }

    /// <summary>Host placement hook invoked before any extension code runs. The host generation
    /// binds this so an isolated module's extension is refused with a typed sandbox error instead
    /// of executing in-process during preview or launch.</summary>
    internal void ConfigureExtensionAuthorization(Action<ILaunchExtension, string>? authorizeExtension) =>
        Volatile.Write(ref _authorizeExtension, authorizeExtension);

    /// <summary>Binds the optional supervised session-stop diagnostics hook. It runs after
    /// session output capture, never for detached launches, and its failures are swallowed so the
    /// launch result is never changed. The optional ordinal provider reserves a globally comparable
    /// stop order under the snapshot store's cross-process lock before background work starts.</summary>
    internal void ConfigureSessionStopObserver(
        Func<LaunchSessionStop, CancellationToken, Task>? observer,
        Func<long>? captureOrdinal = null)
    {
        Volatile.Write(ref _sessionStopOrdinalProvider, captureOrdinal);
        Volatile.Write(ref _sessionStopObserver, observer);
    }

    /// <summary>Describes and, after explicit approval, starts one subject.</summary>
    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        CancellationToken ct = default) => LaunchCoreAsync(input, [], ct);

    /// <summary>Starts one subject with provider-owned material projected to a launch-only secret.</summary>
    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial secret,
        CancellationToken ct = default) =>
        LaunchCoreAsync(input, secret is null ? [] : [secret], ct);

    /// <summary>Starts one subject with several provider-owned materials, each projected to its
    /// own launch-only placeholder. A game session may need more than one value (for example an
    /// identity token and a session token), and splitting them across launches is not an option.</summary>
    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct = default) => LaunchCoreAsync(input, materials, ct);

    private const int MaxLaunchArguments = 256;
    private const int MaxLaunchArgumentLength = 4096;

    private async Task<ApplicationLaunchResult> LaunchCoreAsync(
        ApplicationLaunchRequest input,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(materials);
        if (LaunchArgumentsProblem(input.Arguments) is { } argumentsProblem)
        {
            return Refused(new LaunchRefusal("launch.invalid-request", argumentsProblem));
        }
        var resolution = Resolve(input.Target);
        if (resolution.Refusal is { } resolutionRefusal)
            return Refused(resolutionRefusal);
        var route = resolution.Route!;
        var request = new LaunchRequest(
            input.Identity,
            input.Executable,
            input.Offline,
            input.ServerAddress,
            input.ServerPort,
            input.Arguments);
        LaunchDescription described;
        try
        {
            described = await route.Runner.DescribeAsync(route.Subject, request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Refused(route, new LaunchRefusal(
                "launch.undescribable",
                "No process effect can be proposed until the launch is describable.",
                ex.Message));
        }
        if (described is null)
        {
            return Refused(route, new LaunchRefusal(
                "launch.undescribable",
                "No process effect can be proposed until the launch is describable.",
                "the runner returned no launch description"));
        }

        // Extensions transform the ecosystem's description before validation, preview and consent.
        // They run in deterministic id order, see a generic context, and cannot take over the
        // host-owned secret references or process ownership.
        var registeredExtensions = _extensions.List();
        var authorizeExtension = Volatile.Read(ref _authorizeExtension);
        var extensionOperation = input.AllowLaunch ? "launch" : "launch.plan";
        var baselineValid = false;
        var baseline = described;
        var description = described;
        LaunchExtensionContext? extensionContext = null;
        string[] extensionIds = [];
        if (registeredExtensions.Count > 0)
        {
            if (DescriptionProblem(described) is null)
            {
                baseline = Snapshot(described);
                baselineValid = true;
            }
            description = baseline;
            extensionContext = new LaunchExtensionContext(
                new LaunchExtensionTarget(input.Target.Subject, input.Target.Kind),
                route.Subject,
                request,
                GameIdFor(route, described));
            foreach (var extension in registeredExtensions)
            {
                // Authorization runs outside the extension-failure catch so a placement refusal
                // stays a typed sandbox/api error rather than becoming launch.extension-failed.
                authorizeExtension?.Invoke(extension, extensionOperation);
                LaunchDescription extended;
                try
                {
                    extended = await extension.ExtendAsync(extensionContext, description, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Refused(route, new LaunchRefusal(
                        "launch.extension-failed",
                        $"Launch extension '{extension.Id}' failed to extend the launch description.",
                        ex.Message));
                }
                if (extended is null)
                {
                    return Refused(route, new LaunchRefusal(
                        "launch.extension-failed",
                        $"Launch extension '{extension.Id}' returned no launch description."));
                }
                description = extended with
                {
                    Secrets = described.Secrets,
                    Ownership = described.Ownership,
                };
            }
            extensionIds = [.. registeredExtensions.Select(extension => extension.Id)];
        }
        if (DescriptionProblem(description) is { } descriptionProblem)
        {
            return Refused(route, new LaunchRefusal(
                "launch.undescribable",
                "No process effect can be proposed until the launch is describable.",
                descriptionProblem));
        }

        var secretPlaceholders = description.Secrets.Keys.Concat(materials.OfType<LaunchSecretMaterial>()
            .Select(material => material.Placeholder));
        if (secretPlaceholders.Any(placeholder => !string.IsNullOrEmpty(placeholder) &&
            (Contains(input.ServerAddress, placeholder) || Contains(input.Identity?.Id, placeholder)
                || Contains(input.Target.Subject, placeholder) || Contains(input.Executable, placeholder)
                || ContainsAny(input.Arguments, placeholder))))
        {
            return Refused(route, new LaunchRefusal("launch.placeholder-in-input",
                "A launch selection contains a reserved secret placeholder."));
        }

        var storage = await SubjectRouter.DescribeStorageAsync(route.Storage, route.Subject, ct);

        // Post-exit hooks are part of one supervised launch: they react to the game's exit and
        // cannot run if the launcher has already returned. A daemon-default detach quietly keeps
        // such a launch supervised; an explicit --detach is refused rather than pretending.
        var detach = input.Detach || _defaultDetach;
        if (detach && description.PostExit is { Count: > 0 })
        {
            if (input.Detach)
            {
                return Refused(route, new LaunchRefusal(
                    "launch.detach-hooks",
                    "This launch declares post-exit hooks, which only run after the game exits.",
                    "re-run without --detach so the launch stays supervised through its hooks"));
            }

            detach = false;
        }

        var operation = new OperationId(
            $"process:{route.Subject.Kind}:{route.Subject.Id}:{_operationNonce()}");
        if (await UninstalledAsync(route, ct) is { } installationRefusal)
            return Refused(route, installationRefusal);
        if (!input.AllowLaunch)
        {
            var dryPlan = Plan(operation, description);
            var dryProposal = new Proposal(operation, dryPlan.All);
            var dryConsent = Consent(dryProposal, extensionIds);
            return Result(route, dryConsent) with
            {
                Preview = Preview(route, description, dryPlan.All, dryConsent),
            };
        }

        if (materials.Count != 0 && description.Secrets.Count != 0)
        {
            return Refused(route, new LaunchRefusal(
                "launch.secret-conflict",
                "Scoped launch credentials cannot be combined with consumer-owned secrets."));
        }

        var (secretLeases, secretRefusal) = MintSecrets(materials, route, operation);
        if (secretRefusal is { } refusal)
            return Refused(route, refusal);
        using var secretVault = secretLeases.Count == 0
            ? null
            : new CompositeSecretVault(secretLeases);
        if (secretLeases.Count != 0)
        {
            var secrets = new Dictionary<string, SecretRef>(
                description.Secrets, StringComparer.Ordinal);
            foreach (var lease in secretLeases)
                secrets[lease.Placeholder] = lease.Alias;
            description = description with { Secrets = secrets };
        }

        description = Snapshot(description);

        // Ecosystems validate the description they were given against a fresh resolution before
        // starting. Keep the fields they compare (executable, arguments, working area, areas,
        // environment) as originally described while extensions are applied at the final process
        // boundary, so a launch extension works for every game without game changes.
        var runnerDescription = description;
        if (baselineValid && HasProcessChange(baseline, description))
        {
            runnerDescription = description with
            {
                Executable = baseline.Executable,
                Arguments = baseline.Arguments,
                WorkingArea = baseline.WorkingArea,
                Areas = baseline.Areas,
                Environment = baseline.Environment,
            };
        }

        // A launch is one operation whose steps run in order: any pre-launch hooks, the main
        // process, then any post-exit hooks. Each is a declared, journalled process the supervisor
        // grants and starts on its own single-use boundary — a hook is not ReLib's blind shell but a
        // kernel step exactly like the game, save that it carries no launch secret.
        var plan = Plan(operation, description);
        var proposal = new Proposal(operation, plan.All);
        var consent = Consent(proposal, extensionIds);
        var preview = Preview(route, description, plan.All, consent);

        // A store may own the entire install. Permit its explicitly sealed working directory
        // as a read area for a handoff, retaining the seal on every write.
        var readOnlyHandoff = description.Ownership == ProcessOwnership.Handoff
            && storage.Seals.Any(seal => seal.Prefix == description.WorkingArea);
        await using var session = new KernelSession(
            _workspace,
            readOnlyHandoff ? [.. storage.WritableRoots, description.WorkingArea] : storage.WritableRoots,
            storage.Seals,
            grantedProcesses: plan.Processes,
            secrets: secretVault ?? _host.SecretsFor(route.Source),
            managedHost: _managedHost);

        RecoveryReport recovered;
        try
        {
            recovered = await session.RecoverAsync(ct);
        }
        catch (ApplyLeaseBusyException)
        {
            return Result(route, consent) with
            {
                Refusal = new LaunchRefusal(
                    "launch.workspace-busy",
                    "Another installation or repair is in progress. Wait for it to finish, then press Play again."),
                Caveat = description.Caveat,
                Preview = preview,
            };
        }
        var recoveryDiagnostics = recovered.Steps
            .Select(item => $"{item.Step.Value}: {item.Case}")
            .ToArray();
        if (recovered.Steps.Any(item =>
            item.Case is RecoveryCase.Quarantined or RecoveryCase.Indeterminate))
        {
            return Result(route, consent) with
            {
                Refusal = new LaunchRefusal(
                    "launch.recovery-required",
                    "Launch is blocked because recovery requires a human decision before another process can start."),
                Caveat = description.Caveat,
                Recovered = recoveryDiagnostics,
                RecoveryRequired = true,
                Preview = preview,
            };
        }

        foreach (var stage in proposal.Stages)
            proposal.Approve(stage.Id);

        // Approved extensions prepare side effects (for example patching files) after recovery is
        // established and before any hook or the main process can start. A failure refuses the
        // launch while no process effect exists.
        if (extensionContext is not null)
        {
            foreach (var extension in registeredExtensions)
            {
                authorizeExtension?.Invoke(extension, "launch");
                try
                {
                    await extension.PrepareAsync(extensionContext, description, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Result(route, consent) with
                    {
                        Refusal = new LaunchRefusal(
                            "launch.extension-failed",
                            $"Launch extension '{extension.Id}' failed to prepare the launch.",
                            ex.Message),
                        Caveat = description.Caveat,
                        Recovered = recoveryDiagnostics,
                        Preview = preview,
                    };
                }
            }
        }

        // A pre-launch hook gates the launch: a non-zero exit means the environment the user asked
        // for is not ready, so the main process must not start and no post-exit hook runs.
        foreach (var (hookStep, hook) in plan.Pre)
        {
            var hookOutcome = await session.Supervisor
                .Bind(operation, hookStep)
                .StartAsync(HookSpec(hook), ct);
            if (!hookOutcome.Successful)
                return HookFailure(
                    route, consent, description, preview, recoveryDiagnostics, hook, hookOutcome);
        }

        PlayHandle? play = null;
        using var heartbeatCts = new CancellationTokenSource();
        Task? heartbeat = null;
        ProcessOutcome outcome;
        var launchStartedAt = DateTimeOffset.UtcNow;
        try
        {
            play = await BeginPlayAsync(route, description, operation, detach, ct);
            if (play is not null && play.Tracking == PlayTracking.Supervised)
                heartbeat = HeartbeatLoopAsync(play.Session.SessionId, heartbeatCts.Token);
            var starter = new ApprovedStarter(
                session.Supervisor.Bind(operation, plan.Main),
                runnerDescription,
                description,
                detach);
            outcome = await route.Runner.StartAsync(
                route.Subject,
                request,
                runnerDescription,
                starter,
                ct);
        }
        catch (Exception exception)
        {
            if (play is not null)
                await FailPlayAsync(play.Session.SessionId, exception.Message);
            throw;
        }
        finally
        {
            heartbeatCts.Cancel();
            if (heartbeat is not null)
                await heartbeat;
        }

        if (play is not null)
            await CompletePlayAsync(play, outcome);
        if (!detach)
        {
            await RecordSessionOutputAsync(
                route, description, operation, play, outcome, launchStartedAt);
            await NotifySessionStoppedAsync(route, description, operation, outcome)
                .ConfigureAwait(false);
        }

        // Post-exit hooks run only once the main process actually started; a launch that never
        // started has no exit to react to. A failing post-exit hook does not unstart the game, but
        // it does make the launch unsuccessful and is reported so a script can see it.
        string? hookDiagnostics = null;
        var successful = outcome.Successful;
        if (outcome.Started)
        {
            foreach (var (hookStep, hook) in plan.Post)
            {
                var hookOutcome = await session.Supervisor
                    .Bind(operation, hookStep)
                    .StartAsync(HookSpec(hook), ct);
                if (!hookOutcome.Successful)
                {
                    successful = false;
                    hookDiagnostics = $"{hook.Label} failed: "
                        + (hookOutcome.Error ?? ProcessDiagnostics(hookOutcome) ?? "non-zero exit");
                    break;
                }
            }
        }

        return new ApplicationLaunchResult(
            route.Source,
            route.Subject,
            Approved: true,
            outcome.Started,
            successful,
            outcome.ExitCode,
            outcome.Error,
            consent,
            description.Caveat,
            recoveryDiagnostics,
            Diagnostics: hookDiagnostics
                ?? (outcome.Started && !outcome.Successful ? ProcessDiagnostics(outcome) : null))
        {
            Preview = preview,
            SessionId = outcome.SessionId,
            Detached = detach,
        };
    }

    private async Task NotifySessionStoppedAsync(
        RoutedLaunch route,
        LaunchDescription description,
        OperationId operation,
        ProcessOutcome outcome)
    {
        var observer = Volatile.Read(ref _sessionStopObserver);
        if (observer is null)
            return;
        SessionStopRun? run = null;
        var registered = false;
        try
        {
            var instanceId = !string.IsNullOrWhiteSpace(description.Play?.InstanceId)
                ? description.Play!.InstanceId!
                : route.Subject.Id;
            var endedAt = DateTimeOffset.UtcNow;
            var captureOrdinal = 0L;
            var ordinalProvider = Volatile.Read(ref _sessionStopOrdinalProvider);
            if (ordinalProvider is not null)
                captureOrdinal = await ReserveStopOrdinalAsync(ordinalProvider).ConfigureAwait(false);
            var stop = new LaunchSessionStop(
                GameIdFor(route, description),
                instanceId,
                outcome.SessionId ?? operation.Value,
                outcome.ExitCode,
                endedAt)
            {
                CaptureOrdinal = captureOrdinal,
            };
            run = new SessionStopRun();
            lock (_sessionStopGate)
            {
                if (_sessionStopShutdown)
                {
                    run.Cancellation.Dispose();
                    return;
                }
                var activeRun = run;
                _sessionStopRuns.Add(activeRun);
                registered = true;
                activeRun.Task = Task.Run(async () =>
                {
                    try
                    {
                        await observer(stop, activeRun.Cancellation.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        lock (_sessionStopGate)
                            _sessionStopRuns.Remove(activeRun);
                        activeRun.Cancellation.Dispose();
                    }
                });
            }
            await run.Task.WaitAsync(SessionStopHookTimeout).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Session-stop diagnostics are observability; a synchronous throw, hook failure or
            // slow completion never changes the launch result or blocks post-exit hooks.
            if (run is not null)
            {
                if (registered)
                    ObserveHookFailure(run.Task);
                else
                    run.Cancellation.Dispose();
            }
        }
    }

    /// <summary>Cancels background session-stop captures during host/generation shutdown without
    /// waiting; faults are observed so a slow observer cannot leak unobserved task exceptions.</summary>
    internal void CancelSessionStopObservers()
    {
        var tasks = CancelSessionStopObserversCore();
        foreach (var task in tasks)
            ObserveHookFailure(task);
    }

    /// <summary>Cancels background session-stop captures on shutdown and waits at most
    /// <see cref="SessionStopShutdownTimeout"/> for them to complete. Returns true when every
    /// observer is done; false means callers must keep modules/host alive and defer disposal
    /// until <see cref="WaitForActiveSessionStopObserversAsync"/> completes.</summary>
    internal async Task<bool> ShutdownSessionStopObserversAsync()
    {
        var tasks = CancelSessionStopObserversCore();
        if (tasks.Length == 0)
            return true;
        var completion = Task.WhenAll(tasks);
        try
        {
            await completion.WaitAsync(SessionStopShutdownTimeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            ObserveHookFailure(completion);
            return false;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return true;
        }
    }

    /// <summary>Waits until every currently tracked session-stop observer task has actually
    /// completed, observing non-OOM failures. Used by deferred teardown after the bounded shutdown
    /// wait expired so modules and host resources are never disposed underneath running code.</summary>
    internal async Task WaitForActiveSessionStopObserversAsync()
    {
        Task[] tasks;
        lock (_sessionStopGate)
            tasks = _sessionStopRuns.Select(run => run.Task).ToArray();
        if (tasks.Length == 0)
            return;
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    /// <summary>Number of background session-stop observer tasks that have not completed yet.
    /// Exposed for lifecycle tests and diagnostics.</summary>
    internal int ActiveSessionStopObservers
    {
        get
        {
            lock (_sessionStopGate)
                return _sessionStopRuns.Count;
        }
    }

    private Task[] CancelSessionStopObserversCore()
    {
        SessionStopRun[] runs;
        Task[] tasks;
        lock (_sessionStopGate)
        {
            _sessionStopShutdown = true;
            runs = _sessionStopRuns.ToArray();
            tasks = runs.Select(run => run.Task).ToArray();
        }
        foreach (var run in runs)
        {
            try
            {
                run.Cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        return tasks;
    }

    private static async Task<long> ReserveStopOrdinalAsync(Func<long> provider)
    {
        Task<long>? reservation = null;
        try
        {
            reservation = Task.Run(provider);
            return await reservation.WaitAsync(SessionStopOrdinalTimeout).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (reservation is not null)
                ObserveHookFailure(reservation);
            return 0;
        }
    }

    private static void ObserveHookFailure(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }
        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RecordSessionOutputAsync(
        RoutedLaunch route,
        LaunchDescription description,
        OperationId operation,
        PlayHandle? play,
        ProcessOutcome outcome,
        DateTimeOffset launchStartedAt)
    {
        if (_sessionOutputs is null)
            return;
        try
        {
            var output = new LaunchSessionOutput(
                GameIdFor(route, description),
                description.Play?.InstanceId ?? route.Subject.Id,
                outcome.SessionId ?? operation.Value,
                string.Empty,
                outcome.ExitCode,
                play?.Session.StartedAt ?? launchStartedAt,
                DateTimeOffset.UtcNow,
                outcome.Error);
            await _sessionOutputs.RecordAsync(
                output,
                outcome.StandardOutput,
                outcome.StandardError,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Capturing output is observability, never a launch result gate.
        }
    }

    private async Task<PlayHandle?> BeginPlayAsync(
        RoutedLaunch route,
        LaunchDescription description,
        OperationId operation,
        bool detach,
        CancellationToken ct)
    {
        if (_playTracker is null)
            return null;
        var descriptor = description.Play;
        var tracking = detach
            ? descriptor?.Tracking == PlayTracking.External
                ? PlayTracking.External
                : PlayTracking.Detached
            : descriptor?.Tracking
                ?? (description.Ownership == ProcessOwnership.Platform
                    ? PlayTracking.Supervised
                    : PlayTracking.Detached);
        if (tracking == PlayTracking.External)
            return null;

        var gameId = GameIdFor(route, description);
        var start = new PlaySessionStart(
            gameId,
            descriptor?.GameName ?? gameId,
            SessionId: operation.Value,
            InstanceId: descriptor?.InstanceId ?? route.Subject.Id,
            InstanceName: descriptor?.InstanceName ?? route.Subject.Id,
            AccountId: descriptor?.AccountId,
            Version: descriptor?.Version,
            Loader: descriptor?.Loader,
            Source: PlaySessionSources.Kernel,
            Tracking: tracking == PlayTracking.Supervised
                ? PlayTrackingModes.Supervised
                : PlayTrackingModes.Detached,
            StartedAt: DateTimeOffset.UtcNow,
            NativeRichPresence: descriptor?.NativeRichPresence ?? false);
        try
        {
            var session = await _playTracker.BeginAsync(start, ct);
            return new PlayHandle(session, tracking);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A play-time write is observability, never a launch gate. A broken stats store must
            // not stop the game the person already approved.
            return null;
        }
    }

    private static string GameIdFor(RoutedLaunch route, LaunchDescription description)
    {
        if (!string.IsNullOrWhiteSpace(description.Play?.GameId))
            return description.Play.GameId;
        var kind = route.Subject.Kind;
        var separator = kind.IndexOf('/');
        return separator > 0 ? kind[..separator] : kind;
    }

    private async Task CompletePlayAsync(PlayHandle handle, ProcessOutcome outcome)
    {
        if (_playTracker is null)
            return;
        try
        {
            if (!outcome.Started)
            {
                await FinishPlayAsync(
                    handle.Session.SessionId,
                    PlaySessionStates.Failed,
                    endedAt: DateTimeOffset.UtcNow,
                    duration: TimeSpan.Zero,
                    exitCode: outcome.ExitCode,
                    error: outcome.Error ?? "The game process did not start.",
                    started: false,
                    successful: false);
                return;
            }

            if (outcome.ProcessId is { } processId)
            {
                await _playTracker.AttachProcessAsync(
                    handle.Session.SessionId,
                    processId,
                    outcome.ProcessStartedAt,
                    CancellationToken.None);
            }

            // A detached launch returns as soon as the OS accepted the process. The daemon's
            // reconciler owns its terminal event; writing a zero-second session here would be a lie.
            if (handle.Tracking == PlayTracking.Detached)
            {
                if (outcome.ProcessId is null)
                {
                    await FinishPlayAsync(
                        handle.Session.SessionId,
                        PlaySessionStates.Failed,
                        endedAt: DateTimeOffset.UtcNow,
                        duration: TimeSpan.Zero,
                        exitCode: outcome.ExitCode,
                        error: outcome.Error ?? "The detached process has no observable pid.",
                        started: false,
                        successful: false);
                }

                return;
            }

            var state = outcome.Successful
                ? PlaySessionStates.Exited
                : IsCancellation(outcome.Error)
                    ? PlaySessionStates.Stopped
                    : PlaySessionStates.Failed;
            await FinishPlayAsync(
                handle.Session.SessionId,
                state,
                endedAt: DateTimeOffset.UtcNow,
                duration: outcome.Duration,
                exitCode: outcome.ExitCode,
                error: outcome.Error,
                started: true,
                successful: outcome.Successful);
        }
        catch (Exception)
        {
            // See BeginPlayAsync: observability must not rewrite a completed launch.
        }
    }

    private async Task FailPlayAsync(string sessionId, string error)
    {
        if (_playTracker is null)
            return;
        try
        {
            await FinishPlayAsync(
                sessionId,
                PlaySessionStates.Failed,
                endedAt: DateTimeOffset.UtcNow,
                duration: null,
                exitCode: null,
                error: error,
                started: false,
                successful: false);
        }
        catch (Exception)
        {
            // The launch exception is the authoritative failure.
        }
    }

    private async Task FinishPlayAsync(
        string sessionId,
        string state,
        DateTimeOffset endedAt,
        TimeSpan? duration,
        int? exitCode,
        string? error,
        bool started,
        bool successful)
    {
        if (_playTracker is null)
            return;
        await _playTracker.FinishAsync(
            sessionId,
            new PlaySessionFinish(
                state,
                EndedAt: endedAt,
                Duration: duration,
                ExitCode: exitCode,
                Error: error,
                Started: started,
                Successful: successful),
            CancellationToken.None);
    }

    private async Task HeartbeatLoopAsync(string sessionId, CancellationToken ct)
    {
        if (_playTracker is null)
            return;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct))
                await _playTracker.HeartbeatAsync(sessionId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // A heartbeat is best-effort; the supervised duration is still authoritative.
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool IsCancellation(string? error) =>
        error?.Contains("cancel", StringComparison.OrdinalIgnoreCase) == true;

    private sealed record PlayHandle(PlaySession Session, PlayTracking Tracking);

    /// <summary>An aborted launch whose pre-launch hook exited non-zero: nothing owned by the game
    /// started, so it reads as an approved launch that did not start, with the hook's own tail as
    /// the diagnostic a human reads to see why.</summary>
    private static ApplicationLaunchResult HookFailure(
        RoutedLaunch route,
        string consent,
        LaunchDescription description,
        LaunchPreview preview,
        IReadOnlyList<string> recoveryDiagnostics,
        LaunchHook hook,
        ProcessOutcome outcome) => new(
            route.Source,
            route.Subject,
            Approved: true,
            Started: false,
            Successful: false,
            ExitCode: null,
            Error: $"{hook.Label} failed, so the launch was aborted before the process started.",
            consent,
            description.Caveat,
            recoveryDiagnostics,
            Diagnostics: outcome.Error ?? ProcessDiagnostics(outcome))
        {
            Preview = preview,
        };

    /// <summary>A bounded tail of what a failed process wrote, so an operator sees why it exited
    /// rather than a bare code. Standard error first, since that is where a crashed runtime reports;
    /// standard output only when there was no error. Never surfaced for a successful process.</summary>
    private static string? ProcessDiagnostics(ProcessOutcome outcome)
    {
        const int max = 4000;
        var text = !string.IsNullOrWhiteSpace(outcome.StandardError)
            ? outcome.StandardError
            : outcome.StandardOutput;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.TrimEnd();
        return text.Length <= max ? text : "…" + text[^max..];
    }

    private async Task<LaunchRefusal?> UninstalledAsync(RoutedLaunch route, CancellationToken ct)
    {
        var claimsInstall = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Any(item => item.Source == route.Source
                && string.Equals(item.Value.Kind, route.Subject.Kind, StringComparison.Ordinal)
                && item.Value.Aspects.Contains(Aspects.Reconcilable));
        if (!claimsInstall)
            return null;

        try
        {
            var inspection = await _reconciliation.InspectAsync(
                new ReconciliationTarget(route.Subject.Id, route.Subject.Kind), ct);
            return inspection.IsSatisfied
                ? null
                : new LaunchRefusal(
                    "launch.not-installed",
                    $"'{route.Subject.Id}' is not installed: {inspection.Unsatisfied.Count} of "
                    + $"{inspection.Planned} planned step(s) are not in place, the first being "
                    + $"{inspection.Unsatisfied[0]}. Run: plan apply {route.Subject.Id} --kind "
                    + $"{route.Subject.Kind} --allow-sources all",
                    $"rl plan apply {route.Subject.Id} --kind {route.Subject.Kind} "
                    + "--allow-sources all");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new LaunchRefusal(
                "launch.not-installed",
                $"whether '{route.Subject.Id}' is installed could not be established, so "
                + $"nothing was started: {ex.Message}");
        }
    }

    private static readonly SubjectRouteNaming LaunchNaming = new(
        CodePrefix: "launch",
        NoProvider: "no installed ecosystem offers the process verb, so there is nothing to start",
        UnknownKindLead: "no installed process-capable ecosystem declares the kind",
        AmbiguousLead: "several installed ecosystems claim the process verb",
        AmbiguousTail: "name one unambiguous kind with --kind so the process is never chosen by registration order",
        MissingExportNoun: "process runner",
        DeclaredAs: "launchable",
        MissingExportCode: "missing-runner",
        NoProviderNext: "Install a game module or sign the local module for pinned trust.");

    private static readonly SubjectRouteNaming LaunchStorageNaming = new(
        CodePrefix: "launch",
        NoProvider: LaunchNaming.NoProvider,
        UnknownKindLead: LaunchNaming.UnknownKindLead,
        AmbiguousLead: LaunchNaming.AmbiguousLead,
        AmbiguousTail: LaunchNaming.AmbiguousTail,
        MissingExportNoun: "storage boundary provider",
        MissingExportHint: "filesystem authority cannot be inferred from a subject id",
        MissingExportCode: "missing-storage");

    private LaunchResolution Resolve(LaunchTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var runner = _router.Resolve<ILaunchable>(
            target.Subject, target.Kind, Aspects.Launchable, LaunchNaming);
        if (runner.Refusal is { } runnerRefusal)
            return LaunchResolution.Refused(Translate(runnerRefusal));
        var runnerRoute = runner.Route!;

        var storage = _router.Resolve<IStorageBoundaryProvider>(
            target.Subject, target.Kind, Aspects.Launchable, LaunchStorageNaming,
            source: runnerRoute.Source);
        if (storage.Refusal is { } storageRefusal)
            return LaunchResolution.Refused(Translate(storageRefusal));

        return LaunchResolution.Resolved(new RoutedLaunch(
            runnerRoute.Source,
            runnerRoute.Subject,
            runnerRoute.Service,
            storage.Route!.Service));
    }

    private static LaunchRefusal Translate(SubjectRouteRefusal refusal) =>
        new(refusal.Code, refusal.Message, refusal.Next);

    private (IReadOnlyList<LaunchSecretLease> Leases, LaunchRefusal? Refusal) MintSecrets(
        IReadOnlyList<LaunchSecretMaterial> materials,
        RoutedLaunch route,
        OperationId operation)
    {
        if (materials.Count == 0)
            return ([], null);

        // Validate the whole set before touching a source vault. A duplicate placeholder or an
        // expired material must refuse the launch without consuming any provider secret.
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        foreach (var material in materials)
        {
            if (material is null
                || material.Source is null
                || string.IsNullOrWhiteSpace(material.Reference.Value))
            {
                return ([], new LaunchRefusal(
                    "launch.credential-invalid",
                    "Every launch credential needs a source and a reference."));
            }
            if (string.IsNullOrWhiteSpace(material.Placeholder))
            {
                return ([], new LaunchRefusal(
                    "launch.credential-invalid",
                    "Every launch credential needs a placeholder."));
            }
            if (!placeholders.Add(material.Placeholder))
            {
                return ([], new LaunchRefusal(
                    "launch.credential-invalid",
                    "Launch credentials must use distinct placeholders."));
            }
            if (material.ExpiryUtc is { } expiry && expiry <= now)
            {
                return ([], new LaunchRefusal(
                    "launch.credential-expired",
                    "The launch credential has expired."));
            }
        }

        var leases = new List<LaunchSecretLease>(materials.Count);
        try
        {
            foreach (var material in materials)
            {
                var lifetime = material.ExpiryUtc is { } expiry
                    ? expiry - now
                    : TimeSpan.FromMinutes(1);
                if (lifetime <= TimeSpan.Zero)
                {
                    return ([], new LaunchRefusal(
                        "launch.credential-expired",
                        "The launch credential has expired."));
                }
                leases.Add(_secrets.Mint(
                    material.Provider,
                    material.Source,
                    material.Reference,
                    material.Placeholder,
                    route.Source,
                    operation.Value,
                    lifetime));
            }
            return (leases, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            for (var i = leases.Count - 1; i >= 0; i--)
                leases[i].Dispose();
            return ([], new LaunchRefusal("launch.credential-expired", ex.Message));
        }
    }

    // The ordered steps of one launch operation: any pre-launch hooks, the main process, then any
    // post-exit hooks. Each is its own journalled, capability-granted process; a hook is a sibling
    // of the game, not a shell the kernel runs blind.
    private static LaunchPlan Plan(OperationId operation, LaunchDescription description)
    {
        var pre = (description.PreLaunch ?? [])
            .Select((hook, i) => (
                Step(new StepId($"{operation.Value}#pre{i}"), hook.Executable, hook.WorkingArea, hook.Areas),
                hook))
            .ToArray();
        var post = (description.PostExit ?? [])
            .Select((hook, i) => (
                Step(new StepId($"{operation.Value}#post{i}"), hook.Executable, hook.WorkingArea, hook.Areas),
                hook))
            .ToArray();
        var main = Step(
            new StepId(operation.Value), description.Executable, description.WorkingArea, description.Areas);

        var all = new List<StepEnvelope>(pre.Length + 1 + post.Length);
        all.AddRange(pre.Select(item => item.Item1));
        all.Add(main);
        all.AddRange(post.Select(item => item.Item1));

        var processes = pre.Select(item => item.hook.Executable)
            .Append(description.Executable)
            .Concat(post.Select(item => item.hook.Executable))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new LaunchPlan(pre, main, post, all, processes);
    }

    // Journal outcomes close earlier intents by step id, so process invocations must not share one.
    private static StepEnvelope Step(
        StepId id, string executable, string workingArea, IReadOnlyDictionary<string, string> areas) =>
        new(
            id,
            [
                new Effect("proc", executable, Write: true),
                .. areas.Values
                    .Append(workingArea)
                    .Distinct(StringComparer.Ordinal)
                    .Select(area => new Effect("fs", area, Write: false)),
            ],
            Reversibility.Irreversible,
            Interruptible: false,
            new Payload("re.application/process@1", default));

    // A hook deliberately carries no launch secret: it is the person's own command, and the game's
    // scoped credential must never reach it.
    private static ProcessSpec HookSpec(LaunchHook hook) => new(
        hook.Executable,
        hook.Arguments,
        hook.WorkingArea,
        hook.Areas,
        hook.Environment,
        new Dictionary<string, SecretRef>(StringComparer.Ordinal),
        WaitForExit: true,
        new Dictionary<string, string>(StringComparer.Ordinal),
        ProcessOwnership.Platform);

    // One consent text per stage; irreversible launch steps each form their own stage, so a launch
    // with hooks shows a line per process a human is asked to allow.
    private static string Consent(Proposal proposal, IReadOnlyList<string> extensionIds)
    {
        var text = string.Join("\n", proposal.Stages.Select(stage => proposal.ConsentText(stage.Id)));
        return extensionIds.Count == 0
            ? text
            : text + "\nlaunch extensions: " + string.Join(", ", extensionIds);
    }

    private static bool HasProcessChange(LaunchDescription baseline, LaunchDescription effective) =>
        !string.Equals(baseline.Executable, effective.Executable, StringComparison.Ordinal)
        || !string.Equals(baseline.WorkingArea, effective.WorkingArea, StringComparison.Ordinal)
        || !baseline.Arguments.SequenceEqual(effective.Arguments, StringComparer.Ordinal)
        || !SameContent(baseline.Areas, effective.Areas)
        || !SameContent(baseline.Environment, effective.Environment);

    private static bool SameContent<T>(
        IReadOnlyDictionary<string, T> requested,
        IReadOnlyDictionary<string, T> expected) =>
        requested.Count == expected.Count && requested.All(pair =>
            expected.TryGetValue(pair.Key, out var value)
            && EqualityComparer<T>.Default.Equals(pair.Value, value));

    private static ApplicationLaunchResult Result(RoutedLaunch route, string consent) => new(
        route.Source,
        route.Subject,
        Approved: false,
        Started: false,
        Successful: false,
        ExitCode: null,
        Error: null,
        consent,
        Caveat: null,
        Recovered: []);

    private static ApplicationLaunchResult Refused(RoutedLaunch route, LaunchRefusal refusal) =>
        Result(route, string.Empty) with { Refusal = refusal };

    private static ApplicationLaunchResult Refused(LaunchRefusal refusal) => new(
        new PluginId("re.launch"),
        new EntityRef("launch", "unresolved"),
        Approved: false,
        Started: false,
        Successful: false,
        ExitCode: null,
        Error: null,
        Consent: string.Empty,
        Caveat: null,
        Recovered: [],
        Refusal: refusal);

    private static LaunchPreview Preview(
        RoutedLaunch route,
        LaunchDescription description,
        IReadOnlyList<StepEnvelope> steps,
        string consent) => new(
            route.Source,
            route.Subject,
            description,
            steps.SelectMany(step => step.Effects).ToArray(),
            consent,
            description.Caveat);

    private static string? DescriptionProblem(LaunchDescription? description)
    {
        if (description is null)
            return "the runner returned no launch description";
        if (string.IsNullOrWhiteSpace(description.Executable))
            return "the launch description has no executable";
        if (string.IsNullOrWhiteSpace(description.WorkingArea))
            return "the launch description has no working area";
        if (description.Arguments is null || description.Areas is null
            || description.Secrets is null || description.Environment is null)
            return "the launch description has a null collection";
        if (description.Arguments.Any(argument => argument is null)
            || description.Areas.Any(pair => pair.Key is null || pair.Value is null)
            || description.Secrets.Any(pair => pair.Key is null)
            || description.Environment.Any(pair => pair.Key is null || pair.Value is null))
            return "the launch description has a null entry";
        if (HooksProblem(description.PreLaunch) is { } pre)
            return "pre-launch " + pre;
        if (HooksProblem(description.PostExit) is { } post)
            return "post-exit " + post;
        return null;
    }

    private static string? HooksProblem(IReadOnlyList<LaunchHook>? hooks)
    {
        if (hooks is null)
            return null;
        foreach (var hook in hooks)
        {
            if (hook is null)
                return "contains a null hook";
            if (string.IsNullOrWhiteSpace(hook.Executable)
                || string.IsNullOrWhiteSpace(hook.WorkingArea))
                return $"hook '{hook.Label}' has no executable or working area";
            if (hook.Arguments is null || hook.Areas is null || hook.Environment is null)
                return $"hook '{hook.Label}' has a null collection";
            if (hook.Arguments.Any(argument => argument is null)
                || hook.Areas.Any(pair => pair.Key is null || pair.Value is null)
                || hook.Environment.Any(pair => pair.Key is null || pair.Value is null))
                return $"hook '{hook.Label}' has a null entry";
        }
        return null;
    }

    private static bool Contains(string? input, string placeholder) =>
        input?.Contains(placeholder, StringComparison.Ordinal) == true;

    private static bool ContainsAny(IReadOnlyList<string>? inputs, string placeholder) =>
        inputs is not null && inputs.Any(input => Contains(input, placeholder));

    private static string? LaunchArgumentsProblem(IReadOnlyList<string>? arguments)
    {
        if (arguments is null)
            return null;
        if (arguments.Count > MaxLaunchArguments)
            return $"The launch request carries more than {MaxLaunchArguments} argument overrides.";
        foreach (var argument in arguments)
        {
            if (argument is null || argument.Length > MaxLaunchArgumentLength)
                return $"A launch argument override is missing or longer than {MaxLaunchArgumentLength} characters.";
            foreach (var character in argument)
            {
                if (character == '\0' || char.IsControl(character))
                    return "A launch argument override contains a control character.";
            }
        }
        return null;
    }

    private static LaunchDescription Snapshot(LaunchDescription description) => description with
    {
        Arguments = Array.AsReadOnly(description.Arguments.ToArray()),
        Areas = description.Areas.ToFrozenDictionary(StringComparer.Ordinal),
        Environment = description.Environment.ToFrozenDictionary(StringComparer.Ordinal),
        Secrets = description.Secrets.ToFrozenDictionary(StringComparer.Ordinal),
        PreLaunch = SnapshotHooks(description.PreLaunch),
        PostExit = SnapshotHooks(description.PostExit),
    };

    private static IReadOnlyList<LaunchHook>? SnapshotHooks(IReadOnlyList<LaunchHook>? hooks) =>
        hooks is null ? null : Array.AsReadOnly(hooks.Select(hook => hook with
        {
            Arguments = Array.AsReadOnly(hook.Arguments.ToArray()),
            Areas = hook.Areas.ToFrozenDictionary(StringComparer.Ordinal),
            Environment = hook.Environment.ToFrozenDictionary(StringComparer.Ordinal),
        }).ToArray());

    // Only the host may change ownership, for an explicit or daemon-default detach. The ecosystem
    // must reproduce exactly the description it was handed, including its re-resolution checks;
    // the approved effective description is substituted only at the process boundary so a launch
    // extension can change the executable, arguments, environment or areas without game edits.
    private sealed class ApprovedStarter(
        IProcessStarter inner,
        LaunchDescription expected,
        LaunchDescription approved,
        bool detach) : IProcessStarter
    {
        private int _used;

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _used, 1) != 0)
                throw new InvalidOperationException("the launch already reached its process boundary");

            if (!string.Equals(spec.Executable, expected.Executable, StringComparison.Ordinal)
                || !string.Equals(spec.WorkingArea, expected.WorkingArea, StringComparison.Ordinal)
                || spec.Ownership != expected.Ownership
                || spec.WaitForExit != (expected.Ownership == ProcessOwnership.Platform)
                || !spec.ScrubSensitiveEnvironment
                || !spec.Arguments.SequenceEqual(expected.Arguments, StringComparer.Ordinal)
                || !SameContent(spec.Areas, expected.Areas)
                || !SameContent(spec.Environment, expected.Environment)
                || !SameContent(spec.Secrets, expected.Secrets))
            {
                return Task.FromResult(new ProcessOutcome(false, false, null, null, null,
                    "launch.process-not-approved", TimeSpan.Zero));
            }

            return inner.StartAsync(new ProcessSpec(approved.Executable, approved.Arguments,
                approved.WorkingArea, approved.Areas, approved.Environment, approved.Secrets,
                WaitForExit: !detach && approved.Ownership == ProcessOwnership.Platform,
                spec.Censor.ToFrozenDictionary(StringComparer.Ordinal),
                detach ? ProcessOwnership.Detached : approved.Ownership), ct);
        }
    }

    private sealed record RoutedLaunch(
        PluginId Source,
        EntityRef Subject,
        ILaunchable Runner,
        IStorageBoundaryProvider Storage);

    private sealed record LaunchResolution(RoutedLaunch? Route, LaunchRefusal? Refusal)
    {
        public static LaunchResolution Resolved(RoutedLaunch route) => new(route, null);
        public static LaunchResolution Refused(LaunchRefusal refusal) => new(null, refusal);
    }

    private readonly record struct LaunchPlan(
        IReadOnlyList<(StepEnvelope Step, LaunchHook Hook)> Pre,
        StepEnvelope Main,
        IReadOnlyList<(StepEnvelope Step, LaunchHook Hook)> Post,
        IReadOnlyList<StepEnvelope> All,
        IReadOnlyList<string> Processes);
}
