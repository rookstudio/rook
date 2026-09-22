using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>States what a Minecraft instance is made of, as steps the platform is free to schedule,
/// interrupt, resume and refuse. Not one byte is written here: a plan is a claim about content, and
/// the address it comes from is declared in the step's own effects, which is the only reason a
/// capability can be issued for it at all.
///
/// <para>Every step is a fetch: one read from a declared host paired with one write to one target,
/// promised by the digest the publisher already put in its manifest. That pairing is what lets the
/// platform verify before it commits - the bytes are checked against Mojang's own digest while they
/// are still in staging, so a truncated download is discarded instead of installed.</para>
///
/// <para>The plan is a pure function of the durable descriptor and resolved metadata: called again
/// on retry it names the same steps with the same ids, which is what makes an interrupted install
/// resumable rather than restartable.</para></summary>
internal sealed class MinecraftPlan : IReconcilable
{
    private readonly MinecraftEngine _engine;
    private readonly BindableMinecraftInstanceResolver _instances;
    private readonly BindableManagedJavaState _managedJava;
    private readonly BindableMinecraftModState _mods;
    private readonly BindableMinecraftPackState _packs;
    private readonly AssetIndexReader _assets;

    /// <summary>Creates a planner over one transport, one metadata source and one cache
    /// directory.</summary>
    /// <param name="http">The transport for plan-time asset-index reads. Not owned.</param>
    /// <param name="engine">The shared ReLib metadata and profile resolver.</param>
    /// <param name="instances">The activated named-instance descriptor resolver.</param>
    /// <param name="managedJava">The activated durable managed Java state reader.</param>
    /// <param name="mods">The activated durable mod desired-state reader.</param>
    /// <param name="packs">The activated durable pack desired-state reader.</param>
    /// <param name="cache">Where asset indexes are kept between processes, beside the metadata the
    /// engine caches; null reads them every time.</param>
    public MinecraftPlan(
        HttpClient http,
        MinecraftEngine engine,
        BindableMinecraftInstanceResolver instances,
        BindableManagedJavaState managedJava,
        BindableMinecraftModState mods,
        BindableMinecraftPackState packs,
        string? cache = null)
    {
        _engine = engine;
        _instances = instances;
        _managedJava = managedJava;
        _mods = mods;
        _packs = packs;
        _assets = new AssetIndexReader(http, cache);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        var resolved = await _instances.ResolveAsync(subject, ct: ct);
        var version = resolved.Instance.GameVersion;
        var root = resolved.Instance.StorageRoot;
        var profile = await _engine.ResolveAsync(resolved.Roots, ct);
        var fetches = new Fetches();

        Client(fetches, root, version, profile);

        // Three library families, one loop: the platform places bytes and does not care which
        // classpath a jar will end up on. Which of them the JVM is pointed at is the launch step's
        // business, and it reads the same profile.
        foreach (var library in profile.Libraries
            .Concat(profile.ModuleLibraries)
            .Concat(profile.InstallerLibraries))
        {
            Library(fetches, root, version, library);
        }

        await AssetsAsync(fetches, root, version, profile, ct);

        var natives = NativeProjection.Build(root, profile);
        var java = await ManagedJavaAsync(resolved.Instance, ct);
        var mods = await ModsAsync(resolved.Instance, ct);
        var packs = await PacksAsync(resolved.Instance, ct);
        return [.. fetches.Steps, natives.Step, .. java, .. mods, .. packs];
    }

    /// <summary>The managed Java generation this instance converges to, as steps, when its Java
    /// policy is Managed. Read purely from durable state a selection already resolved: the desired
    /// generation is Pending until an apply confirms it, and Active afterwards, so a re-plan after a
    /// successful install names the same steps rather than needing the network again. A Managed
    /// instance with neither is a selection that never ran, and refusing here is the honest answer.</summary>
    private async Task<IReadOnlyList<PlannedStep>> ManagedJavaAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        if (instance.Java.Mode != MinecraftJavaMode.Managed)
            return [];

        var state = await _managedJava.GetAsync(instance.Id, ct);
        var generation = state.Pending ?? state.Active
            ?? throw new InvalidOperationException(
                $"instance '{instance.Id}' selects managed Java but no runtime generation is "
                + "resolved yet; run java select first");
        return ManagedJavaSteps.Build(generation);
    }

    /// <summary>The mod generation this instance converges to, as governed fetches, read purely from
    /// durable desired state a request already resolved. The desired lock is Pending until an apply
    /// confirms it and Active afterwards, so a re-plan after a successful install names the same
    /// steps rather than needing Modrinth again. An instance with neither has no requested mods, and
    /// no steps is the honest answer — never a refusal, because an empty mod set is a valid one.</summary>
    private async Task<IReadOnlyList<PlannedStep>> ModsAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var state = await _mods.GetAsync(instance.Id, ct);
        var lockState = state.Pending ?? state.Active;
        if (lockState is null)
            return [];
        var fetches = ModGenerationSteps.Build(lockState.Recipe, instance.StorageRoot);
        // A ModLauncher loader (Forge, NeoForge) scans <gameDir>/mods itself and has no addMods
        // property, so the generation is projected into mods/ as one immutable tree the apply
        // replaces atomically. A knot loader is pointed at the external generation directory at
        // launch instead, so its mods/ is left untouched here.
        return IsModLauncherLoader(instance.Loader?.Uid)
            && ModTreeProjection.Build(instance.StorageRoot, lockState.Recipe) is { } projection
            ? [.. fetches, projection]
            : fetches;
    }

    private static bool IsModLauncherLoader(string? uid) =>
        uid is WellKnownUids.Forge or WellKnownUids.NeoForge;

    /// <summary>The pack generation this instance converges to, as governed fetches, read purely
    /// from durable desired state an import already resolved. The desired recipe is Pending until an
    /// apply confirms it and Active afterwards, so a re-plan names the same steps rather than
    /// re-inspecting the archive. The pack's downloads are fetched, and its publisher-owned overrides
    /// are re-materialized from the content store the archive staging admitted them into, so a repair
    /// restores an override deleted from a live instance without the archive present. User-owned
    /// overrides land in sealed subtrees and stay import-time-only. An instance with no imported pack
    /// has no steps, never a refusal.</summary>
    private async Task<IReadOnlyList<PlannedStep>> PacksAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var state = await _packs.GetAsync(instance.Id, ct);
        var recipe = state?.Pending ?? state?.Active;
        return recipe is null
            ? []
            :
            [
                .. PackGenerationSteps.Build(recipe, instance.StorageRoot),
                .. PackOverrideStoreSteps.Build(recipe, instance.StorageRoot),
            ];
    }

    private static void Client(
        Fetches fetches,
        string root,
        string version,
        LaunchProfile profile)
    {
        if (profile.ClientJarUrl is null || profile.ClientJarSha1 is null)
            throw new InvalidOperationException(
                $"version '{version}' publishes no client jar with a digest, so there is nothing "
                + "this ecosystem could promise for it");

        fetches.Add(
            profile.ClientJarUrl,
            Layout.ClientJar(root, version),
            profile.ClientJarSha1,
            SizeOf(profile.ClientJarSize, version, "client jar"));
    }

    private static void Library(
        Fetches fetches,
        string root,
        string version,
        LibraryEntry library)
    {
        // A natives-only library has no main artifact at all - the LWJGL 2 platform jars are the
        // whole class of them - and asking for one would fetch a 404 under a promise.
        var nativeOnly = library.Natives is not null
            && library.Url is null && library.MavenBaseUrl is null;

        if (!nativeOnly)
            fetches.Add(
                UrlOf(library, library.Name, library.Url),
                Layout.Library(root, library.Name),
                DigestOf(library.Sha1, version, library.Name),
                SizeOf(library.Size, version, library.Name));

        if (library.Natives is null)
            return;

        var classifier = Layout.NativeClassifier(library.Natives.Natives, Platform.OsName);
        if (classifier is null)
        {
            // Nothing is missing: a library can simply publish no native for this platform, and the
            // rules that would have excluded it have already been evaluated by the merge.
            return;
        }

        var coordinate = Layout.WithClassifier(library.Name, classifier);
        var published = library.Classifiers is not null
            && library.Classifiers.TryGetValue(classifier, out var entry) ? entry : null;

        fetches.Add(
            UrlOf(library, coordinate, published?.Url),
            Layout.Library(root, coordinate),
            DigestOf(published?.Sha1, version, coordinate),
            SizeOf(published?.Size, version, coordinate));
    }

    private async Task AssetsAsync(
        Fetches fetches,
        string root,
        string version,
        LaunchProfile profile,
        CancellationToken ct)
    {
        if (profile.AssetIndex is not { } index)
            return;

        // Only the hashed layout is laid out here. The two older ones materialize the same objects
        // under their published names, which is a second layout rather than a second download, and
        // refusing is the honest answer until it exists: recorded in docs/known-gaps.md.
        var layout = LegacyAssetIndex.LayoutFor(index);
        if (layout != AssetLayout.Hashed)
            throw new InvalidOperationException(
                $"version '{version}' uses the {layout} asset layout, which this ecosystem does "
                + "not place yet");

        fetches.Add(index.Url, Layout.AssetIndex(root, index.Id), index.Sha1,
            SizeOf(index.Size, version, $"asset index '{index.Id}'"));

        // An asset object is named by its own digest, so the target, the address and the promise
        // are all the same forty characters - the one place in this plan where content addressing
        // is Mojang's own idea rather than the platform's.
        foreach (var asset in await _assets.ReadAsync(index, ct))
            fetches.Add(
                Layout.AssetObjectUrl(asset.Digest),
                Layout.AssetObject(root, asset.Digest),
                asset.Digest,
                asset.Size);
    }

    /// <summary>Where an artifact is published: the resolved url when the manifest gave one, and
    /// the Maven layout under a repository base when it gave a coordinate instead.</summary>
    private static string UrlOf(LibraryEntry library, string coordinate, string? resolved)
    {
        if (resolved is not null)
            return resolved;

        var repository = (library.MavenBaseUrl ?? MavenRepositories.LibrariesMinecraftNet)
            .TrimEnd('/');

        return $"{repository}/{Layout.MavenToRelativePath(coordinate)}";
    }

    /// <summary>The publisher's digest, or a refusal naming exactly what could not be
    /// promised.</summary>
    private static string DigestOf(string? sha1, string version, string coordinate)
        => sha1 ?? throw new InvalidOperationException(
            $"'{coordinate}' in version '{version}' publishes no SHA-1. The platform verifies "
            + "every byte against a promise before committing it, and an unpromised artifact "
            + "would have to be installed on trust");

    /// <summary>The exact publisher size, or a refusal before an unbounded fetch reaches a
    /// realm.</summary>
    private static long SizeOf(long? size, string version, string artifact) =>
        size is >= 0
            ? size.Value
            : throw new InvalidOperationException(
                $"'{artifact}' in version '{version}' publishes no valid byte size. The platform "
                + "bounds every download before reading its body");

    /// <summary>Collects the steps, at most one per target.</summary>
    private sealed class Fetches
    {
        private readonly HashSet<string> _targets = new(StringComparer.Ordinal);
        private readonly List<PlannedStep> _steps = [];

        /// <summary>Every step collected, in the order they were declared.</summary>
        public IReadOnlyList<PlannedStep> Steps => _steps;

        /// <summary>Adds one fetch, unless this target already has one.</summary>
        /// <param name="url">Where the bytes are published.</param>
        /// <param name="target">Where they land, as an address the realm resolves.</param>
        /// <param name="sha1">The publisher's digest for them.</param>
        /// <param name="size">The exact byte size the publisher declared.</param>
        public void Add(string url, string target, string sha1, long size)
        {
            if (size < 0)
                throw new InvalidOperationException(
                    $"'{target}' publishes invalid byte size {size}");

            // Two libraries can resolve to one artifact and thousands of asset names to one object.
            // A plan naming a target twice would journal two intents for one outcome, so the first
            // one wins - they are the same content by construction, since the target is derived
            // from either the coordinate or the digest.
            if (!_targets.Add(target))
                return;

            _steps.Add(new PlannedStep(
                new StepEnvelope(
                    // The target is the step id: one step, one target, and the id a person sees in
                    // a journal is the thing that either arrived or did not.
                    new StepId(target),
                    new[]
                    {
                        new Effect(
                            "net", Layout.Declared(url), Write: false, ExactBytes: size),
                        new Effect("fs", target, Write: true),
                    },
                    // Nothing here is irreversible: content named by a digest can be placed again
                    // from the same digest, so the platform may cut a barrier anywhere it likes and
                    // interrupt any step without owing anyone a compensation.
                    Reversibility.Compensable,
                    Interruptible: true,
                    // A fetch carries no payload. The source address is already in the effect,
                    // where it had to be declared to be granted at all, and a second copy of it in
                    // a payload schema would be a format the platform then has to know.
                    new Payload("eco.minecraft/fetch@1", default)),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [target] = Promise.Published("sha1", sha1),
                }));
        }
    }
}
