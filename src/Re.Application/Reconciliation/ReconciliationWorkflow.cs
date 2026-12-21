using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Application.SubjectRouting;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Reconciliation;

/// <summary>Routes and executes ecosystem reconciliation without depending on a user surface.</summary>
public sealed class ReconciliationWorkflow : IReconciliationWorkflow
{
    private readonly PluginHost _host;
    private readonly KernelWorkspace _workspace;
    private readonly IFetcher? _fetcher;
    private readonly SubjectRouter _router;

    /// <summary>Creates a workflow over the host and kernel surroundings.</summary>
    public ReconciliationWorkflow(
        PluginHost host,
        KernelWorkspace? workspace = null,
        IFetcher? fetcher = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _workspace = workspace ?? KernelWorkspace.Default();
        _fetcher = fetcher;
        _router = new SubjectRouter(_host);
    }

    /// <summary>Builds and validates a plan without applying an effect.</summary>
    public async Task<ReconciliationPlan> PlanAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        var route = Resolve(target, "plan");
        var planned = await route.Planner.PlanAsync(route.Subject, ct);
        var storage = await SubjectRouter.DescribeStorageAsync(route.Storage, route.Subject, ct);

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
        var entries = effects
            .Where(effect => !effect.Write && effect.Kind == LocalArchiveFetcher.DefaultKind)
            .Select(effect => effect.Target)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var prepared = ShapeStageOverrides(steps);
        var fetcher = new LocalArchiveFetcher(archivePath);
        // No seals: an override that enters a user-owned area was consented when its step was built,
        // and the session is scoped to exactly the granted targets, so a seal would only re-litigate
        // a decision the plan already made. Absolute file targets are routed through their parent
        // directory as a declared realm root and expressed relative to it; opening a realm at the
        // file path itself would create a directory there and reject every real override.
        await using var session = new KernelSession(
            _workspace,
            prepared.GrantedAreas,
            seals: null,
            grantedSources: entries,
            fetcher: fetcher,
            grantedProcesses: null,
            secrets: null,
            grantedStore: null,
            realmRoots: prepared.Roots,
            managedHost: null);
        var recovered = await session.RecoverAsync(ct, leaseHeld: true);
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
                unconsented: []);
        }

        var expected = prepared.Steps.ToDictionary(step => step.Step.Id, step => step.Expected);
        var proposal = KernelSession.Propose(
            new OperationId($"stage-overrides:{route.Subject.Kind}:{route.Subject.Id}"),
            prepared.Steps.Select(step => step.Step).ToArray());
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
            recovered,
            unconsented: []);
    }

    /// <summary>Checks the same promises install and repair apply.</summary>
    public async Task<ReconciliationInspection> InspectAsync(
        ReconciliationTarget target,
        CancellationToken ct = default)
    {
        var route = Resolve(target, "inspect");
        var planned = await route.Planner.PlanAsync(route.Subject, ct);
        var storage = await SubjectRouter.DescribeStorageAsync(route.Storage, route.Subject, ct);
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
        var storage = await SubjectRouter.DescribeStorageAsync(route.Storage, route.Subject, ct);

        RecoveryReport recovered;
        await using (var recoverySession = new KernelSession(
            _workspace, [], realmRoots: RealmRootsOf(storage)))
            recovered = await recoverySession.RecoverAsync(ct, leaseHeld: true);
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
        // A cross-volume store copies instead of cloning or linking, so the install still lands
        // correctly but costs the space of a second full tree. That is a capacity trade-off the
        // doctor warns about, not a reason to refuse a legitimate placement.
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

    private static SubjectRouteNaming Naming(string verb) => new(
        CodePrefix: "reconciliation",
        NoProvider: $"no installed ecosystem claims the reconcile verb, so there is nothing to {verb}",
        UnknownKindLead: "no installed ecosystem declares the kind",
        AmbiguousLead: "several installed ecosystems claim the reconcile verb",
        AmbiguousTail: $"name one unambiguous kind with --kind so the {verb} is never chosen by registration order",
        MissingExportNoun: "planner",
        DeclaredAs: "reconcilable",
        MissingExportCode: "missing-planner");

    private static readonly SubjectRouteNaming StorageNaming = new(
        CodePrefix: "reconciliation",
        NoProvider: "no installed ecosystem claims the reconcile verb",
        UnknownKindLead: "no installed ecosystem declares the kind",
        AmbiguousLead: "several installed ecosystems claim the reconcile verb",
        AmbiguousTail: "name one unambiguous kind with --kind",
        MissingExportNoun: "storage boundary provider",
        MissingExportHint: "filesystem authority cannot be inferred from a subject id",
        MissingExportCode: "missing-storage");

    private RoutedReconciliation Resolve(ReconciliationTarget target, string verb)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(target.Subject);

        var planner = _router.Resolve<IReconcilable>(
            target.Subject, target.Kind, Aspects.Reconcilable, Naming(verb));
        if (planner.Refusal is { } plannerRefusal)
            throw plannerRefusal.AsException();
        var plannerRoute = planner.Route!;

        var storage = _router.Resolve<IStorageBoundaryProvider>(
            target.Subject, target.Kind, Aspects.Reconcilable, StorageNaming,
            source: plannerRoute.Source);
        if (storage.Refusal is { } storageRefusal)
            throw storageRefusal.AsException();

        var sources = _host.ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions
            .Where(item => item.Source == plannerRoute.Source)
            .Select(item => item.Value)
            .ToArray();
        return new RoutedReconciliation(
            plannerRoute.Source,
            plannerRoute.Subject,
            plannerRoute.Service,
            storage.Route!.Service,
            sources);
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

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private sealed record ShapedStageOverrides(
        IReadOnlyList<PlannedStep> Steps,
        IReadOnlyList<KernelRealmRoot> Roots,
        IReadOnlyList<string> GrantedAreas);

    /// <summary>Routes absolute override file targets through their parent directory as a declared
    /// realm root, rewriting each effect and promise to the realm-relative file name. Relative
    /// targets keep their existing default-world prefix grants.</summary>
    private static ShapedStageOverrides ShapeStageOverrides(IReadOnlyList<PlannedStep> steps)
    {
        var shaped = new List<PlannedStep>(steps.Count);
        var roots = new List<KernelRealmRoot>();
        var rootIds = new Dictionary<string, string>(PathComparer);
        var granted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var planned in steps)
        {
            if (planned?.Step is null || planned.Expected is null)
            {
                throw new InvalidOperationException("A stage override step is incomplete.");
            }
            if (!string.IsNullOrEmpty(planned.Step.Root))
            {
                throw new InvalidOperationException(
                    "A stage override step may not select a host realm root.");
            }
            var effects = planned.Step.Effects
                ?? throw new InvalidOperationException("A stage override step has no effects.");
            var writes = effects
                .Where(effect => effect.Write && string.Equals(effect.Kind, "fs", StringComparison.Ordinal))
                .ToArray();
            var hasAbsolute = writes.Any(effect => Path.IsPathFullyQualified(effect.Target));
            if (!hasAbsolute)
            {
                foreach (var effect in writes)
                {
                    if (CapabilityBroker.IsRelative(effect.Target)
                        || Path.IsPathRooted(effect.Target))
                    {
                        throw new InvalidOperationException(
                            $"Stage override target '{effect.Target}' is not canonical.");
                    }
                    granted.Add(effect.Target);
                }
                shaped.Add(new PlannedStep(
                    planned.Step with { Effects = [.. effects] },
                    planned.Expected));
                continue;
            }

            if (writes.Length == 0
                || writes.Any(effect => !Path.IsPathFullyQualified(effect.Target)))
            {
                throw new InvalidOperationException(
                    "A stage override step mixes absolute and relative write targets.");
            }
            var first = Path.GetFullPath(writes[0].Target);
            var rootPath = Path.GetDirectoryName(first);
            if (string.IsNullOrEmpty(rootPath)
                || PathComparer.Equals(rootPath, first)
                || CapabilityBroker.IsRelative(first))
            {
                throw new InvalidOperationException(
                    $"Stage override target '{writes[0].Target}' has no parent directory.");
            }
            rootPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            bool sameRoot = true;
            foreach (var write in writes.Skip(1))
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(write.Target));
                if (parent is null
                    || !PathComparer.Equals(
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)),
                        rootPath))
                {
                    sameRoot = false;
                    break;
                }
            }
            if (!sameRoot)
            {
                throw new InvalidOperationException(
                    "A stage override step cannot write across multiple host directories.");
            }
            if (!rootIds.TryGetValue(rootPath, out var rootId))
            {
                rootId = "override-" + Convert.ToHexStringLower(
                    SHA256.HashData(Encoding.UTF8.GetBytes(rootPath)))[..16];
                rootIds[rootPath] = rootId;
                roots.Add(new KernelRealmRoot(rootId, rootPath));
            }

            var mapped = new Dictionary<string, string>(StringComparer.Ordinal);
            var transformed = new List<Effect>(effects.Count);
            foreach (var effect in effects)
            {
                if (effect.Write
                    && string.Equals(effect.Kind, EffectKinds.FileSystem, StringComparison.Ordinal)
                    && Path.IsPathFullyQualified(effect.Target))
                {
                    var full = Path.GetFullPath(effect.Target);
                    var name = Path.GetFileName(full);
                    if (string.IsNullOrEmpty(name) || CapabilityBroker.IsRelative(name))
                    {
                        throw new InvalidOperationException(
                            $"Stage override target '{effect.Target}' has no safe file name.");
                    }
                    if (mapped.TryGetValue(effect.Target, out var duplicate)
                        && !string.Equals(duplicate, name, StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            $"Stage override target '{effect.Target}' maps ambiguously.");
                    }
                    mapped[effect.Target] = name;
                    transformed.Add(effect with { Target = name });
                    continue;
                }
                if (!effect.Write
                    && string.Equals(
                        effect.Kind,
                        LocalArchiveFetcher.DefaultKind,
                        StringComparison.Ordinal))
                {
                    transformed.Add(effect);
                    continue;
                }
                throw new InvalidOperationException(
                    "An absolute stage override step may contain only archive reads and absolute "
                    + $"filesystem writes (got {effect.Kind} '{effect.Target}').");
            }

            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in planned.Expected)
            {
                if (mapped.TryGetValue(pair.Key, out var replacement))
                    expected[replacement] = pair.Value;
                else
                    expected[pair.Key] = pair.Value;
            }
            shaped.Add(new PlannedStep(
                planned.Step with
                {
                    Effects = transformed,
                    Root = rootId,
                },
                expected));
        }
        return new ShapedStageOverrides(shaped, roots, [.. granted]);
    }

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
}
