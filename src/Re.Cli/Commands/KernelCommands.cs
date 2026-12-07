using Re.Abi;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what would happen: the apply pipeline minus the approval, so a dry-run cannot
/// drift from the real path.</summary>
[Command("re.cli/plan.show", Summary = "Show what applying would do, without writing the world or the journal")]
public sealed class PlanShowCommand : ICommand<PlanShowInput, PlanShowOutput>
{
    private readonly ReconciliationWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public PlanShowCommand(ReconciliationWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <summary>Creates the command over substituted host and kernel surroundings.</summary>
    public PlanShowCommand(
        PluginHost host, KernelWorkspace? workspace = null, IFetcher? fetcher = null)
        : this(new ReconciliationWorkflow(host, workspace, fetcher))
    {
    }

    /// <inheritdoc />
    public async Task<PlanShowOutput> HandleAsync(
        PlanShowInput input, IExecutionContext context, CancellationToken ct)
    {
        var plan = await _workflow.PlanAsync(
            new ReconciliationTarget(input.Subject, input.Kind), ct);
        return new PlanShowOutput(
            plan.Subject.Kind,
            plan.Subject.Id,
            plan.Stages.Select(stage => new StageRow(
                stage.Stage,
                stage.Steps,
                stage.PayloadBytes,
                stage.Irreversible,
                stage.Consent,
                stage.RefusalCodes)).ToArray(),
            plan.Reflink,
            plan.Sources.Select(source => new SourceRow(
                source.Kind, source.Prefix, source.Purpose)).ToArray());
    }
}

/// <summary>Input for <see cref="PlanShowCommand"/>.</summary>
/// <param name="Subject">The subject id to plan for.</param>
/// <param name="Kind">The subject kind, required when several reconcilable ecosystems are
/// installed.</param>
public sealed record PlanShowInput(
    [property: Argument("subject", help: "The subject to plan for.")] string Subject,
    [property: Option("--kind", help:
        "The subject kind, required when several reconcilable ecosystems are installed."),
        Completer(typeof(ReconcilableKindCompleter))]
    string? Kind = null);

/// <summary>One source an ecosystem declared it needs to reach, as a surface shows it.</summary>
/// <param name="Kind">The effect family, e.g. <c>net</c>.</param>
/// <param name="Prefix">The address prefix; everything under it, nothing beside it.</param>
/// <param name="Purpose">Why, in the ecosystem's own words.</param>
public sealed record SourceRow(string Kind, string Prefix, string Purpose);

/// <summary>One stage of a proposal, as a surface shows it.</summary>
/// <param name="Stage">Position in the proposal.</param>
/// <param name="Steps">How many steps it holds.</param>
/// <param name="Bytes">How many payload bytes it carries. Not how much lands in the world: a step
/// that fetches carries no payload, and its size is the source's business until the bytes arrive.</param>
/// <param name="Irreversible">Whether it cannot be undone.</param>
/// <param name="Consent">The consent text, authored by the kernel.</param>
/// <param name="Refusals">Diagnostic codes that would refuse it before the first byte.</param>
public sealed record StageRow(
    int Stage, int Steps, int Bytes, bool Irreversible, string Consent, IReadOnlyList<string> Refusals);

/// <summary>Output of <see cref="PlanShowCommand"/>.</summary>
/// <param name="Kind">The subject kind planned for.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Stages">The stages, in order.</param>
/// <param name="Reflink">Whether the storage area shares extents, i.e. whether deduplication is
/// real here.</param>
/// <param name="Sources">Where this ecosystem declared it needs to reach; consent for these is asked
/// for at apply time, so showing them is how a person learns what they will be asked.</param>
public sealed record PlanShowOutput(
    string Kind,
    string Subject,
    IReadOnlyList<StageRow> Stages,
    bool Reflink,
    IReadOnlyList<SourceRow> Sources) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Kind", Kind),
            new("Subject", Subject),
            new("Stages", Stages.Count.ToString()),
            new("Payload", $"{Stages.Sum(s => s.Bytes)} bytes carried in the plan"),
            new("Deduplication", Reflink ? "real (reflink)" : "copies (no reflink here)"),
        };

        foreach (var source in Sources)
            fields.Add(new ResultField(
                $"Reach ({source.Kind})", $"{source.Prefix} — {source.Purpose}"));

        if (Sources.Count > 0)
            fields.Add(new ResultField(
                "Consent",
                "applying needs --allow-sources with the prefixes above, or 'all'; without it a " +
                "step reaching outside is refused before a packet moves"));

        foreach (var stage in Stages)
            fields.Add(new ResultField(
                $"Stage {stage.Stage}",
                stage.Refusals.Count > 0
                    ? $"REFUSED: {string.Join(", ", stage.Refusals)}"
                    : stage.Consent));

        return fields;
    }
}

/// <summary>Applies a plan: propose, approve the stages the caller allowed, and converge;
/// irreversible stages are skipped unless named explicitly.</summary>
[Command("re.cli/plan.apply", Summary = "Apply a plan, approving reversible stages by default")]
public sealed class PlanApplyCommand : ICommand<PlanApplyInput, PlanApplyOutput>
{
    private readonly ReconciliationWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public PlanApplyCommand(ReconciliationWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <summary>Creates the command over substituted host and kernel surroundings.</summary>
    public PlanApplyCommand(
        PluginHost host, KernelWorkspace? workspace = null, IFetcher? fetcher = null)
        : this(new ReconciliationWorkflow(host, workspace, fetcher))
    {
    }

    /// <inheritdoc />
    public async Task<PlanApplyOutput> HandleAsync(
        PlanApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        var irreversible = (input.AllowIrreversible ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => int.TryParse(value, out var stage) ? stage : -1)
            .ToArray();
        var sources = ParseSourceConsent(input.AllowSources);
        var result = await _workflow.InstallAsync(
            new ReconciliationApplyRequest(
                new ReconciliationTarget(input.Subject, input.Kind),
                sources,
                irreversible),
            ct);
        return new PlanApplyOutput(
            result.Subject.Kind,
            result.Subject.Id,
            result.Outcome.ToString(),
            result.Applied,
            result.Skipped,
            result.Failed.Select(item => $"{item.Step.Value}: {item.Code}").ToArray(),
            result.DeclinedStages,
            result.Recovered.Select(item => $"{item.Step.Value}: {item.Case}").ToArray(),
            result.UnconsentedSources);
    }

    internal static ReconciliationSourceConsent ParseSourceConsent(string? allowed)
    {
        var named = (allowed ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return named.Any(value => string.Equals(value, "all", StringComparison.OrdinalIgnoreCase))
            ? ReconciliationSourceConsent.All
            : new ReconciliationSourceConsent(false, named);
    }
}

/// <summary>Input for <see cref="PlanApplyCommand"/>.</summary>
/// <param name="Subject">The subject id to converge.</param>
/// <param name="AllowIrreversible">Comma-separated stage numbers consented to; absent means
/// none.</param>
/// <param name="Kind">The subject kind, required when several reconcilable ecosystems are
/// installed.</param>
/// <param name="AllowSources">Comma-separated address prefixes this run may read from, as
/// <c>plan show</c> printed them, or <c>all</c> for every prefix the ecosystem declared. Absent
/// grants nothing, so a step reaching outside is refused before a packet moves; a prefix nothing
/// declared is refused outright rather than granted.</param>
public sealed record PlanApplyInput(
    [property: Argument("subject", help: "The subject to converge.")] string Subject,
    [property: Option("--allow-irreversible", help:
        "Comma-separated stage numbers consented to; absent consents to none.")]
    string? AllowIrreversible = null,
    [property: Option("--kind", help:
        "The subject kind, required when several reconcilable ecosystems are installed."),
        Completer(typeof(ReconcilableKindCompleter))]
    string? Kind = null,
    [property: Option("--allow-sources", help:
        "Comma-separated address prefixes this run may read from, as plan show printed them, "
        + "or 'all'; absent grants nothing.", Effect = ParamEffect.Network)]
    string? AllowSources = null);

/// <summary>Output of <see cref="PlanApplyCommand"/>.</summary>
/// <param name="Kind">The subject kind.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Outcome">Which of the four outcomes this run reached.</param>
/// <param name="Applied">Steps applied.</param>
/// <param name="Skipped">Steps already satisfied.</param>
/// <param name="Failed">Failures, each attributed to its step and diagnostic code.</param>
/// <param name="DeclinedStages">Irreversible stages left unapproved; reported, not silently
/// dropped.</param>
/// <param name="Recovered">What an earlier interrupted run left, and what was concluded about it.</param>
/// <param name="UnconsentedSources">Declared reach this run was not granted; reported, because a
/// plan refused for want of consent must say what consent it wanted.</param>
public sealed record PlanApplyOutput(
    string Kind,
    string Subject,
    string Outcome,
    int Applied,
    int Skipped,
    IReadOnlyList<string> Failed,
    IReadOnlyList<int> DeclinedStages,
    IReadOnlyList<string> Recovered,
    IReadOnlyList<string> UnconsentedSources) : IPresentableResult, ICommandOutcome
{
    /// <inheritdoc />
    /// <remarks>Converged, or not, in one bit. Unapproved stages count against it although nothing
    /// went wrong: the subject is not in the state that was asked for, and a caller reading
    /// "Complete" beside exit 0 would install half a game and never learn it. A declined launch is
    /// the opposite case - there the refusal is the whole command - which is why
    /// <see cref="LaunchOutput"/> answers this differently.</remarks>
    public bool Succeeded =>
        Failed.Count == 0
        && DeclinedStages.Count == 0
        && string.Equals(Outcome, nameof(OutcomeKind.Complete), StringComparison.Ordinal);

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Subject", $"{Subject} ({Kind})"),
            new("Outcome", Outcome),
            new("Applied", Applied.ToString()),
            new("Skipped", $"{Skipped} (already satisfied)"),
        };

        if (Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", Recovered)));
        if (DeclinedStages.Count > 0)
            fields.Add(new ResultField(
                "Not approved",
                $"stage(s) {string.Join(", ", DeclinedStages)} are irreversible — " +
                "re-run with --allow-irreversible to consent"));
        if (UnconsentedSources.Count > 0)
            fields.Add(new ResultField(
                "Not consented",
                string.Join(", ", UnconsentedSources) +
                " — re-run with --allow-sources to let this plan read from them"));
        if (Failed.Count > 0)
            fields.Add(new ResultField("Failed", string.Join("; ", Failed)));

        return fields;
    }
}

/// <summary>Reads the journal: what the platform intended and what it achieved.</summary>
[Command("re.cli/journal.show", Summary = "Show what the platform intended and achieved")]
public sealed class JournalShowCommand : ICommand<JournalShowInput, JournalShowOutput>
{
    private readonly KernelWorkspace _workspace;

    /// <summary>Creates the command.</summary>
    /// <param name="workspace">Where the journal lives; defaults to the user's.</param>
    public JournalShowCommand(KernelWorkspace? workspace = null)
        => _workspace = workspace ?? KernelWorkspace.Default();

    /// <inheritdoc />
    public async Task<JournalShowOutput> HandleAsync(
        JournalShowInput input, IExecutionContext context, CancellationToken ct)
    {
        // Reads only: no area is granted, because nothing here writes.
        await using var session = new KernelSession(_workspace, Array.Empty<string>());
        var entries = await session.ReadJournalAsync(ct);

        var take = input.Tail is > 0 ? entries.TakeLast(input.Tail.Value).ToList() : entries;

        return new JournalShowOutput(
            entries.Count,
            take.Select(e => new JournalRow(
                e.Sequence, e.Operation.Value, e.Step.Value, e.Kind.ToString(),
                string.Join(", ", e.Effects.Where(x => x.Write).Select(x => x.Target)))).ToList());
    }
}

/// <summary>Input for <see cref="JournalShowCommand"/>.</summary>
/// <param name="Tail">Show only the last N rows. Absent shows everything.</param>
public sealed record JournalShowInput(
    [property: Option("--tail", help: "Show only the last N rows; absent shows everything.")]
    int? Tail);

/// <summary>One journal row as a surface shows it.</summary>
/// <param name="Sequence">Position, and the reference a diagnostic points at.</param>
/// <param name="Operation">Which run.</param>
/// <param name="Step">Which step.</param>
/// <param name="Kind">Intent or outcome.</param>
/// <param name="Writes">Targets it declared it would write.</param>
public sealed record JournalRow(
    long Sequence, string Operation, string Step, string Kind, string Writes);

/// <summary>Output of <see cref="JournalShowCommand"/>.</summary>
/// <param name="Total">How many rows the journal holds.</param>
/// <param name="Rows">The rows shown.</param>
public sealed record JournalShowOutput(long Total, IReadOnlyList<JournalRow> Rows);

/// <summary>Runs recovery on demand and reports what it concluded; normally recovery is part of
/// applying.</summary>
[Command("re.cli/kernel.recover", Summary = "Resolve anything an interrupted run left behind")]
public sealed class KernelRecoverCommand : ICommand<KernelRecoverInput, KernelRecoverOutput>
{
    private readonly KernelWorkspace _workspace;

    /// <summary>Creates the command.</summary>
    /// <param name="workspace">The workspace to recover; defaults to the user's.</param>
    public KernelRecoverCommand(KernelWorkspace? workspace = null)
        => _workspace = workspace ?? KernelWorkspace.Default();

    /// <inheritdoc />
    public async Task<KernelRecoverOutput> HandleAsync(
        KernelRecoverInput input, IExecutionContext context, CancellationToken ct)
    {
        // Recovery never writes into the world, so it needs no granted area.
        await using var session = new KernelSession(_workspace, Array.Empty<string>());
        var report = await session.RecoverAsync(ct);

        return new KernelRecoverOutput(
            report.Steps.Count,
            report.Retryable.Count,
            report.Quarantined.Select(q => $"{q.Step.Value}: {string.Join(", ", q.Targets)}").ToList());
    }
}

/// <summary>Input for <see cref="KernelRecoverCommand"/> — deliberately empty.</summary>
public sealed record KernelRecoverInput();

/// <summary>Output of <see cref="KernelRecoverCommand"/>.</summary>
/// <param name="Interrupted">How many steps were found unfinished.</param>
/// <param name="Retryable">How many can simply be run again.</param>
/// <param name="Quarantined">Steps whose world could not be explained; non-empty means the platform
/// will not guess.</param>
public sealed record KernelRecoverOutput(
    int Interrupted, int Retryable, IReadOnlyList<string> Quarantined) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Interrupted", Interrupted.ToString()),
            new("Retryable", Retryable.ToString()),
        };

        if (Quarantined.Count > 0)
            fields.Add(new ResultField(
                "Quarantined",
                string.Join("; ", Quarantined) + " — the platform will not guess about these"));

        return fields;
    }
}

/// <summary>Starts a subject only after an explicit irreversible-effect consent.</summary>
[Command("re.cli/launch", Summary = "Start a subject through its ecosystem and the kernel supervisor")]
public sealed class LaunchCommand : ICommand<LaunchInput, LaunchOutput>
{
    private readonly LaunchWorkflow _workflow;

    /// <summary>Creates the command over the shared application workflow.</summary>
    public LaunchCommand(LaunchWorkflow workflow) =>
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));

    /// <summary>Creates the command over the host and workspace.</summary>
    public LaunchCommand(PluginHost host, KernelWorkspace? workspace = null)
        : this(new LaunchWorkflow(host, workspace))
    {
    }

    /// <inheritdoc />
    public async Task<LaunchOutput> HandleAsync(
        LaunchInput input, IExecutionContext context, CancellationToken ct)
    {
        var result = await _workflow.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget(input.Subject, input.Kind),
                input.Anonymous
                    ? LaunchIdentity.Anonymous
                    : input.Identity is { Length: > 0 } ? LaunchIdentity.Named(input.Identity) : null,
                input.Executable,
                input.AllowLaunch,
                input.Offline,
                Detach: input.Detach),
            ct);
        return new LaunchOutput(
            result.Subject.Kind,
            result.Subject.Id,
            result.Approved,
            result.Started,
            result.Successful,
            result.ExitCode,
            result.Error,
            result.Consent,
            result.Caveat,
            result.Recovered,
            result.Refusal,
            result.SessionId,
            result.Detached);
    }
}

/// <summary>Input for <see cref="LaunchCommand"/>.</summary>
/// <param name="Subject">The subject id to start.</param>
/// <param name="AllowLaunch">Explicit consent to the irreversible process effect.</param>
/// <param name="Kind">The subject kind, required when several ecosystems can start one.</param>
/// <param name="Identity">The identity selected for this launch, interpreted by the ecosystem.</param>
/// <param name="Executable">An exact executable target; null lets the ecosystem discover one.</param>
/// <param name="Anonymous">Start without an identity even when one is selected.</param>
/// <param name="Offline">Start without an online session; ecosystems without one ignore it.</param>
/// <param name="Detach">Return once the process is running and keep the session durable.</param>
public sealed record LaunchInput(
    [property: Argument("subject", help: "The subject to start.")] string Subject,
    [property: Flag("--allow-launch", help:
        "Consent to the irreversible process launch; without it the launch is refused.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Option("--kind", help:
        "The subject kind, required when several ecosystems can start the same subject."),
        Completer(typeof(LaunchableKindCompleter))]
    string? Kind = null,
    [property: Option("--identity", help:
        "The identity to launch as, interpreted by the ecosystem.")]
    string? Identity = null,
    [property: Option("--executable", help:
        "An exact executable to run; omit to let the ecosystem discover one.")]
    string? Executable = null,
    [property: Flag("--anonymous", help:
        "Start without an identity even when one is selected.")]
    bool Anonymous = false,
    [property: Flag("--offline", help:
        "Start without an online session; ecosystems that have no offline mode ignore it.")]
    bool Offline = false,
    [property: Flag("--detach", help:
        "Return once the process is running and keep the session durable; refused when the "
        + "launch declares post-exit hooks.",
        Effect = ParamEffect.Process)]
    bool Detach = false);

/// <summary>Typed surface result for one launch request.</summary>
public sealed record LaunchOutput(
    string Kind,
    string Subject,
    bool Approved,
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    string Consent,
    string? Caveat,
    IReadOnlyList<string> Recovered,
    LaunchRefusal? Refusal = null,
    string? SessionId = null,
    bool Detached = false) : IPresentableResult, ICommandOutcome
{
    internal static LaunchOutput Declined(string kind, string subject, string consent) => new(
        kind, subject, Approved: false, Started: false, Successful: false, ExitCode: null,
        Error: null, consent, Caveat: null, Recovered: Array.Empty<string>());

    /// <summary>A launch the platform will not perform, whatever the caller consented to. Distinct
    /// from a decline: a decline is answered by consenting, and this is answered by fixing
    /// something.</summary>
    internal static LaunchOutput Refused(
        string kind, string subject, string consent, LaunchRefusal refusal) => new(
        kind, subject, Approved: false, Started: false, Successful: false, ExitCode: null,
        Error: null, consent, Caveat: null, Recovered: Array.Empty<string>(), refusal);

    /// <inheritdoc />
    /// <remarks>A launch nobody approved is the consent gate working rather than a failure:
    /// running <c>launch</c> without <c>--allow-launch</c> is how a person asks what the launch
    /// would consent to, and a two-step ritual whose first step reported failure could not be
    /// scripted. A refusal is the other thing entirely - the platform declining to act - and has to
    /// reach a script as one. Once approved the question is the game's: it has to have started, and
    /// to have exited cleanly.</remarks>
    public bool Succeeded => Refusal is null && (!Approved || (Started && Successful));

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Subject", $"{Subject} ({Kind})"),
            new("Approval", Approved ? "approved" : "not approved"),
            new("Process", !Started
                ? "not started"
                : Detached ? "running (detached)" : Successful ? "completed successfully" : "failed"),
            new("Consent", Consent),
        };
        if (SessionId is not null)
            fields.Add(new ResultField("Session", SessionId));
        if (Refusal is { } refusal)
        {
            fields.Add(new ResultField("Refused", $"{refusal.Code}: {refusal.Message}"));
            if (refusal.Next is not null)
                fields.Add(new ResultField("Next", refusal.Next));
        }
        else if (!Approved)
            fields.Add(new ResultField(
                "Next", "re-run with --allow-launch to consent to the irreversible process"));
        if (ExitCode is not null)
            fields.Add(new ResultField("Exit code", ExitCode.Value.ToString()));
        if (Error is not null)
            fields.Add(new ResultField("Error", Error));
        if (Caveat is not null)
            fields.Add(new ResultField("Caveat", Caveat));
        if (Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", Recovered)));
        return fields;
    }
}
