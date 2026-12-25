using Re.Abi;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;
using Re.Product;
using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>Builds the one active CLI generation from the process-scoped host runtime: loads one
/// module set, publishes the catalog and derived read models, composes platform/module plugins and
/// runs the admitted CLI surface.</summary>
internal static class ActiveComposition
{
    internal static async Task<int> RunAsync(HostRuntime runtime, string[] args)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(args);

        var paths = runtime.Paths;
        var productSettings = runtime.ProductSettings;
        var moduleTrust = runtime.ModuleTrust;
        var operationProgress = runtime.OperationProgress;
        var configurePlatformPlugins = runtime.ConfigurePlatformPlugins
            ?? throw new InvalidOperationException(
                "The active CLI composition requires platform plugin registration.");
        // The CLI surface hooks (built-in kernel commands and daemon control) are active-composition
        // only; the daemon process path never creates them.
        runtime.Host.AddPlugin(
            ReCliPlugin.PluginId,
            new ReCliPlugin(
                runtime.Host,
                runtime.Workspace,
                runtime.Fetcher,
                runtime.Launch,
                runtime.ProcessSessions,
                runtime.PlayStats,
                runtime.PlayStats,
                runtime.ExternalPlay),
            PlatformTrust.Clamp(ReCliPlugin.PluginId, TrustLevel.Trusted));
        var moduleServices = runtime.CreateModuleServices(
            productSettings,
            daemonMode: false,
            moduleTrust,
            runtime.StartupRevocations,
            runtime.StartupRevocationError,
            moduleLaunchExtensions: runtime.LaunchExtensions);
        StartupTrace.Mark("pre-load");
        var officialAddons = runtime.LoadOfficialAddons(
            moduleTrust,
            DateTimeOffset.UtcNow,
            runtime.StartupEnrollment,
            runtime.RevocationGate);
        var placementPolicy = await productSettings
            .ReadModulePlacementAsync(CancellationToken.None)
            .ConfigureAwait(false);
        var guestHost = new GuestModuleHost(
            runtime.SandboxModuleDispatcher,
            moduleServices,
            paths,
            runtime.Prompt,
            placementPolicy: placementPolicy,
            unsandboxedGrants: runtime.ModuleUnsandboxedGrants,
            time: moduleServices.Find<TimeProvider>());
        var modules = runtime.ReleaseInventoryError is null
            ? LauncherModuleLoader.Load(
                runtime.ModuleDeployment.LoadRoots,
                moduleServices,
                authority: runtime.ReleaseAuthority,
                trustPolicy: moduleTrust,
                revocations: runtime.StartupRevocations,
                revocationGate: runtime.RevocationGate,
                snapshotCacheRoot: Path.Combine(paths.Cache, "module-snapshots"),
                activeCommandRoot: ActiveCommandRoot(args),
                officialAddonAuthority: officialAddons.Authority,
                guestHost: guestHost)
            : HostRuntime.RefusedModuleSet(runtime.ReleaseInventoryError);
        HostRuntime.RecordOfficialAddonState(modules, officialAddons);
        await using var moduleLifetime = new ActiveModuleLifetime(runtime, modules);
        StartupTrace.Mark("modules loaded");
        // Passive readers pin the catalog generation derived only from admitted manifests. A failed
        // publication leaves the previous generation in place and never blocks CLI startup.
        var catalogSnapshot = ModuleCatalogProjection.Publish(paths, modules);
        ModuleInventoryProjection.Publish(
            paths,
            runtime.ModuleDeployment,
            modules,
            new ModuleInventoryProjectionInput(
                catalogSnapshot,
                runtime.StartupRevocations,
                runtime.StartupRevocationError));
        moduleServices.Require<ModuleHealthRegistry>().Observe(modules);
        HostRuntime.ReportModuleDiagnostics(modules, runtime.ModuleDeployment.Root);
        HostRuntime.ApplyModuleContributions(moduleServices, modules);
        HostRuntime.ApplyLaunchExtensions(moduleServices, modules);
        HostRuntime.ApplyStoreIntegrations(moduleServices, modules);
        // The active CLI composition runs in-process too: bind the same fail-closed placement
        // gate for dynamic game providers and launch extensions so an isolated module cannot run
        // contribution code here either.
        var activeDispatcher = new ModuleOperationDispatcher(
            ModulePlacementMap.FromModules(modules),
            runtime.SandboxModuleDispatcher);
        if (moduleServices.Require<IGameStatusRegistry>() is GameStatusRegistry activeGames)
        {
            activeGames.ConfigureContributionAuthorization(
                (contribution, operation) =>
                    activeDispatcher.AuthorizeContribution(contribution, operation));
        }
        runtime.Launch.ConfigureExtensionAuthorization((extension, operation) =>
            activeDispatcher.AuthorizeContribution(extension, operation));
        var deferredModulePlugins =
            new List<(PluginId Id, IPlugin Plugin, TrustLevel Trust, ModuleOrigin? Origin)>();
        foreach (var (id, plugin) in modules.Plugins)
            deferredModulePlugins.Add((id, plugin, modules.TrustLevelOf(id), modules.OriginOf(id)));

        // A game module still declares one static contribution through AddGame; extension modules add
        // providers that re-read their own source on every surface read. Both land in the same registry.
        // A module may name the plugin that owns a card: the registration is attached after the plugin
        // exists, so disabling that plugin hides the card without unloading the module.
        var gameStatuses = moduleServices.Require<IGameStatusRegistry>();
        var gameRegistrations = new List<(PluginId Owner, IPluginAttachment Handle)>();
        foreach (var game in modules.Games)
        {
            var handle = gameStatuses.Register(game);
            if (modules.GameOwners.TryGetValue(game, out var owner))
                gameRegistrations.Add((owner, handle));
        }

        var statusPublisher = new PlatformStatusReadModelPublisher(
            StaticReadModelStore.ForPaths(paths),
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            StaticReadModelStore.ScopeFor(paths),
            ReadModelValidationContext.Current(
                catalogSnapshot?.Generation,
                moduleTrust.Mode.ToString()));
        var composition = new LauncherComposition(
            CompositionKind.ActiveCli,
            runtime.Host,
            paths,
            runtime.Workspace,
            productSettings,
            runtime.PlayStats,
            runtime.ExternalPlay,
            runtime.Launch,
            runtime.LaunchExtensions,
            runtime.Reconciliation,
            runtime.Fetcher,
            runtime.Http,
            runtime.FeedHttp,
            runtime.Completion,
            runtime.ModuleDeployment,
            moduleTrust,
            runtime.MachineReadable,
            operationProgress,
            services: moduleServices,
            modules: modules,
            revocations: runtime.StartupRevocations,
            revocationError: runtime.StartupRevocationError,
            statusPublisher: statusPublisher);
        configurePlatformPlugins(composition);

        // Host-owned module management and completion read-model surfaces are core plugins; modules
        // cannot claim their ids (the deferred loop below reports the duplicate).
        Add(ModuleManagementPlugin.Id,
            new ModuleManagementPlugin(runtime.ModuleDeployment, moduleServices, runtime.StartupRevocations)
            {
                ReleaseRefusals = modules.ReleaseRefusals,
                ReleaseAuthority = runtime.ReleaseAuthority,
            },
            TrustLevel.Trusted);
        Add(
            AssetManagementPlugin.Id,
            new AssetManagementPlugin(runtime.ModuleDeployment),
            TrustLevel.Trusted);
        Add(
            CompletionReadModelPlugin.Id,
            new CompletionReadModelPlugin(runtime.Completion),
            TrustLevel.Trusted);

        // Core plugins are registered first; a module that claims one of their ids is rejected by the
        // same module health path as any other duplicate instead of aborting composition.
        foreach (var (id, plugin, trust, origin) in deferredModulePlugins)
        {
            try
            {
                Add(id, plugin, trust, origin);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                moduleServices.Require<ModuleHealthRegistry>()
                    .RecordPluginRejection(modules, id, exception.Message);
                Console.Error.WriteLine($"module: plugin '{id.Value}' rejected: {exception.Message}");
            }
        }

        foreach (var (owner, handle) in gameRegistrations)
        {
            try
            {
                runtime.Host.Attach(owner, handle);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                Console.Error.WriteLine(
                    $"module: game status owner '{owner.Value}' rejected: {exception.Message}");
            }
        }
        foreach (var (plugin, attachment) in modules.Attachments)
        {
            try
            {
                runtime.Host.Attach(plugin, attachment);
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                Console.Error.WriteLine(
                    $"module: contribution owner '{plugin.Value}' rejected: {exception.Message}");
            }
        }

        await runtime.Host.BuildAsync();
        StartupTrace.Mark("host built");
        moduleServices.Require<ModuleHealthRegistry>().ObserveHost(runtime.Host, modules);
        moduleServices.Require<ModuleHealthRegistry>().ObserveDiagnostics(runtime.Host, modules);

        // A module that owns live items can expose one command per item without regenerating its
        // module. Only sources the loader granted to a loaded module's declared command roots reach the
        // CLI; an ungranted or mutated source stays invisible.
        IReadOnlyList<IDynamicCommandSource>? dynamicSources =
            modules.AdmittedDynamicSources is { Count: > 0 } admitted ? admitted : null;
        var appOptions = LauncherApplicationOptions.Create(
            LauncherIdentity.Version(),
            modules.GameCommandRoots.ToHashSet(StringComparer.Ordinal),
            modules.Modules.Count);

        // Platform groups come first: the surface keeps the first summary and rank for a duplicate
        // name, so a module cannot relabel a host root by declaring the same group.
        var groups = PlatformSurfaceMetadata.Groups()
            .Concat(modules.Groups.Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank)))
            .ToArray();

        var app = ReCliApplication.CreateWithSurface(
            runtime.Host,
            out var admittedSurface,
            appOptions,
            groups,
            dynamicSources);
        composition.NotifySurfaceBuilt(admittedSurface);
        runtime.Completion.Attach(app);
        // Passive help reads this bounded static surface without composing the host again. The snapshot
        // reuses the surface just built for this run and binds to the published catalog generation; a
        // failed capture or write leaves the active command and the previous snapshot untouched.
        if (!modules.IsCommandSubset)
            ActiveCompositionCapture.Publish(
                paths,
                admittedSurface,
                groups,
                modules.GameCommandRoots,
                modules.Modules.Count,
                catalogSnapshot?.Generation,
                moduleTrust.Mode.ToString());
        StartupTrace.Mark("catalog");
        var exitCode = await app.RunAsync(args);

        // A shell completion request already paid to compose the catalog. If the installed snapshot is
        // missing or stale, republish it from that same catalog so the next Tab uses the frontend. The
        // cache owns its failure handling: a refresh must never change the completion already written.
        if (CompletionReadModel.IsCompletionComplete(args))
        {
            await runtime.Completion.RefreshIfStaleAsync();
        }

        return exitCode;

        void Add(PluginId id, IPlugin plugin, TrustLevel claimed, ModuleOrigin? origin = null)
            => runtime.Host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed), origin);
    }

    /// <summary>Disposes active CLI modules only after any background session-stop capture using
    /// them has actually completed; cancellation is signalled first through the launch workflow.</summary>
    internal static ValueTask DisposeActiveModulesAsync(
        HostRuntime runtime,
        LauncherModuleSet modules)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var teardown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = TryRegisterTeardown(runtime, teardown);
        return DisposeActiveModulesAsync(runtime, modules, teardown);
    }

    private static async ValueTask DisposeActiveModulesAsync(
        HostRuntime runtime,
        LauncherModuleSet modules,
        TaskCompletionSource teardown)
    {
        var launch = runtime.Launch;
        try
        {
            if (await launch.ShutdownSessionStopObserversAsync().ConfigureAwait(false))
            {
                try
                {
                    modules.Dispose();
                }
                finally
                {
                    teardown.TrySetResult();
                }
                return;
            }
        }
        catch
        {
            teardown.TrySetResult();
            throw;
        }
        _ = DisposeModulesWhenObserversFinishAsync(launch, modules, teardown);
    }

    private static bool TryRegisterTeardown(
        HostRuntime runtime,
        TaskCompletionSource teardown)
    {
        try
        {
            runtime.RegisterTeardown(teardown.Task);
            return true;
        }
        catch (InvalidOperationException)
        {
            // The host runtime already sealed its teardown loop; still cancel observers and dispose
            // modules so a concurrent/reversed disposal order cannot leak or mask cleanup errors.
            return false;
        }
    }

    private static async Task DisposeModulesWhenObserversFinishAsync(
        LaunchWorkflow launch,
        LauncherModuleSet modules,
        TaskCompletionSource teardown)
    {
        try
        {
            await launch.WaitForActiveSessionStopObserversAsync().ConfigureAwait(false);
            modules.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        finally
        {
            teardown.TrySetResult();
        }
    }

    private sealed class ActiveModuleLifetime : IAsyncDisposable
    {
        private readonly HostRuntime _runtime;
        private readonly LauncherModuleSet _modules;
        private readonly TaskCompletionSource _teardown =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ActiveModuleLifetime(HostRuntime runtime, LauncherModuleSet modules)
        {
            _runtime = runtime;
            _modules = modules;
            _ = TryRegisterTeardown(runtime, _teardown);
        }

        public ValueTask DisposeAsync() =>
            DisposeActiveModulesAsync(_runtime, _modules, _teardown);
    }

    // The first positional token is the command root after the global switches have been removed.
    // A module manifest can declare that root for lazy composition, allowing the loader to skip
    // modules the command cannot reach. Home, help and host roots return null for the full set.
    private static string? ActiveCommandRoot(string[] arguments)
    {
        foreach (var token in CliArguments.Scan(arguments).Remaining)
        {
            var argument = token.Text;
            if (string.Equals(argument, "--", StringComparison.Ordinal))
                break;
            if (argument.Length == 0 || argument[0] == '-')
                continue;
            return PlatformSurfaceMetadata.IsPlatformRoot(argument) ? null : argument;
        }
        return null;
    }
}
