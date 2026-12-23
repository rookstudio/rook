using Re.Accounts;
using Re.Application.Diagnostics;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Api;

/// <summary>Every dependency the typed application API composes over existing registries,
/// workflows and domain services. Missing optional capabilities fail closed with
/// <c>api.capability-unavailable</c> rather than inventing behaviour.</summary>
public sealed record ApplicationApiDependencies
{
    /// <summary>The live game status registry; always required.</summary>
    public required IGameStatusRegistry Games { get; set; }

    /// <summary>The host-owned module surface registry. Missing means no module supplies a
    /// surface: overview returns an empty surface list and surface edits fail closed with
    /// <c>api.capability-unavailable</c>.</summary>
    public IModuleSurfaceRegistry? Surfaces { get; set; }

    /// <summary>The canonical game target registry.</summary>
    public IGameTargetRegistry? Targets { get; set; }

    /// <summary>The platform checkpoint service.</summary>
    public IGameTargetCheckpoints? Checkpoints { get; set; }

    /// <summary>The play-time stats source.</summary>
    public IPlayStats? Stats { get; set; }

    /// <summary>The non-secret account directory.</summary>
    public IAccountDirectory? Accounts { get; set; }

    /// <summary>The account mutation service.</summary>
    public AccountService? AccountService { get; set; }

    /// <summary>The installed account provider registry.</summary>
    public AccountProviderRegistry? AccountProviders { get; set; }

    /// <summary>The account session broker; defaults to <see cref="AccountService"/>.</summary>
    public IAccountSessionBroker? AccountBroker { get; set; }

    /// <summary>The product settings service.</summary>
    public ISettingsService? Settings { get; set; }

    /// <summary>The launcher-local identity store.</summary>
    public ILocalIdentities? LocalIdentities { get; set; }

    /// <summary>The product doctor service.</summary>
    public IProductDoctor? Doctor { get; set; }

    /// <summary>Optional typed diagnostics service backing <c>IDiagnosticsApi</c>. Missing fails
    /// closed with <c>api.capability-unavailable</c>; the daemon generation and active CLI
    /// composition provide it with the generation's pack catalog and snapshot store.</summary>
    internal InstanceDiagnosticsService? Diagnostics { get; set; }

    /// <summary>The shared supervised launch workflow.</summary>
    public LaunchWorkflow? Launch { get; set; }

    /// <summary>Read-only installed module inventory, trust audit and signed registry offers.
    /// Missing fails closed with <c>api.capability-unavailable</c>.</summary>
    public IModuleCatalogSource? Modules { get; set; }

    /// <summary>Typed module installation over the host's signed registry authority, existing
    /// module management staging/commit path and generation reload. Missing fails closed with
    /// <c>api.capability-unavailable</c>.</summary>
    public IModuleMutationSource? ModuleMutations { get; set; }

    /// <summary>Planned per-module, per-profile unsandboxed grant and revocation source over the
    /// durable host-owned grant store and generation reload. Missing fails closed with
    /// <c>api.capability-unavailable</c>; desktop can consume this later.</summary>
    public IModuleUnsandboxedGrantSource? UnsandboxedGrants { get; set; }

    /// <summary>Host-owned bounded application-install trigger source backing
    /// <see cref="IModulesApi.QueryApplicationInstallTriggersAsync"/>. Missing fails closed with
    /// <c>api.capability-unavailable</c>; the host generation wires a lazy cached detector and the
    /// result is only a discovery suggestion, never consent or authority.</summary>
    public IApplicationTriggerSource? ApplicationTriggers { get; set; }

    /// <summary>The managed content-update workflow.</summary>
    public Re.Application.ContentUpdates.ContentUpdateWorkflow? ContentUpdates { get; set; }

    /// <summary>The content-pack lifecycle workflow.</summary>
    public Re.Application.ContentUpdates.ContentPackWorkflow? ContentPacks { get; set; }

    /// <summary>The initial catalog generation; required and never empty.</summary>
    public required string CatalogGeneration { get; set; }

    /// <summary>The initial digest of the catalog generation; required and never empty.</summary>
    public required string CatalogDigest { get; set; }

    /// <summary>The initial module trust mode token; required and validated fail-closed.</summary>
    public required string TrustMode { get; set; }

    /// <summary>The module contract version the runtime was composed against; required.</summary>
    public required string ModuleContractVersion { get; set; }

    /// <summary>The clock used for timestamps and observed-at fields.</summary>
    public TimeProvider? Time { get; set; }

    /// <summary>Host-side catalog reload contract for a trust-mode change. When wired (daemon
    /// generation), the new catalog identity is advertised only after the reload succeeds and the
    /// stored setting rolls back on failure. Null keeps the local in-process synthesis for the CLI
    /// one-shot runtime.</summary>
    public Func<CatalogReloadRequest, CancellationToken, Task<CatalogReloadResult>>? ReloadCatalog { get; set; }

    /// <summary>Optional durable mutation revision probe shared with external writers. A change
    /// publishes <c>state.external-write</c> resync before snapshots/streams are trusted.</summary>
    public Func<long>? ExternalStateRevision { get; set; }

    /// <summary>Optional bounded interval between idle external-revision probes for live state
    /// watchers. Defaults to one second when <see cref="ExternalStateRevision"/> is wired.</summary>
    public TimeSpan? ExternalStatePollInterval { get; set; }

    /// <summary>Optional logging seam for failures of <see cref="ExternalStateRevision"/>; a probe
    /// failure still emits a fail-closed resync rather than killing watchers.</summary>
    public Action<Exception>? ExternalStateProbeError { get; set; }

    /// <summary>When true (daemon/host generation runtime), a trust-mode change requires
    /// <see cref="ReloadCatalog"/> and fails/rolls back when it is unavailable instead of
    /// synthesizing an in-memory catalog generation. Local CLI one-shot runtimes leave this false
    /// until their own reload path exists.</summary>
    public bool RequireCatalogReload { get; set; }

    /// <summary>Host placement gate for module-owned contributions. Internal so the typed API
    /// contract stays free of host placement types while the daemon generation still gates every
    /// module-backed call before work runs in-process.</summary>
    internal IApplicationModuleDispatcher? ModuleDispatcher { get; set; }
}

/// <summary>Host-owned placement seam used by the typed application API. The host resolves a
/// contribution's module ownership fail-closed and either executes trusted in-process work or
/// refuses sandboxed/unknown modules with a typed error; the API never falls back unguarded.</summary>
internal interface IApplicationModuleDispatcher
{
    /// <summary>Fails closed unless the contribution is host-trusted or a trusted in-process
    /// module; sandboxed and unknown contributions are refused without running any code.</summary>
    void Authorize(object contribution, string operation);

    /// <summary>Resolves the admitted module id that owns a contribution after
    /// <see cref="Authorize"/> accepted it; null means host-trusted.</summary>
    string? ModuleIdOf(object contribution);

    Task<T> DispatchAsync<T>(
        object contribution,
        string operation,
        Func<CancellationToken, Task<T>> inProcess,
        CancellationToken ct = default);
}

/// <summary>Compensating rollback context for a trust-mode reload. It travels through an async-local
/// instead of the public request record so the host can restore the exact previous catalog identity
/// without changing the stable public reload contract.</summary>
internal sealed record CatalogReloadRollbackContext(
    string TrustMode,
    string PreviousTrustMode,
    string OriginalGeneration,
    string OriginalDigest,
    string OriginalTrustMode,
    string OriginalContractVersion);

internal static class CatalogReloadScope
{
    private static readonly AsyncLocal<CatalogReloadRollbackContext?> Current = new();

    internal static CatalogReloadRollbackContext? Rollback => Current.Value;

    internal static IDisposable Enter(CatalogReloadRollbackContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var prior = Current.Value;
        Current.Value = context;
        return new Restore(prior);
    }

    private sealed class Restore(CatalogReloadRollbackContext? prior) : IDisposable
    {
        public void Dispose() => Current.Value = prior;
    }
}

/// <summary>Request to reload the catalog generation for a trust-mode change.</summary>
public sealed record CatalogReloadRequest(string TrustMode, string PreviousTrustMode);

/// <summary>Result of a successful host catalog reload: the identity the daemon publishes only
/// after the new generation loaded completely.</summary>
public sealed record CatalogReloadResult(
    string CatalogGeneration,
    string CatalogDigest,
    string TrustMode,
    string ModuleContractVersion,
    IReadOnlyList<string>? ChangedModules = null);

/// <summary>The process-scoped application core shared by every host generation: one state hub
/// (catalog identity, epoch, revision), one effect planner lock and one operation coordinator over
/// one operation store. Generations create only API views over this core; no second coordinator or
/// ledger can coexist in one core.</summary>
public sealed class ApplicationCore
{
    private ApplicationCore(
        StateHub state,
        OperationCoordinator operations,
        EffectPlanner planner,
        SemaphoreSlim trustGate)
    {
        State = state;
        Operations = operations;
        Planner = planner;
        TrustGate = trustGate;
    }

    /// <summary>The shared state/revision/epoch hub.</summary>
    public StateHub State { get; }

    /// <summary>The one process-wide operation coordinator and ledger.</summary>
    public OperationCoordinator Operations { get; }

    /// <summary>The one cross-generation re-plan/consent lock.</summary>
    internal EffectPlanner Planner { get; }

    /// <summary>Serializes trust-mode setting writes, host reloads and catalog publication across
    /// every generation API sharing this core.</summary>
    internal SemaphoreSlim TrustGate { get; }

    /// <summary>Creates a process core without touching durable recovery.</summary>
    public static ApplicationCore Create(
        ApplicationApiDependencies initial,
        IOperationStore? store = null,
        string? daemonEpoch = null,
        int historyLimit = 256,
        int subscriberLimit = 128,
        int retention = 64)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ValidateIdentity(initial);
        var time = initial.Time ?? TimeProvider.System;
        var state = new StateHub(
            initial.CatalogGeneration,
            initial.CatalogDigest,
            initial.TrustMode,
            initial.ModuleContractVersion,
            time,
            historyLimit,
            subscriberLimit,
            daemonEpoch,
            initial.ExternalStateRevision,
            initial.ExternalStatePollInterval,
            initial.ExternalStateProbeError);
        var operations = new OperationCoordinator(
            state,
            store,
            time,
            historyLimit,
            subscriberLimit,
            retention);
        return new ApplicationCore(state, operations, new EffectPlanner(), new SemaphoreSlim(1, 1));
    }

    /// <summary>Creates a process core and loads the durable operation store: interrupted
    /// in-flight operations are sealed as <c>RecoveryRequired</c> and never replayed.</summary>
    public static async Task<ApplicationCore> CreateAsync(
        ApplicationApiDependencies initial,
        IOperationStore store,
        string? daemonEpoch = null,
        int historyLimit = 256,
        int subscriberLimit = 128,
        int retention = 64,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var core = Create(initial, store, daemonEpoch, historyLimit, subscriberLimit, retention);
        await core.Operations.RecoverAsync(ct).ConfigureAwait(false);
        return core;
    }

    /// <summary>Loads the durable operation store and seals interrupted in-flight operations as
    /// <c>RecoveryRequired</c> without replay. <see cref="CreateAsync"/> already runs this before
    /// returning; call it explicitly only for a core created with <see cref="Create"/>.</summary>
    public Task RecoverAsync(CancellationToken ct = default) => Operations.RecoverAsync(ct);

    /// <summary>Builds a generation-scoped API over the shared state hub, planner and coordinator.
    /// Catalog/trust identity always comes from <see cref="State"/>, never stale generation
    /// dependency copies.</summary>
    public ApplicationApi CreateApi(ApplicationApiDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        if (dependencies.Games is null)
            throw new ArgumentException("The game status registry is required.", nameof(dependencies));
        ValidateIdentity(dependencies);
        return new ApplicationApi(
            dependencies,
            State,
            Operations,
            Planner,
            TrustGate,
            dependencies.Time ?? TimeProvider.System);
    }

    internal static void ValidateIdentity(ApplicationApiDependencies dependencies)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            dependencies.CatalogGeneration, nameof(dependencies.CatalogGeneration));
        ArgumentException.ThrowIfNullOrWhiteSpace(
            dependencies.CatalogDigest, nameof(dependencies.CatalogDigest));
        ArgumentException.ThrowIfNullOrWhiteSpace(
            dependencies.TrustMode, nameof(dependencies.TrustMode));
        if (dependencies.TrustMode is not ("permissive" or "pinned"))
        {
            throw new ArgumentException(
                $"The trust mode '{dependencies.TrustMode}' is not a supported closed value.",
                nameof(dependencies));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(
            dependencies.ModuleContractVersion, nameof(dependencies.ModuleContractVersion));
    }
}

/// <summary>The single in-process runtime surface: one <see cref="ApplicationCore"/> plus the
/// <see cref="IApplicationApi"/> view over it. A daemon generation or CLI one-shot holds one of
/// these and a future daemon proxy implements the same interface over a typed wire.</summary>
public sealed class ApplicationRuntime
{
    private ApplicationRuntime(
        ApplicationCore core,
        ApplicationApiDependencies dependencies,
        ApplicationApi implementation)
    {
        Core = core;
        Dependencies = dependencies;
        Implementation = implementation;
        Api = implementation;
    }

    /// <summary>The process-scoped core shared by future generations.</summary>
    public ApplicationCore Core { get; }

    /// <summary>The composed state/revision/epoch hub.</summary>
    public StateHub State => Core.State;

    /// <summary>The composed operation coordinator.</summary>
    public OperationCoordinator Operations => Core.Operations;

    /// <summary>The concrete implementation (useful for in-process callers that also publish state).</summary>
    internal ApplicationApi Implementation { get; }

    /// <summary>The typed surface-neutral application API.</summary>
    public IApplicationApi Api { get; }

    /// <summary>The dependencies this runtime was created with. Current catalog/trust identity is
    /// read from <see cref="State"/> and may move ahead of these construction values.</summary>
    public ApplicationApiDependencies Dependencies { get; }

    /// <summary>Creates one runtime over the supplied services. Without an explicit store the
    /// runtime uses the process-scoped <see cref="InMemoryOperationStore"/> (CLI one-shot).</summary>
    public static ApplicationRuntime Create(
        ApplicationApiDependencies dependencies,
        IOperationStore? store = null,
        string? daemonEpoch = null) =>
        CreateFromCore(ApplicationCore.Create(dependencies, store, daemonEpoch), dependencies);

    /// <summary>Creates one durable runtime and recovers its store before serving any call.</summary>
    public static async Task<ApplicationRuntime> CreateAsync(
        ApplicationApiDependencies dependencies,
        IOperationStore store,
        string? daemonEpoch = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var core = await ApplicationCore
            .CreateAsync(dependencies, store, daemonEpoch, ct: ct)
            .ConfigureAwait(false);
        return CreateFromCore(core, dependencies);
    }

    /// <summary>Loads the durable operation store and seals interrupted work without replay;
    /// <see cref="CreateAsync"/> already does this at startup.</summary>
    public Task RecoverAsync(CancellationToken ct = default) => Core.RecoverAsync(ct);

    /// <summary>Creates a runtime view over an existing core, used by host generations.</summary>
    public static ApplicationRuntime FromCore(
        ApplicationCore core, ApplicationApiDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(core);
        return CreateFromCore(core, dependencies);
    }

    private static ApplicationRuntime CreateFromCore(
        ApplicationCore core, ApplicationApiDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        var implementation = core.CreateApi(dependencies);
        return new ApplicationRuntime(core, dependencies, implementation);
    }

    /// <summary>Publishes a catalog generation change so state watchers receive invalidation and a
    /// resync signal when their cursor is bound to the previous generation.</summary>
    public CatalogChangedEvent NotifyCatalogChanged(
        string catalogGeneration,
        string catalogDigest,
        string trustMode,
        string moduleContractVersion,
        IReadOnlyList<string>? changedModules = null) =>
        State.PublishCatalog(
            catalogGeneration,
            catalogDigest,
            trustMode,
            moduleContractVersion,
            changedModules);
}

/// <summary>Implements the typed application API over existing registries, workflows and services.</summary>
public sealed partial class ApplicationApi : IApplicationApi, ISurfaceApi
{
    private readonly ApplicationApiDependencies _deps;
    private readonly StateHub _state;
    private readonly OperationCoordinator _operations;
    private readonly EffectPlanner _planner;
    private readonly SemaphoreSlim _trustGate;
    private readonly TimeProvider _time;

    internal ApplicationApi(
        ApplicationApiDependencies dependencies,
        StateHub state,
        OperationCoordinator operations,
        EffectPlanner planner,
        SemaphoreSlim trustGate,
        TimeProvider time)
    {
        _deps = dependencies;
        _state = state;
        _operations = operations;
        _planner = planner;
        _trustGate = trustGate;
        _time = time;
    }

    internal ApplicationApiDependencies Dependencies => _deps;
    internal StateHub State => _state;
    internal OperationCoordinator Operations => _operations;
    internal EffectPlanner Planner => _planner;
    internal TimeProvider Time => _time;

    /// <inheritdoc />
    public IAsyncEnumerable<StateEvent> WatchStateAsync(
        StateCursor cursor,
        StateQuery? filter = null,
        CancellationToken ct = default) =>
        _state.WatchAsync(cursor, filter, ct);

    internal StateSnapshot Snapshot() => _state.Snapshot();

    /// <summary>Runs the host placement gate for every registered game that the call would touch.
    /// A null/blank game id means the call iterates all registered games. Refusals surface as typed
    /// <c>sandbox.unavailable</c>/<c>module.operation.unavailable</c> before any module code runs.</summary>
    internal async Task EnsureModulePlacementAsync(
        string operation,
        string? gameId,
        CancellationToken ct)
    {
        if (_deps.ModuleDispatcher is null)
            return;
        var games = await _deps.Games.ListAsync(ct).ConfigureAwait(false);
        await AuthorizeGamesAsync(games, operation, gameId, ct).ConfigureAwait(false);
    }

    /// <summary>Reads one game snapshot and runs the placement gate on every game the operation
    /// touches, returning the exact snapshot the caller must read and inspect. This prevents a
    /// provider from swapping in an unauthorized game between the gate and the actual read.</summary>
    internal async Task<IReadOnlyList<IGameStatus>> ListGamesForModuleOperationAsync(
        string operation,
        string? gameId,
        CancellationToken ct)
    {
        var games = await _deps.Games.ListAsync(ct).ConfigureAwait(false);
        if (_deps.ModuleDispatcher is not null)
            await AuthorizeGamesAsync(games, operation, gameId, ct).ConfigureAwait(false);
        return games;
    }

    private async Task AuthorizeGamesAsync(
        IReadOnlyList<IGameStatus> games,
        string operation,
        string? gameId,
        CancellationToken ct)
    {
        var dispatcher = _deps.ModuleDispatcher;
        if (dispatcher is null)
            return;
        foreach (var game in games)
        {
            if (game is null)
                continue;
            if (!string.IsNullOrWhiteSpace(gameId)
                && !string.Equals(game.Id, gameId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            await dispatcher.DispatchAsync(
                game,
                operation,
                _ => Task.FromResult(true),
                ct).ConfigureAwait(false);
        }
    }

    internal async Task EnsureAccountProvidersDispatchableAsync(
        string operation,
        CancellationToken ct)
    {
        if (_deps.ModuleDispatcher is null || _deps.AccountProviders is null)
            return;
        foreach (var provider in _deps.AccountProviders.List())
        {
            await _deps.ModuleDispatcher.DispatchAsync(
                provider,
                operation,
                _ => Task.FromResult(true),
                ct).ConfigureAwait(false);
        }
    }

    internal T Require<T>(T? value, string capability) where T : class
    {
        if (value is null)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                $"The '{capability}' capability is not wired into this runtime.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = capability,
                }));
        }
        AuthorizeDependency(value, capability);
        return value;
    }

    /// <summary>Authorizes a resolved service/probe contribution fail-closed before the typed
    /// API invokes it. Host-owned service implementations pass; a sandboxed isolated module or
    /// unknown/dynamic contribution is refused with a typed error and never runs in-process.</summary>
    internal void AuthorizeDependency(object? contribution, string operation)
    {
        if (contribution is null || _deps.ModuleDispatcher is null)
            return;
        _deps.ModuleDispatcher.Authorize(contribution, operation);
        if (contribution is Doctor.ProductDoctor doctor)
        {
            foreach (var probe in doctor.Probes)
                _deps.ModuleDispatcher.Authorize(probe, operation);
        }
    }

    internal static ApiException Invalid(string message, string? code = null) =>
        new(new ApiError(code ?? ApiErrorCodes.ArgumentInvalid, message));

    internal static string RequireText(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw Invalid($"'{name}' is required.");
        return value.Trim();
    }

    internal static IReadOnlyList<ApiDiagnostic> Diagnostic(
        string code,
        ApiSeverity severity,
        string message,
        string? hint = null,
        IReadOnlyDictionary<string, string>? details = null) =>
        [new ApiDiagnostic(code, severity, message, hint, details)];
}
