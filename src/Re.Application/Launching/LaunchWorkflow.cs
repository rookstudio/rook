using Re.Abi;
using Re.Application.Reconciliation;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Launching;

/// <summary>Routes launchable subjects through explicit consent and kernel supervision.</summary>
public sealed class LaunchWorkflow
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;
    private readonly ReconciliationWorkflow _reconciliation;
    private readonly LaunchSecretBroker _secrets;
    private readonly Func<string> _operationNonce;
    private readonly SubjectRouter _router;

    /// <summary>Creates a launch workflow over the host and kernel surroundings.</summary>
    public LaunchWorkflow(
        PluginHost host,
        KernelWorkspace? workspace = null,
        ReconciliationWorkflow? reconciliation = null,
        LaunchSecretBroker? secrets = null,
        Func<string>? operationNonce = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _workspace = workspace ?? KernelWorkspace.Default();
        _reconciliation = reconciliation ?? new ReconciliationWorkflow(host, _workspace);
        _secrets = secrets ?? new LaunchSecretBroker();
        _operationNonce = operationNonce ?? (() => Guid.NewGuid().ToString("N"));
        _router = new SubjectRouter(_host);
    }

    /// <summary>Describes and, after explicit approval, starts one subject.</summary>
    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        CancellationToken ct = default) => LaunchCoreAsync(input, null, ct);

    /// <summary>Starts one subject with provider-owned material projected to a launch-only secret.</summary>
    public Task<ApplicationLaunchResult> LaunchAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial secret,
        CancellationToken ct = default) => LaunchCoreAsync(input, secret, ct);

    private async Task<ApplicationLaunchResult> LaunchCoreAsync(
        ApplicationLaunchRequest input,
        LaunchSecretMaterial? secret,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var resolution = Resolve(input.Target);
        if (resolution.Refusal is { } resolutionRefusal)
            return Refused(resolutionRefusal);
        var route = resolution.Route!;
        var request = new LaunchRequest(
            input.Identity,
            input.Executable,
            input.Offline,
            input.ServerAddress,
            input.ServerPort);
        LaunchDescription description;
        try
        {
            description = await route.Runner.DescribeAsync(route.Subject, request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Refused(route, new LaunchRefusal(
                "launch.undescribable",
                "No process effect can be proposed until the launch is describable.",
                ex.Message));
        }

        var storage = await SubjectRouter.DescribeStorageAsync(route.Storage, route.Subject, ct);
        var operation = new OperationId(
            $"process:{route.Subject.Kind}:{route.Subject.Id}:{_operationNonce()}");
        if (await UninstalledAsync(route, ct) is { } installationRefusal)
            return Refused(route, installationRefusal);
        if (!input.AllowLaunch)
        {
            var dryPlan = Plan(operation, description);
            var dryProposal = new Proposal(operation, dryPlan.All);
            var dryConsent = Consent(dryProposal);
            return Result(route, dryConsent) with
            {
                Preview = Preview(route, description, dryPlan.All, dryConsent),
            };
        }

        if (secret is not null && description.Secrets.Count != 0)
        {
            return Refused(route, new LaunchRefusal(
                "launch.secret-conflict",
                "A scoped launch credential cannot be combined with consumer-owned secrets."));
        }

        var (secretLease, secretRefusal) = MintSecret(secret, route, operation);
        if (secretRefusal is { } refusal)
            return Refused(route, refusal);
        using var lease = secretLease;
        if (secretLease is not null)
        {
            description = description with
            {
                Secrets = new Dictionary<string, SecretRef>(description.Secrets, StringComparer.Ordinal)
                {
                    [secretLease.Placeholder] = secretLease.Alias,
                },
            };
        }

        // A launch is one operation whose steps run in order: any pre-launch hooks, the main
        // process, then any post-exit hooks. Each is a declared, journalled process the supervisor
        // grants and starts on its own single-use boundary — a hook is not ReLib's blind shell but a
        // kernel step exactly like the game, save that it carries no launch secret.
        var plan = Plan(operation, description);
        var proposal = new Proposal(operation, plan.All);
        var consent = Consent(proposal);
        var preview = Preview(route, description, plan.All, consent);

        await using var session = new KernelSession(
            _workspace,
            storage.WritableRoots,
            storage.Seals,
            grantedProcesses: plan.Processes,
            secrets: secretLease?.Vault ?? _host.SecretsFor(route.Source));

        var recovered = await session.RecoverAsync(ct);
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

        var outcome = await route.Runner.StartAsync(
            route.Subject,
            request,
            description,
            session.Supervisor.Bind(operation, plan.Main),
            ct);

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
        };
    }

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

    private (LaunchSecretLease? Lease, LaunchRefusal? Refusal) MintSecret(
        LaunchSecretMaterial? secret,
        RoutedLaunch route,
        OperationId operation)
    {
        if (secret is null)
            return (null, null);
        if (secret.ExpiryUtc is { } expiry && expiry <= DateTimeOffset.UtcNow)
        {
            return (null, new LaunchRefusal(
                "launch.credential-expired",
                "The launch credential has expired."));
        }

        try
        {
            return (
                _secrets.Mint(
                    secret.Provider,
                    secret.Source,
                    secret.Reference,
                    secret.Placeholder,
                    route.Source,
                    operation.Value,
                    TimeSpan.FromMinutes(1)),
                null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, new LaunchRefusal("launch.credential-expired", ex.Message));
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
    private static string Consent(Proposal proposal) =>
        string.Join("\n", proposal.Stages.Select(stage => proposal.ConsentText(stage.Id)));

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
