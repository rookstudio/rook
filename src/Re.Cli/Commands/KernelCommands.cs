using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Finds subjects to converge by asking the vocabulary, never by knowing a game. Shared by
/// every kernel command, so all of them are game-agnostic for the same reason.</summary>
internal static class ReconcilableSubjects
{
    /// <summary>The kinds that claim the reconcile verb, and the plan provider for each.</summary>
    /// <param name="host">The broker holding resolved contributions.</param>
    /// <returns>Kind name paired with its planner.</returns>
    internal static IReadOnlyList<(string Kind, IReconcilable Planner)> Resolve(PluginHost host)
    {
        var found = new List<(string, IReconcilable)>();

        foreach (var contribution in host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds).Contributions)
        {
            if (!contribution.Value.Aspects.Contains(Aspects.Reconcilable))
                continue;

            // The planner comes from the contributing plugin's own container: the platform routes to
            // whoever claimed the verb, and never needs to know which ecosystem that is.
            if (host.Services(contribution.Source).GetService(typeof(IReconcilable)) is IReconcilable planner)
                found.Add((contribution.Value.Kind, planner));
        }

        return found;
    }

    /// <summary>Picks the planner for a subject: the only reconcilable ecosystem there is, the one a
    /// person named with <c>--kind</c>, or a refusal. Never a guess: with several ecosystems
    /// installed, a bare subject id does not say which one owns it, and routing one ecosystem's
    /// writes through another's planner would land them inside the wrong granted area — silently,
    /// because both planners build targets as <c>{subject}/...</c>.</summary>
    /// <param name="host">The broker holding resolved contributions.</param>
    /// <param name="kind">The kind a person named, or null to accept the only one.</param>
    /// <param name="verb">What the calling command is doing, for its refusal message.</param>
    /// <returns>The named kind and its planner.</returns>
    internal static (string Kind, IReconcilable Planner) Route(PluginHost host, string? kind, string verb)
    {
        var planners = Resolve(host);
        if (planners.Count == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem claims the reconcile verb, so there is nothing to {verb}");

        if (kind is null)
        {
            if (planners.Count > 1)
                throw new InvalidOperationException(
                    "several installed ecosystems claim the reconcile verb ("
                    + string.Join(", ", planners.Select(p => $"'{p.Kind}'"))
                    + $"); name one with --kind so the {verb} goes to a chosen ecosystem, not to "
                    + "whichever registered first");

            return planners[0];
        }

        var named = planners.FirstOrDefault(p => string.Equals(p.Kind, kind, StringComparison.Ordinal));
        if (named == default)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{kind}' (installed: "
                + string.Join(", ", planners.Select(p => $"'{p.Kind}'")) + ")");

        return named;
    }
}

/// <summary>Shows what would happen and stops. Same pipeline as apply, minus the approval — which is
/// the point: a dry-run is not a separate code path that could drift from the real one, it is the real
/// one halted before consent.</summary>
[Command("re.cli/plan.show", Summary = "Show what applying would do, without writing the world or the journal")]
public sealed class PlanShowCommand : ICommand<PlanShowInput, PlanShowOutput>
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;

    /// <summary>Creates the command.</summary>
    /// <param name="host">The broker to resolve verbs against.</param>
    /// <param name="workspace">Where this run keeps its journal and world. Defaults to the user's
    /// workspace; a test injects a throwaway one so it never proves itself on real data.</param>
    public PlanShowCommand(PluginHost host, KernelWorkspace? workspace = null)
    {
        _host = host;
        _workspace = workspace ?? KernelWorkspace.Default();
    }

    /// <inheritdoc />
    public async Task<PlanShowOutput> HandleAsync(
        PlanShowInput input, IExecutionContext context, CancellationToken ct)
    {
        var (kind, planner) = ReconcilableSubjects.Route(_host, input.Kind, verb: "plan");
        var subject = new EntityRef(kind, input.Subject);

        // Granted: this subject's own area, and nothing else. A seal keeps the ecosystem out of its
        // own user data even though the grant would otherwise reach it — the case a narrow grant
        // cannot express, because the allow-list would have to grow for every new operation.
        await using var session = new KernelSession(
            _workspace,
            grantedAreas: new[] { input.Subject },
            seals: new[] { new Seal("fs", $"{input.Subject}/user-data", "user-data") });

        var planned = await planner.PlanAsync(subject, ct);
        var proposal = KernelSession.Propose(new OperationId($"plan:{input.Subject}"), planned);

        var stages = new List<StageRow>();
        foreach (var stage in proposal.Stages)
        {
            var refusals = stage.Steps
                .Select(session.Validate)
                .Where(d => d is not null)
                .Select(d => d!.Code)
                .Distinct()
                .ToList();

            stages.Add(new StageRow(
                stage.Id,
                stage.Steps.Count,
                stage.Steps.Sum(s => s.Body.Bytes.Length),
                stage.Irreversible,
                proposal.ConsentText(stage.Id),
                refusals));
        }

        return new PlanShowOutput(kind, input.Subject, stages, session.Features.Reflink);
    }
}

/// <summary>Input for <see cref="PlanShowCommand"/>.</summary>
/// <param name="Subject">The subject id to plan for.</param>
/// <param name="Kind">The subject kind (an ecosystem's own name for its subjects), required when
/// several reconcilable ecosystems are installed so the planner is chosen, not guessed.</param>
public sealed record PlanShowInput(
    [property: Argument("subject")] string Subject,
    [property: Option("--kind")] string? Kind = null);

/// <summary>One stage of a proposal, as a surface shows it.</summary>
/// <param name="Stage">Position in the proposal.</param>
/// <param name="Steps">How many steps it holds.</param>
/// <param name="Bytes">How much it writes.</param>
/// <param name="Irreversible">Whether it cannot be undone.</param>
/// <param name="Consent">The consent text, authored by the kernel.</param>
/// <param name="Refusals">Diagnostic codes that would refuse it before the first byte.</param>
public sealed record StageRow(
    int Stage, int Steps, int Bytes, bool Irreversible, string Consent, IReadOnlyList<string> Refusals);

/// <summary>Output of <see cref="PlanShowCommand"/>.</summary>
/// <param name="Kind">The subject kind planned for.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Stages">The stages, in order.</param>
/// <param name="Reflink">Whether the storage area shares extents, which decides whether
/// deduplication is real here or a slogan.</param>
public sealed record PlanShowOutput(
    string Kind, string Subject, IReadOnlyList<StageRow> Stages, bool Reflink) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe()
    {
        var fields = new List<ResultField>
        {
            new("Kind", Kind),
            new("Subject", Subject),
            new("Stages", Stages.Count.ToString()),
            new("Writes", $"{Stages.Sum(s => s.Bytes)} bytes"),
            new("Deduplication", Reflink ? "real (reflink)" : "copies (no reflink here)"),
        };

        foreach (var stage in Stages)
            fields.Add(new ResultField(
                $"Stage {stage.Stage}",
                stage.Refusals.Count > 0
                    ? $"REFUSED: {string.Join(", ", stage.Refusals)}"
                    : stage.Consent));

        return fields;
    }
}

/// <summary>Applies a plan: propose, approve the stages the caller allowed, and converge. Irreversible
/// stages are skipped unless named explicitly, so the destructive half of a plan can never be agreed
/// to by accident.</summary>
[Command("re.cli/plan.apply", Summary = "Apply a plan, approving reversible stages by default")]
public sealed class PlanApplyCommand : ICommand<PlanApplyInput, PlanApplyOutput>
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;

    /// <summary>Creates the command.</summary>
    /// <param name="host">The broker to resolve verbs against.</param>
    /// <param name="workspace">Where this run keeps its journal and world; defaults to the user's.</param>
    public PlanApplyCommand(PluginHost host, KernelWorkspace? workspace = null)
    {
        _host = host;
        _workspace = workspace ?? KernelWorkspace.Default();
    }

    /// <inheritdoc />
    public async Task<PlanApplyOutput> HandleAsync(
        PlanApplyInput input, IExecutionContext context, CancellationToken ct)
    {
        var (kind, planner) = ReconcilableSubjects.Route(_host, input.Kind, verb: "apply");
        var subject = new EntityRef(kind, input.Subject);

        await using var session = new KernelSession(
            _workspace,
            grantedAreas: new[] { input.Subject },
            seals: new[] { new Seal("fs", $"{input.Subject}/user-data", "user-data") });

        // Recovery first, always: an interrupted earlier run is the normal case.
        var recovered = await session.RecoverAsync(ct);

        var planned = await planner.PlanAsync(subject, ct);
        var byId = planned.ToDictionary(p => p.Step.Id, p => p.Expected);
        var proposal = KernelSession.Propose(new OperationId($"apply:{input.Subject}"), planned);

        var allowIrreversible = (input.AllowIrreversible ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, out var n) ? n : -1)
            .ToHashSet();

        var declined = new List<int>();
        foreach (var stage in proposal.Stages)
        {
            if (!stage.Irreversible || allowIrreversible.Contains(stage.Id))
                proposal.Approve(stage.Id);
            else
                declined.Add(stage.Id);
        }

        var outcome = await session.Reconciler.ApplyAsync(
            proposal.Operation, proposal.ApprovedSteps, byId, ct);

        return new PlanApplyOutput(
            kind,
            input.Subject,
            outcome.Kind.ToString(),
            outcome.Applied.Count,
            outcome.Skipped.Count,
            outcome.Failed.Select(f => $"{f.Step.Value}: {f.Reason.Code}").ToList(),
            declined,
            recovered.Steps.Select(s => $"{s.Step.Value}: {s.Case}").ToList());
    }
}

/// <summary>Input for <see cref="PlanApplyCommand"/>.</summary>
/// <param name="Subject">The subject id to converge.</param>
/// <param name="AllowIrreversible">Comma-separated stage numbers whose irreversible work is
/// consented to. Absent means none, so nothing destructive happens without being named.</param>
/// <param name="Kind">The subject kind, required when several reconcilable ecosystems are
/// installed so the planner is chosen, not guessed.</param>
public sealed record PlanApplyInput(
    [property: Argument("subject")] string Subject,
    [property: Option("--allow-irreversible")] string? AllowIrreversible = null,
    [property: Option("--kind")] string? Kind = null);

/// <summary>Output of <see cref="PlanApplyCommand"/>.</summary>
/// <param name="Kind">The subject kind.</param>
/// <param name="Subject">The subject id.</param>
/// <param name="Outcome">Which of the four outcomes this run reached.</param>
/// <param name="Applied">Steps applied.</param>
/// <param name="Skipped">Steps already satisfied. Idempotence, made visible.</param>
/// <param name="Failed">Failures, each attributed to its step and diagnostic code.</param>
/// <param name="DeclinedStages">Stages left unapproved because they are irreversible and were not
/// named. Reported rather than silently dropped.</param>
/// <param name="Recovered">What an earlier interrupted run left, and what was concluded about it.</param>
public sealed record PlanApplyOutput(
    string Kind,
    string Subject,
    string Outcome,
    int Applied,
    int Skipped,
    IReadOnlyList<string> Failed,
    IReadOnlyList<int> DeclinedStages,
    IReadOnlyList<string> Recovered) : IPresentableResult
{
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
        if (Failed.Count > 0)
            fields.Add(new ResultField("Failed", string.Join("; ", Failed)));

        return fields;
    }
}

/// <summary>Reads the journal: what the platform intended and what it achieved. The answer to "what
/// did this thing do to my disk", and the reason that question has an answer at all.</summary>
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
public sealed record JournalShowInput([property: Option("--tail")] int? Tail);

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

/// <summary>Runs recovery on demand and reports what it concluded. Normally recovery happens as part
/// of applying; this exposes it so a person can see the state without changing anything else.</summary>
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
        // Recovery observes and discards staged forms; it never writes into the world, so it needs no
        // granted area of its own.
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
/// <param name="Quarantined">Steps whose world could not be explained, with their exact targets. A
/// non-empty list is the platform saying it will not guess.</param>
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
