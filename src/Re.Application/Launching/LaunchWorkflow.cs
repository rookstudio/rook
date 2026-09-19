using Re.Abi;
using Re.Application.Reconciliation;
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
        var route = Resolve(input.Target);
        var request = new LaunchRequest(input.Identity, input.Executable);
        LaunchDescription description;
        try
        {
            description = await route.Runner.DescribeAsync(route.Subject, request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Refused(
                route,
                "No process effect can be proposed until the launch is describable.",
                ex.Message);
        }

        var storage = await DescribeStorageAsync(route, ct);
        var operation = new OperationId(
            $"process:{route.Subject.Kind}:{route.Subject.Id}:{_operationNonce()}");
        if (await UninstalledAsync(route, ct) is { } installationRefusal)
            return Refused(route, "No process effect was approved.", installationRefusal);
        if (!input.AllowLaunch)
        {
            var dryStep = ProcessStep(operation, description);
            var dryProposal = new Proposal(operation, [dryStep]);
            return Result(route, dryProposal.ConsentText(dryProposal.Stages.Single().Id));
        }

        if (secret is not null && description.Secrets.Count != 0)
        {
            return Refused(
                route,
                "No process effect was approved.",
                "A scoped launch credential cannot be combined with consumer-owned secrets.");
        }

        LaunchSecretLease? secretLease;
        try
        {
            secretLease = MintSecret(secret, route, operation);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Refused(route, "No process effect was approved.", ex.Message);
        }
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

        var step = ProcessStep(operation, description);
        var proposal = new Proposal(operation, [step]);
        var stage = proposal.Stages.Single();
        var consent = proposal.ConsentText(stage.Id);

        await using var session = new KernelSession(
            _workspace,
            storage.WritableRoots,
            storage.Seals,
            grantedProcesses: [description.Executable],
            secrets: secretLease?.Vault ?? _host.SecretsFor(route.Source));

        var recovered = await session.RecoverAsync(ct);
        var recoveryDiagnostics = recovered.Steps
            .Select(item => $"{item.Step.Value}: {item.Case}")
            .ToArray();
        if (recovered.Steps.Any(item =>
            item.Case is RecoveryCase.Quarantined or RecoveryCase.Indeterminate))
        {
            return Refused(
                route,
                consent,
                "Launch is blocked because recovery requires a human decision before another process can start.") with
            {
                Caveat = description.Caveat,
                Recovered = recoveryDiagnostics,
                RecoveryRequired = true,
            };
        }

        proposal.Approve(stage.Id);
        var outcome = await route.Runner.StartAsync(
            route.Subject,
            request,
            description,
            session.Supervisor.Bind(operation, step),
            ct);
        return new ApplicationLaunchResult(
            route.Source,
            route.Subject,
            Approved: true,
            outcome.Started,
            outcome.Successful,
            outcome.ExitCode,
            outcome.Error,
            consent,
            description.Caveat,
            recoveryDiagnostics,
            Diagnostics: outcome.Started && !outcome.Successful
                ? ProcessDiagnostics(outcome)
                : null);
    }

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

    private async Task<string?> UninstalledAsync(RoutedLaunch route, CancellationToken ct)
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
                : $"'{route.Subject.Id}' is not installed: {inspection.Unsatisfied.Count} of "
                    + $"{inspection.Planned} planned step(s) are not in place, the first being "
                    + $"{inspection.Unsatisfied[0]}. Run: plan apply {route.Subject.Id} --kind "
                    + $"{route.Subject.Kind} --allow-sources all";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return $"whether '{route.Subject.Id}' is installed could not be established, so "
                + $"nothing was started: {ex.Message}";
        }
    }

    private RoutedLaunch Resolve(LaunchTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);
        var launchable = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => item.Value.Aspects.Contains(Aspects.Launchable))
            .ToArray();
        if (launchable.Length == 0)
            throw new InvalidOperationException(
                "no installed ecosystem claims the process verb, so there is nothing to start");

        var candidates = target.Kind is null
            ? launchable
            : launchable.Where(item => string.Equals(
                item.Value.Kind, target.Kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed process-capable ecosystem declares the kind '{target.Kind}' "
                + "(installed: "
                + string.Join(", ", launchable.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems claim the process verb ("
                + string.Join(", ", candidates.Select(item => $"'{item.Value.Kind}' from "
                    + $"'{item.Source.Value}'"))
                + "); name one unambiguous kind with --kind so the process is never chosen by "
                + "registration order");

        var selected = candidates[0];
        var services = _host.Services(selected.Source);
        if (services.GetService(typeof(ILaunchable)) is not ILaunchable runner)
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' launchable "
                + "but exports no process runner");
        if (services.GetService(typeof(IStorageBoundaryProvider))
            is not IStorageBoundaryProvider storage)
        {
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' owns '{selected.Value.Kind}' but exports no "
                + "storage boundary provider; filesystem authority cannot be inferred from a subject id");
        }

        return new RoutedLaunch(
            selected.Source,
            new EntityRef(selected.Value.Kind, target.Subject),
            runner,
            storage);
    }

    private LaunchSecretLease? MintSecret(
        LaunchSecretMaterial? secret,
        RoutedLaunch route,
        OperationId operation)
    {
        if (secret is null)
            return null;
        if (secret.ExpiryUtc is { } expiry && expiry <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("The launch credential has expired.");

        return _secrets.Mint(
            secret,
            route.Source,
            operation.Value,
            TimeSpan.FromMinutes(1));
    }

    private static async Task<SubjectStorage> DescribeStorageAsync(
        RoutedLaunch route,
        CancellationToken ct)
    {
        var declaration = await route.Storage.DescribeAsync(route.Subject, ct);
        return new SubjectStorage(
            declaration.WritableRoots.Where(root => root.Kind == "fs")
                .Select(root => root.Target)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            declaration.SealedSubtrees.Where(seal => seal.Kind == "fs")
                .Select(seal => new Seal(seal.Kind, seal.Prefix, seal.Reason))
                .ToArray());
    }

    // Journal outcomes close earlier intents by step id, so process invocations must not share one.
    private static StepEnvelope ProcessStep(OperationId operation, LaunchDescription description) =>
        new(
            new StepId(operation.Value),
            [
                new Effect("proc", description.Executable, Write: true),
                .. description.Areas.Values
                    .Append(description.WorkingArea)
                    .Distinct(StringComparer.Ordinal)
                    .Select(area => new Effect("fs", area, Write: false)),
            ],
            Reversibility.Irreversible,
            Interruptible: false,
            new Payload("re.application/process@1", default));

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

    private static ApplicationLaunchResult Refused(
        RoutedLaunch route,
        string consent,
        string refusal) => Result(route, consent) with { Refusal = refusal };

    private sealed record RoutedLaunch(
        PluginId Source,
        EntityRef Subject,
        ILaunchable Runner,
        IStorageBoundaryProvider Storage);

    private sealed record SubjectStorage(
        IReadOnlyList<string> WritableRoots,
        IReadOnlyList<Seal> Seals);
}
