using Re.Abi;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>Where a run keeps its journal, staged writes and world — one place, so a command never
/// builds a path and the kernel never learns one.</summary>
public sealed record KernelWorkspace(string Root)
{
    /// <summary>The default workspace under the user's data directory.</summary>
    public static KernelWorkspace Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "relauncher", "kernel"));

    /// <summary>Where committed bytes live.</summary>
    public string World => Path.Combine(Root, "world");

    /// <summary>Where uncommitted writes wait; a staged form is unreferenced, so discarding it in
    /// recovery is safe.</summary>
    public string Stage => Path.Combine(Root, "stage");

    /// <summary>Where admitted content lives, addressed by its digest; a sibling of the world so
    /// a materialization is a clone or a link rather than a copy across a device
    /// boundary.</summary>
    public string Store => Path.Combine(Root, "store");

    /// <summary>The journal database.</summary>
    public string Journal => Path.Combine(Root, "journal.db");

    /// <summary>Where a projection's canonical tree digest is recorded, beside the journal. It only
    /// accelerates the satisfaction check, so a lost record costs a full verification rather than
    /// correctness — which is why it lives here and not inside the write-ahead journal.</summary>
    public string Projections => Path.Combine(Root, "projections");
}

/// <summary>Assembles the kernel for one command: a thin bridge that takes a plan from an
/// ecosystem, drives propose → approve → apply (a dry-run stops before approving — there is no
/// shorter route a surface could take), and reports. Opening materializes the workspace, an empty
/// journal database, and a probe of the staging area for what the filesystem can do.</summary>
public sealed class KernelSession : IAsyncDisposable
{
    private readonly SqliteJournal _journal;
    private readonly LocalRealm _realm;
    private readonly CapabilityBroker _broker;
    private readonly IFetcher? _fetcher;

    /// <summary>Opens a session over <paramref name="workspace"/>, granting exactly the areas
    /// named.</summary>
    /// <param name="workspace">Where the journal and world live.</param>
    /// <param name="grantedAreas">Target prefixes this session may write; an empty list grants
    /// nothing, there is no ambient grant or "everything" prefix, and a step reaching outside is
    /// refused before the first byte. Pass the subject's area, not the workspace.</param>
    /// <param name="seals">Areas nothing may write; user data belongs here.</param>
    /// <param name="grantedSources">Address prefixes this session may read from outside the
    /// machine,
    /// in the fetcher's own effect family. Null or empty grants nothing, so a plan that would
    /// download is refused before a packet moves rather than after: reach is consented to, never
    /// assumed from the fact that a step asked.</param>
    /// <param name="fetcher">How bytes come from outside; null leaves the session filesystem-only
    /// and any step declaring a read outside is refused for want of a grant.</param>
    /// <param name="grantedProcesses">Executable targets this session may start. Null or empty
    /// grants no process reach.</param>
    /// <param name="secrets">The contributing plugin's scoped vault. Required only when a process
    /// request carries secret references.</param>
    /// <param name="grantedStore">Blob addresses this session may re-materialize from the content
    /// store. Null or empty grants no store read; a store read reaches nothing outside the machine,
    /// so this is the plan's declaration of which already-admitted blobs it will place, not a
    /// person's consent to a host.</param>
    public KernelSession(
        KernelWorkspace workspace,
        IReadOnlyList<string> grantedAreas,
        IReadOnlyList<Seal>? seals = null,
        IReadOnlyList<string>? grantedSources = null,
        IFetcher? fetcher = null,
        IReadOnlyList<string>? grantedProcesses = null,
        ISecretVault? secrets = null,
        IReadOnlyList<string>? grantedStore = null)
    {
        Directory.CreateDirectory(workspace.Root);
        _journal = new SqliteJournal(workspace.Journal);
        _realm = new LocalRealm(
            workspace.World, workspace.Stage, workspace.Store, projections: workspace.Projections);
        // One consented list drives both enforcement points: the broker covers the address a step
        // declared, and the fetcher covers wherever a publisher redirects it - which no plan could
        // have declared, and which nothing outside this list may reach.
        var sources = grantedSources ?? Array.Empty<string>();
        _fetcher = fetcher?.Within(sources);

        var granted = new Dictionary<string, IReadOnlyList<string>>
        {
            ["fs"] = grantedAreas,
            ["proc"] = grantedProcesses ?? Array.Empty<string>(),
        };
        if (_fetcher is not null)
            granted[_fetcher.Kind] = sources;

        // A store read reaches nothing outside the machine, so its grant is not a person's consent
        // to a host but the plan's own declaration of which already-admitted blobs it will place. The
        // blob id is content-addressed, so covering exactly the declared ids grants no more than the
        // bytes the plan named - the same "grant exactly what was declared" the fetcher grants under.
        var store = grantedStore ?? Array.Empty<string>();
        if (store.Count > 0)
            granted[LocalRealm.StoreSourceKind] = store;

        _broker = new CapabilityBroker(granted, seals);

        var ordinaryObserver = new RealmObserver(_realm);
        var archiveObserver = new ArchiveProjectionObserver(_realm, ordinaryObserver);
        Observer = new ArtifactTreeProjectionObserver(_realm, archiveObserver);
        var ordinaryExecutor = new RealmExecutor(_realm, _fetcher);
        var archiveExecutor = new ArchiveProjectionExecutor(_realm, ordinaryExecutor);
        Reconciler = new Reconciler(
            _journal, Observer,
            new ArtifactTreeProjectionExecutor(_realm, archiveExecutor), _broker,
            adaptive: new AdaptiveBarrierPolicy(BarrierPolicy.Default.MaxConcurrency));
        Supervisor = new ProcessSupervisor(
            _journal, _broker, secrets ?? RefusingSecretVault.Instance, _realm);
        Questions = new QuestionChannel();
    }

    /// <summary>What the world currently looks like.</summary>
    public IWorldObserver Observer { get; }

    /// <summary>The engine that applies a plan.</summary>
    public Reconciler Reconciler { get; }

    /// <summary>The process boundary over this session's journal, grants and realm.</summary>
    public ISupervisor Supervisor { get; }

    /// <summary>The only channel from contributed code to a person.</summary>
    public QuestionChannel Questions { get; }

    /// <summary>What the realm can honestly do, for a surface to report rather than
    /// assume.</summary>
    public RealmFeatures Features => _realm.Features;

    /// <summary>Resolves what the world would be brought to, without touching it; nothing is
    /// approved yet.</summary>
    public static Proposal Propose(OperationId operation, IReadOnlyList<StepEnvelope> planned) =>
        new(operation, planned);

    /// <summary>Why a step may not run, or null when it may; checked before the first
    /// byte.</summary>
    public Diagnostic? Validate(StepEnvelope step) => _broker.Validate(step);

    /// <summary>Recovers anything an earlier run left unfinished; an interrupted run is the normal
    /// case, so this runs before any command touches the world. It also collects projection ledger
    /// records whose target is gone — a harmless accelerator sweep folded into the pass that already
    /// runs once before work begins, so the ledger tracks live projections rather than growing
    /// without bound.</summary>
    public async Task<RecoveryReport> RecoverAsync(CancellationToken ct)
    {
        var report = await new Recovery(_journal, Observer).RunAsync(ct).ConfigureAwait(false);
        await _realm.PruneOrphanedProjectionsAsync(ct).ConfigureAwait(false);
        return report;
    }

    /// <summary>Reads every journal row, oldest first.</summary>
    public Task<IReadOnlyList<JournalEntry>> ReadJournalAsync(CancellationToken ct) =>
        _journal.ReadAllAsync(ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _journal.DisposeAsync();

    private sealed class RefusingSecretVault : ISecretVault
    {
        public static readonly RefusingSecretVault Instance = new();

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
            throw new InvalidOperationException("this kernel session has no secret vault");

        public Task<T> UseAsync<T>(
            SecretRef reference, Func<string, Task<T>> use, CancellationToken ct = default) =>
            throw new InvalidOperationException("this kernel session has no secret vault");

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
            throw new InvalidOperationException("this kernel session has no secret vault");
    }

    /// <summary>Observes the world through a realm.</summary>
    private sealed class RealmObserver(LocalRealm realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(
            Effect effect, Fingerprint? promised, CancellationToken ct) =>
            realm.FingerprintAsync(effect.Target, BlobId.AlgorithmOf(promised), ct);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm.HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm.DiscardAsync(step, ct);
    }

    /// <summary>Applies a step through the realm, under the handle the kernel issued. Two shapes,
    /// told apart by the step's own declaration rather than by a payload schema: a step declaring a
    /// read outside the machine has its target filled from there, and every other step places the
    /// bytes it carries. The kernel therefore learns no download format — the address is already in
    /// the effect, where it had to be declared to be granted at all.</summary>
    private sealed class RealmExecutor(LocalRealm realm, IFetcher? fetcher) : IStepExecutor
    {
        public async Task ExecuteAsync(
            StepEnvelope step,
            ICapability capability,
            IReadOnlyDictionary<string, string> expected,
            CancellationToken ct)
        {
            var writes = step.Effects.Where(e => e.Write).ToList();
            var storeSources = step.Effects
                .Where(e => !e.Write && e.Kind == LocalRealm.StoreSourceKind).ToList();
            var sources = fetcher is null
                ? new List<Effect>()
                : step.Effects.Where(e => !e.Write && e.Kind == fetcher.Kind).ToList();

            // A store materialization places a blob the realm already holds: one store read paired
            // with one write, addressed by the blob id, with no fetcher and nothing read from
            // outside. It is the source family a repair restores a deleted pack override under.
            if (storeSources.Count > 0)
            {
                if (storeSources.Count != 1 || writes.Count != 1 || sources.Count != 0)
                    throw new InvalidOperationException(
                        $"step '{step.Id.Value}' declares {storeSources.Count} store sources, " +
                        $"{sources.Count} fetch sources and {writes.Count} writes; a store " +
                        "materialization pairs exactly one store read with one write");
                await realm.MaterializeFromStoreAsync(
                    capability, step.Id, writes[0].Target, storeSources[0], ct);
                return;
            }

            if (sources.Count == 0)
            {
                foreach (var effect in writes)
                    await realm.WriteAsync(
                        capability, step.Id, effect.Target, step.Body.Bytes,
                        Promised(expected, effect), ct);
                return;
            }

            // One source, one target: a step that fetched two things could only report one outcome,
            // and the resumable unit the whole design rests on is the step.
            if (sources.Count != 1 || writes.Count != 1)
                throw new InvalidOperationException(
                    $"step '{step.Id.Value}' declares {sources.Count} sources and {writes.Count} " +
                    "writes; a fetch step pairs exactly one of each");

            await realm.WriteAsync(
                capability, step.Id, writes[0].Target, fetcher!, sources[0],
                Promised(expected, writes[0]), ct);
        }

        private static Fingerprint? Promised(
            IReadOnlyDictionary<string, string> expected, Effect effect) =>
            expected.TryGetValue(effect.Target, out var promise) ? new Fingerprint(promise) : null;
    }
}
