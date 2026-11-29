using Re.Abi;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Reconciliation;

/// <summary>Routes and executes ecosystem reconciliation without depending on a user surface.</summary>
public sealed class ReconciliationWorkflow
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;
    private readonly IFetcher? _fetcher;

    /// <summary>Creates a workflow over the host and kernel surroundings.</summary>
    public ReconciliationWorkflow(
        PluginHost host,
        KernelWorkspace? workspace = null,
        IFetcher? fetcher = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _workspace = workspace ?? KernelWorkspace.Default();
        _fetcher = fetcher;
    }

    /// <summary>Builds and validates a plan without applying an effect.</summary>
    public async Task<ReconciliationPlan> PlanAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        var route = Resolve(target, "plan");
        var planned = await route.Planner.PlanAsync(route.Subject, ct);
        var storage = await DescribeStorageAsync(route, ct);

        using var owned = _fetcher is null ? new HttpFetcher() : null;
        var fetcher = _fetcher ?? owned!;
        await using var session = OpenSession(
            storage,
            route.Sources.Where(source => source.Kind == fetcher.Kind)
                .Select(source => source.Prefix)
                .ToArray(),
            fetcher,
            StoreGrantsOf(planned));
        var proposal = KernelSession.Propose(
            new OperationId($"plan:{route.Subject.Kind}:{route.Subject.Id}"),
            planned.Select(item => item.Step).ToArray());
        var stages = proposal.Stages.Select(stage => new ReconciliationStage(
            stage.Id,
            stage.Steps.Count,
            stage.Steps.Sum(step => step.Body.Bytes.Length),
            stage.Irreversible,
            proposal.ConsentText(stage.Id),
            stage.Steps.Select(session.Validate)
                .Where(diagnostic => diagnostic is not null)
                .Select(diagnostic => diagnostic!.Code)
                .Distinct(StringComparer.Ordinal)
                .ToArray()))
            .ToArray();

        // Only report sources the plan actually reaches, and the exact bytes it declares. A consent
        // prompt that lists every possible loader/mod host and "0 bytes" for a vanilla install is
        // both noisy and misleading; an untouched declaration is not reach.
        var netEffects = planned
            .SelectMany(item => item.Step.Effects)
            .Where(effect => effect.Kind == fetcher.Kind && !effect.Write)
            .ToArray();
        var reached = route.Sources
            .Where(source => source.Kind == fetcher.Kind
                && netEffects.Any(effect => effect.Target.StartsWith(
                    source.Prefix, StringComparison.Ordinal)))
            .Select(source => new ReconciliationSource(source.Kind, source.Prefix, source.Purpose))
            .ToArray();
        return new ReconciliationPlan(
            route.Source,
            route.Subject,
            stages,
            session.Features.Reflink,
            route.Sources.Select(source => new ReconciliationSource(
                source.Kind, source.Prefix, source.Purpose)).ToArray(),
            netEffects.Sum(effect => effect.ExactBytes ?? 0),
            session.Features.SameVolume,
            reached);
    }

    /// <summary>Installs the selected subject from its desired state.</summary>
    public Task<ReconciliationApplyResult> InstallAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null) =>
        ApplyAsync(request, "install", allowIrreversible: true, ct, progress);

    /// <summary>Reconciles managed state while preserving declared seals.</summary>
    public Task<ReconciliationApplyResult> RepairAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null) =>
        ApplyAsync(request, "repair", allowIrreversible: false, ct, progress);

    /// <summary>Admits a set of prepared override steps into an instance from a local archive the
    /// person named. Each step reads one archive entry and writes it to a confined instance target
    /// under the digest the caller promised; the session is granted exactly those write targets and
    /// archive entries and nothing else, and no seals, because whether a target enters user-owned
    /// storage was already consented when the steps were built. An empty set is a trivial success, so
    /// a caller can always call this after an install without first checking for overrides.</summary>
    /// <param name="target">The instance the overrides belong to, for the reported subject.</param>
    /// <param name="archivePath">The local archive the entries are read from.</param>
    /// <param name="steps">Prepared admission steps: a local-archive read paired with a confined
    /// write, each promised by the override's digest.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<ReconciliationApplyResult> StageOverridesAsync(
        ReconciliationTarget target,
        string archivePath,
        IReadOnlyList<PlannedStep> steps,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(steps);
        var route = Resolve(target, "stage overrides");
        if (steps.Count == 0)
            return Result(
                route, OperationStatus.Succeeded, "reconciliation.complete", OutcomeKind.Complete,
                applied: 0, skipped: 0, failed: [], declined: [],
                new RecoveryReport([]), unconsented: []);

        // Admission writes into the instance, so it takes the same exclusive workspace lease as
        // install and repair; staging must not interleave with another writer's apply.
        using var lease = ApplyLease.Acquire(_workspace);

        var effects = steps.SelectMany(step => step.Step.Effects).ToArray();
        var writable = effects
            .Where(effect => effect.Write && effect.Kind == "fs")
            .Select(effect => effect.Target)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var entries = effects
            .Where(effect => !effect.Write && effect.Kind == LocalArchiveFetcher.DefaultKind)
            .Select(effect => effect.Target)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var fetcher = new LocalArchiveFetcher(archivePath);
        // No seals: an override that enters a user-owned area was consented when its step was built,
        // and the session is scoped to exactly the granted targets, so a seal would only re-litigate
        // a decision the plan already made.
        var storage = new SubjectStorage(writable, []);
        await using var session = OpenSession(storage, entries, fetcher);
        var expected = steps.ToDictionary(step => step.Step.Id, step => step.Expected);
        var proposal = KernelSession.Propose(
            new OperationId($"stage-overrides:{route.Subject.Kind}:{route.Subject.Id}"),
            steps.Select(step => step.Step).ToArray());
        foreach (var stage in proposal.Stages)
            proposal.Approve(stage.Id);

        var outcome = await session.Reconciler.ApplyAsync(
            proposal.Operation, proposal.ApprovedSteps, expected, ct);
        var status = outcome.Kind == OutcomeKind.Complete && outcome.Failed.Count == 0
            ? OperationStatus.Succeeded
            : OperationStatus.Failed;
        return Result(
            route,
            status,
            status == OperationStatus.Succeeded
                ? "reconciliation.complete"
                : "reconciliation.incomplete",
            outcome.Kind,
            outcome.Applied.Count,
            outcome.Skipped.Count,
            outcome.Failed.Select(item => new ReconciliationFailure(
                item.Step, item.Reason.Code)).ToArray(),
            declined: [],
            new RecoveryReport([]),
            unconsented: []);
    }

    /// <summary>Checks the same promises install and repair apply.</summary>
    public async Task<ReconciliationInspection> InspectAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        var route = Resolve(target, "inspect");
        var planned = await route.Planner.PlanAsync(route.Subject, ct);
        var storage = await DescribeStorageAsync(route, ct);
        await using var session = OpenSession(storage, [], fetcher: null);
        var unsatisfied = await session.Reconciler.UnsatisfiedAsync(
            planned.Select(item => item.Step).ToArray(),
            planned.ToDictionary(item => item.Step.Id, item => item.Expected),
            ct);
        return new ReconciliationInspection(
            route.Source, route.Subject, planned.Count, unsatisfied);
    }

    private async Task<ReconciliationApplyResult> ApplyAsync(
        ReconciliationApplyRequest request,
        string operation,
        bool allowIrreversible,
        CancellationToken ct,
        IProgress<ReconcileProgress>? progress = null)
    {
        var route = Resolve(request.Target, operation);
        using var owned = _fetcher is null ? new HttpFetcher() : null;
        var fetcher = _fetcher ?? owned!;
        var declared = route.Sources.Where(source => source.Kind == fetcher.Kind).ToArray();
        var (consented, unconsented) = Consent(request.Sources, declared);

        // One apply per workspace at a time. The lease spans recovery -> plan -> apply: the recovery
        // report and the plan the apply is judged against must describe this run's world, not one a
        // second writer changed between them. Dry-run planning (PlanAsync) and the consent prompt
        // that precedes an apply are deliberately outside the lease — they perform no effects while
        // a person decides — and StageOverridesAsync takes the same lease because admission writes.
        // Contention refuses immediately rather than queueing behind the holder.
        using var lease = ApplyLease.Acquire(_workspace);

        // Storage boundaries are declaration-only, so they are read before recovery: an interrupted
        // step written against an external root must be observed against that same root, not the
        // workspace world. The recovery report and the apply that follows then describe one world.
        var storage = await DescribeStorageAsync(route, ct);

        RecoveryReport recovered;
        await using (var recoverySession = new KernelSession(
            _workspace, [], realmRoots: RealmRootsOf(storage)))
            recovered = await recoverySession.RecoverAsync(ct);
        if (recovered.Quarantined.Count > 0)
        {
            return Result(
                route,
                OperationStatus.RecoveryRequired,
                "reconciliation.recovery-required",
                OutcomeKind.Wedged,
                applied: 0,
                skipped: 0,
                failed: [],
                declined: [],
                recovered,
                unconsented);
        }

        var planned = await route.Planner.PlanAsync(route.Subject, ct);
        var expected = planned.ToDictionary(item => item.Step.Id, item => item.Expected);

        // A refusal should name only the declared hosts this plan actually reaches. Listing every
        // loader or mod host an ecosystem could ever use makes a vanilla install's refusal look far
        // scarier than it is, and an untouched declaration is not reach.
        var reachedTargets = planned
            .SelectMany(item => item.Step.Effects)
            .Where(effect => effect.Kind == fetcher.Kind && !effect.Write)
            .Select(effect => effect.Target)
            .ToArray();
        var withheld = unconsented
            .Where(prefix => reachedTargets.Any(target =>
                target.StartsWith(prefix, StringComparison.Ordinal)))
            .ToArray();
        // A fresh install with no source consent is refused before the orchestrator streams a
        // per-file plan that cannot land. A plan that reaches no outside host and writes no payload
        // is local-only work (for example a repair that only fixes links), so it still proceeds.
        if (!request.Sources.AllDeclared
            && request.Sources.Prefixes.Count == 0
            && withheld.Length > 0
            && planned.Any(item =>
                item.Step.Body.Bytes.Length > 0
                || item.Step.Effects.Any(effect =>
                    effect.Kind == fetcher.Kind && !effect.Write)))
        {
            return Result(
                route,
                OperationStatus.Failed,
                "reconciliation.source-consent-required",
                OutcomeKind.Refused,
                applied: 0,
                skipped: 0,
                failed: [new ReconciliationFailure(
                    new StepId("source-consent"), "capability.ungranted")],
                declined: [],
                new RecoveryReport([]),
                withheld);
        }
        await using var session = OpenSession(
            storage, consented, fetcher, StoreGrantsOf(planned));
        // A cross-volume store can only copy, which turns a deduplicated install into a second
        // full tree. Refuse before any effect and name the placement fix; an unknown volume is not
        // treated as a mismatch.
        if (!session.Features.SameVolume
            && planned.Any(item => item.Step.Body.Bytes.Length > 0
                || item.Step.Effects.Any(effect => effect.Write)))
        {
            return Result(
                route,
                OperationStatus.Failed,
                "reconciliation.cross-volume",
                OutcomeKind.Refused,
                applied: 0,
                skipped: 0,
                failed: [new ReconciliationFailure(
                    new StepId("materialization"), "storage.cross-volume")],
                declined: [],
                new RecoveryReport([]),
                withheld);
        }
        var proposal = KernelSession.Propose(
            new OperationId($"{operation}:{route.Subject.Kind}:{route.Subject.Id}"),
            planned.Select(item => item.Step).ToArray());
        var approvedIrreversible = allowIrreversible
            ? request.ApprovedIrreversibleStages.ToHashSet()
            : [];
        var indeterminate = recovered.Steps
            .Where(item => item.Case == RecoveryCase.Indeterminate)
            .Select(item => item.Step)
            .ToHashSet();
        var declined = new List<int>();
        var satisfiedIrreversible = 0;
        foreach (var stage in proposal.Stages)
        {
            if (!stage.Irreversible)
            {
                proposal.Approve(stage.Id);
                continue;
            }

            if (allowIrreversible && approvedIrreversible.Contains(stage.Id))
            {
                proposal.Approve(stage.Id);
                continue;
            }

            if (!allowIrreversible
                && !stage.Steps.Any(step => indeterminate.Contains(step.Id))
                && (await session.Reconciler.UnsatisfiedAsync(stage.Steps, expected, ct)).Count == 0)
            {
                satisfiedIrreversible += stage.Steps.Count;
                continue;
            }

            declined.Add(stage.Id);
        }

        var approved = proposal.ApprovedSteps
            .Where(step => !indeterminate.Contains(step.Id))
            .ToArray();
        var withheldIndeterminate = proposal.ApprovedSteps.Count - approved.Length;
        var outcome = await session.Reconciler.ApplyAsync(
            proposal.Operation,
            approved,
            expected,
            ct,
            progress);
        var status = outcome.Kind == OutcomeKind.Complete
            && outcome.Failed.Count == 0
            && declined.Count == 0
            && withheldIndeterminate == 0
                ? OperationStatus.Succeeded
                : OperationStatus.Failed;
        return Result(
            route,
            status,
            status == OperationStatus.Succeeded
                ? "reconciliation.complete"
                : "reconciliation.incomplete",
            outcome.Kind,
            outcome.Applied.Count,
            outcome.Skipped.Count + satisfiedIrreversible,
            outcome.Failed.Select(item => new ReconciliationFailure(
                item.Step, item.Reason.Code)).ToArray(),
            declined,
            recovered,
            withheld);
    }

    private static ReconciliationApplyResult Result(
        RoutedReconciliation route,
        OperationStatus status,
        string code,
        OutcomeKind outcome,
        int applied,
        int skipped,
        IReadOnlyList<ReconciliationFailure> failed,
        IReadOnlyList<int> declined,
        RecoveryReport recovered,
        IReadOnlyList<string> unconsented) =>
        new(
            route.Source,
            route.Subject,
            status,
            code,
            outcome,
            applied,
            skipped,
            failed,
            declined,
            recovered.Steps.Select(item => new ReconciliationRecovery(
                item.Step, item.Case, item.Targets)).ToArray(),
            unconsented);

    private RoutedReconciliation Resolve(ReconciliationTarget target, string verb)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);
        var contributions = _host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions
            .Where(item => item.Value.Aspects.Contains(Aspects.Reconcilable))
            .ToArray();
        if (contributions.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem claims the reconcile verb, so there is nothing to {verb}");

        var candidates = target.Kind is null
            ? contributions
            : contributions.Where(item => string.Equals(
                item.Value.Kind, target.Kind, StringComparison.Ordinal)).ToArray();
        if (candidates.Length == 0)
            throw new InvalidOperationException(
                $"no installed ecosystem declares the kind '{target.Kind}' (installed: "
                + string.Join(", ", contributions.Select(item => $"'{item.Value.Kind}'")) + ")");
        if (candidates.Length > 1)
            throw new InvalidOperationException(
                "several installed ecosystems claim the reconcile verb ("
                + string.Join(", ", candidates.Select(item => $"'{item.Value.Kind}' from "
                    + $"'{item.Source.Value}'"))
                + $"); name one unambiguous kind with --kind so the {verb} is never chosen by "
                + "registration order");

        var selected = candidates[0];
        var services = _host.Services(selected.Source);
        if (services.GetService(typeof(IReconcilable)) is not IReconcilable planner)
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' declares '{selected.Value.Kind}' reconcilable "
                + "but exports no planner");
        if (services.GetService(typeof(IStorageBoundaryProvider))
            is not IStorageBoundaryProvider storage)
        {
            throw new InvalidOperationException(
                $"ecosystem '{selected.Source.Value}' owns '{selected.Value.Kind}' but exports no "
                + "storage boundary provider; filesystem authority cannot be inferred from a subject id");
        }

        var sources = _host.ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions
            .Where(item => item.Source == selected.Source)
            .Select(item => item.Value)
            .ToArray();
        return new RoutedReconciliation(
            selected.Source,
            new EntityRef(selected.Value.Kind, target.Subject),
            planner,
            storage,
            sources);
    }

    private static async Task<SubjectStorage> DescribeStorageAsync(
        RoutedReconciliation route,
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

    private KernelSession OpenSession(
        SubjectStorage storage,
        IReadOnlyList<string> sources,
        IFetcher? fetcher,
        IReadOnlyList<string>? grantedStore = null) =>
        new(_workspace, storage.WritableRoots, storage.Seals, sources, fetcher,
            grantedProcesses: null, secrets: null, grantedStore: grantedStore,
            realmRoots: RealmRootsOf(storage));

    /// <summary>The realms a session opens for a subject: the workspace world, plus one realm per
    /// declared writable root that names an absolute directory. A root id is that same opaque
    /// declared target — stable across a restart and already the string the ecosystem's plan uses —
    /// so a step routes by naming it and the kernel parses no path. A relative writable root is an
    /// area inside the world the default realm already serves, so it needs no realm of its own and
    /// keeps its existing prefix grant.</summary>
    private IReadOnlyList<KernelRealmRoot> RealmRootsOf(SubjectStorage storage) =>
    [
        KernelRealmRoot.World(_workspace),
        .. storage.WritableRoots
            .Where(Path.IsPathRooted)
            .Distinct(StringComparer.Ordinal)
            .Select(root => new KernelRealmRoot(root, root)),
    ];

    // A store read reaches nothing outside the machine, so its grant is the plan's own declaration
    // of which already-admitted blobs it will place, not a person's consent to a host. Covering
    // exactly the content-addressed ids the plan named grants no more than the bytes it declared,
    // so the grant is derived from the plan rather than solicited.
    private static IReadOnlyList<string> StoreGrantsOf(IEnumerable<PlannedStep> planned) =>
        planned
            .SelectMany(item => item.Step.Effects)
            .Where(effect => !effect.Write && effect.Kind == LocalRealm.StoreSourceKind)
            .Select(effect => effect.Target)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static (IReadOnlyList<string> Consented, IReadOnlyList<string> Unconsented) Consent(
        ReconciliationSourceConsent consent,
        IReadOnlyList<SourceDeclaration> declared)
    {
        ArgumentNullException.ThrowIfNull(consent);
        if (consent.AllDeclared)
            return (declared.Select(item => item.Prefix).ToArray(), []);
        var named = consent.Prefixes.Distinct(StringComparer.Ordinal).ToArray();
        var undeclared = named.Where(prefix => !declared.Any(item => item.Prefix == prefix)).ToArray();
        if (undeclared.Length > 0)
            throw new InvalidOperationException(
                "nothing declared these sources, so consenting to them would grant reach no "
                + "ecosystem asked for: "
                + string.Join(", ", undeclared.Select(prefix => $"'{prefix}'")));
        return (
            named,
            declared.Select(item => item.Prefix)
                .Where(prefix => !named.Contains(prefix, StringComparer.Ordinal))
                .ToArray());
    }

    private sealed record RoutedReconciliation(
        PluginId Source,
        EntityRef Subject,
        IReconcilable Planner,
        IStorageBoundaryProvider Storage,
        IReadOnlyList<SourceDeclaration> Sources);

    private sealed record SubjectStorage(
        IReadOnlyList<string> WritableRoots,
        IReadOnlyList<Seal> Seals);
}
