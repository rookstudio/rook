using Re.Abi;
using Re.Kernel.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Re.Kernel;

/// <summary>One absolute directory tree a session may journal effects into. The host composition
/// declares these; the kernel builds no path and applies no allowlist, so a root is a statement of
/// where an ecosystem's files live rather than a permission to be checked again.</summary>
/// <param name="Id">Stable, opaque, caller-supplied id a step names in
/// <see cref="StepEnvelope.Root"/>; never parsed as a path.</param>
/// <param name="Path">The absolute directory the realm owns. Every target routed to this root is
/// resolved beneath it and refused if it escapes.</param>
public sealed record KernelRealmRoot(string Id, string Path)
{
    /// <summary>The id of the session's default root, the one a step with no
    /// <see cref="StepEnvelope.Root"/> reaches.</summary>
    public const string DefaultId = "world";

    /// <summary>The default root: the workspace's own world directory.</summary>
    public static KernelRealmRoot World(KernelWorkspace workspace) =>
        new(DefaultId, workspace.World);
}

/// <summary>Where a run keeps its journal, staged writes and world — one place, so a command never
/// builds a path and the kernel never learns one.</summary>
public sealed record KernelWorkspace(string Root)
{
    /// <summary>The default workspace under the user's data directory.</summary>
    public static KernelWorkspace Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "rook", "kernel"));

    /// <summary>Where committed bytes live.</summary>
    public string World => Path.Combine(Root, "world");

    /// <summary>Where uncommitted writes wait; a staged form is unreferenced, so discarding it in
    /// recovery is safe.</summary>
    public string Stage => Path.Combine(Root, "stage");

    /// <summary>Where admitted content lives, addressed by its digest; defaults to a sibling of the
    /// world so a materialization is a clone or a link rather than a copy across a device
    /// boundary. A deployment may place it on another volume, where materialization copies.</summary>
    public string Store => StoreRoot ?? Path.Combine(Root, "store");

    /// <summary>An explicit store location. Null keeps the store beside the world.</summary>
    public string? StoreRoot { get; init; }

    /// <summary>Additional content-store roots after <see cref="Store"/>, in lookup order. The
    /// primary is always <see cref="Store"/>; blanks and duplicates are ignored. Null keeps the
    /// store single-root.</summary>
    public IReadOnlyList<string>? AdditionalStoreRoots { get; init; }

    /// <summary>Soft byte targets for some or all roots. Admission prefers a root below its
    /// target, and rebalancing moves overflow to roots with room. A target must name a configured
    /// root; null keeps every root untargeted.</summary>
    public IReadOnlyList<ContentStoreRootCapacity>? StoreCapacities { get; init; }

    /// <summary>Every content-store root in lookup order: <see cref="Store"/> first, then
    /// <see cref="AdditionalStoreRoots"/> with blanks and exact duplicates removed, so admission and
    /// lookup agree on which root wins a tie.</summary>
    public IReadOnlyList<string> StoreRoots
    {
        get
        {
            var roots = new List<string> { Store };
            var seen = new HashSet<string>(PathComparison) { Path.GetFullPath(Store) };
            foreach (var root in AdditionalStoreRoots ?? [])
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;
                if (seen.Add(Path.GetFullPath(root)))
                    roots.Add(root);
            }
            return roots;
        }
    }

    /// <summary>Reads an OS path list, as <c>RL_KERNEL_STORE_ROOTS</c> carries it: entries split on
    /// <see cref="Path.PathSeparator"/>, blanks ignored, exact duplicates removed in first-seen
    /// order. Each surviving entry is made absolute; an empty variable yields no additional roots.
    /// </summary>
    public static IReadOnlyList<string> ParseStoreRoots(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var seen = new HashSet<string>(PathComparison);
        var roots = new List<string>();
        foreach (var part in value.Split(Path.PathSeparator))
        {
            var entry = part.Trim();
            if (entry.Length == 0)
                continue;
            var full = Path.GetFullPath(entry);
            if (seen.Add(full))
                roots.Add(full);
        }
        return roots;
    }

    /// <summary>Reads per-root soft byte targets, as <c>RL_KERNEL_STORE_CAPACITY</c> carries them:
    /// entries split on <see cref="Path.PathSeparator"/>, each <c>ROOT=SIZE</c>. A size is exact
    /// bytes or a binary suffix (<c>KiB</c>, <c>MiB</c>, <c>GiB</c>, <c>TiB</c>, case-insensitive).
    /// Blanks are ignored; a malformed entry, a negative size or two targets for one root is a
    /// configuration error rather than a silently dropped target.
    /// </summary>
    public static IReadOnlyList<ContentStoreRootCapacity> ParseStoreCapacities(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var seen = new HashSet<string>(PathComparison);
        var targets = new List<ContentStoreRootCapacity>();
        foreach (var part in value.Split(Path.PathSeparator))
        {
            var entry = part.Trim();
            if (entry.Length == 0)
                continue;
            var separator = entry.LastIndexOf('=');
            if (separator <= 0 || separator == entry.Length - 1)
                throw new ArgumentException(
                    $"'{entry}' must be ROOT=SIZE for a content-store capacity", nameof(value));
            var path = entry[..separator].Trim();
            var size = entry[(separator + 1)..].Trim();
            if (path.Length == 0 || size.Length == 0)
                throw new ArgumentException(
                    $"'{entry}' must be ROOT=SIZE for a content-store capacity", nameof(value));
            var full = Path.GetFullPath(path);
            if (!seen.Add(full))
                throw new ArgumentException(
                    $"content-store root '{full}' has more than one capacity target", nameof(value));
            targets.Add(new ContentStoreRootCapacity(full, ParseCapacityBytes(size, entry)));
        }
        return targets;
    }

    private static long ParseCapacityBytes(string text, string entry)
    {
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
            && bytes >= 0)
        {
            return bytes;
        }

        (string Suffix, long Factor)[] units =
        [
            ("KiB", 1L << 10),
            ("MiB", 1L << 20),
            ("GiB", 1L << 30),
            ("TiB", 1L << 40),
            ("B", 1),
        ];
        foreach (var (suffix, factor) in units)
        {
            if (!text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                continue;
            var number = text[..^suffix.Length].Trim();
            if (long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                && value >= 0
                && value <= long.MaxValue / factor)
            {
                return value * factor;
            }
        }

        throw new ArgumentException(
            $"'{entry}' does not carry a byte size (use bytes or KiB/MiB/GiB/TiB)", nameof(text));
    }

    private static StringComparer PathComparison =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The journal database.</summary>
    public string Journal => Path.Combine(Root, "journal.db");

    /// <summary>The apply lease file. Its existence means nothing; membership is decided by an open
    /// exclusive handle (<see cref="ApplyLease"/>).</summary>
    public string ApplyLock => Path.Combine(Root, "apply.lock");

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
    private readonly KernelWorkspace _workspace;
    private readonly SqliteJournal _journal;
    private readonly IReadOnlyDictionary<string, LocalRealm> _realms;
    private readonly LocalRealm _defaultRealm;
    private readonly IReadOnlyList<string> _rootIds;
    private readonly IReadOnlyList<string> _missingRoots;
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
    /// <param name="managedHost">Optional durable session host a detached process is started
    /// through; platform-owned processes stay supervised in this session.</param>
    public KernelSession(
        KernelWorkspace workspace,
        IReadOnlyList<string> grantedAreas,
        IReadOnlyList<Seal>? seals = null,
        IReadOnlyList<string>? grantedSources = null,
        IFetcher? fetcher = null,
        IReadOnlyList<string>? grantedProcesses = null,
        ISecretVault? secrets = null,
        IReadOnlyList<string>? grantedStore = null,
        IManagedProcessHost? managedHost = null)
        : this(
            workspace, grantedAreas, seals, grantedSources, fetcher, grantedProcesses, secrets,
            grantedStore, realmRoots: null, managedHost: managedHost)
    {
    }

    /// <summary>Opens the session with the roots named in addition to the workspace world; see the
    /// single-root overload for the other parameters.</summary>
    /// <param name="workspace">Where the journal and world live.</param>
    /// <param name="grantedAreas">Target prefixes this session may write under the default
    /// root.</param>
    /// <param name="realmRoots">Additional absolute roots the session may journal into, each
    /// declared by host composition and named by steps through <see cref="StepEnvelope.Root"/>. The
    /// default <c>world</c> root is always open; an entry with that id replaces it, which is how a
    /// host points the whole session at one external directory. One realm is opened per root over
    /// the session's shared stage and store, so each root keeps its own escape boundary while the
    /// journal, staging area and leases stay single.</param>
    public KernelSession(
        KernelWorkspace workspace,
        IReadOnlyList<string> grantedAreas,
        IReadOnlyList<KernelRealmRoot>? realmRoots)
        : this(
            workspace, grantedAreas, seals: null, grantedSources: null, fetcher: null,
            grantedProcesses: null, secrets: null, grantedStore: null, realmRoots,
            managedHost: null)
    {
    }

    /// <summary>Opens the session with the roots named in addition to the workspace world and every
    /// other reach the caller grants; see the single-root overload for each parameter.</summary>
    public KernelSession(
        KernelWorkspace workspace,
        IReadOnlyList<string> grantedAreas,
        IReadOnlyList<Seal>? seals,
        IReadOnlyList<string>? grantedSources,
        IFetcher? fetcher,
        IReadOnlyList<string>? grantedProcesses,
        ISecretVault? secrets,
        IReadOnlyList<string>? grantedStore,
        IReadOnlyList<KernelRealmRoot>? realmRoots,
        IManagedProcessHost? managedHost = null)
    {
        _workspace = workspace;
        Directory.CreateDirectory(workspace.Root);
        _journal = new SqliteJournal(workspace.Journal);

        var roots = DeclareRoots(workspace, realmRoots);
        var realms = new Dictionary<string, LocalRealm>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var root in roots)
        {
            // Captured before the realm materializes the directory: a root that vanished between a
            // journalled intent and this restart is evidence recovery must see, not something the
            // session should quietly recreate and report as "nothing was there".
            var existed = Directory.Exists(root.Path);
            realms[root.Id] = OpenRealm(root, workspace, seals);
            if (!existed && !string.Equals(root.Id, KernelRealmRoot.DefaultId, StringComparison.Ordinal))
                missing.Add(root.Id);
        }

        _realms = realms;
        _defaultRealm = realms[KernelRealmRoot.DefaultId];
        _rootIds = roots.Select(root => root.Id).ToArray();
        _missingRoots = missing;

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

        // The additional roots are declared by composition, so the declaration is the grant for
        // their filesystem family; every other family still needs its named prefix.
        _broker = new CapabilityBroker(
            granted, seals,
            _rootIds.Where(id => !string.Equals(id, KernelRealmRoot.DefaultId, StringComparison.Ordinal))
                .ToArray());

        var ordinaryObserver = new RealmObserver(ResolveRealm);
        var archiveObserver = new ArchiveProjectionObserver(
            _defaultRealm, ordinaryObserver, ResolveRealm);
        Observer = new ArtifactTreeProjectionObserver(
            _defaultRealm, archiveObserver, ResolveRealm);
        var ordinaryExecutor = new RealmExecutor(ResolveRealm, _fetcher);
        var archiveExecutor = new ArchiveProjectionExecutor(
            _defaultRealm, ordinaryExecutor, ResolveRealm);
        Reconciler = new Reconciler(
            _journal, Observer,
            new ArtifactTreeProjectionExecutor(_defaultRealm, archiveExecutor, ResolveRealm), _broker,
            adaptive: new AdaptiveBarrierPolicy(BarrierPolicy.Default.MaxConcurrency));
        Supervisor = new ProcessSupervisor(
            _journal, _broker, secrets ?? RefusingSecretVault.Instance,
            _defaultRealm, _realms, managedHost);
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
    public RealmFeatures Features => _defaultRealm.Features;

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
    public Task<RecoveryReport> RecoverAsync(CancellationToken ct) =>
        RecoverAsync(ct, leaseHeld: false);

    /// <summary>Recovery is a writer: it can discard a staged tree or close a process intent. Take
    /// the workspace apply lease unless the caller already holds it (reconciliation spans recovery
    /// and apply under one lease).</summary>
    internal async Task<RecoveryReport> RecoverAsync(CancellationToken ct, bool leaseHeld)
    {
        IDisposable? lease = null;
        try
        {
            if (!leaseHeld)
                lease = ApplyLease.Acquire(_workspace);

            // Recovery observes through the same root router the apply path uses, so an intent
            // written against an external root is classified against that root and not against
            // the world.
            var report = await new Recovery(_journal, Observer, _rootIds, _missingRoots)
                .RunAsync(ct).ConfigureAwait(false);
            foreach (var realm in _realms.Values)
                await realm.PruneOrphanedProjectionsAsync(ct).ConfigureAwait(false);
            return report;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    /// <summary>Reads every journal row, oldest first.</summary>
    public Task<IReadOnlyList<JournalEntry>> ReadJournalAsync(CancellationToken ct) =>
        _journal.ReadAllAsync(ct);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _journal.DisposeAsync();

    /// <summary>Turns an opaque root id into the realm opened for it. Null and the default id reach
    /// the session's world; a root that was never declared is refused with a typed diagnostic
    /// naming it rather than silently reaching some other directory.</summary>
    private LocalRealm ResolveRealm(string? root)
    {
        if (root is null
            || string.Equals(root, KernelRealmRoot.DefaultId, StringComparison.Ordinal))
            return _defaultRealm;
        if (_realms.TryGetValue(root, out var realm))
            return realm;

        throw new CapabilityRefusedException(new Diagnostic(
            "realm.unknown-root", null, null,
            $"root '{root}' is not open in this session; the host composition declares which roots " +
            "a plan may reach"));
    }

    /// <summary>The roots to open: the workspace world, plus every declared root, where a declared
    /// entry for the default id replaces the workspace world.</summary>
    private static IReadOnlyList<KernelRealmRoot> DeclareRoots(
        KernelWorkspace workspace, IReadOnlyList<KernelRealmRoot>? declared)
    {
        var roots = new Dictionary<string, KernelRealmRoot>(StringComparer.Ordinal)
        {
            [KernelRealmRoot.DefaultId] = KernelRealmRoot.World(workspace),
        };
        foreach (var root in declared ?? [])
        {
            ArgumentNullException.ThrowIfNull(root);
            ArgumentException.ThrowIfNullOrWhiteSpace(root.Id);
            if (!Path.IsPathRooted(root.Path))
                throw new ArgumentException(
                    $"realm root '{root.Id}' must be an absolute path so a restart resolves the " +
                    "same directory", nameof(declared));
            roots[root.Id] = root;
        }
        return roots.Values.ToArray();
    }

    /// <summary>Opens a realm over a root, sharing the workspace's stage and store. Each root gets
    /// its own projection ledger so an accelerator record for one root can never be read against
    /// another root's identical relative target; the default root keeps the workspace's original
    /// ledger so an existing one stays valid.</summary>
    private static LocalRealm OpenRealm(
        KernelRealmRoot root, KernelWorkspace workspace, IReadOnlyList<Seal>? seals)
    {
        var projections = string.Equals(root.Id, KernelRealmRoot.DefaultId, StringComparison.Ordinal)
            ? workspace.Projections
            : Path.Combine(workspace.Projections, "roots", RootKey(root.Id));
        return new LocalRealm(
            root.Path, workspace.Stage, workspace.Store,
            storeCapacities: workspace.StoreCapacities ?? [],
            storeRoots: workspace.StoreRoots,
            projections: projections,
            seals: seals);
    }

    private static string RootKey(string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..16];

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

    /// <summary>Observes a target inside the realm named by the effect's root.</summary>
    private sealed class RealmObserver(Func<string?, LocalRealm> realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(
            Effect effect, Fingerprint? promised, CancellationToken ct) =>
            ObserveAsync(null, effect, promised, ct);

        public Task<Fingerprint?> ObserveAsync(
            string? root, Effect effect, Fingerprint? promised, CancellationToken ct) =>
            realm(root).FingerprintAsync(effect.Target, BlobId.AlgorithmOf(promised), ct);

        public Task<bool> ExistsAsync(string? root, Effect effect, CancellationToken ct) =>
            Task.FromResult(realm(root).Exists(effect.Target));

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm(null).HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm(null).DiscardAsync(step, ct);
    }

    /// <summary>Applies a step through the realm its root names, under the handle the kernel
    /// issued. Three shapes, told apart by the step's own declaration rather than by a payload
    /// schema: a store read places an already-admitted blob, a read outside the machine has its
    /// target filled from there, and every other step places the bytes it carries. A delete effect
    /// removes its target instead of placing bytes and pairs with no source. The kernel therefore
    /// learns no download format — the address is already in the effect, where it had to be
    /// declared to be granted at all.</summary>
    private sealed class RealmExecutor(
        Func<string?, LocalRealm> realms, IFetcher? fetcher) : IStepExecutor
    {
        public async Task ExecuteAsync(
            StepEnvelope step,
            ICapability capability,
            IReadOnlyDictionary<string, string> expected,
            CancellationToken ct)
        {
            var realm = realms(step.Root);
            var deletes = step.Effects.Where(EffectKinds.IsDelete).ToList();
            var writes = step.Effects
                .Where(effect => effect.Write && !EffectKinds.IsDelete(effect))
                .ToList();
            var storeSources = step.Effects
                .Where(e => !e.Write && e.Kind == LocalRealm.StoreSourceKind).ToList();
            var sources = fetcher is null
                ? new List<Effect>()
                : step.Effects.Where(e => !e.Write && e.Kind == fetcher.Kind).ToList();

            // A delete removes what is there; it has no bytes to place and therefore no source to
            // pair with. Writes declared alongside it run first, so a step can replace a target and
            // remove an obsolete sibling in one journalled unit.
            if (deletes.Count > 0)
            {
                if (storeSources.Count > 0 || sources.Count > 0)
                    throw new InvalidOperationException(
                        $"step '{step.Id.Value}' declares a delete together with a read source; a " +
                        "delete removes a target and has nothing to read");
                foreach (var effect in writes)
                    await realm.WriteAsync(
                        capability, step.Id, effect.Target, step.Body.Bytes,
                        Promised(expected, effect), ct);
                foreach (var effect in deletes)
                    await realm.DeleteAsync(capability, step.Id, effect.Target, ct);
                return;
            }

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
