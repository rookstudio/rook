using System.Diagnostics;
using System.Globalization;
using Re.Application.Api;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>Owns the daemon's current and draining generations. A reload builds a complete next
/// generation and publishes its catalog identity only after the build succeeds; the pointer swap,
/// catalog-state publication and trust update happen under one switch gate. The previous generation
/// is retired, not disposed, until every lease on it reaches zero. Shutdown cancels active
/// operations cooperatively and waits only a bounded grace period instead of hanging on a prompt
/// or long-running operation.</summary>
internal sealed class GenerationManager : IAsyncDisposable
{
    private readonly LauncherRuntime _launcher;
    private readonly Func<ModuleTrustPolicy, IGuestGrantConsent?, CancellationToken, Task<PendingGeneration>> _prepare;
    private readonly SemaphoreSlim _switchGate = new(1, 1);
    private readonly object _gate = new();
    private readonly List<HostGeneration> _retired = [];
    private readonly List<GenerationIdentity> _identities = [];
    private readonly ModuleTrustPolicy _baseTrust;
    private ApplicationCore? _core;
    private HostGeneration? _current;
    private ModuleTrustPolicy _trust;
    private TrustRollbackSnapshot? _rollbackTarget;
    private CancellationTokenSource? _schedulingCts;
    private bool _scheduling;
    private bool _draining;
    private int _disposed;
    private int _shutdownAbandoned;

    internal GenerationManager(
        LauncherRuntime launcher,
        Func<ModuleTrustPolicy, IGuestGrantConsent?, CancellationToken, Task<PendingGeneration>> prepare,
        ModuleTrustPolicy initialTrust)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _prepare = prepare ?? throw new ArgumentNullException(nameof(prepare));
        _trust = initialTrust ?? throw new ArgumentNullException(nameof(initialTrust));
        _baseTrust = initialTrust;
    }

    internal HostGeneration Current
    {
        get
        {
            var current = Volatile.Read(ref _current);
            if (Volatile.Read(ref _disposed) != 0
                || current is null
                || current.IsRetired
                || current.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(GenerationManager));
            }
            return current;
        }
    }

    internal bool IsDraining
    {
        get
        {
            lock (_gate)
                return _draining;
        }
    }

    internal ModuleTrustPolicy CurrentTrust => _trust;

    /// <summary>Maximum cooperative drain wait during shutdown. Production waits several seconds;
    /// tests may lower it. After the grace expires the process exits with durable in-flight rows
    /// left for next-start recovery rather than hanging on non-cooperative work.</summary>
    internal TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Test seam invoked after catalog publication and before the pointer swap, so tests
    /// can prove a post-publish failure restores the disk pointer and keeps the old generation.</summary>
    internal Action<HostGeneration>? AfterPublishHook { get; set; }

    /// <summary>Test seam invoked after the pointer swap and StateHub catalog publication, so
    /// tests can prove a failure at that point restores the pointer, disk and state identity and
    /// keeps the previous generation current.</summary>
    internal Action<HostGeneration>? AfterSwapHook { get; set; }

    /// <summary>Test seam invoked inside the atomic publication critical section immediately after
    /// the new generation becomes current (with drain marking already applied), so tests can probe
    /// the published generation before the switch gate is released.</summary>
    internal Action<HostGeneration>? AfterCurrentPublishedHook { get; set; }

    /// <summary>Initial delay before the first scheduled-update evaluation per generation. Tests
    /// may shorten it; production uses the default.</summary>
    internal TimeSpan SchedulerInitialDelay { get; set; } = DaemonOperationScheduler.DefaultInitialDelay;

    /// <summary>Delay between scheduled-update polling passes per generation.</summary>
    internal TimeSpan SchedulerPollInterval { get; set; } = DaemonOperationScheduler.DefaultPollInterval;

    /// <summary>Period between scheduled official add-on inventory refreshes per generation.
    /// The pass waits for the scheduler initial delay and this interval before its first refresh,
    /// and skips entirely when the generation's services provide no refresh seam. A null or
    /// non-positive value disables the background pass; tests may shorten or bypass it.</summary>
    internal TimeSpan? OfficialAddonRefreshInterval { get; set; } =
        DaemonOperationScheduler.DefaultOfficialAddonRefreshInterval;

    internal void AttachCore(ApplicationCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        _core = core;
    }

    internal async Task<HostGeneration> InitializeAsync(
        PendingGeneration pending,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pending);
        await _switchGate.WaitAsync(ct).ConfigureAwait(false);
        HostGeneration? generation = null;
        CatalogPublication? publication = null;
        var swapped = false;
        try
        {
            ThrowIfDisposed();
            var core = RequireCore();
            core.State.InitializeCatalogForStartup(
                pending.CatalogSnapshot.Generation,
                pending.CatalogSnapshot.Digest,
                pending.TrustMode,
                ModuleContract.Version.ToString(CultureInfo.InvariantCulture));
            generation = CreateGeneration(core, pending);
            pending = null!;
            publication = LauncherGenerationFactory.PublishCatalog(
                _launcher.Runtime, generation.Generation, previous: null);
            PublishCurrentGeneration(generation, expected: null);
            swapped = true;
            _trust = generation.TrustPolicy;
            _launcher.UpdateCurrentTrust(_trust);
            if (SchedulingToken() is { } token)
                generation.StartScheduler(token);
            publication.Commit();
            publication = null;
            RememberIdentity(generation.CatalogSnapshot, generation.TrustPolicy);
            return generation;
        }
        catch
        {
            if (swapped)
            {
                lock (_gate)
                    Interlocked.CompareExchange(ref _current, null, generation);
            }
            publication?.Restore();
            if (generation is not null)
                await generation.DisposeAsync().ConfigureAwait(false);
            else if (pending is not null)
                await pending.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _switchGate.Release();
        }
    }

    /// <summary>Builds and swaps the next generation under the current trust policy, publishing a
    /// typed <see cref="CatalogChangedEvent"/> through the shared state hub while holding the switch
    /// gate. On any build or post-publish failure the current generation, disk catalog pointer,
    /// inventory bytes and advertised state identity all remain at the previous generation.</summary>
    internal async Task<HostGeneration> ReloadAsync(CancellationToken ct = default)
    {
        await _switchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var (generation, _) = await ReloadCoreAsync(
                _trust,
                publishCatalogEvent: true,
                updateTrust: false,
                restoreSnapshot: null,
                ct).ConfigureAwait(false);
            return RejectIfShutdownAbandoned(generation);
        }
        finally
        {
            _switchGate.Release();
        }
    }

    /// <summary>Builds and swaps the next generation after a durable module install committed to
    /// disk, publishing a typed <see cref="CatalogChangedEvent"/> through the shared state hub
    /// while holding the switch gate. This is distinct from the trust-mode reload: it keeps the
    /// current trust policy, never updates it and never rolls back a stored setting. On failure the
    /// previous generation, disk catalog pointer, inventory bytes and advertised state identity all
    /// remain current. The returned observation captures whether the installed module actually
    /// loaded and its health before the switch gate is released.</summary>
    internal async Task<ModuleInstallReloadObservation> ReloadForModuleInstallAsync(
        string moduleId,
        string expectedVersion,
        IGuestGrantConsent? grantConsent,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedVersion);
        await _switchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var (generation, changed) = await ReloadCoreAsync(
                _trust,
                publishCatalogEvent: true,
                updateTrust: false,
                restoreSnapshot: null,
                ct, grantConsent).ConfigureAwait(false);
            generation = RejectIfShutdownAbandoned(generation);
            var healthSnapshot = generation.Services.Find<ModuleHealthRegistry>()?.Snapshot() ?? [];
            var observed = generation.Modules.Modules
                .Select(item =>
                {
                    var health = healthSnapshot.FirstOrDefault(candidate =>
                        string.Equals(candidate.ModuleId, item.Module.Id, StringComparison.Ordinal));
                    return new ModuleActivationObservation(
                        item.Module.Id,
                        item.ManifestVersion,
                        health?.State,
                        health?.Errors.ToArray() ?? []);
                })
                .ToArray();
            var module = observed.FirstOrDefault(item =>
                string.Equals(item.ModuleId, moduleId, StringComparison.Ordinal));
            var loadedVersion = module?.Version;
            var loaded = module is not null
                && string.Equals(loadedVersion, expectedVersion, StringComparison.Ordinal);
            return new ModuleInstallReloadObservation(
                generation.CatalogGeneration,
                generation.CatalogDigest,
                generation.TrustMode,
                generation.ModuleContractVersion,
                changed,
                loaded,
                loadedVersion,
                module?.HealthState,
                module?.HealthErrors ?? [])
            {
                Modules = observed,
            };
        }
        finally
        {
            _switchGate.Release();
        }
    }

    /// <summary>The trust-mode reload contract exposed to <c>SettingsApi</c>. It builds/swaps and
    /// publishes the generation identity atomically under the switch gate (so a concurrent reload
    /// can never be overwritten by an older trust result). A compensating rollback signaled through
    /// the internal reload scope restores the exact previous catalog snapshot identity, trust policy
    /// and disk pointer; if module descriptors changed so that identity is no longer publishable it
    /// returns a fresh coherent identity that the caller accepts authoritatively. RequireRevocation
    /// is recomputed for the target mode rather than inherited from the prior pinned policy.</summary>
    internal async Task<CatalogReloadResult> ReloadForTrustAsync(
        CatalogReloadRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var mode = ParseTrustMode(request.TrustMode);
        await _switchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            var previous = Volatile.Read(ref _current)
                ?? throw new InvalidOperationException("No generation is current.");
            var rollback = CatalogReloadScope.Rollback;
            if (rollback is not null
                && string.Equals(rollback.TrustMode, request.TrustMode, StringComparison.Ordinal)
                && string.Equals(
                    _trust.Mode.ToString().ToLowerInvariant(),
                    request.TrustMode,
                    StringComparison.Ordinal)
                && string.Equals(
                    previous.CatalogGeneration,
                    rollback.OriginalGeneration,
                    StringComparison.Ordinal)
                && string.Equals(previous.CatalogDigest, rollback.OriginalDigest, StringComparison.Ordinal)
                && string.Equals(previous.TrustMode, rollback.OriginalTrustMode, StringComparison.Ordinal)
                && string.Equals(
                    previous.ModuleContractVersion,
                    rollback.OriginalContractVersion,
                    StringComparison.Ordinal))
            {
                // The failed forward reload never swapped (for example a build failure before
                // publication); the original generation is still current and already carries the
                // requested trust mode, so a compensating rollback is a no-op identity report.
                return Result(previous, []);
            }
            if (rollback is not null
                && _rollbackTarget is { } target
                && string.Equals(rollback.TrustMode, request.TrustMode, StringComparison.Ordinal)
                && string.Equals(rollback.PreviousTrustMode, request.PreviousTrustMode, StringComparison.Ordinal)
                && string.Equals(rollback.OriginalTrustMode, target.TrustMode, StringComparison.Ordinal)
                && string.Equals(rollback.OriginalContractVersion, target.ContractVersion, StringComparison.Ordinal)
                && string.Equals(target.TrustMode, request.TrustMode, StringComparison.Ordinal))
            {
                // A manual reload may have interleaved between SettingsApi's snapshot and the
                // forward trust swap, so the current generation (and _rollbackTarget) can differ
                // from the identity SettingsApi observed. Recover the exact original snapshot
                // from the host's bounded identity history; if module descriptors changed it is
                // no longer publishable and ReloadCore restores a fresh coherent identity below.
                var original = FindIdentity(rollback.OriginalGeneration, rollback.OriginalDigest);
                var (restored, changed) = await ReloadCoreAsync(
                    original?.Trust ?? target.TrustPolicy,
                    publishCatalogEvent: true,
                    updateTrust: true,
                    restoreSnapshot: original?.Catalog ?? target.Catalog,
                    ct).ConfigureAwait(false);
                _rollbackTarget = null;
                return Result(RejectIfShutdownAbandoned(restored), changed);
            }

            var nextTrust = TrustForMode(mode);
            var (generation, changedModules) = await ReloadCoreAsync(
                nextTrust,
                publishCatalogEvent: true,
                updateTrust: true,
                restoreSnapshot: null,
                ct).ConfigureAwait(false);
            _rollbackTarget = new TrustRollbackSnapshot(
                previous.CatalogSnapshot,
                previous.TrustPolicy,
                previous.ModuleContractVersion,
                previous.TrustMode);
            return Result(RejectIfShutdownAbandoned(generation), changedModules);
        }
        finally
        {
            _switchGate.Release();
        }
    }

    private static CatalogReloadResult Result(
        HostGeneration generation,
        IReadOnlyList<string> changed) =>
        new(
            generation.CatalogGeneration,
            generation.CatalogDigest,
            generation.TrustMode,
            generation.ModuleContractVersion,
            changed);

    private async Task<(HostGeneration Generation, IReadOnlyList<string> Changed)> ReloadCoreAsync(
        ModuleTrustPolicy trust,
        bool publishCatalogEvent,
        bool updateTrust,
        ModuleCatalogSnapshot? restoreSnapshot,
        CancellationToken ct,
        IGuestGrantConsent? grantConsent = null)
    {
        var core = RequireCore();
        var previous = Volatile.Read(ref _current)
            ?? throw new InvalidOperationException("No generation is current.");
        PendingGeneration? pending = null;
        HostGeneration? next = null;
        CatalogPublication? publication = null;
        var swapped = false;
        var statePublished = false;
        var trustChanged = false;
        var priorTrust = _trust;
        try
        {
            pending = await _prepare(trust, grantConsent, ct).ConfigureAwait(false);
            if (Volatile.Read(ref _shutdownAbandoned) != 0)
                throw new ObjectDisposedException(nameof(GenerationManager));
            if (restoreSnapshot is not null)
                pending = RestoreIdentityIfPublishable(pending, restoreSnapshot, trust);
            next = CreateGeneration(core, pending);
            pending = null;
            publication = LauncherGenerationFactory.PublishCatalog(
                _launcher.Runtime, next.Generation, previous.CatalogSnapshot);
            AfterPublishHook?.Invoke(next);
            var changed = LauncherGenerationFactory.ChangedModules(
                previous.CatalogSnapshot, next.CatalogSnapshot);
            PublishCurrentGeneration(next, expected: previous);
            swapped = true;
            if (publishCatalogEvent)
            {
                core.State.PublishCatalog(
                    next.CatalogGeneration,
                    next.CatalogDigest,
                    next.TrustMode,
                    next.ModuleContractVersion,
                    changed);
                statePublished = true;
            }
            if (updateTrust)
            {
                _trust = next.TrustPolicy;
                _launcher.UpdateCurrentTrust(_trust);
                trustChanged = true;
            }
            AfterSwapHook?.Invoke(next);
            if (Volatile.Read(ref _shutdownAbandoned) != 0)
                throw new ObjectDisposedException(nameof(GenerationManager));
            if (SchedulingToken() is { } schedulingToken)
                next.StartScheduler(schedulingToken);
            Retire(previous);
            publication.Commit();
            publication = null;
            RememberIdentity(next.CatalogSnapshot, next.TrustPolicy);
            return (next, changed);
        }
        catch
        {
            if (swapped && next is not null)
            {
                lock (_gate)
                {
                    var current = Interlocked.CompareExchange(ref _current, previous, next);
                    if (!ReferenceEquals(current, previous))
                        Interlocked.Exchange(ref _current, previous);
                    if (!_draining)
                        previous.CancelDrain();
                }
            }
            if (statePublished && next is not null)
            {
                var state = core.State.Catalog();
                if (string.Equals(state.Generation, next.CatalogGeneration, StringComparison.Ordinal)
                    && string.Equals(state.Digest, next.CatalogDigest, StringComparison.Ordinal)
                    && string.Equals(state.TrustMode, next.TrustMode, StringComparison.Ordinal)
                    && string.Equals(
                        state.ContractVersion, next.ModuleContractVersion, StringComparison.Ordinal))
                {
                    try
                    {
                        core.State.PublishCatalog(
                            previous.CatalogGeneration,
                            previous.CatalogDigest,
                            previous.TrustMode,
                            previous.ModuleContractVersion,
                            LauncherGenerationFactory.ChangedModules(
                                next.CatalogSnapshot, previous.CatalogSnapshot));
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        // The old generation remains current and disk is restored; a state restore
                        // failure is not allowed to mask the original reload failure.
                    }
                }
            }
            if (trustChanged)
            {
                _trust = priorTrust;
                _launcher.UpdateCurrentTrust(_trust);
            }
            publication?.Restore();
            if (next is not null)
                await next.DisposeAsync().ConfigureAwait(false);
            else if (pending is not null)
                await pending.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static PendingGeneration RestoreIdentityIfPublishable(
        PendingGeneration pending,
        ModuleCatalogSnapshot restoreSnapshot,
        ModuleTrustPolicy trust)
    {
        if (LauncherGenerationFactory.ChangedModules(
                restoreSnapshot, pending.CatalogSnapshot).Count != 0)
        {
            return pending;
        }
        var restored = LauncherGenerationFactory.CreateCatalogSnapshot(
            pending.CatalogSnapshot.Descriptors,
            restoreSnapshot.Generation,
            LauncherGenerationFactory.ParsePublishedAt(restoreSnapshot.PublishedAt));
        return string.Equals(restored.Digest, restoreSnapshot.Digest, StringComparison.Ordinal)
            ? pending.WithCatalog(restoreSnapshot, trust)
            : pending;
    }

    private (ApplicationApi RawApi, ModuleOperationDispatcher Dispatcher) BuildApi(
        ApplicationCore core,
        PendingGeneration pending)
    {
        var dispatcher = new ModuleOperationDispatcher(
            pending.Placement,
            _launcher.Runtime.SandboxModuleDispatcher);
        var dependencies = LauncherGenerationFactory.BuildDependencies(
            _launcher,
            pending,
            ReloadForTrustAsync,
            dispatcher,
            ReloadForModuleInstallAsync,
            IsModuleLoadedInCurrentGeneration);
        if (dependencies.Games is GameStatusRegistry registry)
        {
            registry.ConfigureContributionAuthorization(
                (contribution, operation) =>
                    dispatcher.AuthorizeContribution(contribution, operation));
        }
        if (dependencies.Launch is { } launch)
            launch.ConfigureExtensionAuthorization((extension, operation) =>
                dispatcher.AuthorizeContribution(extension, operation));
        return (core.CreateApi(dependencies), dispatcher);
    }

    internal bool IsModuleLoadedInCurrentGeneration(string moduleId, string expectedVersion)
    {
        HostGeneration? current;
        lock (_gate)
            current = Volatile.Read(ref _current);
        if (current is null || current.IsRetired || current.IsDisposed)
            return false;
        try
        {
            var module = current.Modules.Modules.FirstOrDefault(candidate =>
                string.Equals(candidate.Module.Id, moduleId, StringComparison.Ordinal)
                && string.Equals(candidate.ManifestVersion, expectedVersion, StringComparison.Ordinal));
            if (module is null)
                return false;
            var health = current.Services.Find<ModuleHealthRegistry>()?.Snapshot()
                .FirstOrDefault(item =>
                    string.Equals(item.ModuleId, moduleId, StringComparison.Ordinal));
            return health is null or { State: "loaded" };
        }
        catch (Exception exception) when (exception is ObjectDisposedException
            or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private HostGeneration CreateGeneration(ApplicationCore core, PendingGeneration pending)
    {
        var (rawApi, dispatcher) = BuildApi(core, pending);
        var generation = new HostGeneration(
            core,
            pending,
            rawApi,
            dispatcher,
            _launcher.Host.Store);
        generation.AttachScheduler(new DaemonOperationScheduler(
            generation,
            core,
            _launcher.Time,
            () => (SchedulerInitialDelay, SchedulerPollInterval),
            () => OfficialAddonRefreshInterval));
        return generation;
    }

    private void RememberIdentity(ModuleCatalogSnapshot catalog, ModuleTrustPolicy trust)
    {
        lock (_gate)
        {
            _identities.RemoveAll(item =>
                string.Equals(item.Catalog.Generation, catalog.Generation, StringComparison.Ordinal)
                && string.Equals(item.Catalog.Digest, catalog.Digest, StringComparison.Ordinal));
            _identities.Add(new GenerationIdentity(catalog, trust));
            while (_identities.Count > 16)
                _identities.RemoveAt(0);
        }
    }

    private GenerationIdentity? FindIdentity(string generation, string digest)
    {
        lock (_gate)
        {
            for (var index = _identities.Count - 1; index >= 0; index--)
            {
                var item = _identities[index];
                if (string.Equals(item.Catalog.Generation, generation, StringComparison.Ordinal)
                    && string.Equals(item.Catalog.Digest, digest, StringComparison.Ordinal))
                {
                    return item;
                }
            }
            return null;
        }
    }

    private HostGeneration RejectIfShutdownAbandoned(HostGeneration generation)
    {
        if (Volatile.Read(ref _shutdownAbandoned) == 0)
            return generation;
        Interlocked.CompareExchange(ref _current, null, generation);
        generation.Retire();
        throw new ObjectDisposedException(nameof(GenerationManager));
    }

    private ModuleTrustPolicy TrustForMode(ModuleTrustMode mode)
    {
        var policy = _baseTrust with { Mode = mode };
        var requireRevocation = mode == ModuleTrustMode.Pinned
            || File.Exists(_launcher.Runtime.RevocationCache);
        return policy with { RequireRevocation = requireRevocation };
    }

    /// <summary>Publishes a prepared generation atomically with respect to drain state. Under
    /// <see cref="_gate"/> the new generation is marked draining before it becomes visible through
    /// <see cref="_current"/>, so a concurrent request reading the lock-free current pointer can
    /// never acquire an operation lease on an undrained generation between swap and drain marking.
    /// CancelDrain synchronizes on the same lock.</summary>
    private void PublishCurrentGeneration(HostGeneration generation, HostGeneration? expected)
    {
        lock (_gate)
        {
            if (_draining)
                generation.BeginDrain();
            if (expected is null)
            {
                if (Volatile.Read(ref _current) is not null)
                    throw new InvalidOperationException(
                        "A daemon generation is already current.");
                Interlocked.Exchange(ref _current, generation);
            }
            else
            {
                var swappedPrevious = Interlocked.CompareExchange(ref _current, generation, expected);
                if (!ReferenceEquals(swappedPrevious, expected))
                {
                    throw new InvalidOperationException(
                        "The daemon generation changed concurrently during a reload.");
                }
            }
            AfterCurrentPublishedHook?.Invoke(generation);
        }
    }

    private void Retire(HostGeneration generation)
    {
        lock (_gate)
            _retired.Add(generation);
        generation.Retire();
        _ = generation.Disposed.ContinueWith(
            _ =>
            {
                lock (_gate)
                    _retired.Remove(generation);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>Refuses new operation starts on the current generation and waits up to
    /// <paramref name="timeout"/> for in-flight leases to drain. Queries and state watch keep
    /// serving; a timeout returns false while the generation stays draining so the caller can
    /// report busy or cancel the drain explicitly.</summary>
    internal async Task<bool> DrainAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        HostGeneration generation;
        await _switchGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            generation = Current;
            lock (_gate)
            {
                _draining = true;
                generation.BeginDrain();
            }
        }
        finally
        {
            _switchGate.Release();
        }
        // Drain waits for every process-wide active operation, not only leases owned by the
        // current generation: after a reload an operation may still be running on a retired
        // generation and it must be allowed to finish before the daemon reports drained. Query/
        // plan call leases remain excluded, and the switch gate is released before waiting so
        // reload/dispose are never blocked by a long query.
        var deadline = Stopwatch.GetTimestamp()
            + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (HasActiveOperations(generation))
        {
            var remaining = Remaining(deadline);
            if (remaining <= TimeSpan.Zero)
                return false;
            await Task.Delay(
                remaining < TimeSpan.FromMilliseconds(10)
                    ? remaining
                    : TimeSpan.FromMilliseconds(10),
                ct).ConfigureAwait(false);
        }
        return true;
    }

    private bool HasActiveOperations(HostGeneration generation)
    {
        if (generation.ActiveOperations > 0)
            return true;
        lock (_gate)
        {
            foreach (var retired in _retired)
            {
                if (retired.ActiveOperations > 0)
                    return true;
            }
        }
        return _core is { } core && core.Operations.ActiveOperationIds().Count > 0;
    }

    internal void CancelDrain()
    {
        HostGeneration? generation;
        lock (_gate)
        {
            _draining = false;
            generation = Volatile.Read(ref _current);
            generation?.CancelDrain();
        }
    }

    internal void StartScheduling(CancellationToken ct)
    {
        CancellationToken token;
        HostGeneration? current;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_scheduling)
                return;
            _scheduling = true;
            _schedulingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            token = _schedulingCts.Token;
            current = Volatile.Read(ref _current);
        }
        try
        {
            if (current is null)
            {
                throw new InvalidOperationException(
                    "No daemon generation is current; scheduled operations cannot start.");
            }
            current.StartScheduler(token);
        }
        catch
        {
            lock (_gate)
            {
                _scheduling = false;
                _schedulingCts?.Dispose();
                _schedulingCts = null;
            }
            throw;
        }
    }

    private CancellationToken? SchedulingToken()
    {
        lock (_gate)
            return _scheduling && _schedulingCts is not null ? _schedulingCts.Token : null;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        var grace = ShutdownGrace < TimeSpan.Zero ? TimeSpan.Zero : ShutdownGrace;
        var deadline = Stopwatch.GetTimestamp()
            + (long)(grace.TotalSeconds * Stopwatch.Frequency);
        HostGeneration? current = null;
        HostGeneration[] retired = [];
        CancellationTokenSource? schedulingCts = null;
        var gateAcquired = await _switchGate
            .WaitAsync(grace, CancellationToken.None)
            .ConfigureAwait(false);
        if (gateAcquired)
        {
            try
            {
                lock (_gate)
                {
                    _scheduling = false;
                    schedulingCts = _schedulingCts;
                    _schedulingCts = null;
                    current = Interlocked.Exchange(ref _current, null);
                    retired = _retired.ToArray();
                }
                CancelScheduling(schedulingCts);
            }
            finally
            {
                _switchGate.Release();
            }
        }
        else
        {
            // A reload is still holding the switch gate past the shutdown budget. Mark the gate
            // abandoned so the reload rolls back/disposes any generation it produces, snapshot
            // what exists now, and continue with the bounded shutdown instead of hanging.
            lock (_gate)
            {
                _shutdownAbandoned = 1;
                _scheduling = false;
                schedulingCts = _schedulingCts;
                _schedulingCts = null;
                current = Volatile.Read(ref _current);
                retired = _retired.ToArray();
            }
            CancelScheduling(schedulingCts);
            if (_switchGate.Wait(0))
            {
                try
                {
                    lock (_gate)
                    {
                        current = Interlocked.Exchange(ref _current, null) ?? current;
                        retired = _retired.ToArray();
                    }
                }
                finally
                {
                    _switchGate.Release();
                }
            }
        }

        // Cooperative shutdown: cancel active operations (including prompt waits and long work)
        // within the remaining grace budget and wait a bounded time for their leases to drain.
        // Any operation that ignores cancellation leaves its durable row in flight for
        // next-start RecoveryRequired sealing.
        try
        {
            await CancelActiveOperationsAsync(deadline).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Cancellation is cooperative; a bookkeeping failure still falls through to the
            // bounded wait below.
        }

        var waiting = new List<Task>();
        if (current is not null)
        {
            current.Retire();
            waiting.Add(current.Disposed);
        }
        foreach (var generation in retired)
        {
            if (!ReferenceEquals(generation, current))
                waiting.Add(generation.Disposed);
        }
        if (waiting.Count > 0)
        {
            var all = Task.WhenAll(waiting);
            var remaining = Remaining(deadline);
            if (remaining > TimeSpan.Zero)
                _ = await Task.WhenAny(all, Task.Delay(remaining)).ConfigureAwait(false);
        }
        schedulingCts?.Dispose();
        lock (_gate)
            _retired.Clear();
    }

    private static void CancelScheduling(CancellationTokenSource? schedulingCts)
    {
        if (schedulingCts is null)
            return;
        try
        {
            schedulingCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task CancelActiveOperationsAsync(long deadline)
    {
        if (_core is null)
            return;
        // Enumerate every in-flight operation from the coordinator's in-memory ledger instead of
        // paging QueryOperationsAsync: that query calls StateHub.Snapshot and its synchronous
        // external-revision probe, which a slow/locked store could hold past the shutdown budget.
        var operationIds = _core.Operations.ActiveOperationIds();
        var cancels = new List<Task>(operationIds.Count);
        foreach (var operationId in operationIds)
        {
            if (Remaining(deadline) <= TimeSpan.Zero)
                break;
            try
            {
                var cancel = _core.Operations.CancelOperationAsync(operationId, CancellationToken.None);
                if (cancel.IsCompleted)
                {
                    _ = cancel.Exception;
                }
                else
                {
                    cancels.Add(cancel);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The operation may have finished between the snapshot and cancel; the lease wait
                // below decides whether the generation can be released within the grace.
            }
        }
        if (cancels.Count == 0)
            return;
        var all = Task.WhenAll(cancels);
        _ = all.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        var remaining = Remaining(deadline);
        if (remaining > TimeSpan.Zero)
            _ = await Task.WhenAny(all, Task.Delay(remaining)).ConfigureAwait(false);
    }

    private static TimeSpan Remaining(long deadline)
    {
        var ticks = deadline - Stopwatch.GetTimestamp();
        return ticks <= 0
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(ticks / (double)Stopwatch.Frequency);
    }

    private ApplicationCore RequireCore() =>
        _core ?? throw new InvalidOperationException("The process application core is not attached.");

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private static ModuleTrustMode ParseTrustMode(string? value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "permissive" => ModuleTrustMode.Permissive,
            "pinned" => ModuleTrustMode.Pinned,
            _ => throw new ArgumentException(
                $"Trust mode '{value}' is not one of 'permissive' or 'pinned'.",
                nameof(value)),
        };

    private sealed record TrustRollbackSnapshot(
        ModuleCatalogSnapshot Catalog,
        ModuleTrustPolicy TrustPolicy,
        string ContractVersion,
        string TrustMode);

    private sealed record GenerationIdentity(
        ModuleCatalogSnapshot Catalog,
        ModuleTrustPolicy Trust);
}
