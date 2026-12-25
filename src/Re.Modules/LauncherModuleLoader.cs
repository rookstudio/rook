using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Product;
using Re.Product.Sharing;
using Re.Module.Sdk;
using Re.Modules;
using Re.GameKit;

namespace Re.Modules;

/// <summary>One directory the release-authority admission seam refused before it could enter the
/// candidate set. The error text is also recorded in <see cref="LauncherModuleSet.Errors"/>; the
/// typed fields keep the refusal reason available to diagnostics and tests.</summary>
internal sealed record ModuleReleaseRefusal(
    string Directory,
    string? ModuleId,
    ModuleReleaseInventoryEntry? Entry,
    ReleaseInventoryStatus Status,
    ReleaseInventoryReason Reason,
    string Error)
{
    internal bool IsReserved => Status == ReleaseInventoryStatus.Reserved;
}

/// <summary>One module after registration, with the plugin identities it contributed.</summary>
public sealed record LoadedModule(
    ILauncherModule Module,
    IReadOnlyList<(PluginId Id, IPlugin Plugin)> Plugins)
{
    /// <summary>The permissions the manifest declared, preserved for consumers that gate actions
    /// on them. The loader does not interpret the names; trust is still assigned, not claimed.</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>The descriptive capability names the manifest declared. Not a permission grant and
    /// not enforced by the host.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The canonical execution mode the manifest declared. <c>isolated</c> still loads and
    /// registers in-process for now; only command execution moves to a worker later.</summary>
    public string Execution { get; init; } = ModuleExecution.InProcess;

    /// <summary>What the loader actually verified before executing the module.</summary>
    public ModuleVerification Verification { get; init; } = ModuleVerification.Unsigned;

    /// <summary>The contract major read from the assembly's <c>Re.Module.Contracts</c> reference.
    /// Admission guarantees it equals <see cref="ModuleContract.Version"/>.</summary>
    public int ContractVersion { get; init; } = ModuleContract.Version;

    /// <summary>The full referenced contract assembly version, for module-list diagnostics.</summary>
    public string ContractAssemblyVersion { get; init; } = ModuleAbi.HostAssemblyVersion;

    /// <summary>The contract version the manifest optionally claimed, kept only as metadata; the
    /// PE reference above is authoritative.</summary>
    public int? DeclaredContractVersion { get; init; }

    /// <summary>The manifest version that admitted this module.</summary>
    public string ManifestVersion { get; init; } = "0.0.0";

    /// <summary>The manifest schema version that admitted this module.</summary>
    public int SchemaVersion { get; init; }

    /// <summary>The generation id shared by every module in one loader result.</summary>
    public string GenerationId { get; init; } = string.Empty;

    /// <summary>The admitted module directory or package snapshot.</summary>
    public string? SnapshotPath { get; init; }

    /// <summary>True when host placement sent this module to a guest session instead of loading
    /// it in-process. A guest never authorizes a desktop companion.</summary>
    internal bool Guest { get; init; }

    // A guest entry is a host shim. Only components actually admitted in this generation
    // can establish ownership of their in-process sibling assemblies.
    internal Assembly[] HostComponents { get; init; } = [];

    /// <summary>The manifest assembly admitted for this loaded generation.</summary>
    internal string ManifestAssembly { get; init; } = string.Empty;

    /// <summary>The manifest entry admitted for this loaded generation.</summary>
    internal string ManifestEntry { get; init; } = string.Empty;

    /// <summary>The manifest kind admitted for this loaded generation.</summary>
    internal string ManifestKind { get; init; } = string.Empty;

    /// <summary>The manifest entry assembly digest verified for this loaded generation.</summary>
    internal string ManifestSha256 { get; init; } = string.Empty;

    /// <summary>The verified key id that signed the admitted package, when signed.</summary>
    internal string? SignerId { get; init; }

    /// <summary>The validated optional desktop companion read from the verified snapshot.</summary>
    internal ModuleDesktopCompanion? DesktopCompanion { get; init; }

    /// <summary>Loader provenance for broker diagnostics and point ownership.</summary>
    public ModuleOrigin Origin => new(
        Module.Id,
        ManifestVersion,
        SchemaVersion,
        GenerationId,
        SnapshotPath,
        Verification.ToString());
}

/// <summary>One module-owned launch extension plus the execution mode of the module that declared
/// it, so a host generation can refuse isolated extension code before it reaches the launch
/// workflow.</summary>
public sealed record LaunchExtensionContribution(
    ILaunchExtension Extension,
    string ModuleId,
    string Execution);

/// <summary>One module-owned dynamic game-status provider plus the execution mode of the module
/// that declared it, recorded for placement and ownership diagnostics.</summary>
public sealed record GameStatusProviderContribution(
    IGameStatusProvider Provider,
    string ModuleId,
    string Execution);

/// <summary>Everything a startup module scan produced. Errors are values, never a reason to keep the
/// platform from starting: a broken game module leaves the core usable. The set owns one collectible
/// load context for its whole generation: disposing it drops the module lists and unloads that
/// context, so a daemon can swap generations without leaving the old assemblies mapped.</summary>
public sealed class LauncherModuleSet : IDisposable
{
    private static readonly ConcurrentDictionary<string, byte> EphemeralSnapshots =
        new(StringComparer.Ordinal);

    // A test host or a command that exits without disposing its set must not leave a private
    // snapshot in /tmp. The hook deletes only paths this process created; a disposed set removes
    // its own path first.
    static LauncherModuleSet()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var path in EphemeralSnapshots.Keys)
                TryDeleteDirectory(path);
        };
    }

    internal static void TrackEphemeralSnapshot(string path) =>
        EphemeralSnapshots.TryAdd(path, 0);

    private static void ForgetEphemeralSnapshot(string path) =>
        EphemeralSnapshots.TryRemove(path, out _);

    private AssemblyLoadContext? _context;
    private DynamicCommandSourceRegistry? _dynamicSources;
    private readonly List<IDynamicCommandSource> _contributedDynamicSources = [];
    private readonly List<string> _snapshots = [];
    private readonly Lock _dynamicGrantGate = new();
    private readonly Dictionary<IDynamicCommandSource, DynamicCommandGrant> _dynamicGrants =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _dynamicRootOwners =
        new(StringComparer.Ordinal);
    private readonly List<Action> _cleanups = [];
    private readonly Lock _cleanupGate = new();
    private int _unloaded;

    /// <summary>Identifies one loader result. A plugin registered from this set carries the same
    /// id, so a stale object can be told from the current generation.</summary>
    public string GenerationId { get; init; } = Guid.NewGuid().ToString("n");

    /// <summary>True until <see cref="Unload"/> has been called. A set without loaded assemblies
    /// has nothing to unload.</summary>
    public bool IsLoaded => Volatile.Read(ref _context) is not null;

    /// <summary>The dynamic command sources this generation admitted: the loader granted each one
    /// a command root owned by the verified module that contributed it, and the source still
    /// reports the identity and root the grant named. A source added outside a module's
    /// registration window, or one that mutates either value afterwards, is not returned.</summary>
    public IReadOnlyList<IDynamicCommandSource> AdmittedDynamicSources
    {
        get
        {
            if (_dynamicSources is not { } registry)
                return [];

            var live = registry.Sources.ToHashSet(ReferenceEqualityComparer.Instance);
            lock (_dynamicGrantGate)
            {
                return _dynamicGrants
                    .Where(entry => live.Contains(entry.Key)
                        && string.Equals(entry.Key.Id, entry.Value.SourceId, StringComparison.Ordinal)
                        && string.Equals(
                            ModuleDynamicSourceRoots.Of(entry.Key), entry.Value.Root, StringComparison.Ordinal))
                    .Select(entry => entry.Key)
                    .ToArray();
            }
        }
    }

    /// <summary>Modules in their declared dependency order.</summary>
    public List<LoadedModule> Modules { get; } = [];

    internal bool IsCommandSubset { get; set; }

    /// <summary>Every plugin contributed by a module, in load order.</summary>
    public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

    /// <summary>Module-owned help groups.</summary>
    public List<ModuleCommandGroup> Groups { get; } = [];

    /// <summary>Root command names contributed by game modules, for the launcher's home page.</summary>
    public HashSet<string> GameCommandRoots { get; } = new(StringComparer.Ordinal);

    /// <summary>Module-owned doctor probes.</summary>
    public List<IDoctorProbe> DoctorProbes { get; } = [];

    /// <summary>Daemon operation kinds claimed by modules.</summary>
    public Dictionary<string, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>>> DaemonHandlers
        { get; } = new(StringComparer.Ordinal);

    /// <summary>Game status contributions from modules, in load order. Each entry is the one
    /// <see cref="IGameStatus"/> a game module owns; the platform aggregates them without naming a
    /// game.</summary>
    public List<IGameStatus> Games { get; } = [];

    /// <summary>The plugin that owns a game contribution's activation, when the module named one.
    /// The composition registers the card with the registry and attaches the returned handle to
    /// this plugin.</summary>
    public Dictionary<IGameStatus, PluginId> GameOwners { get; } =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>Module-registered provider handles whose visibility follows a plugin's activation.
    /// The composition attaches them after the plugin exists; the provider remains generation-owned
    /// for disposal.</summary>
    public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];

    /// <summary>Account providers contributed by modules, in load order. The composition applies
    /// them to the seeded registry after the load succeeds; validation loads never mutate it.</summary>
    public List<IAccountProvider> AccountProviders { get; } = [];

    /// <summary>Shared-profile adapters contributed by modules, in load order. The composition
    /// applies them to the seeded registry after the load succeeds.</summary>
    public List<IShareGame> ShareGames { get; } = [];

    /// <summary>Neutral content-sort providers contributed by modules, in load order. The
    /// composition applies them to the seeded registry after the load succeeds.</summary>
    public List<IContentSortProvider> ContentSortProviders { get; } = [];

    /// <summary>Generic launch extensions contributed by modules, in load order. The composition
    /// applies them to the seeded registry after the load succeeds.</summary>
    public List<ILaunchExtension> LaunchExtensions { get; } = [];

    /// <summary>Loader-recorded ownership and execution mode for every admitted launch extension.
    /// Host generations use this to refuse isolated extension code before invocation.</summary>
    public List<LaunchExtensionContribution> LaunchExtensionContributions { get; } = [];

    /// <summary>Loader-recorded ownership and execution mode for every committed dynamic game
    /// status provider. Kept alongside the registry metadata for diagnostics and tests.</summary>
    public List<GameStatusProviderContribution> GameStatusProviders { get; } = [];

    /// <summary>Generic store integrations contributed by modules, in load order. The composition
    /// applies them to the seeded registry after the load succeeds.</summary>
    public List<IStoreIntegration> StoreIntegrations { get; } = [];

    /// <summary>Human-readable load failures, surfaced as startup diagnostics.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>Typed release-authority refusals recorded before any candidate was loaded or
    /// probed. Empty on the legacy authority-null path.</summary>
    internal List<ModuleReleaseRefusal> ReleaseRefusals { get; } = [];

    /// <summary>Typed official add-on refusals recorded before any candidate was deduped,
    /// ordered, snapshotted, loaded or probed. Kept separate from host release refusals so the
    /// host-owned official store is never treated as a legacy user folder.</summary>
    internal List<OfficialAddonRefusal> OfficialAddonRefusals { get; } = [];

    /// <summary>Non-fatal official add-on observations, such as a malformed active record or a
    /// disabled add-on snapshot, while the bundled modules keep loading.</summary>
    internal List<string> OfficialAddonWarnings { get; } = [];

    /// <summary>Non-fatal load observations that are worth surfacing but must not keep the
    /// platform from starting, such as a module carrying a <c>Re.*</c> assembly the loader could
    /// not classify as shared or module-owned. The copy keeps loading from the module directory.</summary>
    public List<string> Warnings { get; } = [];

    private readonly Dictionary<PluginId, ModuleVerification> _pluginVerification = new();

    /// <summary>The trust evidence the loader established for the module that contributed
    /// <paramref name="pluginId"/>. A plugin the loader did not record reads as unsigned.</summary>
    public ModuleVerification VerificationOf(PluginId pluginId) =>
        _pluginVerification.TryGetValue(pluginId, out var verification)
            ? verification
            : ModuleVerification.Unsigned;

    /// <summary>The loader origin for the module that contributed <paramref name="pluginId"/>.
    /// Null when the plugin was not registered by this set.</summary>
    public ModuleOrigin? OriginOf(PluginId pluginId) =>
        Modules.FirstOrDefault(module => module.Plugins.Any(plugin => plugin.Id == pluginId))?.Origin;

    /// <summary>Maps a contributed plugin to the trust tier the composition should claim:
    /// <see cref="TrustLevel.Signed"/> only when the module's version-6 signature covered every
    /// listed file and declaration. Digest-only is not a publisher identity.</summary>
    public TrustLevel TrustLevelOf(PluginId pluginId) =>
        VerificationOf(pluginId) is ModuleVerification.Signed
            ? TrustLevel.Signed
            : TrustLevel.Unsigned;

    /// <summary>Registers a cleanup the loader runs once when this generation unloads. Cleanups run
    /// in reverse registration order, so a provider contributed early is withdrawn after the
    /// objects that depend on it. A cleanup registered after the generation already unloaded runs
    /// immediately: a stale generation must not leak a registration into the next one.</summary>
    public void Track(Action cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        lock (_cleanupGate)
        {
            if (Volatile.Read(ref _unloaded) == 0)
            {
                _cleanups.Add(cleanup);
                return;
            }
        }

        cleanup();
    }

    /// <summary>Registers a disposable whose lifetime is bounded by this generation.</summary>
    public void Track(IDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);
        Track(disposable.Dispose);
    }

    /// <summary>Unloads the generation's assembly context and drops every module-owned object the
    /// set holds. This is terminal: the lists are cleared, so a caller that keeps the set cannot
    /// inspect the old generation after the swap. The runtime defers actual collection until
    /// running handlers have returned.</summary>
    public bool Unload()
    {
        if (Interlocked.Exchange(ref _unloaded, 1) != 0)
            return false;

        RunCleanups();
        var context = Interlocked.Exchange(ref _context, null);
        if (context is null)
            return false;

        Modules.Clear();
        Plugins.Clear();
        Groups.Clear();
        GameCommandRoots.Clear();
        DoctorProbes.Clear();
        DaemonHandlers.Clear();
        Games.Clear();
        GameOwners.Clear();
        Attachments.Clear();
        AccountProviders.Clear();
        ShareGames.Clear();
        ContentSortProviders.Clear();
        LaunchExtensions.Clear();
        LaunchExtensionContributions.Clear();
        GameStatusProviders.Clear();
        StoreIntegrations.Clear();
        IDynamicCommandSource[] contributed;
        lock (_dynamicGrantGate)
            contributed = _contributedDynamicSources.ToArray();
        RemoveDynamicSources(contributed);
        _dynamicSources = null;
        _pluginVerification.Clear();
        context.Unload();
        context = null;
        DeleteEphemeralSnapshots();
        _snapshots.Clear();
        return true;
    }

    private void DeleteEphemeralSnapshots()
    {
        foreach (var snapshot in _snapshots)
        {
            if (LauncherModuleSet.TryDeleteDirectory(snapshot))
            {
                LauncherModuleSet.ForgetEphemeralSnapshot(snapshot);
                continue;
            }

            // Windows keeps a loaded assembly mapped until the collectible context is actually
            // collected; unload is cooperative. Retry with collection so a disposed generation
            // does not leak its private tree.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                if (LauncherModuleSet.TryDeleteDirectory(snapshot))
                {
                    LauncherModuleSet.ForgetEphemeralSnapshot(snapshot);
                    break;
                }
                Thread.Sleep(10);
            }
        }
    }

    internal void RecordSnapshot(string path) => _snapshots.Add(path);

    /// <summary>Ephemeral snapshots this generation owns; tests use it to prove unload removes
    /// the private trees. Persistent cache snapshots are deliberately not listed.</summary>
    internal IReadOnlyList<string> SnapshotsForTests => _snapshots;

    private void RunCleanups()
    {
        Action[] cleanups;
        lock (_cleanupGate)
        {
            cleanups = [.. _cleanups];
            _cleanups.Clear();
        }

        // A failing cleanup must not keep the rest of the generation, or its assembly context,
        // alive. Provider handles in particular are no-ops once their entry is already gone.
        for (var index = cleanups.Length - 1; index >= 0; index--)
        {
            try
            {
                cleanups[index]();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
    }

    internal static bool TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal void AttachDynamicSourceRegistry(DynamicCommandSourceRegistry? registry) =>
        _dynamicSources = registry;

    /// <summary>The root a loaded module already owns, or null. The loader grants a root only
    /// after the contributing source matches one of the module's declared command groups, so a
    /// second module cannot claim the same root in this generation.</summary>
    internal string? DynamicRootOwner(string root)
    {
        lock (_dynamicGrantGate)
            return _dynamicRootOwners.TryGetValue(root, out var owner) ? owner : null;
    }

    /// <summary>Records an admitted source and the root the loader issued to its owner. The
    /// caller has already verified the root belongs to the module's declared groups.</summary>
    internal void GrantDynamicSources(string ownerId, IEnumerable<IDynamicCommandSource> sources)
    {
        var grant = sources.ToArray();
        lock (_dynamicGrantGate)
        {
            foreach (var source in grant)
            {
                var root = ModuleDynamicSourceRoots.Of(source);
                _dynamicGrants[source] = new DynamicCommandGrant(ownerId, root, source.Id);
                _dynamicRootOwners[root] = ownerId;
                _contributedDynamicSources.Add(source);
            }
        }
    }

    internal void RemoveDynamicSources(IEnumerable<IDynamicCommandSource> sources)
    {
        var removed = sources.ToArray();
        if (removed.Length == 0)
            return;

        var removedSet = removed.ToHashSet(ReferenceEqualityComparer.Instance);
        DynamicCommandSourceRegistry? registry;
        lock (_dynamicGrantGate)
        {
            _contributedDynamicSources.RemoveAll(removedSet.Contains);
            foreach (var source in removed)
            {
                if (!_dynamicGrants.Remove(source, out var grant))
                    continue;
                if (_dynamicGrants.Values.Any(value =>
                        string.Equals(value.Root, grant.Root, StringComparison.Ordinal)))
                {
                    continue;
                }
                if (_dynamicRootOwners.TryGetValue(grant.Root, out var owner)
                    && string.Equals(owner, grant.OwnerId, StringComparison.Ordinal))
                {
                    _dynamicRootOwners.Remove(grant.Root);
                }
            }
            registry = _dynamicSources;
        }
        if (registry is null)
            return;
        foreach (var source in removed)
            registry.Remove(source);
    }

    /// <inheritdoc />
    public void Dispose() => Unload();

    internal void AttachContext(AssemblyLoadContext context) =>
        _context = context;

    internal void RecordPluginVerification(PluginId pluginId, ModuleVerification verification) =>
        _pluginVerification.TryAdd(pluginId, verification);

    private sealed record DynamicCommandGrant(string OwnerId, string Root, string SourceId);
}

/// <summary>Loads trusted startup modules from a directory of manifests. The platform has no
/// compile-time reference to a module assembly; a module owns its commands, ecosystem plugin and
/// product services.</summary>
public static partial class LauncherModuleLoader
{
    // The sharing decision lives in ModuleAssemblySharing below. It is not part of the load flow:
    // both the scan-time diagnostic and the load context read the same predicate.

    /// <summary>Loads every module under <paramref name="root"/>; a missing directory is the
    /// supported platform-only composition. <paramref name="trustPolicy"/> defaults to permissive,
    /// which keeps existing unsigned installations loading unchanged.</summary>
    public static LauncherModuleSet Load(
        string root,
        ModuleServices services,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null,
        string? snapshotCacheRoot = null,
        string? activeCommandRoot = null) =>
        LoadCore([root], services, trustPolicy, now, availableModuleIds, revocations,
            snapshotCacheRoot, activeCommandRoot, authority: null, revocationGate: null,
            guestHost: null);

    /// <summary>Loads every module under each root in order. Bundled roots belong before the
    /// writable user root; a duplicate id keeps the first manifest and reports the later one.
    /// <paramref name="snapshotCacheRoot"/> keeps admission snapshots across runs; a null root
    /// keeps the historical ephemeral snapshot so callers that validate a staging tree do not
    /// leave persistent state behind.</summary>
    public static LauncherModuleSet Load(
        IReadOnlyList<string> roots,
        ModuleServices services,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null,
        string? snapshotCacheRoot = null,
        string? activeCommandRoot = null) =>
        LoadCore(roots, services, trustPolicy, now, availableModuleIds, revocations,
            snapshotCacheRoot, activeCommandRoot, authority: null, revocationGate: null,
            guestHost: null);

    /// <summary>Release-authority admission seam. When <paramref name="authority"/> is supplied,
    /// every manifest directory is classified against the verified protected release inventory
    /// before dedupe, ordering, sibling resolution, snapshot/cache lookup or CLR probing. Only an
    /// exact host <see cref="ReleaseInventoryStatus.ReleaseMember"/> directory enters the
    /// candidate set; all other directories are refused and recorded without loading.</summary>
    internal static LauncherModuleSet Load(
        string root,
        ModuleServices services,
        ModuleReleaseAuthority? authority,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null,
        string? snapshotCacheRoot = null,
        string? activeCommandRoot = null,
        IModuleRevocationAdmissionGate? revocationGate = null,
        OfficialAddonAuthority? officialAddonAuthority = null,
        IModuleGuestHost? guestHost = null) =>
        LoadCore([root], services, trustPolicy, now, availableModuleIds, revocations,
            snapshotCacheRoot, activeCommandRoot, authority, revocationGate, officialAddonAuthority,
            guestHost);

    /// <summary>Release-authority admission seam over multiple roots. Root order never authorizes
    /// a directory: every candidate must independently match its exact release inventory entry
    /// and resolve physically inside the verified release root.</summary>
    internal static LauncherModuleSet Load(
        IReadOnlyList<string> roots,
        ModuleServices services,
        ModuleReleaseAuthority? authority,
        ModuleTrustPolicy? trustPolicy = null,
        DateTimeOffset? now = null,
        IReadOnlySet<string>? availableModuleIds = null,
        ModuleRevocationList? revocations = null,
        string? snapshotCacheRoot = null,
        string? activeCommandRoot = null,
        IModuleRevocationAdmissionGate? revocationGate = null,
        OfficialAddonAuthority? officialAddonAuthority = null,
        IModuleGuestHost? guestHost = null) =>
        LoadCore(roots, services, trustPolicy, now, availableModuleIds, revocations,
            snapshotCacheRoot, activeCommandRoot, authority, revocationGate, officialAddonAuthority,
            guestHost);

    private static LauncherModuleSet LoadCore(
        IReadOnlyList<string> roots,
        ModuleServices services,
        ModuleTrustPolicy? trustPolicy,
        DateTimeOffset? now,
        IReadOnlySet<string>? availableModuleIds,
        ModuleRevocationList? revocations,
        string? snapshotCacheRoot,
        string? activeCommandRoot,
        ModuleReleaseAuthority? authority,
        IModuleRevocationAdmissionGate? revocationGate,
        OfficialAddonAuthority? officialAddonAuthority = null,
        IModuleGuestHost? guestHost = null)
    {
        StartupTrace.Mark("loader: start");
        if (services.Find<AccountProviderRegistry>() is null)
            services.Provide(new AccountProviderRegistry());
        if (services.Find<ShareGameRegistry>() is null)
            services.Provide(new ShareGameRegistry());
        if (services.Find<ContentSortProviderRegistry>() is null)
            services.Provide(new ContentSortProviderRegistry());
        if (services.Find<LaunchExtensionRegistry>() is null)
            services.Provide(new LaunchExtensionRegistry());
        if (services.Find<StoreIntegrationRegistry>() is null)
            services.Provide(new StoreIntegrationRegistry());
        if (services.Find<PartyInviteRegistry>() is null)
            services.Provide(new PartyInviteRegistry());

        var result = new LauncherModuleSet { GenerationId = Guid.NewGuid().ToString("n") };
        var surfaceRegistry = services.Find<IModuleSurfaceRegistry>() as ModuleSurfaceRegistry;
        var organizerCandidates = new List<string>();
        var dynamicSources = services.Find<DynamicCommandSourceRegistry>();
        result.AttachDynamicSourceRegistry(dynamicSources);
        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        var effectiveNow = now ?? DateTimeOffset.UtcNow;
        var manifests = new List<ModuleManifest>();
        var candidateDirectories = new List<string>();
        var externalGuestDirectories = new HashSet<string>(StringComparer.Ordinal);
        var discoveredModuleIds = snapshotCacheRoot is not null
            ? new HashSet<string>(StringComparer.Ordinal)
            : null;
        var anyModuleRootExists = false;
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;
            anyModuleRootExists = true;

            foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                var manifestPath = Path.Combine(directory, ModuleManifest.FileName);
                if (!File.Exists(manifestPath))
                    continue;

                candidateDirectories.Add(directory);
                if (discoveredModuleIds is not null)
                {
                    var directoryName = Path.GetFileName(
                        Path.TrimEndingDirectorySeparator(directory));
                    if (!string.IsNullOrEmpty(directoryName))
                        discoveredModuleIds.Add(directoryName);
                }
            }
        }

        var admittedHostEntries = new Dictionary<string, ModuleReleaseInventoryEntry>(StringComparer.Ordinal);
        var admittedAddonEntries = new Dictionary<string, OfficialAddonInventoryEntry>(StringComparer.Ordinal);
        var hostDirectories = new Dictionary<string, string>(StringComparer.Ordinal);
        var addonDirectories = new Dictionary<string, string>(StringComparer.Ordinal);
        if (authority is null && officialAddonAuthority is null)
        {
            foreach (var directory in candidateDirectories)
            {
                if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
                {
                    result.Errors.Add(error);
                    continue;
                }

                manifests.Add(manifest);
            }
        }
        else
        {
            // Host release admission and official add-on admission are decided before dedupe,
            // ordering, dependency resolution, snapshot lookup or any PE/CLR probing. A host
            // candidate enters only with an exact protected release entry inside the verified
            // release root; an official add-on enters only from the host-owned
            // content-addressed store with an exact signed inventory entry.
            if (authority is not null)
            {
                var classified = new List<(string Directory, ModuleReleaseInventoryEntry Entry)>();
                foreach (var directory in candidateDirectories)
                {
                    var match = authority.CheckDirectory(directory);
                    if (!match.IsReleaseMember
                        || match.Entry is null
                        || !string.Equals(
                            match.Entry.Role,
                            ModuleReleaseInventoryEntry.HostRole,
                            StringComparison.Ordinal))
                    {
                        var reservedOfficial = officialAddonAuthority is not null
                            && officialAddonAuthority.TryReservePlainCopy(directory, out var reserve)
                            && reserve.Entry is not null;
                        if (!reservedOfficial
                            && guestHost is not null
                            && match.Reason == ReleaseInventoryReason.OutsideReleaseRoot
                            && TryReadInProcessExternalDirectory(
                                directory,
                                authority,
                                officialAddonAuthority,
                                guestHost,
                                out var inProcessManifest))
                        {
                            manifests.Add(inProcessManifest);
                            continue;
                        }

                        if (!reservedOfficial
                            && guestHost is not null
                            && match.Reason == ReleaseInventoryReason.OutsideReleaseRoot
                            && TryReadExternalGuestDirectory(
                                directory,
                                out var externalGuestManifest))
                        {
                            manifests.Add(externalGuestManifest);
                            externalGuestDirectories.Add(Path.GetFullPath(directory));
                            continue;
                        }

                        if (!reservedOfficial
                            && guestHost is not null
                            && match.Reason == ReleaseInventoryReason.OutsideReleaseRoot
                            && TryReadGrantAdmittedDirectory(
                                directory,
                                authority,
                                officialAddonAuthority,
                                guestHost,
                                out var grantManifest))
                        {
                            manifests.Add(grantManifest);
                            externalGuestDirectories.Add(Path.GetFullPath(directory));
                            continue;
                        }

                        if (match.IsReleaseMember)
                        {
                            match = new ModuleReleaseInventoryMatch(
                                ReleaseInventoryStatus.Reserved,
                                ReleaseInventoryReason.NonHostRole,
                                match.Entry,
                                match.Entry is null
                                    ? $"Module directory '{directory}' has no release inventory entry."
                                    : $"Module '{match.Entry.Id}' is recorded in the release inventory "
                                      + $"with role '{match.Entry.Role}', not "
                                      + $"'{ModuleReleaseInventoryEntry.HostRole}'.");
                        }
                        RecordReleaseRefusal(result, authority, directory, match);
                        if (officialAddonAuthority is not null
                            && officialAddonAuthority.TryReservePlainCopy(directory, out var plainReserve)
                            && plainReserve.Entry is not null)
                        {
                            result.OfficialAddonRefusals.Add(new OfficialAddonRefusal(
                                directory,
                                plainReserve.Entry.Id,
                                plainReserve.Entry,
                                plainReserve.Status,
                                plainReserve.Reason,
                                plainReserve.Error
                                ?? $"Official add-on '{plainReserve.Entry.Id}' must load from the "
                                   + "host-owned content-addressed store."));
                        }
                        continue;
                    }

                    classified.Add((directory, match.Entry));
                }

                // One inventory id reserves exactly one host directory. If two directories match
                // the same exact entry, refuse both rather than admitting whichever root or name
                // came first.
                var admittedDirectories = new List<(string Directory, ModuleReleaseInventoryEntry Entry)>();
                foreach (var group in classified.GroupBy(item => item.Entry.Id, StringComparer.Ordinal))
                {
                    var items = group.ToArray();
                    if (items.Length > 1)
                    {
                        foreach (var item in items)
                        {
                            RecordReleaseRefusal(
                                result,
                                authority,
                                item.Directory,
                                new ModuleReleaseInventoryMatch(
                                    ReleaseInventoryStatus.Mismatch,
                                    ReleaseInventoryReason.EntryMismatch,
                                    item.Entry,
                                    $"Module '{item.Entry.Id}' matches more than one release "
                                    + $"directory; '{item.Directory}' is refused because a reserved "
                                    + "release id admits one directory."));
                        }
                        continue;
                    }
                    admittedDirectories.Add(items[0]);
                }

                foreach (var (directory, entry) in admittedDirectories)
                {
                    if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
                    {
                        RecordReleaseRefusal(
                            result,
                            authority,
                            directory,
                            new ModuleReleaseInventoryMatch(
                                ReleaseInventoryStatus.Invalid,
                                ReleaseInventoryReason.InvalidManifest,
                                entry,
                                error));
                        continue;
                    }
                    manifests.Add(manifest);
                    admittedHostEntries[manifest.Id] = entry;
                    hostDirectories[manifest.Id] = directory;
                }
            }
            else if (officialAddonAuthority is not null)
            {
                // Mixed development composition without a host inventory still refuses plain
                // copies of ids the verified official add-on snapshot reserves.
                foreach (var directory in candidateDirectories)
                {
                    if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
                    {
                        result.Errors.Add(error);
                        continue;
                    }
                    if (officialAddonAuthority.TryReservePlainCopy(directory, out var reserve)
                        && reserve.Entry is not null)
                    {
                        RecordOfficialAddonRefusal(result, directory, reserve, addError: true);
                        continue;
                    }
                    if (officialAddonAuthority.IsReservedOfficialId(manifest.Id))
                    {
                        RecordOfficialAddonRefusal(
                            result,
                            directory,
                            new OfficialAddonMatch(
                                OfficialAddonAdmissionStatus.Reserved,
                                OfficialAddonAdmissionReason.ReservedId,
                                officialAddonAuthority.FindEntry(manifest.Id),
                                null,
                                $"Module '{manifest.Id}' is reserved by the verified official add-on "
                                + "inventory or its enrolled official namespace; refused."),
                            addError: true);
                        continue;
                    }
                    manifests.Add(manifest);
                }
            }

            if (officialAddonAuthority is not null)
            {
                var active = officialAddonAuthority.DiscoverActiveDirectories(out var activeErrors);
                foreach (var activeError in activeErrors)
                {
                    result.OfficialAddonWarnings.Add(activeError);
                    result.Warnings.Add(activeError);
                }
                foreach (var (_, directory) in active)
                {
                    if (discoveredModuleIds is not null)
                    {
                        var directoryName = Path.GetFileName(
                            Path.TrimEndingDirectorySeparator(directory));
                        if (!string.IsNullOrEmpty(directoryName))
                            discoveredModuleIds.Add(directoryName);
                    }
                    var match = officialAddonAuthority.CheckDirectory(
                        directory,
                        policy,
                        effectiveNow,
                        revocations);
                    if (!match.IsAdmitted || match.Entry is null)
                    {
                        RecordOfficialAddonRefusal(result, directory, match, addError: true);
                        continue;
                    }
                    if (!ModuleManifestReader.TryRead(
                            directory,
                            out var manifest,
                            out var manifestError))
                    {
                        RecordOfficialAddonRefusal(
                            result,
                            directory,
                            new OfficialAddonMatch(
                                OfficialAddonAdmissionStatus.Invalid,
                                OfficialAddonAdmissionReason.InvalidManifest,
                                match.Entry,
                                match.SignerSha256,
                                manifestError),
                            addError: true);
                        continue;
                    }
                    discoveredModuleIds?.Add(manifest.Id);
                    if (!string.Equals(manifest.Id, match.Entry.Id, StringComparison.Ordinal))
                    {
                        RecordOfficialAddonRefusal(
                            result,
                            directory,
                            new OfficialAddonMatch(
                                OfficialAddonAdmissionStatus.Mismatch,
                                OfficialAddonAdmissionReason.EntryMismatch,
                                match.Entry,
                                match.SignerSha256,
                                $"Official add-on store directory '{directory}' declares id "
                                + $"'{manifest.Id}', not '{match.Entry.Id}'."),
                            addError: true);
                        continue;
                    }
                    if (admittedAddonEntries.ContainsKey(manifest.Id))
                    {
                        RecordOfficialAddonRefusal(
                            result,
                            directory,
                            new OfficialAddonMatch(
                                OfficialAddonAdmissionStatus.Reserved,
                                OfficialAddonAdmissionReason.DuplicateId,
                                match.Entry,
                                match.SignerSha256,
                                $"Official add-on '{manifest.Id}' is active more than once; "
                                + $"'{directory}' is refused."),
                            addError: true);
                        continue;
                    }
                    manifests.Add(manifest);
                    admittedAddonEntries[manifest.Id] = match.Entry;
                    addonDirectories[manifest.Id] = directory;
                }
            }

            foreach (var duplicateId in admittedHostEntries.Keys
                         .Intersect(admittedAddonEntries.Keys, StringComparer.Ordinal)
                         .ToArray())
            {
                var hostEntry = admittedHostEntries[duplicateId];
                var addonEntry = admittedAddonEntries[duplicateId];
                var hostDirectory = hostDirectories[duplicateId];
                var addonDirectory = addonDirectories[duplicateId];
                RecordReleaseRefusal(
                    result,
                    authority!,
                    hostDirectory,
                    new ModuleReleaseInventoryMatch(
                        ReleaseInventoryStatus.Reserved,
                        ReleaseInventoryReason.EntryMismatch,
                        hostEntry,
                        $"Module '{duplicateId}' is admitted by both the host release inventory and "
                        + "the official add-on inventory; both are refused."));
                RecordOfficialAddonRefusal(
                    result,
                    addonDirectory,
                    new OfficialAddonMatch(
                        OfficialAddonAdmissionStatus.Reserved,
                        OfficialAddonAdmissionReason.ReservedId,
                        addonEntry,
                        null,
                        $"Official add-on '{duplicateId}' collides with a reserved host release "
                        + "id; both are refused."),
                    addError: true);
                manifests.RemoveAll(manifest => string.Equals(manifest.Id, duplicateId, StringComparison.Ordinal));
                admittedHostEntries.Remove(duplicateId);
                admittedAddonEntries.Remove(duplicateId);
                hostDirectories.Remove(duplicateId);
                addonDirectories.Remove(duplicateId);
            }
        }

        if (revocationGate is not null)
        {
            var admittedManifests = new List<ModuleManifest>(manifests.Count);
            foreach (var manifest in manifests)
            {
                var packageDigest = manifest.Sha256;
                if (string.IsNullOrWhiteSpace(packageDigest))
                {
                    var assemblyPath = ModulePackageInspector.ResolveAssemblyPath(
                        manifest.Directory,
                        manifest.Assembly);
                    if (assemblyPath is null)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its "
                            + "module directory; refusing before revocation digest hashing.");
                        continue;
                    }
                    try
                    {
                        packageDigest = ModuleTrustVerifier.ComputeSha256(assemblyPath);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' package digest could not be computed for "
                            + $"revocation admission: {exception.Message}");
                        continue;
                    }
                }
                var decision = revocationGate.Check(
                    manifest,
                    packageDigest,
                    now ?? DateTimeOffset.UtcNow);
                if (!decision.Admitted)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' was refused by revocation admission "
                        + $"{decision.Code}: {decision.Detail}");
                    continue;
                }
                admittedManifests.Add(manifest);
            }
            manifests = admittedManifests;
        }

        if (StartupTrace.IsEnabled)
            StartupTrace.Mark($"loader: manifests {manifests.Count}");
        if (discoveredModuleIds is not null)
        {
            foreach (var manifest in manifests)
                discoveredModuleIds.Add(manifest.Id);
            if (anyModuleRootExists
                && PruneOrphanSnapshotModules(snapshotCacheRoot, discoveredModuleIds) > 0)
            {
                GarbageCollectSnapshotObjects(snapshotCacheRoot!);
            }
        }
        // Only the writable deployment owns pause markers. Staging and bundled roots must
        // never be able to opt out of validation or suppress a launcher-owned package.
        if (roots.Count > 0)
        {
            var userRoot = roots[^1];
            manifests.RemoveAll(manifest => !admittedHostEntries.ContainsKey(manifest.Id)
                && (admittedAddonEntries.ContainsKey(manifest.Id)
                    || string.Equals(Path.GetDirectoryName(manifest.Directory),
                        Path.TrimEndingDirectorySeparator(userRoot), StringComparison.Ordinal))
                && ModulePackageState.IsDisabled(userRoot, manifest.Id));
        }
        if (manifests.Count == 0)
            return result;
        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            result.Errors.Add(policy.ConfigurationError);

        using var trustKeys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var trustKeyError);
        var keyConfigured = policy.HasConfiguredKey;
        if (trustKeyError is not null && (keyConfigured || policy.Mode == ModuleTrustMode.Pinned))
            result.Errors.Add(trustKeyError);
        if (policy.Mode == ModuleTrustMode.Pinned && !keyConfigured)
            result.Errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");

        if (policy.Mode == ModuleTrustMode.Pinned && trustKeys.Keys.Count == 0)
            return result;

        if (revocations is not null)
        {
            if (revocations.Stale)
            {
                result.Errors.Add(
                    $"Module revocation list '{revocations.Source}' expired more than "
                    + $"{policy.OfflineGraceDays} days ago; refusing modules until it is refreshed.");
                if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                    return result;
            }
        }
        else if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            ModuleTrustKeySet? revocationKeys = null;
            try
            {
                if (policy.HasSeparateRevocationAnchor)
                {
                    revocationKeys = ModuleTrustVerifier.LoadRevocationKeys(
                        policy,
                        out var revocationKeyError);
                    if (revocationKeyError is not null)
                    {
                        result.Errors.Add(revocationKeyError);
                        if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                            return result;
                    }
                }

                revocations = ModuleTrustVerifier.LoadRevocation(
                    policy.RevocationPath,
                    revocationKeys?.Keys ?? trustKeys.Keys,
                    revocationKeys?.Error ?? trustKeyError,
                    TimeSpan.FromDays(policy.OfflineGraceDays),
                    now ?? DateTimeOffset.UtcNow,
                    out var revocationError);
                if (revocationError is not null)
                {
                    result.Errors.Add(revocationError);
                    if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                        return result;
                }
                else if (revocations!.Stale)
                {
                    result.Errors.Add(
                        $"Module revocation list '{policy.RevocationPath}' expired more than "
                        + $"{policy.OfflineGraceDays} days ago; refusing modules until it is refreshed.");
                    if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                        return result;
                }
            }
            finally
            {
                revocationKeys?.Dispose();
            }
        }
        else if (policy.RequireRevocation || policy.Mode == ModuleTrustMode.Pinned)
        {
            result.Errors.Add(
                "Module revocation is required but no verified revocation list is available.");
            return result;
        }

        StartupTrace.Mark("loader: policy/revocation");
        if (officialAddonAuthority is not null && admittedAddonEntries.Count > 0)
        {
            ValidateOfficialAddonDependencies(
                manifests,
                admittedHostEntries,
                admittedAddonEntries,
                result);
        }
        if (manifests.Count == 0)
            return result;
        if (StartupTrace.IsEnabled)
            StartupTrace.Mark($"loader: manifests {manifests.Count}");

        // A declared command root can be served without registering every other module. Roots
        // live in contributes.games[].roots and contributes.commandRoots; unknown and platform
        // roots keep the full composition.
        var activeModuleIds = ActiveModuleIds(manifests, activeCommandRoot);
        result.IsCommandSubset = activeModuleIds is not null;
        if (activeModuleIds is not null && StartupTrace.IsEnabled)
            StartupTrace.Mark($"loader: active modules {activeModuleIds.Count}");

        var unique = new List<ModuleManifest>(manifests.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            if (seenIds.Add(manifest.Id))
                unique.Add(manifest);
            else
                result.Errors.Add(
                    $"Module '{manifest.Id}' is installed twice; the first manifest stays.");
        }

        if (activeModuleIds is not null)
            unique.RemoveAll(manifest => !activeModuleIds.Contains(manifest.Id));

        foreach (var manifest in unique)
            ReportUnclassifiedAssemblies(manifest, result.Warnings);

        // With a host release or official add-on authority, the dependency closure may only see
        // admitted authority members; externally-declared availability cannot substitute for a
        // refused or unlisted module.
        var dependencyAvailability = authority is null && officialAddonAuthority is null
            ? availableModuleIds
            : null;
        var ordered = Order(unique, result.Errors, dependencyAvailability);
        var allowAuthorityFreeRegistryModules = services.Find<ModuleDevelopmentAdmission>() is not null
            && authority is null
            && officialAddonAuthority is null;

        // A guest module's manifest-declared game ids become its owned scope before any guest
        // session exists. Two manifests declaring the same static game id would both claim it,
        // so refuse every manifest that declares a duplicated id before any path resolution,
        // snapshot admission or guest-module creation.
        var declaredGameOwners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var manifest in ordered)
        {
            foreach (var game in manifest.Contributes?.Games ?? [])
            {
                if (!declaredGameOwners.TryGetValue(game.Id, out var owners))
                    declaredGameOwners[game.Id] = owners = [];
                owners.Add(manifest.Id);
            }
        }
        var duplicateDeclaredGameIds = new HashSet<string>(
            declaredGameOwners
                .Where(pair => pair.Value.Count > 1)
                .Select(pair => pair.Key),
            StringComparer.Ordinal);
        if (duplicateDeclaredGameIds.Count > 0)
        {
            foreach (var (gameId, owners) in declaredGameOwners)
            {
                if (!duplicateDeclaredGameIds.Contains(gameId))
                    continue;
                result.Errors.Add(
                    $"Declared game id '{gameId}' is claimed by more than one module "
                    + $"({string.Join(", ", owners.Select(owner => $"'{owner}'"))}); "
                    + "every claiming module is refused.");
            }
            ordered.RemoveAll(manifest =>
                (manifest.Contributes?.Games ?? []).Any(
                    game => duplicateDeclaredGameIds.Contains(game.Id)));
        }

        var seenPluginIds = new HashSet<PluginId>();
        var seenProbeIds = new HashSet<string>(StringComparer.Ordinal);
        var seenGameIds = new HashSet<string>(StringComparer.Ordinal);
        var seenAccountProviderIds = new HashSet<string>(StringComparer.Ordinal);
        var seenShareGameIds = new HashSet<string>(StringComparer.Ordinal);
        var seenContentSortProviderIds = new HashSet<string>(StringComparer.Ordinal);
        var seenLaunchExtensionIds = new HashSet<string>(StringComparer.Ordinal);
        var seenStoreIntegrationKinds = new HashSet<string>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var manifest in ordered)
        {
            var path = ModuleAssemblyPath(manifest, result.Errors);
            if (path is not null)
                paths[manifest.Id] = path;
        }

        // Admission happens before any resolver knows a directory. A refused module must not stay
        // reachable as a sibling dependency: its bytes were never trusted, and a per-module
        // resolver would otherwise load them for an admitted module that names the same assembly.
        StartupTrace.Mark("loader: order/paths");
        var admitted = new List<(ModuleManifest Manifest, string Path, ModuleTrustCheck Trust, ModuleAbiCheck Abi, bool Persistent, bool Guest, IReadOnlyList<ModulePackageComponent> Components, bool HostComponentsAllowed)>();
        var admissionStarted = StartupTrace.IsEnabled ? Stopwatch.GetTimestamp() : 0;
        var cacheHits = 0;
        var cacheFills = 0;
        var probeErrors = snapshotCacheRoot is not null ? new List<string>() : null;
        var snapshots = new string?[ordered.Count];
        List<int>? misses = null;
        for (var index = 0; index < ordered.Count; index++)
        {
            var manifest = ordered[index];
            if (!paths.TryGetValue(manifest.Id, out var path))
                continue;
            if (!File.Exists(path))
            {
                result.Errors.Add($"Module '{manifest.Id}' assembly '{path}' is missing.");
                continue;
            }

            // A persistent snapshot is keyed by the source tree's content fingerprint, and a
            // metadata-to-fingerprint sidecar lets a warm hit reuse it without re-reading source
            // bytes. On a ready cache hit the copied bytes are verified below (trust, ABI,
            // dependencies) every command, while the source directory is not re-verified: any
            // source change alters the metadata signature and misses the cache, so the source
            // checks run before the copy on a fill.
            string? readySnapshot = null;
            if (snapshotCacheRoot is not null)
            {
                probeErrors!.Clear();
                readySnapshot = ResolveReadyPersistentSnapshot(
                    manifest, snapshotCacheRoot, probeErrors);
            }

            if (readySnapshot is not null)
            {
                cacheHits++;
                snapshots[index] = readySnapshot;
            }
            else
            {
                var trust = ModuleTrustVerifier.VerifyManifest(
                    manifest.Id,
                    manifest.Version,
                    manifest.Assembly,
                    manifest.Sha256,
                    manifest.Signature,
                    manifest.SignatureAlgorithm,
                    manifest.MinHostApi,
                    manifest.Permissions,
                    manifest.Directory,
                    policy,
                    null,
                    trustKeyError,
                    manifest.SignatureVersion,
                    manifest.Files,
                    revocations,
                    trustKeys.Keys,
                    manifest.SignatureDeclarations(),
                    manifest.PackageFormat);
                if (trust.Error is not null)
                {
                    result.Errors.Add(trust.Error);
                    continue;
                }

                // The install directory can be hundreds of megabytes (a portable module carries
                // runtime assets for every platform). Read the entry PE reference before copying it,
                // so a module built against another contract is refused in milliseconds instead of
                // after a full snapshot copy. The snapshot is still inspected again below: this check
                // is a fast rejection, not the security boundary.
                var sourceAbi = ModuleAbi.Inspect(path);
                if (sourceAbi.Describe(manifest.Id) is { } sourceAbiError)
                {
                    result.Errors.Add(sourceAbiError);
                    continue;
                }

                var sourceDependencyErrors = ModuleAbi.InspectDependencies(manifest.Directory, path);
                if (sourceDependencyErrors.Count > 0)
                {
                    foreach (var (dependency, error) in sourceDependencyErrors)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' dependency '{Path.GetFileName(dependency)}' "
                            + $"{error}.");
                    }
                    continue;
                }

                if (snapshotCacheRoot is null)
                {
                    snapshots[index] = EphemeralSnapshot(manifest, result.Errors);
                }
                else
                {
                    (misses ??= []).Add(index);
                }
            }
        }

        // Only independent, already source-checked copies run concurrently. Trust keys,
        // placement policy, diagnostics and assembly registration stay on the owner thread.
        if (misses is not null)
        {
            var errors = new List<string>?[misses.Count];
            void Fill(int slot)
            {
                var index = misses[slot];
                var manifest = ordered[index];
                var failures = new List<string>();
                var signature = ComputeSnapshotMetadataSignature(manifest.Directory);
                var fingerprint = ModuleFingerprint(manifest.Directory, failures);
                if (fingerprint is not null)
                {
                    snapshots[index] = FillPersistentSnapshot(
                        manifest, snapshotCacheRoot!, fingerprint, failures, out var filled);
                    if (filled)
                    {
                        Interlocked.Increment(ref cacheFills);
                        UpdateSnapshotFingerprintCache(
                            snapshotCacheRoot!, manifest.Id, manifest.Directory, signature, fingerprint);
                    }
                }
                if (failures.Count != 0)
                    errors[slot] = failures;
            }
            if (misses.Count == 1)
                Fill(0);
            else
                Parallel.For(0, misses.Count, new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount),
                }, Fill);
            foreach (var failures in errors)
                if (failures is not null)
                    result.Errors.AddRange(failures);
            if (cacheFills != 0)
                GarbageCollectSnapshotObjects(snapshotCacheRoot!);
        }

        var persistent = snapshotCacheRoot is not null;
        for (var index = 0; index < ordered.Count; index++)
        {
            if (snapshots[index] is not { } snapshot)
                continue;
            var manifest = ordered[index];

            var snapshotPath = Path.GetFullPath(
                Path.Combine(snapshot, manifest.Assembly));
            var snapshotPrefix = snapshot.EndsWith(Path.DirectorySeparatorChar)
                ? snapshot
                : snapshot + Path.DirectorySeparatorChar;
            if (!snapshotPath.StartsWith(snapshotPrefix, StringComparison.Ordinal))
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its snapshot.");
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }

            var snapshotTrust = ModuleTrustVerifier.VerifyManifest(
                manifest.Id,
                manifest.Version,
                manifest.Assembly,
                manifest.Sha256,
                manifest.Signature,
                manifest.SignatureAlgorithm,
                manifest.MinHostApi,
                manifest.Permissions,
                snapshot,
                policy,
                null,
                trustKeyError,
                manifest.SignatureVersion,
                manifest.Files,
                revocations,
                trustKeys.Keys,
                manifest.SignatureDeclarations(),
                manifest.PackageFormat);
            if (snapshotTrust.Error is not null)
            {
                result.Errors.Add(snapshotTrust.Error);
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }

            if (officialAddonAuthority is not null
                && admittedAddonEntries.TryGetValue(manifest.Id, out var officialEntry))
            {
                var snapshotOfficial = officialAddonAuthority.MatchPackage(
                    snapshot,
                    policy,
                    effectiveNow,
                    revocations);
                if (!snapshotOfficial.IsAdmitted
                    || snapshotOfficial.Entry is null
                    || !string.Equals(
                        snapshotOfficial.Entry.TreeDigest,
                        officialEntry.TreeDigest,
                        StringComparison.Ordinal))
                {
                    result.Errors.Add(
                        snapshotOfficial.Error
                        ?? $"Official add-on '{manifest.Id}' snapshot no longer matches the "
                           + "verified official add-on inventory entry; refusing before load.");
                    if (snapshotOfficial.Entry is not null)
                    {
                        result.OfficialAddonRefusals.Add(new OfficialAddonRefusal(
                            manifest.Directory,
                            manifest.Id,
                            snapshotOfficial.Entry,
                            snapshotOfficial.Status,
                            snapshotOfficial.Reason,
                            snapshotOfficial.Error ?? "Official add-on snapshot verification failed."));
                    }
                    LauncherModuleSet.TryDeleteDirectory(snapshot);
                    continue;
                }
            }

            var abi = ModuleAbi.Inspect(snapshotPath);
            if (abi.Describe(manifest.Id) is { } abiError)
            {
                result.Errors.Add(abiError);
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }

            var dependencyErrors = ModuleAbi.InspectDependencies(snapshot, snapshotPath);
            if (dependencyErrors.Count > 0)
            {
                foreach (var (dependency, error) in dependencyErrors)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' dependency '{Path.GetFileName(dependency)}' "
                        + $"{error}.");
                }
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }

            var snapshotDirectory = Path.GetDirectoryName(snapshotPath)!;
            if (!ModulePackageComponents.ValidateDirectory(
                    snapshotDirectory,
                    manifest,
                    out var components,
                    out var componentsError))
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' package components invalid: {componentsError}");
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }

            var externalGuest = externalGuestDirectories.Contains(
                Path.GetFullPath(manifest.Directory));
            var hostRelease = authority is not null
                && admittedHostEntries.ContainsKey(manifest.Id);
            var officialAddon = officialAddonAuthority is not null
                && admittedAddonEntries.ContainsKey(manifest.Id);
            // Admission role comes only from verified authority above. The host placement seam
            // receives it explicitly so policy cannot reinterpret a manifest claim as authority.
            var placementRole = hostRelease
                ? ModulePlacementRole.HostRelease
                : officialAddon
                    ? ModulePlacementRole.OfficialAddon
                    : externalGuest
                        ? ModulePlacementRole.ExternalGuest
                        : manifest.IsRegistryOnly
                            ? ModulePlacementRole.PublisherRegistry
                            : ModulePlacementRole.Bundled;
            var hasGrants = File.Exists(
                Path.Combine(snapshotDirectory, ModuleSandboxGrantsFile.FileName));
            var guest = false;
            var placementGrantAuthorized = false;
            if (guestHost is not null)
            {
                try
                {
                    var placement = guestHost.DecidePlacement(
                        manifest,
                        placementRole,
                        snapshotDirectory,
                        snapshotTrust,
                        allowAuthorityFreeRegistryModules);
                    if (placement.IsRefused)
                    {
                        result.Errors.Add(
                            placement.Error
                            ?? $"Module '{manifest.Id}' was refused by host placement policy.");
                        LauncherModuleSet.TryDeleteDirectory(snapshot);
                        continue;
                    }
                    guest = placement.IsGuest;
                    placementGrantAuthorized = placement.IsGrantAuthorized;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' guest placement could not be decided: "
                        + exception.Message);
                    LauncherModuleSet.TryDeleteDirectory(snapshot);
                    continue;
                }
            }
            else if (hasGrants
                && placementRole is ModulePlacementRole.OfficialAddon
                    or ModulePlacementRole.ExternalGuest
                    or ModulePlacementRole.PublisherRegistry)
            {
                // Without a composed guest host there is no policy seam to place a grants-bearing
                // non-release package; refuse rather than falling back to in-process loading.
                result.Errors.Add(
                    $"Module '{manifest.Id}' requires guest placement because it declares "
                    + $"{ModuleSandboxGrantsFile.FileName}, but no guest host is composed; "
                    + "the module is refused.");
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }
            var hostComponentsAllowed = components.Count == 0
                || (guestHost is not null
                    ? guestHost.AllowsHostComponents(
                        manifest,
                        placementRole,
                        snapshotDirectory,
                        placementGrantAuthorized,
                        allowAuthorityFreeRegistryModules,
                        guest)
                    : placementRole is ModulePlacementRole.HostRelease
                        or ModulePlacementRole.Bundled
                        or ModulePlacementRole.OfficialAddon);
            if (components.Count > 0
                && !hostComponentsAllowed
                && placementRole is ModulePlacementRole.ExternalGuest
                    or ModulePlacementRole.PublisherRegistry)
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' declares host-trusted package components but is "
                    + "placed in the guest without a valid per-module unsandboxed grant; remove "
                    + $"{ModuleSandboxGrantsFile.FileName}, set modules.placement=in-process, or "
                    + "grant this exact module unsandboxed execution.");
                LauncherModuleSet.TryDeleteDirectory(snapshot);
                continue;
            }
            if (!persistent)
                result.RecordSnapshot(snapshot);
            admitted.Add((
                manifest,
                snapshotPath,
                snapshotTrust,
                abi,
                persistent,
                guest,
                components,
                hostComponentsAllowed));
        }
        if (StartupTrace.IsEnabled)
        {
            var admissionMs = Stopwatch.GetElapsedTime(admissionStarted).TotalMilliseconds;
            StartupTrace.Mark(
                $"loader: admission {admissionMs:F1} ms (cache hits {cacheHits}, fills {cacheFills})");
        }

        // One name in the module load context resolves to one first-loaded assembly. Two
        // admitted modules carrying different bytes for the same assembly would silently bind
        // one of them; refuse the later module before the context exists so the conflict names
        // both owners instead of surfacing as an arbitrary type identity.
        StartupTrace.Mark("loader: conflicts");
        var inProcessAdmitted = admitted
            .Where(admission => !admission.Guest)
            .Select(admission => (
                admission.Manifest,
                admission.Path,
                admission.Trust,
                admission.Abi,
                admission.Persistent))
            .ToList();
        var identityCache = LoadIdentityCache(inProcessAdmitted);
        var conflicting = ConflictingAssemblyModules(
            inProcessAdmitted
                .Select(admission => (
                    admission.Manifest.Id,
                    Path.GetDirectoryName(admission.Path)!))
                .ToList(),
            result.Errors,
            identityCache,
            (directory, identities) => StoreIdentityCache(inProcessAdmitted, directory, identities));
        if (conflicting.Count > 0)
        {
            foreach (var admission in admitted
                         .Where(admission => conflicting.Contains(admission.Manifest.Id))
                         .ToList())
            {
                LauncherModuleSet.TryDeleteDirectory(Path.GetDirectoryName(admission.Path)!);
            }
            admitted = admitted
                .Where(admission => !conflicting.Contains(admission.Manifest.Id))
                .ToList();
        }

        StartupTrace.Mark("loader: context");
        var loadContextPaths = admitted
            .SelectMany(admission => new[] { admission.Path }
                .Concat(admission.Components.Select(component =>
                    Path.Combine(Path.GetDirectoryName(admission.Path)!, component.Assembly))))
            .ToArray();
        var context = new ModuleLoadContext(loadContextPaths);
        if (admitted.Count > 0)
            result.AttachContext(context);
        else
            context.Unload(); // No manifest reached an assembly; nothing can own the context.

        var loadedModuleIds = new HashSet<string>(StringComparer.Ordinal);
        var loadStarted = StartupTrace.IsEnabled ? Stopwatch.GetTimestamp() : 0;
        foreach (var admission in admitted)
        {
            var manifest = admission.Manifest;
            var path = admission.Path;
            var trust = admission.Trust;
            var abi = admission.Abi;
            var missingDependency = MissingAdmissionDependency(
                manifest, loadedModuleIds, dependencyAvailability);
            if (missingDependency is not null)
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' requires '{missingDependency.Id}', which could not be "
                    + "admitted; the dependent module is skipped.");
                continue;
            }

            if (admission.Guest
                && manifest.Contributes?.Games is { Count: > 0 } declaredGuestGames)
            {
                var collidingGameIds = declaredGuestGames
                    .Select(game => game.Id)
                    .Where(seenGameIds.Contains)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                if (collidingGameIds.Length > 0)
                {
                    result.Errors.Add(
                        $"Guest module '{manifest.Id}' declares game id "
                        + $"{string.Join(", ", collidingGameIds.Select(id => $"'{id}'"))}, which "
                        + "an earlier module already registered; the guest module is refused.");
                    continue;
                }
            }

            try
            {
                ILauncherModule module;
                if (admission.Guest)
                {
                    if (guestHost is null)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' requires guest placement but no guest host is "
                            + "composed; the module is refused.");
                        continue;
                    }

                    try
                    {
                        module = guestHost.CreateGuestModule(
                            manifest,
                            Path.GetDirectoryName(path)!,
                            path,
                            trust,
                            result.GenerationId,
                            result.StoreIntegrations);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' guest registration failed: {exception.Message}");
                        continue;
                    }
                }
                else
                {
                    var assembly = context.LoadFromAssemblyPath(path);
                    var contract = assembly.GetCustomAttribute<LauncherModuleContractAttribute>();
                    if (contract is null || contract.Version != ModuleContract.Version)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' speaks contract "
                            + $"{contract?.Version.ToString() ?? "none"}; this host speaks "
                            + $"{ModuleContract.Version}.");
                        continue;
                    }

                    if (assembly.GetType(manifest.Entry, throwOnError: false) is not { } entry
                        || !typeof(ILauncherModule).IsAssignableFrom(entry)
                        || Activator.CreateInstance(entry) is not ILauncherModule loadedModule)
                    {
                        result.Errors.Add(
                            $"Module '{manifest.Id}' entry '{manifest.Entry}' is not a constructible "
                            + $"{nameof(ILauncherModule)}.");
                        continue;
                    }

                    module = loadedModule;
                }

                if (!string.Equals(manifest.Id, module.Id, StringComparison.Ordinal))
                {
                    result.Errors.Add(
                        $"Module '{manifest.Id}' declares identity '{module.Id}'; the manifest and "
                        + "the module must agree.");
                    continue;
                }

                var componentModules = new List<(ModulePackageComponent Descriptor, ILauncherModule Module)>();
                if (admission.Components.Count > 0 && !admission.HostComponentsAllowed)
                {
                    foreach (var component in admission.Components)
                    {
                        result.Warnings.Add(
                            $"Module '{manifest.Id}' host-trusted component '{component.Id}' is not "
                            + "loaded because host placement policy does not permit in-process "
                            + "components.");
                    }
                }
                else
                {
                    foreach (var component in admission.Components)
                    {
                        var componentPath = ModulePackageInspector.ResolveAssemblyPath(
                            Path.GetDirectoryName(path)!,
                            component.Assembly);
                        if (componentPath is null || !File.Exists(componentPath))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' component '{component.Id}' assembly "
                                + $"'{component.Assembly}' is missing from its verified snapshot.");
                            continue;
                        }
                        try
                        {
                            var componentAssembly = context.LoadFromAssemblyPath(componentPath);
                            var componentContract =
                                componentAssembly.GetCustomAttribute<LauncherModuleContractAttribute>();
                            if (componentContract is null
                                || componentContract.Version != ModuleContract.Version)
                            {
                                result.Errors.Add(
                                    $"Module '{manifest.Id}' component '{component.Id}' speaks "
                                    + $"contract {componentContract?.Version.ToString() ?? "none"}; "
                                    + $"this host speaks {ModuleContract.Version}.");
                                continue;
                            }
                            if (componentAssembly.GetType(component.Entry, throwOnError: false)
                                    is not { } componentEntry
                                || !typeof(ILauncherModule).IsAssignableFrom(componentEntry)
                                || Activator.CreateInstance(componentEntry)
                                    is not ILauncherModule componentModule)
                            {
                                result.Errors.Add(
                                    $"Module '{manifest.Id}' component '{component.Id}' entry "
                                    + $"'{component.Entry}' is not a constructible "
                                    + $"{nameof(ILauncherModule)}.");
                                continue;
                            }
                            if (!string.Equals(component.Id, componentModule.Id, StringComparison.Ordinal))
                            {
                                result.Errors.Add(
                                    $"Module '{manifest.Id}' component '{component.Id}' declares "
                                    + $"identity '{componentModule.Id}'; the declaration and "
                                    + "component must agree.");
                                continue;
                            }
                            if (componentModule.Groups is not { Count: 0 })
                            {
                                result.Errors.Add(
                                    $"Module '{manifest.Id}' component '{component.Id}' declares "
                                    + "command groups; components cannot declare command groups.");
                                continue;
                            }
                            componentModules.Add((component, componentModule));
                        }
                        catch (Exception exception) when (exception is not OutOfMemoryException)
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' component '{component.Id}' could not be "
                                + $"loaded: {exception.Message}");
                        }
                    }
                    if (result.Errors.Count > 0
                        && componentModules.Count != admission.Components.Count)
                    {
                        // A broken component declaration must not silently turn into a partially
                        // initialized package; the parent module is refused for this generation.
                        continue;
                    }
                }

                var origin = new ModuleOrigin(
                    manifest.Id,
                    manifest.Version,
                    manifest.SchemaVersion,
                    result.GenerationId,
                    manifest.Directory,
                    trust.Verification.ToString());
                var staged = services.Fork();
                staged.Origin = origin;
                var builder = new ModuleBuilder(staged);
                var execution = ModuleExecution.Normalize(manifest.Execution);
                var liveGames = staged.Find<IGameStatusRegistry>();
                var stagedGames = liveGames is null
                    ? null
                    : new StagedGameStatusRegistry(liveGames, manifest.Id);
                if (stagedGames is not null)
                    staged.ReplaceForHost<IGameStatusRegistry>(stagedGames);
                var sourcesBefore = dynamicSources?.Sources;
                IDynamicCommandSource[] addedSources = [];
                var netplay = staged.Find<NetplayGameRegistry>();
                var netplayBefore = netplay?.Games.ToArray() ?? [];
                var liveSurfaces = staged.Find<IModuleSurfaceRegistry>();
                var stagedSurfaces = liveSurfaces is null
                    ? null
                    : new StagedModuleSurfaceRegistry(liveSurfaces, manifest.Id);
                if (stagedSurfaces is not null)
                    staged.ReplaceForHost<IModuleSurfaceRegistry>(stagedSurfaces);
                var serverBrowsers = staged.Find<ServerBrowserRegistry>();
                var serverBrowsersBefore = serverBrowsers?.List().ToArray() ?? [];
                var parties = staged.Find<PartyInviteRegistry>();
                var partySourcesBefore = parties?.SourcesSnapshot ?? [];
                var partyJoinersBefore = parties?.JoinersSnapshot ?? [];
                var moduleAdmitted = false;
                try
                {
                    var sharedOptions = staged.Find<ModuleOptions>();
                    if (sharedOptions is not null)
                        staged.ReplaceForHost(sharedOptions.WithSettings(manifest.Settings));
                    try
                    {
                        module.Configure(builder);
                        foreach (var (component, componentModule) in componentModules)
                        {
                            var pluginsBefore = builder.Plugins.Count;
                            var gamesBefore = builder.Games.Count;
                            var doctorBefore = builder.DoctorProbes.Count;
                            var accountBefore = builder.AccountProviders.Count;
                            var shareBefore = builder.ShareGames.Count;
                            var sortBefore = builder.ContentSortProviders.Count;
                            var launchBefore = builder.LaunchExtensions.Count;
                            var storeBefore = builder.StoreIntegrations.Count;
                            var attachmentsBefore = builder.Attachments.Count;
                            var daemonBefore = builder.DaemonHandlers.Count;
                            var ownersBefore = builder.GameOwners.Count;
                            try
                            {
                                componentModule.Configure(builder);
                            }
                            catch (Exception exception) when (exception is not OperationCanceledException)
                            {
                                throw new InvalidOperationException(
                                    $"component '{component.Id}' registration failed: "
                                    + exception.Message,
                                    exception);
                            }
                            if (builder.Plugins.Count < pluginsBefore
                                || builder.Games.Count != gamesBefore
                                || builder.DoctorProbes.Count != doctorBefore
                                || builder.AccountProviders.Count < accountBefore
                                || builder.ShareGames.Count != shareBefore
                                || builder.ContentSortProviders.Count != sortBefore
                                || builder.LaunchExtensions.Count != launchBefore
                                || builder.StoreIntegrations.Count != storeBefore
                                || builder.Attachments.Count != attachmentsBefore
                                || builder.DaemonHandlers.Count != daemonBefore
                                || builder.GameOwners.Count != ownersBefore)
                            {
                                throw new InvalidOperationException(
                                    $"component '{component.Id}' may only add plugins and "
                                    + "account providers; it cannot register games or other "
                                    + "providers.");
                            }
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        RestoreDynamicSourcesAfterFailure(dynamicSources, sourcesBefore, result);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' registration failed: {exception.Message}");
                        continue;
                    }
                    finally
                    {
                        if (sharedOptions is not null)
                        {
                            // The module may retain builder.Services. Do not hand it back the
                            // unfiltered options; the live bag keeps the host instance for the
                            // next module's fork.
                            staged.ReplaceForHost(sharedOptions);
                            staged.RemoveForHost<ModuleOptions>();
                        }
                    }
                    addedSources = dynamicSources is null
                        ? []
                        : dynamicSources.Sources
                            .Where(source => sourcesBefore is null
                                || !sourcesBefore.Contains(source))
                            .ToArray();
                    if (dynamicSources is not null && sourcesBefore is not null)
                    {
                        var currentSources = dynamicSources.Sources.ToHashSet(
                            ReferenceEqualityComparer.Instance);
                        var removedSources = sourcesBefore
                            .Where(source => !currentSources.Contains(source))
                            .ToArray();
                        if (removedSources.Length > 0)
                        {
                            // Withdraw the offending additions first: one may reuse the id of a
                            // source this module removed, and restoring the victim must not race
                            // that duplicate.
                            result.RemoveDynamicSources(addedSources);
                            foreach (var source in removedSources)
                                dynamicSources.Add(source);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' removes another module's dynamic command "
                                + "source during registration; the loader only admits additive "
                                + "contributions.");
                            continue;
                        }
                    }
                    if (netplay is not null)
                    {
                        var replaced = netplayBefore
                            .Where(game => !ReferenceEquals(netplay.Find(game.GameId), game))
                            .Select(game => game.GameId)
                            .ToArray();
                        if (replaced.Length > 0)
                        {
                            result.RemoveDynamicSources(addedSources);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' replaces or removes netplay adapter "
                                + $"{string.Join(", ", replaced)} during registration; the loader "
                                + "only admits additive contributions.");
                            continue;
                        }
                    }
                    if (serverBrowsers is not null)
                    {
                        var beforeById = serverBrowsersBefore.ToDictionary(
                            browser => browser.GameId, StringComparer.Ordinal);
                        var after = serverBrowsers.List().ToDictionary(
                            browser => browser.GameId, StringComparer.Ordinal);
                        var changed = beforeById
                            .Where(entry => !after.TryGetValue(entry.Key, out var browser)
                                || !ReferenceEquals(entry.Value, browser))
                            .Select(entry => entry.Key)
                            .ToArray();
                        if (changed.Length > 0)
                        {
                            result.RemoveDynamicSources(addedSources);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' replaces or removes server browser "
                                + $"{string.Join(", ", changed)} during registration; the loader "
                                + "only admits additive contributions.");
                            continue;
                        }
                    }
                    if (parties is not null)
                    {
                        var sources = parties.SourcesSnapshot.ToDictionary(
                            source => source.SourceId, StringComparer.Ordinal);
                        var joiners = parties.JoinersSnapshot.ToDictionary(
                            joiner => joiner.SourceId, StringComparer.Ordinal);
                        var changed = partySourcesBefore
                            .Where(source => !sources.TryGetValue(source.SourceId, out var current)
                                || !ReferenceEquals(source, current))
                            .Select(source => source.SourceId)
                            .Concat(partyJoinersBefore
                                .Where(joiner => !joiners.TryGetValue(joiner.SourceId, out var current)
                                    || !ReferenceEquals(joiner, current))
                                .Select(joiner => joiner.SourceId))
                            .ToArray();
                        if (changed.Length > 0)
                        {
                            result.RemoveDynamicSources(addedSources);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' replaces or removes party provider "
                                + $"{string.Join(", ", changed)} during registration; the loader "
                                + "only admits additive contributions.");
                            continue;
                        }
                    }
                    if (stagedGames is { PendingGames.Count: > 0 } withGames)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' registers game status "
                            + $"{string.Join(", ", withGames.PendingGames.Select(game => game.Id))} "
                            + "through the shared registry; use AddGame(...) so the catalog check can "
                            + "see it.");
                        continue;
                    }
                    if (stagedGames is { PendingRemovals.Count: > 0 } removing)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' removes game status "
                            + $"{string.Join(", ", removing.PendingRemovals)} during registration; "
                            + "the loader only admits additive contributions.");
                        continue;
                    }
                    if (stagedGames is { PendingProviderRemovals.Count: > 0 })
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' removes a game status provider during "
                            + "registration; the loader only admits additive contributions.");
                        continue;
                    }
                    if (manifest.IsGame && builder.Games.Count == 0)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Game module '{manifest.Id}' declares kind 'game' but contributes no "
                            + "game status; the GUI cannot list it. Add AddGame(...).");
                        continue;
                    }

                    var declaredGames = manifest.Contributes?.Games ?? [];
                    if (declaredGames.Count > 0)
                    {
                        var actual = builder.Games
                            .GroupBy(game => game.Id, StringComparer.Ordinal)
                            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
                        var missing = declaredGames
                            .Where(game => !actual.ContainsKey(game.Id))
                            .Select(game => game.Id)
                            .ToArray();
                        var undeclared = actual.Keys
                            .Where(id => declaredGames.All(game => !string.Equals(game.Id, id, StringComparison.Ordinal)))
                            .ToArray();
                        var duplicated = actual
                            .Where(entry => entry.Value.Length > 1)
                            .Select(entry => entry.Key)
                            .ToArray();
                        if (missing.Length > 0 || undeclared.Length > 0 || duplicated.Length > 0)
                        {
                            result.RemoveDynamicSources(addedSources);
                            var detail = new List<string>();
                            if (missing.Length > 0)
                                detail.Add("missing AddGame: " + string.Join(", ", missing));
                            if (undeclared.Length > 0)
                                detail.Add("undeclared AddGame: " + string.Join(", ", undeclared));
                            if (duplicated.Length > 0)
                                detail.Add("duplicate AddGame: " + string.Join(", ", duplicated));
                            result.Errors.Add(
                                $"Module '{manifest.Id}' contributes.games does not match registration "
                                + $"({string.Join("; ", detail)}).");
                            continue;
                        }
                    }

                    var commandGroups = module.Groups?.ToArray();
                    if (commandGroups is null)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' returned a null command group list.");
                        continue;
                    }
                    var groupNames = new HashSet<string>(StringComparer.Ordinal);
                    var invalidGroup = false;
                    foreach (var group in commandGroups)
                    {
                        if (group is null
                            || string.IsNullOrWhiteSpace(group.Name)
                            || group.Name.Any(char.IsControl)
                            || !groupNames.Add(group.Name))
                        {
                            invalidGroup = true;
                            break;
                        }
                    }
                    if (invalidGroup)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' has an invalid or duplicate command group.");
                        continue;
                    }

                    var unownedDynamicRoots = addedSources
                        .Where(source => !groupNames.Contains(ModuleDynamicSourceRoots.Of(source)))
                        .Select(source => $"'{source.Id}' -> '{ModuleDynamicSourceRoots.Of(source)}'")
                        .ToArray();
                    if (unownedDynamicRoots.Length > 0)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' dynamic command source "
                            + $"{string.Join(", ", unownedDynamicRoots)} declares a root outside "
                            + "its command groups; the host issues no root the module did not "
                            + "declare in Groups.");
                        continue;
                    }

                    var conflictingDynamicRoots = addedSources
                        .Select(source => (
                            Source: source,
                            Owner: result.DynamicRootOwner(ModuleDynamicSourceRoots.Of(source))))
                        .Where(entry => entry.Owner is not null
                            && !string.Equals(entry.Owner, manifest.Id, StringComparison.Ordinal))
                        .Select(entry =>
                            $"'{entry.Source.Id}' -> '{ModuleDynamicSourceRoots.Of(entry.Source)}' "
                            + $"(owned by '{entry.Owner}')")
                        .ToArray();
                    if (conflictingDynamicRoots.Length > 0)
                    {
                        result.RemoveDynamicSources(addedSources);
                        result.Errors.Add(
                            $"Module '{manifest.Id}' dynamic command source "
                            + $"{string.Join(", ", conflictingDynamicRoots)} claims a command root "
                            + "another loaded module already owns; the first owner stays.");
                        continue;
                    }

                    var contributedProviders = stagedGames?.PendingProviders.ToArray() ?? [];
                    if (stagedGames is not null)
                    {
                        try
                        {
                            stagedGames.Commit();
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            result.RemoveDynamicSources(addedSources);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' game registration could not be committed: "
                                + exception.Message);
                            continue;
                        }
                    }

                    if (stagedSurfaces is not null)
                    {
                        try
                        {
                            foreach (var handle in stagedSurfaces.Commit())
                                result.Track(handle.Dispose);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                            result.RemoveDynamicSources(addedSources);
                            result.Errors.Add(
                                $"Module '{manifest.Id}' surface registration could not be committed: "
                                + exception.Message);
                            continue;
                        }
                    }
                    result.GrantDynamicSources(manifest.Id, addedSources);
                    var acceptedPlugins = new List<(PluginId Id, IPlugin Plugin)>();
                    var acceptedPluginIds = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var (pluginId, plugin) in builder.Plugins)
                    {
                        if (!seenPluginIds.Add(pluginId))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' plugin '{pluginId.Value}' is declared twice; "
                                + "the later declaration is ignored.");
                            continue;
                        }
                        result.RecordPluginVerification(pluginId, trust.Verification);
                        result.Plugins.Add((pluginId, plugin));
                        acceptedPlugins.Add((pluginId, plugin));
                        acceptedPluginIds.Add(pluginId.Value);
                    }
                    ModuleDesktopCompanion? desktopCompanion = null;
                    if (!admission.Guest && trust.Verification == ModuleVerification.Signed
                        && !string.IsNullOrWhiteSpace(trust.SignerId))
                    {
                        if (!ModuleDesktopCompanionReader.TryRead(
                                Path.GetDirectoryName(path)!, manifest, out var candidate, out var desktopError))
                            result.Warnings.Add($"Module '{manifest.Id}' desktop view ignored: {desktopError}");
                        else if (candidate is not null)
                            desktopCompanion = candidate with { Signer = trust.SignerId };
                    }
                    result.Modules.Add(
                        new LoadedModule(module, acceptedPlugins)
                        {
                            Permissions = manifest.Permissions?.ToArray() ?? [],
                            Capabilities = manifest.Capabilities?.ToArray() ?? [],
                            Execution = execution,
                            Verification = trust.Verification,
                            ContractVersion = abi.ActualVersion?.Major ?? ModuleContract.Version,
                            ContractAssemblyVersion = abi.ActualVersion?.ToString()
                                ?? ModuleAbi.HostAssemblyVersion,
                            DeclaredContractVersion = manifest.ContractVersion,
                            ManifestVersion = manifest.Version,
                            SchemaVersion = manifest.SchemaVersion,
                            GenerationId = result.GenerationId,
                            SnapshotPath = manifest.Directory,
                            Guest = admission.Guest,
                            HostComponents = componentModules.Select(c => c.Module.GetType().Assembly).ToArray(),
                            ManifestAssembly = manifest.Assembly,
                            ManifestEntry = manifest.Entry,
                            ManifestKind = manifest.IsGame ? ModuleKinds.Game : ModuleKinds.Extension,
                            ManifestSha256 = manifest.Sha256 ?? string.Empty,
                            SignerId = trust.SignerId,
                            DesktopCompanion = desktopCompanion,
                        });
                    if (liveGames is not null)
                        staged.ReplaceForHost(liveGames);
                    if (stagedSurfaces is not null)
                        staged.RemoveForHost<IModuleSurfaceRegistry>();
                    services.AbsorbFrom(staged);
                    moduleAdmitted = true;
                    loadedModuleIds.Add(manifest.Id);
                    if (IsLibraryOrganizerCandidate(manifest, commandGroups))
                        organizerCandidates.Add(manifest.Id);
                    TrackProviderAdditions(result, netplay, netplayBefore);
                    TrackServerBrowserAdditions(result, serverBrowsers, serverBrowsersBefore);
                    TrackPartyAdditions(
                        result, parties, partySourcesBefore, partyJoinersBefore);
                    result.Groups.AddRange(commandGroups);
                    if (manifest.IsGame)
                        result.GameCommandRoots.UnionWith(commandGroups.Select(group => group.Name));
                    foreach (var probe in builder.DoctorProbes)
                    {
                        if (!seenProbeIds.Add(probe.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' doctor probe '{probe.Id}' is declared twice; "
                                + "the later declaration is ignored.");
                            continue;
                        }
                        result.DoctorProbes.Add(probe);
                    }
                    var contributedGames = new List<IGameStatus>();
                    foreach (var game in builder.Games)
                    {
                        if (string.IsNullOrWhiteSpace(game.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers a game status with an empty id.");
                            continue;
                        }
                        if (!seenGameIds.Add(game.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' game status '{game.Id}' is declared twice; "
                                + "the later declaration is ignored.");
                            continue;
                        }
                        result.Games.Add(game);
                        if (builder.GameOwners.TryGetValue(game, out var owner))
                        {
                            if (acceptedPluginIds.Contains(owner.Value))
                            {
                                result.GameOwners[game] = owner;
                            }
                            else
                            {
                                // The card stays visible for the whole generation; only the
                                // lifecycle handle is refused, so a typo cannot hide a game or
                                // hand its visibility to another module's plugin.
                                result.Errors.Add(
                                    $"Module '{manifest.Id}' game status '{game.Id}' names owner "
                                    + $"plugin '{owner.Value}', which the module did not declare; "
                                    + "the game stays generation-scoped.");
                            }
                        }
                        contributedGames.Add(game);
                    }
                    TrackGameStatusAdditions(result, liveGames, contributedGames);
                    foreach (var provider in contributedProviders)
                    {
                        result.GameStatusProviders.Add(
                            new GameStatusProviderContribution(provider, manifest.Id, execution));
                    }
                    TrackGameStatusProviderAdditions(
                        result, liveGames, contributedProviders);
                    foreach (var (plugin, attachment) in builder.Attachments)
                    {
                        if (!acceptedPluginIds.Contains(plugin.Value))
                        {
                            // The module generation owns the handle; never dispose a rejected one.
                            result.Errors.Add(
                                $"Module '{manifest.Id}' attachment names plugin '{plugin.Value}', "
                                + "which the module did not declare; the attachment is ignored.");
                            continue;
                        }
                        result.Attachments.Add((plugin, attachment));
                    }
                    foreach (var provider in builder.AccountProviders)
                    {
                        if (string.IsNullOrWhiteSpace(provider.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers an account provider with an empty id.");
                            continue;
                        }
                        if (!seenAccountProviderIds.Add(provider.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' account provider '{provider.Id}' is declared "
                                + "twice; the later declaration is ignored.");
                            continue;
                        }
                        result.AccountProviders.Add(provider);
                    }
                    foreach (var game in builder.ShareGames)
                    {
                        if (string.IsNullOrWhiteSpace(game.GameId))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers a share adapter with an empty game id.");
                            continue;
                        }
                        if (!seenShareGameIds.Add(game.GameId))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' share adapter for game '{game.GameId}' is "
                                + "declared twice; the later declaration is ignored.");
                            continue;
                        }
                        result.ShareGames.Add(game);
                    }
                    foreach (var provider in builder.ContentSortProviders)
                    {
                        if (string.IsNullOrWhiteSpace(provider.GameId))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers a content sort provider with "
                                + "an empty game id.");
                            continue;
                        }
                        if (!seenContentSortProviderIds.Add(provider.GameId))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' content sort provider for game "
                                + $"'{provider.GameId}' is declared twice; the later declaration "
                                + "is ignored.");
                            continue;
                        }
                        result.ContentSortProviders.Add(provider);
                    }
                    foreach (var extension in builder.LaunchExtensions)
                    {
                        if (string.IsNullOrWhiteSpace(extension.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers a launch extension with an "
                                + "empty id.");
                            continue;
                        }
                        if (!seenLaunchExtensionIds.Add(extension.Id))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' launch extension '{extension.Id}' is "
                                + "declared twice; the later declaration is ignored.");
                            continue;
                        }
                        result.LaunchExtensions.Add(extension);
                        result.LaunchExtensionContributions.Add(
                            new LaunchExtensionContribution(extension, manifest.Id, execution));
                    }
                    foreach (var integration in builder.StoreIntegrations)
                    {
                        if (string.IsNullOrWhiteSpace(integration.Kind))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' registers a store integration with an "
                                + "empty kind.");
                            continue;
                        }
                        if (!seenStoreIntegrationKinds.Add(integration.Kind))
                        {
                            result.Errors.Add(
                                $"Module '{manifest.Id}' store integration '{integration.Kind}' is "
                                + "declared twice; the later declaration is ignored.");
                            continue;
                        }
                        result.StoreIntegrations.Add(integration);
                    }
                    foreach (var (kind, handler) in builder.DaemonHandlers)
                    {
                        if (!result.DaemonHandlers.TryAdd(kind, handler))
                            result.Errors.Add(
                                $"Module '{manifest.Id}' claims daemon kind '{kind}' twice; "
                                + "the first claimant stays.");
                    }
                }
                finally
                {
                    if (!moduleAdmitted)
                    {
                        result.RemoveDynamicSources(addedSources);
                        RollbackNetplay(netplay, netplayBefore);
                        RollbackServerBrowsers(serverBrowsers, serverBrowsersBefore);
                        RollbackParty(parties, partySourcesBefore, partyJoinersBefore);
                    }
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                result.Errors.Add(
                    $"Module '{manifest.Id}' failed to load: "
                    + $"{exception.GetType().Name}: {exception.Message}");
            }
        }

        if (organizerCandidates.Count == 1)
        {
            surfaceRegistry?.MarkOrganizer(organizerCandidates[0]);
        }
        else if (organizerCandidates.Count > 1)
        {
            result.Warnings.Add(
                "Catalog organizer role is ambiguous: "
                + string.Join(", ", organizerCandidates.Order(StringComparer.Ordinal))
                + "; no module surface is granted the catalog role.");
        }
        if (StartupTrace.IsEnabled)
            StartupTrace.Mark(
                $"loader: load/register {Stopwatch.GetElapsedTime(loadStarted).TotalMilliseconds:F1} ms");
        StartupTrace.Mark("loader: complete");
        if (activeModuleIds is not null
            && !result.Groups.Any(group => string.Equals(
                group.Name, activeCommandRoot, StringComparison.Ordinal)))
        {
            result.Errors.Add(
                $"Command root '{activeCommandRoot}' was declared by a module that did not "
                + "register a command group for it; the filtered composition is incomplete.");
        }
        return result;
    }

    /// <summary>Records one refused directory as both a concise startup error and a typed refusal
    /// entry, without touching snapshots or loading any assembly.</summary>
    /// <summary>Resolves every official add-on dependency pin to an admitted host release member
    /// or admitted official add-on with the exact version and descriptor digest. A manifest
    /// requirement must be pinned unless it is an optional dependency with no admitted provider.
    /// Failures remove the dependent and repeat so a refused transitive target cannot stay
    /// reachable through another add-on.</summary>
    private static void ValidateOfficialAddonDependencies(
        List<ModuleManifest> manifests,
        IReadOnlyDictionary<string, ModuleReleaseInventoryEntry> hostEntries,
        Dictionary<string, OfficialAddonInventoryEntry> addonEntries,
        LauncherModuleSet result)
    {
        var changed = true;
        while (changed)
        {
            changed = false;
            var manifestById = manifests
                .GroupBy(manifest => manifest.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var available = new Dictionary<string, (string Version, string DescriptorDigest)>(
                StringComparer.Ordinal);
            foreach (var (id, entry) in hostEntries)
            {
                if (manifestById.ContainsKey(id))
                    available[id] = (entry.Version, entry.DescriptorDigest);
            }
            foreach (var (id, entry) in addonEntries)
            {
                if (manifestById.ContainsKey(id))
                    available[id] = (entry.Version, entry.DescriptorDigest);
            }

            foreach (var id in addonEntries.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray())
            {
                var entry = addonEntries[id];
                if (!manifestById.TryGetValue(id, out var manifest))
                {
                    addonEntries.Remove(id);
                    changed = true;
                    continue;
                }
                string? failure = null;
                var pinnedIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pin in entry.Dependencies)
                {
                    if (!OfficialAddonInventory.TryParseDependency(
                            pin,
                            out var dependencyId,
                            out var dependencyVersion,
                            out var dependencyDigest))
                    {
                        failure = $"Official add-on '{id}' has invalid dependency pin '{pin}'.";
                        break;
                    }
                    pinnedIds.Add(dependencyId);
                    if (!available.TryGetValue(dependencyId, out var target))
                    {
                        failure = $"Official add-on '{id}' dependency pin '{pin}' does not resolve "
                            + "to an admitted release or official add-on entry.";
                        break;
                    }
                    if (!string.Equals(target.Version, dependencyVersion, StringComparison.Ordinal)
                        || !string.Equals(
                            target.DescriptorDigest,
                            dependencyDigest,
                            StringComparison.Ordinal))
                    {
                        failure = $"Official add-on '{id}' dependency pin '{pin}' does not match "
                            + $"the admitted version/descriptor for '{dependencyId}'.";
                        break;
                    }
                }
                if (failure is null)
                {
                    foreach (var requirement in manifest.Requirements())
                    {
                        if (pinnedIds.Contains(requirement.Id))
                            continue;
                        if (requirement.Optional && !available.ContainsKey(requirement.Id))
                            continue;
                        failure = $"Official add-on '{id}' dependency '{requirement.Id}' is not "
                            + "pinned by its approved official add-on inventory closure.";
                        break;
                    }
                }
                if (failure is null)
                    continue;
                manifests.RemoveAll(candidate =>
                    string.Equals(candidate.Id, id, StringComparison.Ordinal));
                addonEntries.Remove(id);
                result.Errors.Add(failure);
                result.OfficialAddonRefusals.Add(new OfficialAddonRefusal(
                    manifest.Directory,
                    id,
                    entry,
                    OfficialAddonAdmissionStatus.Mismatch,
                    OfficialAddonAdmissionReason.DependencyMismatch,
                    failure));
                changed = true;
            }
        }
    }

    /// <summary>Admits a plain third-party registry directory outside the release root when host
    /// placement policy elects in-process execution for it. Reserved release and official-addon
    /// ids, symlinks and non-registry packages never enter through this path; normal trust,
    /// revocation, ABI, dependency and snapshot checks still run afterwards.</summary>
    private static bool TryReadInProcessExternalDirectory(
        string directory,
        ModuleReleaseAuthority authority,
        OfficialAddonAuthority? officialAddonAuthority,
        IModuleGuestHost guestHost,
        out ModuleManifest manifest)
    {
        manifest = new ModuleManifest();
        try
        {
            if (new DirectoryInfo(directory).LinkTarget is not null)
                return false;
            if (!ModuleManifestReader.TryRead(directory, out var parsed, out _))
                return false;
            if (!parsed.IsRegistryOnly
                || authority.IsReservedId(parsed.Id)
                || officialAddonAuthority?.IsReservedOfficialId(parsed.Id) == true)
            {
                return false;
            }
            if (!guestHost.AdmitsExternalInProcessModule(parsed, directory))
                return false;
            manifest = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryReadExternalGuestDirectory(
        string directory,
        out ModuleManifest manifest)
    {
        manifest = new ModuleManifest();
        try
        {
            if (new DirectoryInfo(directory).LinkTarget is not null)
                return false;
            if (!ModuleManifestReader.TryRead(directory, out var parsed, out _))
                return false;
            if (!parsed.IsRegistryOnly
                || !File.Exists(Path.Combine(directory, ModuleSandboxGrantsFile.FileName)))
            {
                return false;
            }
            manifest = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Admits a user-writable third-party directory outside the release root only when
    /// the host reports an active grant matching its package identity, the id is not reserved by
    /// the host release or official add-on authority, and the directory is not a symlink. All
    /// trust, revocation, ABI, dependency and snapshot checks still run afterwards.</summary>
    private static bool TryReadGrantAdmittedDirectory(
        string directory,
        ModuleReleaseAuthority authority,
        OfficialAddonAuthority? officialAddonAuthority,
        IModuleGuestHost guestHost,
        out ModuleManifest manifest)
    {
        manifest = new ModuleManifest();
        try
        {
            if (new DirectoryInfo(directory).LinkTarget is not null)
                return false;
            if (!ModuleManifestReader.TryRead(directory, out var parsed, out _))
                return false;
            if (authority.IsReservedId(parsed.Id)
                || officialAddonAuthority?.IsReservedOfficialId(parsed.Id) == true)
            {
                return false;
            }
            if (!guestHost.AllowsGrantCandidate(parsed, directory))
                return false;
            manifest = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Records one official add-on refusal as a concise diagnostic and a typed refusal
    /// without touching snapshots or loading any assembly.</summary>
    private static void RecordOfficialAddonRefusal(
        LauncherModuleSet result,
        string directory,
        OfficialAddonMatch match,
        bool addError)
    {
        var error = match.Error;
        if (string.IsNullOrWhiteSpace(error))
        {
            error = match.Status switch
            {
                OfficialAddonAdmissionStatus.NotListed =>
                    $"Official add-on directory '{directory}' is not listed in the verified "
                    + "official add-on inventory; refused.",
                OfficialAddonAdmissionStatus.Reserved =>
                    $"Official add-on directory '{directory}' is reserved or is a plain copy; refused.",
                OfficialAddonAdmissionStatus.OutsideStore =>
                    $"Official add-on directory '{directory}' is outside the host-owned official "
                    + "add-on store; refused.",
                OfficialAddonAdmissionStatus.Mismatch =>
                    $"Official add-on directory '{directory}' does not match its official add-on "
                    + "inventory entry; refused.",
                OfficialAddonAdmissionStatus.Invalid =>
                    $"Official add-on directory '{directory}' could not be validated against the "
                    + "official add-on inventory; refused.",
                _ => $"Official add-on directory '{directory}' is not an admitted official add-on; refused.",
            };
        }
        if (addError)
            result.Errors.Add(error);
        result.OfficialAddonRefusals.Add(new OfficialAddonRefusal(
            directory,
            match.Entry?.Id,
            match.Entry,
            match.Status,
            match.Reason,
            error));
    }

    private static void RecordReleaseRefusal(
        LauncherModuleSet result,
        ModuleReleaseAuthority authority,
        string directory,
        ModuleReleaseInventoryMatch match)
    {
        var error = match.Error;
        if (string.IsNullOrWhiteSpace(error))
        {
            error = match.Status switch
            {
                ReleaseInventoryStatus.NotListed =>
                    $"Module directory '{directory}' is not listed in release inventory "
                    + $"'{authority.Inventory.ReleaseId}' ({authority.Inventory.Rid}); refused.",
                ReleaseInventoryStatus.Reserved =>
                    $"Module directory '{directory}' is reserved by the release inventory with a "
                    + "non-host role; refused.",
                ReleaseInventoryStatus.OutsideReleaseRoot =>
                    $"Module directory '{directory}' is outside the verified release image; "
                    + "refused.",
                ReleaseInventoryStatus.Mismatch =>
                    $"Module directory '{directory}' does not match its release inventory entry; "
                    + "refused.",
                ReleaseInventoryStatus.Invalid =>
                    $"Module directory '{directory}' could not be validated against the release "
                    + "inventory; refused.",
                _ => $"Module directory '{directory}' is not an admitted release member; refused.",
            };
        }

        result.Errors.Add(error);
        result.ReleaseRefusals.Add(new ModuleReleaseRefusal(
            directory,
            match.Entry?.Id,
            match.Entry,
            match.Status,
            match.Reason,
            error));
    }

    /// <summary>Withdraws the netplay adapters this module added when the generation unloads. The
    /// cleanup names the instance it registered: an adapter another generation installed under the
    /// same id afterwards stays.</summary>
    internal static void TrackProviderAdditions(
        LauncherModuleSet result,
        NetplayGameRegistry? registry,
        IReadOnlyList<INetplayGame> before)
    {
        if (registry is null)
            return;
        var previous = before.ToHashSet(ReferenceEqualityComparer.Instance);
        var added = registry.Games
            .Where(game => !previous.Contains(game))
            .Select(game => (game.GameId, Game: game))
            .ToArray();
        if (added.Length == 0)
            return;
        result.Track(() =>
        {
            foreach (var (gameId, game) in added)
                registry.Remove(gameId, game);
        });
    }

    /// <summary>Withdraws the server browsers this module added when the generation unloads.</summary>
    internal static void TrackServerBrowserAdditions(
        LauncherModuleSet result,
        ServerBrowserRegistry? registry,
        IReadOnlyList<IServerBrowser> before)
    {
        if (registry is null)
            return;
        var previous = before.ToHashSet(ReferenceEqualityComparer.Instance);
        var added = registry.List()
            .Where(browser => !previous.Contains(browser))
            .Select(browser => (browser.GameId, Browser: browser))
            .ToArray();
        if (added.Length == 0)
            return;
        result.Track(() =>
        {
            foreach (var (gameId, browser) in added)
                registry.Remove(gameId, browser);
        });
    }

    /// <summary>Withdraws the party invite sources and joiners this module added when the
    /// generation unloads.</summary>
    internal static void TrackPartyAdditions(
        LauncherModuleSet result,
        PartyInviteRegistry? registry,
        IReadOnlyList<IPartyInviteSource> sourcesBefore,
        IReadOnlyList<IPartyJoinService> joinersBefore)
    {
        if (registry is null)
            return;

        var previousSources = sourcesBefore.ToHashSet(ReferenceEqualityComparer.Instance);
        var addedSources = registry.SourcesSnapshot
            .Where(source => !previousSources.Contains(source))
            .Select(source => (source.SourceId, Source: source))
            .ToArray();
        var previousJoiners = joinersBefore.ToHashSet(ReferenceEqualityComparer.Instance);
        var addedJoiners = registry.JoinersSnapshot
            .Where(joiner => !previousJoiners.Contains(joiner))
            .Select(joiner => (joiner.SourceId, Joiner: joiner))
            .ToArray();
        if (addedSources.Length == 0 && addedJoiners.Length == 0)
            return;
        result.Track(() =>
        {
            foreach (var (sourceId, source) in addedSources)
                registry.RemoveSource(sourceId, source);
            foreach (var (sourceId, joiner) in addedJoiners)
                registry.RemoveJoiner(sourceId, joiner);
        });
    }

    /// <summary>Withdraws the static game statuses this module added. The interface only removes
    /// by id, so the cleanup reads the live contribution first and removes it only when the id
    /// still names the same instance; a later replacement is never withdrawn.</summary>
    internal static void TrackGameStatusAdditions(
        LauncherModuleSet result,
        IGameStatusRegistry? registry,
        IReadOnlyList<IGameStatus> added)
    {
        if (registry is null || added.Count == 0)
            return;
        var owned = added
            .Where(game => !string.IsNullOrWhiteSpace(game.Id))
            .Select(game => (game.Id, Game: game))
            .ToArray();
        if (owned.Length == 0)
            return;
        result.Track(() =>
        {
            var current = StaticGameSnapshot(registry);
            foreach (var (gameId, game) in owned)
            {
                if (current.TryGetValue(gameId, out var installed)
                    && ReferenceEquals(installed, game))
                {
                    registry.Remove(gameId);
                }
            }
        });
    }

    /// <summary>Withdraws the dynamic game-status providers this module committed when the
    /// generation unloads. Providers are reference-keyed, so a replacement generation's provider
    /// stays.</summary>
    internal static void TrackGameStatusProviderAdditions(
        LauncherModuleSet result,
        IGameStatusRegistry? registry,
        IReadOnlyList<IGameStatusProvider> added)
    {
        if (registry is null || added.Count == 0)
            return;
        var owned = added.ToArray();
        result.Track(() =>
        {
            foreach (var provider in owned)
                registry.RemoveProvider(provider);
        });
    }

    private static Dictionary<string, IGameStatus> StaticGameSnapshot(IGameStatusRegistry registry)
    {
        var snapshot = new Dictionary<string, IGameStatus>(StringComparer.Ordinal);
        IReadOnlyList<IGameStatus> games = registry is GameStatusRegistry concrete
            ? concrete.StaticGamesSnapshot()
            : registry.ListAsync().GetAwaiter().GetResult();
        foreach (var game in games)
        {
            if (game is not null && !snapshot.ContainsKey(game.Id))
                snapshot[game.Id] = game;
        }
        return snapshot;
    }

    /// <summary>Withdraws the sources a failed registration added and restores any it removed.
    /// Withdrawal must happen first: a failed registration can reuse the id of the source it
    /// removed, and restoring the victim while the impostor is still registered would throw.</summary>
    private static void RestoreDynamicSourcesAfterFailure(
        DynamicCommandSourceRegistry? registry,
        IReadOnlyList<IDynamicCommandSource>? before,
        LauncherModuleSet result)
    {
        if (registry is null)
            return;

        var current = registry.Sources.ToHashSet<IDynamicCommandSource>(
            ReferenceEqualityComparer.Instance);
        var added = current
            .Where(source => before is null || !before.Contains(source))
            .ToArray();
        result.RemoveDynamicSources(added);
        if (before is null)
            return;

        var restored = registry.Sources.ToHashSet<IDynamicCommandSource>(
            ReferenceEqualityComparer.Instance);
        foreach (var source in before)
        {
            if (!restored.Contains(source))
                registry.Add(source);
        }
    }

    /// <summary>Withdraws a rejected module's party providers and restores any it replaced.</summary>
    internal static void RollbackParty(
        PartyInviteRegistry? registry,
        IReadOnlyList<IPartyInviteSource> sources,
        IReadOnlyList<IPartyJoinService> joiners)
    {
        if (registry is null)
            return;

        var previousSources = sources.ToDictionary(
            source => source.SourceId, StringComparer.Ordinal);
        foreach (var source in registry.SourcesSnapshot)
        {
            if (!previousSources.TryGetValue(source.SourceId, out var existing)
                || !ReferenceEquals(existing, source))
            {
                registry.RemoveSource(source.SourceId);
            }
        }
        foreach (var source in sources)
        {
            if (!registry.SourcesSnapshot.Any(current =>
                    string.Equals(current.SourceId, source.SourceId, StringComparison.Ordinal)))
            {
                registry.AddSource(source);
            }
        }

        var previousJoiners = joiners.ToDictionary(
            joiner => joiner.SourceId, StringComparer.Ordinal);
        foreach (var joiner in registry.JoinersSnapshot)
        {
            if (!previousJoiners.TryGetValue(joiner.SourceId, out var existing)
                || !ReferenceEquals(existing, joiner))
            {
                registry.RemoveJoiner(joiner.SourceId);
            }
        }
        foreach (var joiner in joiners)
        {
            if (!registry.JoinersSnapshot.Any(current =>
                    string.Equals(current.SourceId, joiner.SourceId, StringComparison.Ordinal)))
            {
                registry.AddJoiner(joiner);
            }
        }
    }

    /// <summary>Withdraws a rejected module's server browsers and restores any it replaced.</summary>
    internal static void RollbackServerBrowsers(
        ServerBrowserRegistry? registry,
        IReadOnlyList<IServerBrowser> before)
    {
        if (registry is null)
            return;

        var previous = before.ToDictionary(browser => browser.GameId, StringComparer.Ordinal);
        foreach (var browser in registry.List().ToArray())
        {
            if (!previous.TryGetValue(browser.GameId, out var existing)
                || !ReferenceEquals(existing, browser))
            {
                registry.Remove(browser.GameId);
            }
        }

        foreach (var browser in before)
        {
            if (!registry.List().Any(current =>
                    string.Equals(current.GameId, browser.GameId, StringComparison.Ordinal)))
            {
                registry.Add(browser);
            }
        }
    }

    /// <summary>Withdraws a rejected module's netplay adapters and restores any adapter it
    /// replaced. The registry is a live shared object; registration is not staged by the service
    /// bag.</summary>
    internal static void RollbackNetplay(
        NetplayGameRegistry? registry,
        IReadOnlyList<INetplayGame> before)
    {
        if (registry is null)
            return;

        var previous = before.ToDictionary(game => game.GameId, StringComparer.OrdinalIgnoreCase);
        foreach (var game in registry.Games.ToArray())
        {
            if (!previous.TryGetValue(game.GameId, out var existing)
                || !ReferenceEquals(existing, game))
            {
                registry.Remove(game.GameId);
            }
        }

        foreach (var game in before)
        {
            if (registry.Find(game.GameId) is null)
                registry.Register(game);
        }
    }

    /// <summary>Reports, without failing the load, a module directory that carries a
    /// <c>Re.*</c> assembly the sharing predicate does not classify. Loading it as a module-local
    /// copy is the current behavior; the warning exists so a forgotten platform assembly is visible
    /// instead of silently duplicated.</summary>
    private static void ReportUnclassifiedAssemblies(
        ModuleManifest manifest,
        List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(manifest.Directory)
            || !Directory.Exists(manifest.Directory))
        {
            return;
        }
        // Guest packages are never loaded into the host load context; their dependencies resolve
        // inside the module worker, so an in-process platform-copy warning does not apply.
        if (manifest.IsRegistryOnly
            && File.Exists(Path.Combine(manifest.Directory, ModuleSandboxGrantsFile.FileName)))
        {
            return;
        }

        foreach (var path in Directory
            .EnumerateFiles(manifest.Directory, "*.dll", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!ModuleAssemblySharing.IsUnclassified(name))
                continue;

            warnings.Add(
                $"Module '{manifest.Id}' carries platform assembly '{name}' that is neither "
                + "shared with the host nor module-owned; it loads as a module-local copy. "
                + "Add it to ModuleAssemblySharing.SharedAssemblies if the host also loads it.");
        }
    }

    /// <summary>Returns the persistent snapshot generation when it is already complete and its
    /// readiness marker matches <paramref name="fingerprint"/>. A probe failure is treated as a
    /// miss; the fill path owns diagnostics and the ephemeral fallback.</summary>
    private static string? ReadyPersistentSnapshotPath(
        string moduleId,
        string cacheRoot,
        string fingerprint)
    {
        try
        {
            var moduleRoot = Path.Combine(Path.GetFullPath(cacheRoot), moduleId);
            var final = Path.Combine(moduleRoot, fingerprint);
            var ready = final + ".ready";
            return IsSnapshotReady(final, ready, fingerprint) ? final : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Admits one module into a persistent snapshot generation after the source checks
    /// passed. A cache root keeps the snapshot keyed by the module directory's exact file metadata,
    /// so a subsequent command reuses the same bytes instead of cloning the whole tree again.
    /// Regular files are content-addressed under the cache root's hidden object store and each
    /// snapshot file hard-links to its object (copy fallback when linking is refused), so duplicate
    /// module payloads share one object's bytes while remaining one verified snapshot tree.
    /// Symlinked directories and FIFOs are refused; a symlinked regular file is copied as bytes,
    /// never as a link.</summary>
    private static string? FillPersistentSnapshot(
        ModuleManifest manifest,
        string cacheRoot,
        string fingerprint,
        List<string> errors,
        out bool filled)
    {
        filled = false;
        string? temporary = null;
        string? readyTemporary = null;
        var movedFinal = false;
        string? sidecar = null;
        try
        {
            var fullCacheRoot = Path.GetFullPath(cacheRoot);
            var moduleRoot = Path.Combine(fullCacheRoot, manifest.Id);
            var final = Path.Combine(moduleRoot, fingerprint);
            var ready = final + ".ready";
            sidecar = final + SnapshotObjectsSidecarSuffix;

            // Permission hardening belongs to creation. A cache hit must not mkdir/chmod the same
            // two paths on every command.
            Directory.CreateDirectory(moduleRoot);
            RestrictDirectory(moduleRoot);
            var objectsDirectory = EnsureSnapshotObjectsDirectory(fullCacheRoot);
            temporary = Path.Combine(
                moduleRoot,
                "." + fingerprint + "." + Guid.NewGuid().ToString("n") + ".tmp");
            var referencedObjects = new HashSet<string>(StringComparer.Ordinal);
            var hardlinkAll = string.IsNullOrWhiteSpace(manifest.Signature)
                && manifest.Files is null
                && manifest.SignatureVersion is null;
            CopySnapshot(
                manifest.Directory,
                temporary,
                objectsDirectory,
                referencedObjects,
                manifest.Directory,
                manifest.Assembly,
                hardlinkAll);
            RestrictDirectory(temporary);
            readyTemporary = ready + "." + Guid.NewGuid().ToString("n") + ".tmp";
            File.WriteAllText(readyTemporary, fingerprint);
            try
            {
                Directory.Move(temporary, final);
                temporary = null;
                movedFinal = true;
            }
            catch (IOException) when (Directory.Exists(final))
            {
                // Another process won the same generation. Use it when complete; otherwise fall
                // back to an ephemeral snapshot instead of failing admission on a cache race.
                if (temporary is not null)
                    LauncherModuleSet.TryDeleteDirectory(temporary);
                temporary = null;
                if (IsSnapshotReady(final, ready, fingerprint))
                {
                    filled = true;
                    return final;
                }
                if (readyTemporary is not null)
                    TryDeleteFile(readyTemporary);
                readyTemporary = null;
                return EphemeralSnapshot(manifest, errors);
            }
            try
            {
                // The sidecar must exist before the readiness marker: a concurrent collector sees
                // a ready snapshot only after its referenced object set is durable.
                AtomicFile.WriteJson(
                    sidecar,
                    new SnapshotObjectReferences(
                        1,
                        referencedObjects.Order(StringComparer.Ordinal).ToArray()));
                File.Move(readyTemporary!, ready, overwrite: true);
                readyTemporary = null;
            }
            catch
            {
                if (movedFinal)
                {
                    LauncherModuleSet.TryDeleteDirectory(final);
                    TryDeleteFile(sidecar);
                }
                if (readyTemporary is not null)
                    TryDeleteFile(readyTemporary);
                readyTemporary = null;
                throw;
            }
            filled = true;
            PruneSnapshotCache(moduleRoot, final);
            return final;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            if (temporary is not null)
                LauncherModuleSet.TryDeleteDirectory(temporary);
            if (readyTemporary is not null)
                TryDeleteFile(readyTemporary);
            // A cache directory that cannot be written must not make an otherwise valid module
            // unloadable: fall back to the ephemeral path and let the next run retry the cache.
            return EphemeralSnapshot(manifest, errors);
        }
    }

    private static string? EphemeralSnapshot(ModuleManifest manifest, List<string> errors)
    {
        var snapshot = Path.Combine(
            Path.GetTempPath(), "rl-module-load-" + Guid.NewGuid().ToString("n"));
        try
        {
            CopySnapshot(manifest.Directory, snapshot);
            RestrictDirectory(snapshot);
            LauncherModuleSet.TrackEphemeralSnapshot(snapshot);
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            errors.Add(
                $"Module '{manifest.Id}' could not be snapshotted for loading: {exception.Message}");
            LauncherModuleSet.TryDeleteDirectory(snapshot);
            return null;
        }
    }

    private static bool IsSnapshotReady(string directory, string readyPath, string fingerprint)
    {
        try
        {
            return Directory.Exists(directory)
                && File.Exists(readyPath)
                && string.Equals(File.ReadAllText(readyPath).Trim(), fingerprint, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Keeps the current generation and the newest previous one; a daemon may still be
    /// running from the previous snapshot while a new CLI process fills the next. Temporary trees
    /// older than an hour are crash residue.</summary>
    private static void PruneSnapshotCache(string moduleRoot, string current)
    {
        try
        {
            var directories = Directory.GetDirectories(moduleRoot)
                .Where(path => !string.Equals(path, current, StringComparison.Ordinal))
                .Select(path => new DirectoryInfo(path))
                .OrderByDescending(info => info.LastWriteTimeUtc)
                .ToArray();
            var previousKept = false;
            foreach (var directory in directories)
            {
                var name = directory.Name;
                if (name.StartsWith('.')
                    && DateTime.UtcNow - directory.LastWriteTimeUtc < TimeSpan.FromHours(1))
                {
                    continue;
                }
                if (!name.StartsWith('.') && !previousKept)
                {
                    previousKept = true;
                    continue;
                }
                LauncherModuleSet.TryDeleteDirectory(directory.FullName);
                TryDeleteFile(directory.FullName + ".ready");
                TryDeleteFile(directory.FullName + ".identities.json");
                TryDeleteFile(directory.FullName + SnapshotObjectsSidecarSuffix);
            }

            foreach (var ready in Directory.EnumerateFiles(moduleRoot, "*.ready"))
            {
                if (string.Equals(ready, current + ".ready", StringComparison.Ordinal))
                    continue;
                var snapshot = ready[..^".ready".Length];
                if (!Directory.Exists(snapshot))
                    TryDeleteFile(ready);
            }
            foreach (var suffix in new[] { ".identities.json", SnapshotObjectsSidecarSuffix })
            {
                foreach (var sidecar in Directory.EnumerateFiles(moduleRoot, "*" + suffix))
                {
                    var snapshot = sidecar[..^suffix.Length];
                    if (!string.Equals(snapshot, current, StringComparison.Ordinal)
                        && !Directory.Exists(snapshot))
                    {
                        TryDeleteFile(sidecar);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cache cleanup is best-effort; the next run retries.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Hashes the exact directory shape, file metadata and file contents a snapshot is
    /// keyed by: relative path, type, size, last-write ticks, symlink target, Unix mode and the
    /// bytes of every regular file. Symbolic links anywhere in the tree are refused before the
    /// hash is returned. The field order and UTF-8 NUL-separated format are the v2 contract and
    /// must stay byte-for-byte stable.</summary>
    internal static string? ModuleFingerprint(string directory, List<string> errors)
    {
        try
        {
            var entries = new List<FingerprintEntry>();
            CollectFingerprintEntries(directory, directory, entries);
            entries.Sort((left, right) =>
                StringComparer.Ordinal.Compare(left.Relative, right.Relative));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(FingerprintHeader);
            hash.AppendData(FingerprintSeparator);
            foreach (var entry in entries)
            {
                AppendFingerprint(hash, entry.Relative);
                if (entry.IsDirectory)
                    AppendFingerprintMarker(hash, "d"u8);
                else
                    AppendFingerprintMarker(hash, "f"u8);
                AppendFingerprintNumber(hash, entry.Length);
                AppendFingerprintNumber(hash, entry.ModifiedTicks);
                AppendFingerprint(hash, entry.LinkTarget ?? string.Empty);
                AppendFingerprintNumber(hash, entry.Mode);
                if (!entry.IsDirectory)
                {
                    AppendFingerprintMarker(hash, "c"u8);
                    using var content = new FileStream(
                        Path.Combine(directory, entry.Relative),
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: 1,
                        FileOptions.SequentialScan);
                    var contentBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
                    try
                    {
                        int read;
                        while ((read = content.Read(contentBuffer)) > 0)
                            hash.AppendData(contentBuffer.AsSpan(0, read));
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(contentBuffer);
                    }
                    hash.AppendData(FingerprintSeparator);
                }
            }
            using var manifest = new FileStream(
                Path.Combine(directory, ModuleManifest.FileName),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.SequentialScan);
            var buffer = ArrayPool<byte>.Shared.Rent(4096);
            try
            {
                int read;
                while ((read = manifest.Read(buffer, 0, 4096)) > 0)
                    hash.AppendData(buffer.AsSpan(0, read));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            errors.Add(
                $"Module directory '{directory}' could not be fingerprinted: {exception.Message}");
            return null;
        }
    }

    private static void CollectFingerprintEntries(
        string root,
        string directory,
        List<FingerprintEntry> entries)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var relative = Path.GetRelativePath(root, entry);
            // One FileInfo drives the attribute, time, size and link-target reads instead of
            // separate File.GetAttributes / DirectoryInfo / FileInfo stat calls per entry.
            var info = new FileInfo(entry);
            var attributes = info.Attributes;
            if (info.LinkTarget is not null
                || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException(
                    $"module directory contains the symbolic link '{relative}'");
            }
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                entries.Add(new FingerprintEntry(
                    relative, true, 0, info.LastWriteTimeUtc.Ticks, null, 0));
                CollectFingerprintEntries(root, entry, entries);
                continue;
            }

            RegularFile.EnsureRegularNoFollow(entry);
            var mode = 0;
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    mode = (int)File.GetUnixFileMode(entry);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    mode = 0;
                }
            }
            entries.Add(new FingerprintEntry(
                relative, false, info.Length, info.LastWriteTimeUtc.Ticks, info.LinkTarget, mode));
        }
    }

    private static readonly byte[] FingerprintSeparator = [0];
    private static ReadOnlySpan<byte> FingerprintHeader => "rl-module-fingerprint-v2"u8;

    private static void AppendFingerprintMarker(IncrementalHash hash, ReadOnlySpan<byte> marker)
    {
        hash.AppendData(marker);
        hash.AppendData(FingerprintSeparator);
    }

    private static void AppendFingerprintNumber(IncrementalHash hash, long value)
    {
        Span<byte> buffer = stackalloc byte[20];
        if (!Utf8Formatter.TryFormat(value, buffer, out var written))
        {
            written = Encoding.UTF8.GetBytes(
                value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                buffer);
        }
        hash.AppendData(buffer[..written]);
        hash.AppendData(FingerprintSeparator);
    }

    private static void AppendFingerprint(IncrementalHash hash, string value)
    {
        if (value.Length > 0)
        {
            var maxBytes = Encoding.UTF8.GetMaxByteCount(value.Length);
            if (maxBytes <= 256)
            {
                Span<byte> buffer = stackalloc byte[maxBytes];
                var written = Encoding.UTF8.GetBytes(value.AsSpan(), buffer);
                hash.AppendData(buffer[..written]);
            }
            else
            {
                var buffer = ArrayPool<byte>.Shared.Rent(maxBytes);
                try
                {
                    var written = Encoding.UTF8.GetBytes(value.AsSpan(), buffer);
                    hash.AppendData(buffer.AsSpan(0, written));
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
        hash.AppendData(FingerprintSeparator);
    }

    private static void RestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A pre-created directory with wider mode is still private to the profile; admission
            // must not fail because a filesystem refuses the chmod.
        }
    }

    private readonly record struct FingerprintEntry(
        string Relative,
        bool IsDirectory,
        long Length,
        long ModifiedTicks,
        string? LinkTarget,
        int Mode);

    private static void CopySnapshot(string source, string destination) =>
        CopySnapshot(
            source,
            destination,
            objectsDirectory: null,
            referencedObjects: null,
            sourceRoot: source,
            entryAssembly: null,
            hardlinkAll: false);

    private static void CopySnapshot(
        string source,
        string destination,
        string? objectsDirectory,
        HashSet<string>? referencedObjects,
        string sourceRoot,
        string? entryAssembly,
        bool hardlinkAll)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var relative = Path.GetRelativePath(source, entry);
            var target = Path.Combine(destination, relative);
            var attributes = File.GetAttributes(entry);
            if (new FileInfo(entry).LinkTarget is not null
                || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException(
                    $"module directory contains the symbolic link '{relative}'");
            }
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                CopySnapshot(
                    entry,
                    target,
                    objectsDirectory,
                    referencedObjects,
                    sourceRoot,
                    entryAssembly,
                    hardlinkAll);
                continue;
            }

            RegularFile.EnsureRegularNoFollow(entry);
            if (objectsDirectory is null || referencedObjects is null)
            {
                // The snapshot is an ephemeral admission copy, deleted when the process exits; its
                // durability is irrelevant. File.Copy uses the runtime's native copy path (and can use
                // copy_file_range), avoiding a user-space buffer plus a per-file fsync. That fsync was
                // the dominant startup cost for modules carrying native assets.
                File.Copy(entry, target, overwrite: false);
                continue;
            }
            var rootRelative = Path.GetRelativePath(sourceRoot, entry).Replace('\\', '/');
            var entryRelative = entryAssembly?.Replace('\\', '/');
            var allowHardlink = hardlinkAll
                && (entryRelative is null
                    || !string.Equals(
                        rootRelative,
                        entryRelative,
                        StringComparison.OrdinalIgnoreCase));
            CopySnapshotThroughObjectStore(
                entry,
                target,
                objectsDirectory,
                referencedObjects,
                allowHardlink);
        }
    }

    /// <summary>Resolves a manifest assembly inside its own module directory. A manifest is a
    /// trusted startup input, but a path that escapes its directory is a packaging mistake worth
    /// refusing before any code loads.</summary>
    private static string? ModuleAssemblyPath(ModuleManifest manifest, List<string> errors)
    {
        var directory = Path.GetFullPath(manifest.Directory);
        var path = Path.GetFullPath(Path.Combine(directory, manifest.Assembly));
        var prefix = directory.EndsWith(Path.DirectorySeparatorChar)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            errors.Add(
                $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its module directory.");
            return null;
        }
        return path;
    }

    /// <summary>The first required dependency the admission loop has not loaded and the caller
    /// did not declare available outside the module set. Optional requirements never skip.</summary>
    internal static ModuleRequirement? MissingAdmissionDependency(
        ModuleManifest manifest,
        IReadOnlySet<string> loadedModuleIds,
        IReadOnlySet<string>? availableModuleIds) =>
        manifest.Requirements().FirstOrDefault(requirement =>
            !requirement.Optional
            && !loadedModuleIds.Contains(requirement.Id)
            && availableModuleIds?.Contains(requirement.Id) != true);

    /// <summary>Finds later modules whose copy of the same assembly is not interchangeable with an
    /// earlier module's copy. The module load context resolves a shared name to the first assembly,
    /// so two different versions of a module-owned family library would be silently invisible; the
    /// caller rejects the later module. A module-owned library is identified by its assembly
    /// version, not by raw bytes: the same version built in two checkouts can differ in PE build
    /// metadata while its IL is identical. Third-party dependencies still compare bytes.</summary>
    internal static HashSet<string> ConflictingAssemblyModules(
        IReadOnlyList<(string ModuleId, string Directory)> modules,
        List<string> errors,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? cachedIdentities = null,
        Action<string, IReadOnlyDictionary<string, string>>? storeIdentities = null)
    {
        var owners = new Dictionary<string, (string ModuleId, string Identity)>(StringComparer.Ordinal);
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            IReadOnlyDictionary<string, string>? cachedForModule = null;
            cachedIdentities?.TryGetValue(module.Directory, out cachedForModule);
            var identities = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(
                         module.Directory, "*.dll", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                var simpleName = Path.GetFileNameWithoutExtension(name);
                if (ModuleAssemblySharing.ShouldShare(simpleName)
                    || simpleName.StartsWith("System.", StringComparison.Ordinal)
                    || simpleName.StartsWith("Microsoft.", StringComparison.Ordinal)
                    || simpleName.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(module.Directory, file);
                var owned = ModuleAssemblySharing.IsModuleOwned(simpleName);
                string identity;
                if (cachedForModule is not null
                    && cachedForModule.TryGetValue(relative, out var cached))
                {
                    identity = cached;
                }
                else
                {
                    try
                    {
                        identity = owned
                            ? OwnedAssemblyIdentity(file)
                            : ModuleTrustVerifier.ComputeSha256(file);
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException
                        or BadImageFormatException)
                    {
                        errors.Add(
                            $"Module '{module.ModuleId}' assembly '{name}' could not be read: "
                            + exception.Message);
                        rejected.Add(module.ModuleId);
                        break;
                    }
                }
                identities[relative] = identity;

                if (!owners.TryGetValue(name, out var owner))
                {
                    owners[name] = (module.ModuleId, identity);
                    continue;
                }

                if (string.Equals(owner.ModuleId, module.ModuleId, StringComparison.Ordinal)
                    || string.Equals(owner.Identity, identity, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                errors.Add(owned
                    ? $"Modules '{owner.ModuleId}' and '{module.ModuleId}' carry different versions "
                        + $"of assembly '{name}'; the load context would expose only the first copy."
                    : $"Modules '{owner.ModuleId}' and '{module.ModuleId}' carry different bytes "
                        + $"for assembly '{name}'; the load context would expose only the first copy.");
                rejected.Add(module.ModuleId);
                break;
            }

            // The sidecar is only a derived cache. Rewrite it when it was absent/corrupt or the
            // complete current identity map differs; an unchanged warm snapshot must not pay an
            // atomic file write (and fsync) on every command.
            if (storeIdentities is not null
                && !rejected.Contains(module.ModuleId)
                && (cachedForModule is null
                    || !IdentityMapsEqual(cachedForModule, identities)))
            {
                storeIdentities(module.Directory, identities);
            }
        }

        return rejected;
    }

    private static bool IdentityMapsEqual(
        IReadOnlyDictionary<string, string> cached,
        IReadOnlyDictionary<string, string> current)
    {
        if (cached.Count != current.Count)
            return false;
        foreach (var (key, value) in current)
        {
            if (!cached.TryGetValue(key, out var cachedValue)
                || !string.Equals(cachedValue, value, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> LoadIdentityCache(
        List<(ModuleManifest Manifest, string Path, ModuleTrustCheck Trust, ModuleAbiCheck Abi, bool Persistent)> admitted)
    {
        var cache = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var admission in admitted)
        {
            if (!admission.Persistent)
                continue;
            var directory = Path.GetDirectoryName(admission.Path)!;
            try
            {
                var stored = AtomicFile.ReadJson<ModuleIdentityCache>(directory + ".identities.json");
                if (stored is { Version: 1, Identities: not null })
                    cache[directory] = stored.Identities;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or System.Text.Json.JsonException)
            {
                // A missing or stale sidecar just means this run recomputes the identities.
            }
        }
        return cache;
    }

    private static void StoreIdentityCache(
        List<(ModuleManifest Manifest, string Path, ModuleTrustCheck Trust, ModuleAbiCheck Abi, bool Persistent)> admitted,
        string directory,
        IReadOnlyDictionary<string, string> identities)
    {
        if (!admitted.Any(admission => admission.Persistent
                && string.Equals(
                    Path.GetDirectoryName(admission.Path),
                    directory,
                    StringComparison.Ordinal)))
        {
            return;
        }
        try
        {
            AtomicFile.WriteJson(directory + ".identities.json", new ModuleIdentityCache(1, identities));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Identities are a derived cache; a read-only cache root must not fail admission.
        }
    }

    private sealed record ModuleIdentityCache(
        int Version,
        IReadOnlyDictionary<string, string> Identities);

    /// <summary>The interchangeability key for a module-owned library: its simple name and version.
    /// Build metadata that does not change the assembly identity is deliberately ignored.</summary>
    private static string OwnedAssemblyIdentity(string path)
    {
        var name = AssemblyName.GetAssemblyName(path);
        return (name.Name ?? Path.GetFileNameWithoutExtension(path))
            + " " + (name.Version?.ToString() ?? "0.0.0.0");
    }

    /// <summary>Topologically sorts modules by their <c>after</c> declarations, preserving manifest
    /// order among independent modules. A module whose declared dependency is neither installed nor
    /// provided by the caller is reported and skipped, never loaded; dependents of a skipped module
    /// are skipped for the same reason.</summary>
    internal static List<ModuleManifest> Order(
        IReadOnlyList<ModuleManifest> manifests,
        List<string> errors,
        IReadOnlySet<string>? availableModuleIds = null)
    {
        var byId = manifests.ToDictionary(manifest => manifest.Id, StringComparer.Ordinal);
        var ordered = new List<ModuleManifest>(manifests.Count);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var skipped = new HashSet<string>(StringComparer.Ordinal);
        var cycleNodes = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(ModuleManifest manifest)
        {
            if (visited.Contains(manifest.Id))
                return true;
            if (skipped.Contains(manifest.Id))
                return false;
            if (!visiting.Add(manifest.Id))
            {
                errors.Add($"Module dependency cycle reaches '{manifest.Id}'.");
                cycleNodes.UnionWith(visiting);
                return false;
            }

            var loadable = true;
            foreach (var requirement in manifest.Requirements())
            {
                var dependency = requirement.Id;
                if (string.IsNullOrWhiteSpace(dependency))
                {
                    errors.Add($"Module '{manifest.Id}' has an empty required dependency.");
                    loadable = false;
                    break;
                }

                if (!byId.TryGetValue(dependency, out var before))
                {
                    if (requirement.Optional || availableModuleIds?.Contains(dependency) == true)
                        continue;
                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}', which is not installed.");
                    loadable = false;
                    break;
                }

                if (!Visit(before))
                {
                    if (requirement.Optional)
                    {
                        if (cycleNodes.Contains(manifest.Id))
                        {
                            loadable = false;
                            break;
                        }
                        continue;
                    }

                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}', which could not be loaded.");
                    loadable = false;
                    break;
                }

                if (requirement.Range is { } rangeText
                    && rangeText != "*"
                    && !RangeContains(rangeText, before.Version, out var rangeError))
                {
                    if (requirement.Optional)
                        continue;
                    errors.Add(
                        $"Module '{manifest.Id}' requires '{dependency}' matching '{rangeText}', but "
                        + rangeError);
                    loadable = false;
                    break;
                }
            }

            visiting.Remove(manifest.Id);
            if (!loadable)
            {
                skipped.Add(manifest.Id);
                return false;
            }

            visited.Add(manifest.Id);
            ordered.Add(manifest);
            return true;
        }

        foreach (var manifest in manifests)
            Visit(manifest);

        return ordered;
    }

    private static bool RangeContains(
        string rangeText, string versionText, out string error)
    {
        if (!ModuleVersionRange.TryParse(rangeText, out var range, out var rangeError))
        {
            error = $"its range is invalid: {rangeError}";
            return false;
        }

        if (!ModuleVersion.TryParse(versionText, out var version, out var versionError))
        {
            error = $"installed version '{versionText}' is not a semantic version: {versionError}";
            return false;
        }

        if (range!.Contains(version))
        {
            error = string.Empty;
            return true;
        }

        error = $"installed version '{versionText}' is outside that range.";
        return false;
    }


    /// <summary>Returns the declared modules for a command root plus their manifest dependency
    /// closure, or null when the root is not declared and the full composition must run.</summary>
    internal static IReadOnlySet<string>? ActiveModuleIds(
        IReadOnlyList<ModuleManifest> manifests,
        string? activeCommandRoot)
    {
        if (string.IsNullOrWhiteSpace(activeCommandRoot))
            return null;

        var roots = manifests
            .Where(manifest => DeclaresCommandRoot(manifest, activeCommandRoot))
            .Select(manifest => manifest.Id)
            .ToArray();
        if (roots.Length == 0)
            return null;

        var byId = manifests
            .GroupBy(manifest => manifest.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var active = new HashSet<string>(roots, StringComparer.Ordinal);
        var pending = new Queue<string>(roots);
        while (pending.Count > 0)
        {
            if (!byId.TryGetValue(pending.Dequeue(), out var manifest))
                continue;
            foreach (var requirement in manifest.Requirements())
            {
                if (byId.ContainsKey(requirement.Id))
                {
                    if (active.Add(requirement.Id))
                        pending.Enqueue(requirement.Id);
                }
                else if (!requirement.Optional)
                {
                    // A missing required dependency is a real composition error; run the full
                    // loader so it is reported instead of hiding it behind the command filter.
                    return null;
                }
            }
        }
        return active;
    }

    private const string LibraryCommandRoot = "library";
    private const string LibraryCatalogCapability = "library:catalog";
    private const string LibraryOrganizeCapability = "library:organize";

    /// <summary>The catalog organizer role is admission-derived: the manifest must declare both
    /// library organizer capabilities and the library command root, and the module must register
    /// the matching runtime command group. The caller additionally requires this to be the only
    /// admitted organizer candidate in the generation.</summary>
    private static bool IsLibraryOrganizerCandidate(
        ModuleManifest manifest,
        IReadOnlyList<ModuleCommandGroup> commandGroups)
    {
        var capabilities = manifest.Capabilities;
        if (capabilities is null
            || !capabilities.Contains(LibraryCatalogCapability, StringComparer.Ordinal)
            || !capabilities.Contains(LibraryOrganizeCapability, StringComparer.Ordinal))
        {
            return false;
        }
        if (manifest.Contributes?.CommandRoots?.Contains(
                LibraryCommandRoot, StringComparer.Ordinal) != true)
        {
            return false;
        }
        return commandGroups.Any(group =>
            string.Equals(group.Name, LibraryCommandRoot, StringComparison.Ordinal));
    }

    private static bool DeclaresCommandRoot(ModuleManifest manifest, string root)
    {
        if (manifest.IsGame
            && manifest.Contributes?.Games is { } games
            && games.Any(game => game.Roots?.Contains(root, StringComparer.Ordinal) == true))
        {
            return true;
        }
        return manifest.Contributes?.CommandRoots?.Contains(root, StringComparer.Ordinal) == true;
    }

    private sealed class ModuleBuilder(ModuleServices services) : IModuleConfiguration
    {
        public ModuleServices Services { get; } = services;

        public List<(PluginId Id, IPlugin Plugin)> Plugins { get; } = [];

        public List<IDoctorProbe> DoctorProbes { get; } = [];

        public List<IGameStatus> Games { get; } = [];

        public Dictionary<IGameStatus, PluginId> GameOwners { get; } =
            new(ReferenceEqualityComparer.Instance);

        public List<(PluginId Plugin, IPluginAttachment Attachment)> Attachments { get; } = [];

        public List<IAccountProvider> AccountProviders { get; } = [];

        public List<IShareGame> ShareGames { get; } = [];

        public List<IContentSortProvider> ContentSortProviders { get; } = [];

        public List<ILaunchExtension> LaunchExtensions { get; } = [];

        public List<IStoreIntegration> StoreIntegrations { get; } = [];

        public Dictionary<string, Func<DaemonRequest, CancellationToken, Task<SubmitResolution>>>
            DaemonHandlers { get; } = new(StringComparer.Ordinal);

        public void AddPlugin(PluginId id, IPlugin plugin)
        {
            ArgumentNullException.ThrowIfNull(plugin);
            ArgumentException.ThrowIfNullOrWhiteSpace(id.Value);
            Plugins.Add((id, plugin));
        }

        public void AddDoctorProbe(IDoctorProbe probe)
        {
            ArgumentNullException.ThrowIfNull(probe);
            ArgumentException.ThrowIfNullOrWhiteSpace(probe.Id);
            DoctorProbes.Add(probe);
        }

        public void AddGame(IGameStatus game)
        {
            ArgumentNullException.ThrowIfNull(game);
            ArgumentException.ThrowIfNullOrWhiteSpace(game.Id);
            Games.Add(game);
        }

        public void AddGame(IGameStatus game, PluginId owner)
        {
            ArgumentNullException.ThrowIfNull(game);
            ArgumentException.ThrowIfNullOrWhiteSpace(owner.Value);
            AddGame(game);
            GameOwners[game] = owner;
        }

        public void Attach(PluginId plugin, IPluginAttachment attachment)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            ArgumentException.ThrowIfNullOrWhiteSpace(plugin.Value);
            Attachments.Add((plugin, attachment));
        }

        public void AddAccountProvider(IAccountProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.Id);
            AccountProviders.Add(provider);
        }

        public void AddShareGame(IShareGame game)
        {
            ArgumentNullException.ThrowIfNull(game);
            ArgumentException.ThrowIfNullOrWhiteSpace(game.GameId);
            ShareGames.Add(game);
        }

        public void AddContentSortProvider(IContentSortProvider provider)
        {
            ArgumentNullException.ThrowIfNull(provider);
            ArgumentException.ThrowIfNullOrWhiteSpace(provider.GameId);
            ContentSortProviders.Add(provider);
        }

        public void AddLaunchExtension(ILaunchExtension extension)
        {
            ArgumentNullException.ThrowIfNull(extension);
            ArgumentException.ThrowIfNullOrWhiteSpace(extension.Id);
            LaunchExtensions.Add(extension);
        }

        public void AddStoreIntegration(IStoreIntegration integration)
        {
            ArgumentNullException.ThrowIfNull(integration);
            ArgumentException.ThrowIfNullOrWhiteSpace(integration.Kind);
            StoreIntegrations.Add(integration);
        }

        public void AddDaemonHandler(
            string kind,
            Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
            ArgumentNullException.ThrowIfNull(handler);
            if (!DaemonHandlers.TryAdd(kind, handler))
                throw new InvalidOperationException(
                    $"Daemon operation kind '{kind}' is already claimed in this module.");
        }
    }

    /// <summary>One collectible load context for every module in one generation: modules share
    /// their own dependencies (for example an account bridge used by two games) while platform
    /// assemblies stay the host's single copy. Unloading the generation therefore drops every
    /// module assembly together, including the shared private dependencies.</summary>
    private sealed class ModuleLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver[] _resolvers;
        private readonly string[] _probeDirectories;
        private readonly Dictionary<string, Assembly> _loadedModules = new(StringComparer.Ordinal);

        public ModuleLoadContext(IReadOnlyList<string> modulePaths)
            : base($"rl.modules.{Guid.NewGuid():n}", isCollectible: true)
        {
            _resolvers = modulePaths
                .Where(path => File.Exists(path))
                .Select(path => new AssemblyDependencyResolver(Path.GetFullPath(path)))
                .ToArray();
            _probeDirectories = modulePaths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.GetDirectoryName(Path.GetFullPath(path)))
                .Where(directory => !string.IsNullOrWhiteSpace(directory))
                .Distinct(StringComparer.Ordinal)
                .ToArray()!;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (name is null)
                return null;

            if (ModuleAssemblySharing.ShouldShare(name)
                || name.StartsWith("System.", StringComparison.Ordinal)
                || name.StartsWith("Microsoft.", StringComparison.Ordinal)
                || name.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal))
            {
                // Defer to the default context: this is what preserves type identity between the
                // host's interfaces and a module's implementations.
                return null;
            }

            // Two module folders may both carry the same game library. Sharing the first loaded
            // copy is what keeps one runtime type identity; loading the second path would put two
            // assemblies with the same name into this context.
            if (_loadedModules.TryGetValue(name, out var loaded))
                return loaded;

            foreach (var resolver in _resolvers)
            {
                var path = resolver.ResolveAssemblyToPath(assemblyName);
                if (path is not null && File.Exists(path))
                {
                    var assembly = LoadFromAssemblyPath(path);
                    _loadedModules[name] = assembly;
                    return assembly;
                }
            }

            foreach (var directory in _probeDirectories)
            {
                var candidate = Path.Combine(directory, name + ".dll");
                if (!File.Exists(candidate))
                    continue;
                var assembly = LoadFromAssemblyPath(candidate);
                _loadedModules[name] = assembly;
                return assembly;
            }

            return null;
        }
    }
}

/// <summary>The one decision about which module-carried assemblies stay single. A platform
/// assembly the host also loads must be shared, or its interfaces exist as two runtime types and
/// registration silently stops matching; a module-owned assembly must stay private, or two games
/// would fight over one copy. The shared list stays explicit on purpose: an unknown <c>Re.*</c>
/// assembly is warned about, never guessed into or out of the platform. A host compile reference
/// alone does not make an assembly shared: the deciding question is whether its types cross a
/// host-facing contract. <c>ModuleContractBoundaryTests</c> enforces that rule.</summary>
internal static class ModuleAssemblySharing
{
    /// <summary>Platform assemblies whose types may cross the host/module boundary. The host ships
    /// one copy, and every module defers to it so interface and DTO identity stay exact.</summary>
    private static readonly HashSet<string> SharedAssemblies = new(StringComparer.Ordinal)
    {
        "Re.Abi",
        "Re.Accounts",
        "Re.Application",
        "Re.Cli",
        "Re.Cli.UiKit",
        "Re.Contracts.Commands",
        "Re.Contracts.Games",
        "Re.Host",
        "Re.Kernel",
        "Re.Kernel.Contracts",
        "Re.Module.Contracts",
        "Re.Module.Sdk",
        "Re.Modules",
        "Re.Platform.Local",
        "Re.Product",
        "Re.Vocab.Core",
        "SkiaSharp",
        "Respect.CommandLine",
        "Respect.CommandLine.Abstractions",
        "Respect.CommandLine.Completion",
        "Respect.CommandLine.Process",
        "Spectre.Console",
        "Spectre.Console.Ansi",
    };

    /// <summary>The <c>Re.Module.*</c> names that are host platform rather than a module's own
    /// assembly: contracts and the SDK shim. Every other <c>Re.Module.&lt;Game&gt;</c> belongs to
    /// the module directory that carries it.</summary>
    private static readonly HashSet<string> SharedModuleAssemblies = new(StringComparer.Ordinal)
    {
        "Re.Module.Contracts",
        "Re.Module.Sdk",
    };

    /// <summary>Official implementation libraries whose types do not cross a host-facing contract.
    /// The host may compile-reference one for its own use, but the module generation loads its own
    /// copy and shares one instance across modules. Moving one of these types into a contract is a
    /// deliberate promotion to <see cref="SharedAssemblies"/>, never an accidental reference.</summary>
    private static readonly HashSet<string> ModuleOwnedAssemblies = new(StringComparer.Ordinal)
    {
        "Re.Accounts.ElyBy",
        "Re.Accounts.Microsoft",
        "Re.GameFamilies.Content",
        "Re.GameFamilies.Loaders",
        "Re.GameFamilies.Recipes",
        "Re.GameFamilies.Thunderstore",
        "Re.GameKit",
        "Re.Sharing",
        "Re.Steam",
    };

    /// <summary>True when the host and every module must resolve <paramref name="name"/> to the
    /// same loaded copy. Module-owned families win even if a name were mistakenly listed.</summary>
    public static bool ShouldShare(string name) =>
        SharedAssemblies.Contains(name) && !IsModuleOwned(name);

    /// <summary>True for a <c>Re.*</c> assembly, whether platform or module-owned.</summary>
    public static bool IsPlatformAssembly(string name) =>
        name.StartsWith("Re.", StringComparison.Ordinal);

    /// <summary>True for an assembly a module owns: an ecosystem/game library
    /// (<c>Re.Eco.*</c>, <c>Re.Sample.*</c>) or the module's own <c>Re.Module.&lt;Game&gt;</c>
    /// assembly. The SDK and contracts are platform, not module-owned.</summary>
    public static bool IsModuleOwned(string name)
    {
        if (SharedModuleAssemblies.Contains(name))
            return false;
        if (ModuleOwnedAssemblies.Contains(name))
            return true;
        if (name.StartsWith("Re.Eco.", StringComparison.Ordinal)
            || name.StartsWith("Re.Sample.", StringComparison.Ordinal))
        {
            return true;
        }
        return name.StartsWith("Re.Module.", StringComparison.Ordinal);
    }

    /// <summary>True for a <c>Re.*</c> assembly that is neither shared nor module-owned. The
    /// loader reports it and keeps the module-local copy rather than guessing.</summary>
    public static bool IsUnclassified(string name) =>
        IsPlatformAssembly(name) && !SharedAssemblies.Contains(name) && !IsModuleOwned(name);
}
