using System.Collections.Frozen;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Operations;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Module.Sdk;

/// <summary>The module contract version. This is the fifth module contract; a module built
/// against another version is refused before any of its types are constructed. The SDK is a
/// compile and registration boundary, not a sandbox: modules are trusted startup code.</summary>
public static class ModuleContract
{
    /// <summary>The only contract version this host understands. Version 5 is the Stage 3
    /// cutover: manifest schema 5, exact package format 2, signature version 6, no legacy
    /// isolated execution path and no pre-cut schema or package acceptance. A module built
    /// against an older or newer contract is refused before its types are constructed.</summary>
    public const int Version = 5;
}

/// <summary>What a module contributes to the launcher. A <see cref="Game"/> module must give the
/// overview something to show — one <see cref="IGameStatus"/> — so it cannot load as a set of
/// commands that no surface lists; an <see cref="Extension"/> module (accounts,
/// tools) may add commands without a game page.</summary>
public enum ModuleKind
{
    /// <summary>A non-game extension: account providers, tools, shared services.</summary>
    Extension,

    /// <summary>A playable ecosystem; the manifest declares <c>"kind": "game"</c>.</summary>
    Game,
}

/// <summary>The manifest tokens for <see cref="ModuleKind"/>. A missing kind reads as an
/// extension so schema-1 manifests keep loading.</summary>
public static class ModuleKinds
{
    /// <summary>The manifest token for a playable ecosystem.</summary>
    public const string Game = "game";

    /// <summary>The manifest token for a non-game extension.</summary>
    public const string Extension = "extension";

    /// <summary>True when <paramref name="kind"/> is null, empty or a known token.</summary>
    public static bool IsKnown(string? kind) =>
        string.IsNullOrWhiteSpace(kind)
        || kind.Equals(Game, StringComparison.OrdinalIgnoreCase)
        || kind.Equals(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Maps a manifest token to the SDK kind; unknown tokens are the caller's error to
    /// report before this is reached.</summary>
    public static ModuleKind Parse(string? kind) =>
        string.Equals(kind, Game, StringComparison.OrdinalIgnoreCase)
            ? ModuleKind.Game
            : ModuleKind.Extension;
}

/// <summary>One game a module declares in its manifest. The declaration is catalog metadata: it
/// lets a registry, `rl module show` and the desktop name a game before any assembly is loaded.
/// The loader still compares the ids with the games the module actually registers. <see cref="Roots"/>
/// names command roots this game owns; the first positional argument equal to one of them admits
/// only this game module and its manifest dependency closure for that invocation.</summary>
public sealed record ModuleGameContribution(
    string Id,
    string Name,
    IReadOnlyDictionary<string, string>? StoreIds = null,
    string? Executable = null,
    IReadOnlyList<string>? Roots = null,
    IReadOnlyList<string>? Tools = null);

/// <summary>The declarative section of a module manifest. It is additive and may be absent; a
/// module that declares games is checked against its runtime <c>AddGame</c> calls.
/// <see cref="CommandRoots"/> names the CLI command roots for which the loader must compose this
/// module; a command root may be declared by several modules that participate in the same surface
/// (for example the library aggregator). The root still has to be registered as a runtime
/// <c>ModuleCommandGroup</c> by at least one admitted module.</summary>
public sealed record ModuleContributions(
    IReadOnlyList<ModuleGameContribution>? Games = null,
    IReadOnlyList<string>? CommandRoots = null);

/// <summary>Stamped on a module assembly so the loader can reject an incompatible contract before
/// it enumerates or constructs any module type.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class LauncherModuleContractAttribute(int version) : Attribute
{
    /// <summary>The contract version the module was compiled against.</summary>
    public int Version { get; } = version;
}

/// <summary>A command group whose help text and ordering are owned by the module, not by the CLI
/// framework. A module declares a root such as <c>example-game</c>; the surface only renders it.</summary>
public sealed record ModuleCommandGroup(string Name, string Summary, int Rank = 0);

/// <summary>Host-owned options a module needs but cannot reach through a plugin activation context.
/// <see cref="Configuration"/> is the subset of deployment <c>RELIB_*</c>/<c>RL_*</c> settings the
/// module's manifest declares, so a module cannot read an unrelated ecosystem's configuration by
/// accident. The host still passes only launcher-owned prefixes; this is attenuation, not a
/// process sandbox.</summary>
public sealed record ModuleOptions(
    bool MachineReadable,
    IProgress<Application.OperationProgress>? Progress,
    IReadOnlyDictionary<string, string> Configuration)
{
    /// <summary>True when the machine surface has a prompt channel (for example a GUI daemon)
    /// rather than only redirected standard input.</summary>
    public bool PromptBridge { get; init; }

    /// <summary>True in the long-lived daemon process, so a module with periodic work can run it
    /// there instead of starting a timer in every one-shot command. False in a normal CLI run and
    /// in tests.</summary>
    public bool IsDaemon { get; init; }

    /// <summary>The neutral progress sink for module work. It supplements
    /// <see cref="Progress"/>: a module that does not have a kernel operation id reports here, and
    /// the host maps the snapshot onto its operation view.</summary>
    public IProgress<Application.GameProgress>? GameProgress { get; init; }

    /// <summary>Reports one game-neutral progress snapshot when a sink is attached.</summary>
    public void Report(Application.GameProgress progress) => GameProgress?.Report(progress);

    /// <summary>The setting names the module's manifest declared. A declared name that is absent
    /// at runtime reads as null; an undeclared name is a module bug and <see cref="Setting"/>
    /// reports it instead of returning a silent null. Empty until <see cref="WithSettings"/> runs.</summary>
    public IReadOnlySet<string> DeclaredSettings { get; init; } = FrozenSet<string>.Empty;

    /// <summary>Returns a view that exposes only the named settings and records them as the
    /// declared set. A null or empty list declares nothing: the filtered configuration is empty
    /// and every read is refused rather than silently returning null.</summary>
    public ModuleOptions WithSettings(IEnumerable<string>? settings)
    {
        var allowed = new HashSet<string>(settings ?? [], StringComparer.Ordinal);
        var filtered = Configuration
            .Where(pair => allowed.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return this with
        {
            Configuration = filtered,
            DeclaredSettings = allowed,
        };
    }

    /// <summary>Reads one deployment setting, or null when it is declared but absent or blank.
    /// Throws <see cref="InvalidOperationException"/> when settings were scoped and
    /// <paramref name="name"/> is not one of them, so a module cannot silently depend on a
    /// configuration key its manifest never declared.</summary>
    public string? Setting(string name)
    {
        if (!DeclaredSettings.Contains(name))
        {
            throw new InvalidOperationException(
                $"Setting '{name}' is not declared by this module's manifest; declared settings: "
                + (DeclaredSettings.Count == 0
                    ? "(none)"
                    : string.Join(", ", DeclaredSettings.Order(StringComparer.Ordinal)))
                + ".");
        }

        return Configuration.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
    }
}

/// <summary>A trusted startup module. Modules are discovered before the plugin host is built; a
/// module owns its commands, ecosystem plugins and product services. They are product extensions,
/// not sandboxed third-party plugins.</summary>
public interface ILauncherModule
{
    /// <summary>Stable module identity, used in diagnostics and dependency ordering.</summary>
    string Id { get; }

    /// <summary>Root groups this module contributes to help and routing order.</summary>
    IReadOnlyList<ModuleCommandGroup> Groups { get; }

    /// <summary>Adds plugins and platform extension handlers to the host composition.</summary>
    void Configure(IModuleConfiguration builder);
}

/// <summary>The host-side seam a module uses to register its product code. Trust is assigned by the
/// loader, never claimed by the module.</summary>
public interface IModuleConfiguration
{
    /// <summary>Services shared by the core and every loaded module.</summary>
    ModuleServices Services { get; }

    /// <summary>Contributes the one game status a game module owns: setup steps, install evidence
    /// and instances in a single read. The platform aggregates these without naming a game; a game
    /// with no instance model returns an empty list and declares capabilities accordingly.</summary>
    void AddGame(IGameStatus game);

    /// <summary>Contributes one game status and names the plugin whose activation owns it. The
    /// card is hidden while that plugin is disabled and returns on re-enable. A host that predates
    /// attachment keeps the contribution for the whole module generation.</summary>
    void AddGame(IGameStatus game, PluginId owner)
    {
        _ = owner;
        AddGame(game);
    }

    /// <summary>Attaches a module-registered lifecycle handle to a plugin's activation. The host
    /// suspends it on deactivation or failed activation and resumes it on the next success. The
    /// module still owns disposal when the generation unloads.</summary>
    void Attach(PluginId plugin, IPluginAttachment attachment)
    {
        _ = plugin;
        _ = attachment;
    }

    /// <summary>Registers one account provider. The loader seeds the account provider registry
    /// before modules register and applies accepted contributions after the whole load succeeds; a
    /// provider manifest declares
    /// <c>after: ["accounts"]</c>. A duplicate provider id is a load error.</summary>
    void AddAccountProvider(IAccountProvider provider);

    /// <summary>Registers one shared-profile adapter for a game. The loader seeds the
    /// <see cref="ShareGameRegistry"/> and applies accepted contributions after the whole load
    /// succeeds. A duplicate game id is a load error. The contribution is independent of whether
    /// the sharing module is installed: without it, the adapter is registered but no share command
    /// exists.</summary>
    void AddShareGame(IShareGame game);

    /// <summary>Registers one neutral content-sort provider for a game. The loader seeds the
    /// <see cref="ContentSortProviderRegistry"/> and applies accepted contributions after the whole
    /// load succeeds. A duplicate game id is a load error. A game that declares
    /// <see cref="ContentEditView.Sort"/> must register one.</summary>
    void AddContentSortProvider(IContentSortProvider provider);

    /// <summary>Registers one generic launch extension. The loader stages the contribution with
    /// the rest of the module and the composition seeds a <see cref="LaunchExtensionRegistry"/>
    /// shared with <c>LaunchWorkflow</c>; extensions run in deterministic id order for every
    /// launch. A duplicate id is a load error. The host does not filter by game id.</summary>
    void AddLaunchExtension(ILaunchExtension extension)
    {
        _ = extension;
    }

    /// <summary>Registers one generic store integration. The loader stages the contribution with
    /// the rest of the module and the composition seeds a <see cref="StoreIntegrationRegistry"/>
    /// shared with generic consumers; a duplicate store kind is a load error.</summary>
    void AddStoreIntegration(IStoreIntegration integration)
    {
        _ = integration;
    }

    /// <summary>Registers one plugin under an explicit identity.</summary>
    void AddPlugin(PluginId id, IPlugin plugin);

    /// <summary>Adds one read-only health probe to the platform doctor.</summary>
    void AddDoctorProbe(IDoctorProbe probe);

    /// <summary>Claims one daemon operation kind and the closure that turns a submit into work.</summary>
    void AddDaemonHandler(
        string kind,
        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> handler);
}

/// <summary>A small typed service registry. The core seeds it before modules load; a module may
/// provide a service another module depends on.</summary>
public sealed class ModuleServices
{
    private readonly Dictionary<Type, object> _services = new();
    private bool _sealed;

    /// <summary>The loader-assigned origin for the module that owns this bag. The live bag is
    /// unowned; each per-module fork names its module.</summary>
    public ModuleOrigin? Origin { get; internal set; }

    /// <summary>Seeds the game-adapter, launch-extension, store-integration and surface
    /// registries every composition gets, even when none of those providers is installed. The
    /// optional modules register into them.</summary>
    public ModuleServices()
    {
        _services[typeof(NetplayGameRegistry)] = new NetplayGameRegistry();
        _services[typeof(LaunchExtensionRegistry)] = new LaunchExtensionRegistry();
        _services[typeof(StoreIntegrationRegistry)] = new StoreIntegrationRegistry();
        _services[typeof(IModuleSurfaceRegistry)] = new ModuleSurfaceRegistry();
    }

    /// <summary>Prevents modules from replacing services the host already seeded. New service
    /// keys remain available so one trusted module can provide a service to a later module. This is
    /// an attenuation of the shared bag, not an isolation boundary: in-process modules can still
    /// call <see cref="System.Environment"/> directly.</summary>
    internal void Seal() => _sealed = true;

    /// <summary>Whether the host-owned service keys are sealed.</summary>
    internal bool IsSealed => _sealed;

    /// <summary>Publishes a service under its declared type.</summary>
    public void Provide<T>(T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        Set(typeof(T), value);
    }

    /// <summary>Publishes a service under an explicit interface type.</summary>
    public void Provide(Type serviceType, object value)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(value);
        Set(serviceType, value);
    }

    /// <summary>Copies the host-owned bag for a staging validation. The clone can receive new keys
    /// from package code without leaking them into the live composition; the original host keys
    /// stay sealed and shared by reference.</summary>
    internal ModuleServices Fork()
    {
        var clone = new ModuleServices { _sealed = _sealed, Origin = Origin };
        foreach (var (type, value) in _services)
            clone._services[type] = value;
        return clone;
    }

    /// <summary>Merges the keys a module provided into the live bag after every admission check
    /// passed. A rejected module's staged services never reach the host.</summary>
    internal void AbsorbFrom(ModuleServices staged)
    {
        ArgumentNullException.ThrowIfNull(staged);
        foreach (var (type, value) in staged._services)
            _services[type] = value;
    }

    /// <summary>Host-only replacement used by the loader to hand a module its scoped options.
    /// Modules cannot call this; it exists so the options projection is not a public override
    /// route.</summary>
    internal void ReplaceForHost<T>(T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        _services[typeof(T)] = value;
    }

    /// <summary>Removes a host-owned key from a fork so a module that retained the bag cannot
    /// read the unfiltered instance after registration. The live bag keeps its own key.</summary>
    internal void RemoveForHost<T>() where T : class => _services.Remove(typeof(T));

    private void Set(Type serviceType, object value)
    {
        if (_sealed && _services.ContainsKey(serviceType))
        {
            throw new InvalidOperationException(
                $"Module service '{serviceType.FullName}' is host-sealed and cannot be replaced "
                + "by a module.");
        }

        _services[serviceType] = value;
    }

    /// <summary>Finds a service, or null when no module or the core provided it.</summary>
    public T? Find<T>() where T : class =>
        _services.TryGetValue(typeof(T), out var value) ? (T)value : null;

    /// <summary>Requires a service, naming the contract in the failure.</summary>
    public T Require<T>() where T : class =>
        Find<T>() ?? throw new InvalidOperationException(
            $"Module service '{typeof(T).FullName}' is not available in this composition.");
}
