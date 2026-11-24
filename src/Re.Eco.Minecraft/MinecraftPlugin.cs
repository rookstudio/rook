using Re.Abi;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Eco.Minecraft.Snapshots;
using Re.Vocab.Core;
using ReLib.Mods.Providers.Modrinth;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Sourcing;
using ReLib.Meta.Sources.MetaLauncher;
using ReLib.Meta.Sources.MetaLauncher.Client;

namespace Re.Eco.Minecraft;

/// <summary>Minecraft as an ecosystem: it declares what kind of subject it owns, which hosts it
/// will reach, and how to plan one - and nothing else. It holds no capability, opens no file and
/// knows nothing about journals, barriers or recovery, which is the whole claim the platform
/// makes about what an ecosystem has to be.
///
/// <para>It is also the first ecosystem here that is not a sample: the metadata is Mojang's real
/// published manifests, read through the engine this plugin alone depends on. That dependency is
/// deliberately one plugin's business - a platform that knew Minecraft's metadata format would have
/// stopped being a platform.</para></summary>
public sealed class MinecraftPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.minecraft");

    /// <summary>This ecosystem's own name for its kind of subject. Opaque to the platform: a colon,
    /// a slash and a word the kernel never interprets.</summary>
    public const string Kind = "eco:minecraft/instance";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly IMetaSource _metadata;
    private readonly string _metadataCache;
    private readonly string? _javaTarget;
    private readonly IJavaRuntimeLocator? _javaLocator;
    private readonly MinecraftEngine _engine;
    private readonly MinecraftStorageBoundaryProvider _storageBoundaries = new();
    private readonly MinecraftSettings _settings = new();
    private readonly BindableMinecraftInstanceResolver _instances = new();
    private readonly BindableManagedJavaState _managedJava = new();
    private readonly BindableMinecraftModState _mods = new();
    private readonly BindableMinecraftPackState _packs = new();
    private readonly IModSearchProvider _modSearch;
    private readonly string? _curseForgeApiKey;
    private MinecraftInstanceRegistry? _registry;
    private IStore? _store;

    /// <summary>Creates the ecosystem as a deployment gets it: its own transport, Mojang's manifests
    /// plus loader metadata from PrismLauncher's published repository, and a metadata cache under
    /// this machine's per-user application data.</summary>
    public MinecraftPlugin()
        : this(null, null, null, null, null)
    {
    }

    /// <summary>Creates the ecosystem over substituted parts, which is how it is tested with no
    /// network at all: a transport answering from memory and a metadata source that reads
    /// none.</summary>
    /// <param name="http">The transport; null creates one this plugin then owns.</param>
    /// <param name="metadata">Where component metadata comes from; null composes Mojang and
    /// PrismLauncher loader metadata over the plugin's transport.</param>
    /// <param name="metadataCache">Where the engine persists metadata between processes; null uses
    /// per-user application data.</param>
    /// <param name="javaTarget">The explicit Java executable target; null discovers an installed
    /// runtime matching the resolved profile.</param>
    /// <param name="javaLocator">Optional ReLib runtime locator, used to substitute discovery and
    /// exact-target inspection in tests.</param>
    /// <param name="curseForgeApiKey">The CurseForge API key; null or blank ships without the
    /// CurseForge mod provider, since its API refuses an unkeyed caller.</param>
    public MinecraftPlugin(
        HttpClient? http,
        IMetaSource? metadata,
        string? metadataCache,
        string? javaTarget = null,
        IJavaRuntimeLocator? javaLocator = null,
        string? curseForgeApiKey = null)
    {
        _curseForgeApiKey = string.IsNullOrWhiteSpace(curseForgeApiKey) ? null : curseForgeApiKey;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient();
        _metadata = metadata ?? new MergedMetaSource(
        [
            new MojangMetaSource(_http),
            new MetaLauncherSource(new MetaLauncherHttpClient(_http)),
        ]);
        _metadataCache = metadataCache ?? DefaultMetadataCache();
        _javaTarget = javaTarget;
        _javaLocator = javaLocator;
        _engine = new MinecraftEngine(_http, _metadata, _metadataCache, _javaLocator);

        // ReLib's Modrinth provider claims two one-time properties on the transport it is given -
        // BaseAddress and a User-Agent - and BaseAddress may only be set before that client sends
        // its first request. Building it here, once, while the plugin is assembled, keeps that
        // claim out of whichever command happens to run first and, more importantly, stops every
        // later command from building a second provider over an already-used client, which throws
        // rather than searches. The plugin owns the transport, so it settles this here.
        _modSearch = new ReLibModrinthSearchProvider(new ModrinthModProvider(_http));
    }

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                // Every aspect here is a promise this ecosystem keeps: an instance converges,
                // starts, describes its settings, and describes the user-owned storage a snapshot
                // would cover.
                new[]
                {
                    Aspects.Reconcilable,
                    Aspects.Launchable,
                    Aspects.Snapshotable,
                    Aspects.Presentable,
                },
                DisplayName: "Minecraft instance"));

        // Every host this ecosystem will reach, declared before it reaches one. A person sees these
        // purposes and consents to these prefixes; the broker then grants exactly them, so a step
        // addressing anything else is refused before the first packet instead of found in a log.
        foreach (var source in Layout.Sources)
            builder.Contribute(VocabularyPoints.Sources, source);

        builder.Component<MinecraftInstance>();
        builder.Component<MinecraftManagedJavaState>();
        builder.Component<MinecraftModDesiredState>();
        builder.Component<MinecraftPackDesiredState>();
        builder.Component<MinecraftSnapshot>();
        builder.Export<IStorageBoundaryProvider>(_ => _storageBoundaries);
        builder.Export<IPresentable>(_ => _settings);

        builder.Export<IReconcilable>(_ => new MinecraftPlan(
            _engine, _instances, _managedJava, _mods, _packs));
        builder.Export<ILaunchable>(_ => new MinecraftLaunch(
            _engine, _instances, _managedJava, _mods, _javaTarget));
        builder.Export<ISnapshotable>(_ => new MinecraftSnapshots(_storageBoundaries));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _storageBoundaries.Bind(context.Store);
        _settings.Bind(context.Store);
        _instances.Bind(context.Store);
        _managedJava.Bind(context.Store);
        _mods.Bind(context.Store);
        _packs.Bind(context.Store);
        _store = context.Store;
        _registry = new MinecraftInstanceRegistry(context.Store);
        return Task.CompletedTask;
    }

    /// <summary>Creates one durable named instance after plugin activation.</summary>
    internal Task<MinecraftInstance> CreateInstanceAsync(
        CreateMinecraftInstance request,
        CancellationToken ct = default) =>
        (_registry ?? throw new InvalidOperationException(
            "The Minecraft instance registry is not active."))
        .CreateAsync(request, ct);

    /// <summary>Creates a read-only catalog over this plugin's exact configured metadata source,
    /// governed by the active store so <c>version refresh</c> persists what a listing reads. The
    /// store is bound at activation, so a catalog created before the plugin is active is un-governed
    /// (live only) — every production caller resolves it after activation.</summary>
    internal IMinecraftVersionCatalog CreateVersionCatalog() =>
        new MinecraftVersionCatalog(
            new MinecraftCatalog(_metadata),
            _metadataCache,
            _store is null ? null : new MinecraftCatalogRegistry(_store));

    /// <summary>The active instance registry, so a snapshot resolves an instance's storage root and
    /// game version from the same durable descriptors every other command reads.</summary>
    internal MinecraftInstanceRegistry InstanceRegistry() =>
        _registry ?? throw new InvalidOperationException(
            "The Minecraft instance registry is not active.");

    /// <summary>The durable snapshot metadata registry over the active store.</summary>
    internal MinecraftSnapshotRegistry SnapshotRegistry() =>
        new(_store ?? throw new InvalidOperationException(
            "The Minecraft plugin store is not active."));

    /// <summary>Every content-store address this ecosystem still needs, as promise tokens, so a
    /// collector can treat any blob outside this set as reclaimable. It is an over-approximation on
    /// purpose: a blob named here is never collected, a blob missing here is only a cache entry. It
    /// unions three families that between them name all content a launch, a repair, or a restore can
    /// reach — game files (libraries, assets, the client jar and installer toolchain, derivable only
    /// from each instance's plan against resolved metadata), the durable mod/pack/managed-Java
    /// desired state (both the Active generation the world holds and the Pending one a confirm will
    /// promote, because a superseded generation is still materialized until it is superseded on disk
    /// too), and every snapshot's captured bytes (a restore point must never be swept from under
    /// itself). Non-blob promises — a native extraction recipe, a Java projection tree — are named
    /// here as they fall out of a plan, and a caller that keys on real blob addresses simply ignores
    /// them, because those are materialized into the world rather than held in the store.
    ///
    /// <para>Planning an instance is a pure read of its durable descriptor and resolved metadata, so
    /// this needs no consent and places no byte; but resolving that metadata can reach the network on
    /// a cold cache, exactly as install and repair do. A caller that cannot derive one instance's
    /// plan must therefore fail closed — collect nothing — rather than treat that instance's game
    /// files as unreachable, which is why this throws instead of skipping.</para></summary>
    internal async Task<IReadOnlyCollection<string>> ReachableContentAddressesAsync(
        CancellationToken ct)
    {
        var store = _store ?? throw new InvalidOperationException(
            "The Minecraft plugin store is not active.");
        var reachable = new HashSet<string>(StringComparer.Ordinal);

        // Game files: only a plan against resolved metadata names them, because the durable instance
        // descriptor records a version and roots, not the digests those resolve to. A plan folds in
        // one generation (Pending ?? Active) of mods, packs and Java besides; the durable sweep below
        // then adds the other generation, so nothing a live world holds is missed.
        var plan = new MinecraftPlan(
            _engine, _instances, _managedJava, _mods, _packs);
        foreach (var instance in await InstanceRegistry().ListAsync(ct).ConfigureAwait(false))
        {
            IReadOnlyList<PlannedStep> steps;
            try
            {
                steps = await plan.PlanAsync(new EntityRef(Kind, instance.Id), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new InvalidOperationException(
                    $"cannot derive the content instance '{instance.Id}' still needs, so no blob "
                    + "can be safely collected; resolve or delete the instance and retry "
                    + $"({exception.Message})",
                    exception);
            }

            foreach (var step in steps)
            foreach (var promise in step.Expected.Values)
                reachable.Add(promise);
        }

        // Both generations of every durable desired state, read directly and independently of any
        // instance, so a state left behind by a deleted instance still pins its bytes rather than
        // stranding them as falsely collectable.
        await foreach (var (_, packs) in store.QueryAsync<MinecraftPackDesiredState>(ct)
                           .ConfigureAwait(false))
        {
            AddPack(reachable, packs.Active);
            AddPack(reachable, packs.Pending);
        }

        await foreach (var (_, mods) in store.QueryAsync<MinecraftModDesiredState>(ct)
                           .ConfigureAwait(false))
        {
            AddMods(reachable, mods.Active);
            AddMods(reachable, mods.Pending);
        }

        await foreach (var (_, java) in store.QueryAsync<MinecraftManagedJavaState>(ct)
                           .ConfigureAwait(false))
        {
            AddJava(reachable, java.Active);
            AddJava(reachable, java.Pending);
        }

        await foreach (var (_, snapshot) in store.QueryAsync<MinecraftSnapshot>(ct)
                           .ConfigureAwait(false))
        {
            foreach (var entry in snapshot.Entries)
                reachable.Add(entry.Blob);
        }

        return reachable;
    }

    private static void AddPack(HashSet<string> reachable, PackGenerationRecipe? recipe)
    {
        if (recipe is null)
            return;
        foreach (var download in recipe.Downloads)
            reachable.Add(download.Promise);
        foreach (var @override in recipe.Overrides)
            reachable.Add(@override.Promise);
    }

    private static void AddMods(HashSet<string> reachable, ResolvedModLock? resolved)
    {
        if (resolved is null)
            return;
        foreach (var item in resolved.Recipe.Items)
            reachable.Add(item.Promise);
    }

    private static void AddJava(HashSet<string> reachable, ManagedJavaGeneration? generation)
    {
        if (generation is null)
            return;
        foreach (var artifact in generation.Artifacts)
            reachable.Add(artifact.Promise);
    }

    /// <summary>The user-owned storage boundary of one instance: the sealed subtrees a snapshot
    /// captures and a restore writes back into, resolved from the one provider a launch and a plan
    /// already agree on so the three never disagree about what is a person's own data.</summary>
    internal Task<StorageBoundaryDeclaration> DescribeStorageAsync(
        EntityRef subject,
        CancellationToken ct) =>
        _storageBoundaries.DescribeAsync(subject, ct);

    /// <summary>Creates a Java policy facade over this plugin's configured engine and active store,
    /// including the managed Java desired-state registry backed by the production resolver (engine
    /// profile → runtime describe → durable generation).</summary>
    internal MinecraftJavaRuntimeFacade JavaRuntimeFacade(IStore store) =>
        JavaRuntimeFacade(store, new ManagedJavaResolver(_engine, new MinecraftInstanceRegistry(store)));

    /// <summary>Creates a Java policy facade over a supplied managed resolver instead of the
    /// production one. The resolver is the single seam that reaches the network to describe a
    /// runtime, so substituting it stands a hermetic runtime description in front of the otherwise
    /// real registry, plan, reconciliation, and launch pipeline.</summary>
    internal MinecraftJavaRuntimeFacade JavaRuntimeFacade(IStore store, IManagedJavaResolver resolver)
    {
        var instances = new MinecraftInstanceRegistry(store);
        var managed = new MinecraftManagedJavaRegistry(store, instances, resolver);
        return new MinecraftJavaRuntimeFacade(instances, _engine, managed);
    }

    /// <summary>Creates a durable managed Java registry over the active store and a supplied
    /// resolver. The resolver is where the network describe-and-translate lives, kept out of the
    /// registry so its durable-state workflow stays pure.</summary>
    internal MinecraftManagedJavaRegistry ManagedJavaRegistry(IManagedJavaResolver resolver) =>
        new(
            _store ?? throw new InvalidOperationException(
                "The Minecraft plugin store is not active."),
            new MinecraftInstanceRegistry(_store),
            resolver);

    /// <summary>Creates read-only instance-aware mod discovery over this plugin's transport, fanned
    /// across every configured provider: Modrinth always, and CurseForge when a key is set. The
    /// CurseForge catalogue is mostly Forge and NeoForge content, so keying it is what makes search
    /// useful for those loaders.</summary>
    internal InstanceModSearchService CreateModSearch(IStore store) =>
        new(
            new MinecraftInstanceResolver(new MinecraftInstanceRegistry(store)),
            SearchProviders());

    /// <summary>The discovery providers a search fans across. Modrinth always answers over the
    /// already-built shared search provider; CurseForge joins only when a deployment configured its
    /// API key, since its search endpoint refuses an unkeyed caller.</summary>
    private IReadOnlyList<IModSearchProvider> SearchProviders()
    {
        var providers = new List<IModSearchProvider> { _modSearch };
        if (_curseForgeApiKey is not null)
            providers.Add(new Mods.CurseForge.CurseForgeMetadataProvider(_curseForgeApiKey, _http));
        return providers;
    }

    /// <summary>Creates the durable per-instance mod desired-state registry over this plugin's
    /// transport. The Modrinth metadata provider reads exact-size, digest, and dependency-closure
    /// authority straight into Eco's own <see cref="Mods.ModArtifact"/>; search stays the neutral
    /// discovery seam. The registry itself is pure desired state, so an effectful apply is the
    /// caller's reconciliation, never issued here.</summary>
    internal MinecraftModRegistry CreateModRegistry(IStore store) =>
        new(
            store,
            new MinecraftInstanceRegistry(store),
            Providers());

    /// <summary>The governed metadata providers a mod install resolves against. Modrinth always
    /// ships; CurseForge joins only when a deployment configured its API key, since the CurseForge
    /// API refuses an unkeyed caller. A mod id carries its provider prefix, so the planner routes
    /// <c>curseforge:238222</c> to the CurseForge provider and <c>modrinth:sodium</c> to Modrinth
    /// without either knowing about the other.</summary>
    private IReadOnlyList<IModMetadataProvider> Providers()
    {
        var providers = new List<IModMetadataProvider>
        {
            new Mods.Modrinth.ModrinthMetadataProvider(_modSearch, _http),
        };
        if (_curseForgeApiKey is not null)
            providers.Add(new Mods.CurseForge.CurseForgeMetadataProvider(_curseForgeApiKey, _http));
        return providers;
    }

    /// <summary>Creates the mod registry over this plugin's active store, so a caller mutates the
    /// same durable desired state the reconciler plans from.</summary>
    internal MinecraftModRegistry CreateModRegistry() =>
        CreateModRegistry(_store ?? throw new InvalidOperationException(
            "The Minecraft plugin store is not active."));

    /// <summary>Creates the mod registry over this plugin's active store and a supplied metadata
    /// provider set. The resolving providers are the network seam, kept out of the durable workflow
    /// so a test can drive it with a seeded artifact instead of a live Modrinth read.</summary>
    internal MinecraftModRegistry ModRegistry(IEnumerable<IModMetadataProvider> providers) =>
        new(
            _store ?? throw new InvalidOperationException(
                "The Minecraft plugin store is not active."),
            new MinecraftInstanceRegistry(_store),
            providers);

    /// <summary>The resolver a CurseForge pack import reaches the network through, or null when no
    /// API key was configured. A CurseForge pack names its files only by numeric id, so resolving
    /// them to governed downloads needs the same keyed API the CurseForge mod provider uses; without
    /// a key the pack cannot be resolved and the import path refuses it with a typed diagnostic.</summary>
    internal Packs.CurseForge.ICurseForgePackResolver? CurseForgePackResolver() =>
        _curseForgeApiKey is null
            ? null
            : new Packs.CurseForge.CurseForgePackResolver(_curseForgeApiKey, _http);

    /// <summary>Creates the durable per-instance pack desired-state registry over this plugin's
    /// active store. An import inspects an archive purely and records the desired generation Pending;
    /// the registry itself is pure desired state, so an effectful apply is the caller's
    /// reconciliation, never issued here.</summary>
    internal MinecraftPackRegistry PackRegistry(Func<string, bool>? instanceFileExists = null) =>
        new(
            _store ?? throw new InvalidOperationException(
                "The Minecraft plugin store is not active."),
            new MinecraftInstanceRegistry(_store),
            instanceFileExists);

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct)
    {
        // Only what this plugin created: an injected transport belongs to whoever injected it, and
        // disposing it would break a host that shares one across ecosystems.
        if (_ownsHttp)
            _http.Dispose();

        return Task.CompletedTask;
    }

    /// <summary>Where the metadata cache lives when nobody says otherwise: per-user application
    /// data, because it holds somebody else's published metadata rather than any part of the world
    /// the platform converges. That it is written outside every realm, and therefore outside the
    /// journal, is recorded in docs/known-gaps.md.</summary>
    private static string DefaultMetadataCache() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ReLauncherEx", "eco.minecraft", "meta");
}
