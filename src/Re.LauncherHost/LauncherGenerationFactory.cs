using System.Globalization;
using System.Security.Cryptography;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Api;
using Re.Application.ContentUpdates;
using Re.Application.Diagnostics;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>One completely loaded generation before it becomes current. Preparation loads modules,
/// builds the generation plugin host/services and computes the next catalog identity in memory;
/// nothing is published to disk or the shared state hub until the tree is known good.</summary>
internal sealed class PendingGeneration : IAsyncDisposable
{
    private int _disposed;

    internal TaskCompletionSource TeardownCompleted { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal required LauncherModuleSet Modules { get; init; }
    internal required PluginHost Host { get; init; }
    internal required ModuleServices Services { get; init; }
    internal required ModuleTrustPolicy TrustPolicy { get; init; }
    internal required ModuleCatalogSnapshot CatalogSnapshot { get; init; }
    internal required ModulePlacementMap Placement { get; init; }
    internal ModuleRevocationList? Revocations { get; init; }
    internal string? RevocationError { get; init; }

    internal string TrustMode => TrustPolicy.Mode.ToString().ToLowerInvariant();

    /// <summary>Returns a view over the same loaded generation with a restored catalog identity and
    /// trust policy, used by compensating trust rollback to put the previous generation's exact
    /// identity back on disk and in the current slot.</summary>
    internal PendingGeneration WithCatalog(
        ModuleCatalogSnapshot catalog,
        ModuleTrustPolicy trustPolicy) =>
        new()
        {
            Modules = Modules,
            Host = Host,
            Services = Services,
            TrustPolicy = trustPolicy,
            CatalogSnapshot = catalog,
            Placement = Placement,
            Revocations = Revocations,
            RevocationError = RevocationError,
        };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        LaunchWorkflow? launch = null;
        var observersCompleted = true;
        try
        {
            launch = Services.Find<LaunchWorkflow>();
            if (launch is not null)
            {
                observersCompleted = await launch.ShutdownSessionStopObserversAsync()
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            observersCompleted = launch is null;
        }
        if (!observersCompleted && launch is not null)
        {
            // Stop being the active generation now, but retain the plugin host and module set/ALC
            // until the background observer task actually completes; cleanup happens asynchronously.
            _ = CompleteDeferredTeardownAsync(
                launch, Host, Modules, TeardownCompleted);
            return;
        }
        try
        {
            await DeactivateAndDisposeAsync(Host, Modules).ConfigureAwait(false);
        }
        finally
        {
            TeardownCompleted.TrySetResult();
        }
    }

    private static async Task CompleteDeferredTeardownAsync(
        LaunchWorkflow launch,
        PluginHost host,
        LauncherModuleSet modules,
        TaskCompletionSource completed)
    {
        try
        {
            await launch.WaitForActiveSessionStopObserversAsync().ConfigureAwait(false);
            await DeactivateAndDisposeAsync(host, modules).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        finally
        {
            completed.TrySetResult();
        }
    }

    private static async Task DeactivateAndDisposeAsync(
        PluginHost host,
        LauncherModuleSet modules)
    {
        try
        {
            await host.DeactivateAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A module deactivation failure must not keep its load context alive.
        }
        finally
        {
            modules.Dispose();
        }
    }
}

/// <summary>The daemon generation factory: builds a complete module generation and its typed
/// application dependencies from the process runtime and the current trust policy. It never loads
/// CLI plugins, never creates a daemon gateway and never spawns a command process.</summary>
internal static class LauncherGenerationFactory
{
    internal static Task<PendingGeneration> PrepareAsync(
        HostRuntime runtime,
        ModuleTrustPolicy trust,
        TimeProvider time,
        CancellationToken ct = default) =>
        PrepareAsync(runtime, trust, time, afterActivation: null, ct);

    internal static async Task<PendingGeneration> PrepareAsync(
        HostRuntime runtime,
        ModuleTrustPolicy trust,
        TimeProvider time,
        Action<PluginHost>? afterActivation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(trust);
        ArgumentNullException.ThrowIfNull(time);
        ct.ThrowIfCancellationRequested();
        var paths = runtime.Paths;
        var (revocations, revocationGate, enrollment, revocationError) =
            runtime.ReadRevocationAdmission(trust);
        if (revocationError is not null)
            Console.Error.WriteLine($"module: revocation: {revocationError}");
        var generationTrust = File.Exists(runtime.RevocationCache)
            || trust.Mode == ModuleTrustMode.Pinned
                ? trust with { RequireRevocation = true }
                : trust;
        var officialAddons = runtime.LoadOfficialAddons(
            generationTrust,
            time.GetUtcNow(),
            enrollment,
            revocationGate);
        var placementPolicy = await runtime.ProductSettings
            .ReadModulePlacementAsync(ct)
            .ConfigureAwait(false);

        var moduleHost = new PluginHost(
            runtime.Store,
            new AppEvents(),
            runtime.Jobs,
            runtime.Secrets,
            conflictDemand: null,
            prompt: runtime.Prompt);
        LauncherModuleSet? loaded = null;
        try
        {
            moduleHost.AddPlugin(
                PlatformVocabularyPlugin.PluginId,
                new PlatformVocabularyPlugin(),
                TrustLevel.Trusted);
            var moduleReconciliation = new ReconciliationWorkflow(
                moduleHost, runtime.Workspace, runtime.Fetcher);
            var launchExtensions = new LaunchExtensionRegistry();
            var launch = new LaunchWorkflow(
                moduleHost,
                runtime.Workspace,
                moduleReconciliation,
                playTracker: runtime.PlayStats,
                managedHost: runtime.ManagedProcesses,
                defaultDetach: true,
                sessionOutputs: runtime.LaunchOutputs,
                extensions: launchExtensions);
            var services = runtime.CreateModuleServices(
                runtime.ProductSettings,
                daemonMode: true,
                generationTrust,
                revocations,
                revocationError,
                moduleHost: moduleHost,
                moduleReconciliation: moduleReconciliation,
                moduleLaunch: launch,
                moduleLaunchExtensions: launchExtensions,
                timeProvider: time);
            loaded = runtime.ReleaseInventoryError is null
                ? LauncherModuleLoader.Load(
                    runtime.ModuleDeployment.LoadRoots,
                    services,
                    authority: runtime.ReleaseAuthority,
                    trustPolicy: generationTrust,
                    revocations: revocations,
                    revocationGate: revocationGate,
                    snapshotCacheRoot: Path.Combine(paths.Cache, "module-snapshots"),
                    officialAddonAuthority: officialAddons.Authority,
                    guestHost: new GuestModuleHost(
                        runtime.SandboxModuleDispatcher,
                        services,
                        paths,
                        runtime.Prompt,
                        placementPolicy: placementPolicy,
                        unsandboxedGrants: runtime.ModuleUnsandboxedGrants,
                        time: time))
                : HostRuntime.RefusedModuleSet(runtime.ReleaseInventoryError);
            HostRuntime.RecordOfficialAddonState(loaded, officialAddons);
            // Publish the load observation before diagnostics, contribution application and plugin
            // registration can add rejection/error state. Observing afterwards would overwrite a
            // plugin rejection's degraded state with a fresh loaded/resolved view.
            services.Require<ModuleHealthRegistry>().Observe(loaded);
            HostRuntime.ReportModuleDiagnostics(loaded, runtime.ModuleDeployment.Root);
            HostRuntime.ApplyModuleContributions(services, loaded);
            HostRuntime.ApplyLaunchExtensions(services, loaded);
            HostRuntime.ApplyStoreIntegrations(services, loaded);

            // Host-owned generation plugins come first so a module claiming a core id is the
            // duplicate the module loop reports rather than a later uncaught collision.
            moduleHost.AddPlugin(
                DaemonGenerationPlatformPlugin.Id,
                new DaemonGenerationPlatformPlugin(
                    runtime.PlayStats,
                    runtime.PlayStats,
                    runtime.ExternalPlay),
                TrustLevel.Trusted);
            foreach (var (id, plugin) in loaded.Plugins)
            {
                try
                {
                    moduleHost.AddPlugin(id, plugin, loaded.TrustLevelOf(id), loaded.OriginOf(id));
                }
                catch (Exception exception) when (exception is InvalidOperationException
                    or ArgumentException)
                {
                    services.Require<ModuleHealthRegistry>()
                        .RecordPluginRejection(loaded, id, exception.Message);
                    Console.Error.WriteLine(
                        $"module: plugin '{id.Value}' rejected: {exception.Message}");
                }
            }

            var gameStatuses = services.Require<IGameStatusRegistry>();
            var gameRegistrations = new List<(PluginId Owner, IPluginAttachment Handle)>();
            foreach (var game in loaded.Games)
            {
                var handle = gameStatuses.Register(game);
                if (loaded.GameOwners.TryGetValue(game, out var owner))
                    gameRegistrations.Add((owner, handle));
            }
            foreach (var (owner, handle) in gameRegistrations)
            {
                try
                {
                    moduleHost.Attach(owner, handle);
                }
                catch (Exception exception) when (exception is InvalidOperationException
                    or ArgumentException)
                {
                    Console.Error.WriteLine(
                        $"module: game status owner '{owner.Value}' rejected: {exception.Message}");
                }
            }
            foreach (var (plugin, attachment) in loaded.Attachments)
            {
                try
                {
                    moduleHost.Attach(plugin, attachment);
                }
                catch (Exception exception) when (exception is InvalidOperationException
                    or ArgumentException)
                {
                    Console.Error.WriteLine(
                        $"module: contribution owner '{plugin.Value}' rejected: {exception.Message}");
                }
            }

            await moduleHost.BuildAsync(ct).ConfigureAwait(false);
            afterActivation?.Invoke(moduleHost);
            RequireGenerationComponents(moduleHost);
            var health = services.Require<ModuleHealthRegistry>();
            health.ObserveHost(moduleHost, loaded);
            health.ObserveDiagnostics(moduleHost, loaded);

            var descriptors = ModuleCatalogProjection.Descriptors(loaded);
            var catalog = CreateCatalogSnapshot(descriptors, NewCatalogGenerationId(), time.GetUtcNow());
            var placement = ModulePlacementMap.FromModules(loaded);
            return new PendingGeneration
            {
                Modules = loaded,
                Host = moduleHost,
                Services = services,
                TrustPolicy = generationTrust,
                CatalogSnapshot = catalog,
                Placement = placement,
                Revocations = revocations,
                RevocationError = revocationError,
            };
        }
        catch
        {
            // BuildAsync activated the host platform plugin (whose reconcile timer owns a live
            // loop) and module plugins. Deactivate first so a failed preparation does not leak
            // activated plugins/timers rooted in the generation, then release the module set.
            try
            {
                await moduleHost.DeactivateAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A deactivation failure must not mask the preparation failure.
            }
            loaded?.Dispose();
            throw;
        }
    }

    internal static ApplicationApiDependencies BuildDependencies(
        LauncherRuntime launcher,
        PendingGeneration generation,
        Func<CatalogReloadRequest, CancellationToken, Task<CatalogReloadResult>> reloadCatalog,
        ModuleOperationDispatcher? dispatcher,
        Func<string, string, CancellationToken, Task<ModuleInstallReloadObservation>> reloadModuleInstall,
        Func<string, string, bool> isModuleLoadedInCurrentGeneration)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(generation);
        ArgumentNullException.ThrowIfNull(reloadCatalog);
        ArgumentNullException.ThrowIfNull(reloadModuleInstall);
        ArgumentNullException.ThrowIfNull(isModuleLoadedInCurrentGeneration);
        var services = generation.Services;
        dispatcher ??= new ModuleOperationDispatcher(
            generation.Placement,
            launcher.Runtime.SandboxModuleDispatcher);
        try
        {
            launcher.Runtime.RegisterTeardown(generation.TeardownCompleted.Task);
        }
        catch (InvalidOperationException exception)
        {
            // An abandoned reload can reach generation construction after the host runtime has
            // sealed teardown. Surface a clean disposed-host rejection; the reload caller disposes
            // the pending generation (host + modules + teardown signal) on this failure.
            throw new ObjectDisposedException(
                nameof(GenerationManager),
                $"Cannot build a generation after host runtime teardown started: {exception.Message}");
        }
        var packRevocation = generation.Revocations is { } verifiedRevocations
            && string.IsNullOrWhiteSpace(generation.RevocationError)
            ? new DiagnosticPackRevocation(verifiedRevocations.Match, verified: true)
            : new DiagnosticPackRevocation(
                null,
                verified: false,
                generation.RevocationError ?? "no verified revocation list is available");
        var packCatalog = new DiagnosticPackCatalog(
            launcher.Runtime.ModuleDeployment.AssetRoot,
            packRevocation);
        var games = services.Require<IGameStatusRegistry>();
        var launchOutputs = launcher.Runtime.LaunchOutputs;
        var launchOutputRoot = Path.Combine(launcher.Runtime.Paths.RuntimeRoot, "launch-outputs");
        var diagnosticsWorkflow = new DiagnosticsWorkflow(
            games,
            packCatalog,
            launchOutputs,
            launchOutputRoot);
        var snapshotStore = new DiagnosticSessionSnapshotStore(
            Path.Combine(launcher.Runtime.Paths.Data, "diagnostics", "last"));
        var diagnostics = new InstanceDiagnosticsService(
            diagnosticsWorkflow,
            packCatalog,
            snapshotStore,
            launchOutputs,
            launchOutputRoot,
            launcher.Time);
        var diagnosticsProbe = new DiagnosticPackDoctorProbe(packCatalog);
        var doctor = services.Find<IProductDoctor>();
        if (doctor is ProductDoctor existingDoctor)
        {
            doctor = new ProductDoctor(
                existingDoctor.Probes
                    .Append(diagnosticsProbe)
                    .Concat(generation.Modules.DoctorProbes));
        }
        else if (doctor is null)
        {
            var kernel = new KernelWorkspaceInspection(launcher.Runtime.Workspace);
            var probes = new List<IDoctorProbe>
            {
                new EffectJournalDoctorProbe(kernel),
                new StorageCapacityDoctorProbe(kernel, kernel, kernel),
                new ProductStateDoctorProbe(new ProductStateInspection(launcher.Runtime.Paths.Store)),
                new SecretVaultDoctorProbe(new SecretVaultInspection()),
                new ModuleLoadDoctorProbe(
                    generation.Modules.Errors,
                    generation.Modules.Modules.Count),
            };
            probes.Add(diagnosticsProbe);
            probes.AddRange(generation.Modules.DoctorProbes);
            doctor = new ProductDoctor(probes);
        }
        var moduleDeployment = launcher.Runtime.ModuleDeployment
            with
        { TrustPolicy = generation.TrustPolicy };
        var launch = services.Find<LaunchWorkflow>();
        launch?.ConfigureSessionStopObserver(
            (stop, token) => diagnostics.CaptureSessionStopAsync(stop, token),
            () => snapshotStore.ReserveCaptureOrdinal(TimeSpan.FromMilliseconds(250)));
        return new ApplicationApiDependencies
        {
            Games = games,
            Surfaces = services.Find<IModuleSurfaceRegistry>(),
            Targets = services.Find<IGameTargetRegistry>(),
            Checkpoints = services.Find<IGameTargetCheckpoints>(),
            Stats = services.Find<IPlayStats>(),
            Accounts = services.Find<IAccountDirectory>(),
            AccountService = services.Find<AccountService>(),
            AccountProviders = services.Find<AccountProviderRegistry>(),
            AccountBroker = services.Find<IAccountSessionBroker>(),
            Settings = services.Find<ISettingsService>(),
            LocalIdentities = services.Find<ILocalIdentities>(),
            Doctor = doctor,
            Diagnostics = diagnostics,
            Launch = launch,
            ContentUpdates = services.Find<ContentUpdateWorkflow>(),
            ContentPacks = services.Find<ContentPackWorkflow>(),
            Modules = new GenerationModuleCatalogSource(
                launcher.Runtime.Paths,
                moduleDeployment,
                generation.Services,
                generation.Modules,
                generation.CatalogSnapshot,
                generation.Revocations,
                generation.RevocationError),
            ModuleMutations = new GenerationModuleMutationSource(
                launcher.Runtime,
                moduleDeployment,
                generation.Services,
                generation.CatalogSnapshot,
                launcher.Time,
                () => launcher.Core.State.Snapshot().CatalogGeneration,
                reloadModuleInstall,
                isModuleLoadedInCurrentGeneration),
            UnsandboxedGrants = new GenerationModuleMutationSource(
                launcher.Runtime,
                moduleDeployment,
                generation.Services,
                generation.CatalogSnapshot,
                launcher.Time,
                () => launcher.Core.State.Snapshot().CatalogGeneration,
                reloadModuleInstall,
                isModuleLoadedInCurrentGeneration),
            ApplicationTriggers = services.Find<IApplicationTriggerSource>(),
            CatalogGeneration = generation.CatalogSnapshot.Generation,
            CatalogDigest = generation.CatalogSnapshot.Digest,
            TrustMode = generation.TrustMode,
            ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
            Time = launcher.Time,
            ReloadCatalog = reloadCatalog,
            ExternalStateRevision = launcher.ExternalStateRevision,
            ExternalStatePollInterval = launcher.ExternalStatePollInterval,
            ExternalStateProbeError = launcher.ReportExternalStateProbeError,
            RequireCatalogReload = true,
            ModuleDispatcher = new ApplicationModuleDispatcher(dispatcher),
        };
    }

    internal static ModuleCatalogSnapshot CreateCatalogSnapshot(
        IReadOnlyList<ModuleDescriptor> descriptors,
        string generation,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentException.ThrowIfNullOrWhiteSpace(generation);
        var ordered = descriptors
            .Where(descriptor => descriptor is not null)
            .OrderBy(descriptor => descriptor.Id, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Select(descriptor => descriptor.Id).Distinct(StringComparer.Ordinal).Count()
            != ordered.Length)
        {
            throw new InvalidOperationException("Catalog publication contains duplicate module ids.");
        }
        var publishedAt = now
            .ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture);
        var body = ModuleCatalogSnapshot.CanonicalBody(
            ModuleCatalogSnapshot.CurrentSchemaVersion,
            generation,
            publishedAt,
            ordered);
        var digest = Convert.ToHexStringLower(SHA256.HashData(body));
        return new ModuleCatalogSnapshot(
            ModuleCatalogSnapshot.CurrentSchemaVersion,
            generation,
            publishedAt,
            Array.AsReadOnly(ordered),
            digest);
    }

    internal static CatalogPublication PublishCatalog(
        HostRuntime runtime,
        PendingGeneration pending,
        ModuleCatalogSnapshot? previous)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(pending);
        var paths = runtime.Paths;
        var catalogStore = ModuleCatalogStore.ForPaths(paths);
        var inventoryStore = ModuleInventoryReadModelStore.ForPaths(paths);
        var inventoryPath = inventoryStore.SnapshotPath;
        byte[]? previousInventory = null;
        try
        {
            if (File.Exists(inventoryPath))
                previousInventory = File.ReadAllBytes(inventoryPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            previousInventory = null;
        }

        try
        {
            var published = catalogStore.Publish(
                pending.CatalogSnapshot.Descriptors,
                ParsePublishedAt(pending.CatalogSnapshot.PublishedAt),
                pending.CatalogSnapshot.Generation);
            if (!string.Equals(published.Generation, pending.CatalogSnapshot.Generation, StringComparison.Ordinal)
                || !string.Equals(published.Digest, pending.CatalogSnapshot.Digest, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The catalog publish produced an identity different from the prepared generation.");
            }
            var inventory = ModuleInventoryProjection.Build(
                paths,
                runtime.ModuleDeployment,
                pending.Modules,
                pending.CatalogSnapshot,
                pending.Revocations,
                pending.RevocationError);
            inventoryStore.Write(inventory);
        }
        catch
        {
            RestoreCatalog(runtime, previous, previousInventory);
            throw;
        }
        return new CatalogPublication(runtime, previous, previousInventory);
    }

    internal static void RestoreCatalog(
        HostRuntime runtime,
        ModuleCatalogSnapshot? previous,
        byte[]? previousInventory)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var paths = runtime.Paths;
        var catalogStore = ModuleCatalogStore.ForPaths(paths);
        var inventoryStore = ModuleInventoryReadModelStore.ForPaths(paths);
        var inventoryPath = inventoryStore.SnapshotPath;
        try
        {
            if (previous is not null)
            {
                catalogStore.Publish(
                    previous.Descriptors,
                    ParsePublishedAt(previous.PublishedAt),
                    previous.Generation);
            }
            else if (File.Exists(catalogStore.CurrentPath))
            {
                File.Delete(catalogStore.CurrentPath);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Best-effort pointer restore; the reload still fails and the old generation stays live.
        }
        try
        {
            if (previousInventory is not null)
                File.WriteAllBytes(inventoryPath, previousInventory);
            else if (File.Exists(inventoryPath))
                File.Delete(inventoryPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static IReadOnlyList<string> ChangedModules(
        ModuleCatalogSnapshot? previous,
        ModuleCatalogSnapshot next)
    {
        if (previous is null)
            return next.Descriptors.Select(descriptor => descriptor.Id).ToArray();
        var before = previous.Descriptors.ToDictionary(
            descriptor => descriptor.Id, descriptor => descriptor.Digest, StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (var descriptor in next.Descriptors)
        {
            if (!before.TryGetValue(descriptor.Id, out var digest)
                || !string.Equals(digest, descriptor.Digest, StringComparison.Ordinal))
            {
                changed.Add(descriptor.Id);
            }
        }
        var nextIds = next.Descriptors.Select(descriptor => descriptor.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var descriptor in previous.Descriptors)
        {
            if (!nextIds.Contains(descriptor.Id))
                changed.Add(descriptor.Id);
        }
        return changed.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
    }

    private static string NewCatalogGenerationId() =>
        DateTimeOffset.UtcNow.ToUniversalTime().ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
        + "-" + Guid.NewGuid().ToString("N")[..8];

    internal static DateTimeOffset ParsePublishedAt(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void RequireGenerationComponents(PluginHost host)
    {
        foreach (var componentId in new[]
                 {
                     PlaySessionRecord.SessionKind,
                     PlayGameRecord.GameKind,
                     PlayInstanceRecord.InstanceKind,
                     PlayFinishRecord.FinishKind,
                 })
        {
            if (!host.IsComponentRegistered(componentId))
            {
                throw new InvalidOperationException(
                    $"The daemon generation composition did not register required component '{componentId}'.");
            }
        }
    }
}

/// <summary>One successful catalog/inventory publication. Until committed by the generation
/// manager, restoring it re-publishes the previous disk pointer and inventory bytes so any later
/// failure leaves the previous generation as the sole advertised identity.</summary>
internal sealed class CatalogPublication
{
    private readonly HostRuntime _runtime;
    private readonly ModuleCatalogSnapshot? _previous;
    private readonly byte[]? _previousInventory;
    private int _restored;

    internal CatalogPublication(
        HostRuntime runtime,
        ModuleCatalogSnapshot? previous,
        byte[]? previousInventory)
    {
        _runtime = runtime;
        _previous = previous;
        _previousInventory = previousInventory;
    }

    internal void Commit() => Interlocked.Exchange(ref _restored, 1);

    internal void Restore()
    {
        if (Interlocked.Exchange(ref _restored, 1) != 0)
            return;
        LauncherGenerationFactory.RestoreCatalog(_runtime, _previous, _previousInventory);
    }
}

/// <summary>Host-owned neutral platform plugin for daemon generations. It registers the durable
/// play-time components and the tracker/stats exports and runs the daemon reconcilers; it installs
/// no CLI commands and references no CLI/presentation assembly.</summary>
internal sealed class DaemonGenerationPlatformPlugin(
    IPlayStats stats,
    IPlayTracker tracker,
    IExternalPlaySessions externalPlay) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.playstats");

    private CancellationTokenSource? _cts;
    private Task? _loop;

    public void Configure(IPluginBuilder builder)
    {
        PlayStatsComponents.Register(builder);
        builder.Export<IPlayStats>(_ => stats);
        builder.Export<IPlayTracker>(_ => tracker);
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
        _loop = ReconcileLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public async Task DeactivateAsync(CancellationToken ct)
    {
        _cts?.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task ReconcileLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await stats.ReconcileAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // A transient store failure must not stop the daemon's reconciler.
                }
                if (externalPlay is ExternalPlaySessionRunner runner)
                {
                    try
                    {
                        await runner.ReconcileAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        // External process evidence is observability; a failed read is retried.
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
