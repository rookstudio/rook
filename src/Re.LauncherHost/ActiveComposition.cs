using System.Diagnostics;
using Re.Abi;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Kernel;
using Re.Modules;
using Re.Modules.Management;
using Re.Module.Sdk;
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
        var daemonGateway = new DaemonGateway(
            paths.DaemonSocket,
            paths.DaemonPid,
            new ProcessDaemonLauncher(
                Environment.ProcessPath ?? "rl",
                Path.Combine(paths.RuntimeRoot, "daemon.log"),
                portableRoot: paths.PortableRoot,
                profileRoot: paths.ProfileRoot));
        var moduleServices = runtime.CreateModuleServices(
            productSettings,
            daemonMode: false,
            moduleTrust,
            runtime.StartupRevocations,
            runtime.StartupRevocationError,
            moduleLaunchExtensions: runtime.LaunchExtensions,
            configureServices: services => services.Provide(daemonGateway));
        StartupTrace.Mark("pre-load");
        using var modules = LauncherModuleLoader.Load(
            runtime.ModuleDeployment.LoadRoots,
            moduleServices,
            moduleTrust,
            revocations: runtime.StartupRevocations,
            snapshotCacheRoot: Path.Combine(paths.Cache, "module-snapshots"),
            activeCommandRoot: ActiveCommandRoot(args));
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
        HostRuntime.ReportModuleDiagnostics(modules, runtime.ModuleWorker);
        HostRuntime.ApplyModuleContributions(moduleServices, modules);
        HostRuntime.ApplyLaunchExtensions(moduleServices, modules);
        HostRuntime.ApplyStoreIntegrations(moduleServices, modules);
        // The active CLI composition runs in-process too: bind the same fail-closed placement
        // gate for dynamic game providers and launch extensions so an isolated module cannot run
        // contribution code here either.
        var activeDispatcher = new ModuleOperationDispatcher(
            ModulePlacementMap.FromModules(modules));
        if (moduleServices.Require<IGameStatusRegistry>() is GameStatusRegistry activeGames)
        {
            activeGames.ConfigureContributionAuthorization(
                (contribution, operation) =>
                    activeDispatcher.AuthorizeContribution(contribution, operation));
        }
        var activeExtensionOwners =
            new Dictionary<ILaunchExtension, LaunchExtensionContribution>(
                ReferenceEqualityComparer.Instance);
        foreach (var contribution in modules.LaunchExtensionContributions)
            activeExtensionOwners.TryAdd(contribution.Extension, contribution);
        runtime.Launch.ConfigureExtensionAuthorization((extension, operation) =>
        {
            if (activeExtensionOwners.TryGetValue(extension, out var contribution)
                && string.Equals(
                    contribution.Execution,
                    ModuleExecution.Isolated,
                    StringComparison.Ordinal))
            {
                activeDispatcher.AuthorizeContribution(
                    extension, operation, contribution.ModuleId);
                return;
            }
            activeDispatcher.AuthorizeContribution(extension, operation);
        });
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
            daemonGateway,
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
            new ModuleManagementPlugin(runtime.ModuleDeployment, moduleServices, runtime.StartupRevocations),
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
        // The worker serves the same isolated commands the host routes. It uses Respect's stdio
        // protocol, so the worker executes handlers only instead of composing a second CLI surface.
        var isolatedPluginIds = modules.Modules
            .Where(module => string.Equals(
                module.Execution, ModuleExecution.Isolated, StringComparison.Ordinal))
            .SelectMany(module => module.Plugins.Select(plugin => plugin.Id.Value))
            .ToHashSet(StringComparer.Ordinal);
        var appOptions = LauncherApplicationOptions.Create(
            LauncherIdentity.Version(),
            modules.GameCommandRoots.ToHashSet(StringComparer.Ordinal),
            modules.Modules.Count);
        if (runtime.ModuleWorker)
        {
            var worker = ReCliApplication.CreateIsolatedWorker(
                runtime.Host, isolatedPluginIds, appOptions);
            return await worker.RunAsync();
        }

        // Platform groups come first: the surface keeps the first summary and rank for a duplicate
        // name, so a module cannot relabel a host root by declaring the same group.
        var groups = PlatformSurfaceMetadata.Groups()
            .Concat(modules.Groups.Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank)))
            .ToArray();
        var isolatedInvoker = isolatedPluginIds.Count == 0 ? null : CreateIsolatedInvoker(runtime);

        var app = ReCliApplication.CreateWithSurface(
            runtime.Host,
            out var admittedSurface,
            appOptions,
            groups,
            isolatedPluginIds,
            isolatedInvoker,
            dynamicSources);
        composition.NotifySurfaceBuilt(admittedSurface);
        runtime.Completion.Attach(app);
        // Passive help reads this bounded static surface without composing the host again. The snapshot
        // reuses the surface just built for this run and binds to the published catalog generation; a
        // failed capture or write leaves the active command and the previous snapshot untouched.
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

    // The daemon re-enters itself for every command, exactly as the CLI invocation a person would type.
    // ROOK_RL wins so a development build can point at a published binary; otherwise the running
    // executable is the launcher core, except under `dotnet run`, where it is the host and not `rl`.
    // A worker is the same binary or, under `dotnet run`, the driver plus this entry assembly.
    private static ICommandInvoker CreateIsolatedInvoker(HostRuntime runtime)
    {
        var paths = runtime.Paths;
        var rootArguments = paths.ProfileRoot is { } rootProfile
            ? new[] { "--profile", rootProfile }
            : paths.PortableRoot is { } portableRoot
                ? new[] { "--root", portableRoot }
                : Array.Empty<string>();
        ProcessStartInfo WorkerStart(string executable, IReadOnlyList<string> arguments)
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment["RL_MODULE_WORKER"] = "1";
            start.Environment[WorkerPromptProtocol.InteractiveEnvironment] =
                runtime.Prompt.IsInteractive ? "1" : "0";
            return start;
        }

        ProcessInvoker CreateWorkerInvoker(string executable, IReadOnlyList<string> arguments)
            => new(ReCliApplication.IsolatedWorkerName, WorkerStart(executable, arguments))
            {
                HostCallHandler = (method, payload, ct) =>
                    WorkerPromptProtocol.HandleAsync(runtime.Prompt, method, payload, ct),
            };

        var configured = Environment.GetEnvironmentVariable("ROOK_RL");
        if (!string.IsNullOrWhiteSpace(configured))
            return CreateWorkerInvoker(configured!, rootArguments);

        var process = Environment.ProcessPath;
        if (process is not null
            && string.Equals(
                Path.GetFileNameWithoutExtension(process), "dotnet", StringComparison.OrdinalIgnoreCase)
            && System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name is { Length: > 0 } entry)
        {
            // Assembly.Location is empty in a single-file app; this branch is only the dotnet driver,
            // where the entry assembly sits beside the app's base directory.
            var entryPath = Path.Combine(AppContext.BaseDirectory, entry + ".dll");
            if (File.Exists(entryPath))
                return CreateWorkerInvoker(process, [entryPath, .. rootArguments]);
        }

        return CreateWorkerInvoker(process ?? "rl", rootArguments);
    }
}
