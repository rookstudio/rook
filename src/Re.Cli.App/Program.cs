using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Application.Saving;
using Re.Application.ContentUpdates;
using Re.Application.GameUpdates;
using Re.Cli;
using Re.Cli.App;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Modules;
using Re.Modules.Management;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local;
using Re.GameKit;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;
using Respect.CommandLine;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

// The platform composition root. It knows the host, the kernel, the daemon and the module contract;
// it knows no game. Game commands and ecosystems arrive as startup modules discovered under
// `modules/`, or through RL_MODULES for a development build.
var refreshStatus = PassiveCliRead.IsStatusRefresh(args);
if (refreshStatus)
    args = PassiveCliRead.StripStatusRefresh(args);
var bootstrap = CliArguments.Scan(args);
if (bootstrap.HasErrors)
{
    foreach (var diagnostic in bootstrap.Diagnostics)
    {
        if (diagnostic.Severity == DiagnosticSeverity.Error)
            Console.Error.WriteLine("rl: " + diagnostic.Message);
    }
    return ExitCodes.UsageError;
}
var profileRoot = CliArguments.BootstrapValue(bootstrap, "profile", out var profileError);
if (profileError is not null)
{
    Console.Error.WriteLine("rl: " + profileError);
    return ExitCodes.UsageError;
}
var rootOption = CliArguments.BootstrapValue(bootstrap, "root", out var rootError);
if (rootError is not null)
{
    Console.Error.WriteLine("rl: " + rootError);
    return ExitCodes.UsageError;
}
if (profileRoot is not null && rootOption is not null)
{
    Console.Error.WriteLine("rl: use either --profile or --root, not both.");
    return ExitCodes.UsageError;
}
// The binary can identify itself without opening a profile or executing installed modules.
// Mixed requests still need the real catalog (local switches, the terminator and diagnostics).
if (bootstrap.Remaining.Any(token => token.Text == "--version")
    && bootstrap.Remaining.All(token => token.Text is "--version" or "--json" or "--no-color"))
{
    var versionApp = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
    {
        Name = "rl", Version = LauncherVersion(), Parser = CliArguments.ApplicationParser,
    });
    return await versionApp.RunAsync(args);
}
var paths = ProductPaths.FromEnvironment(rootOption, null, profileRoot);
StartupTrace.Mark("paths");
// A shell completion query can be answered from the profile snapshot before product.db, modules
// or a host exist. A miss falls through to the active composition, which also refreshes it.
if (CompletionQueryFastPath.TryWrite(args, paths, Console.Out))
    return ExitCodes.Success;
var remaining = bootstrap.Remaining.Select(token => token.Text).ToArray();
if (PassiveCliRead.MayRequestHelp(remaining))
{
    var helpExit = await PassiveCliRead.TryRunHelpAsync(
        args, remaining, paths, LauncherVersion()).ConfigureAwait(false);
    if (helpExit is not null)
        return helpExit.Value;
}
if (!refreshStatus && PassiveLibraryRead.Matches(remaining))
    return await PassiveLibraryRead.RunAsync(args, paths, LauncherVersion());
if (!refreshStatus
    && PassiveCliRead.Matches(remaining)
    && (PassiveCliRead.MatchesCacheStatus(remaining)
        || PassiveCliRead.MatchesModuleSchema(remaining)
        || PassiveCliRead.MatchesCompletionScript(remaining)
        || PassiveCliRead.MatchesStatus(remaining)
        || PassiveCliRead.CanReadWithoutStore(paths)))
{
    return await PassiveCliRead.RunAsync(args, paths, LauncherVersion());
}
var moduleWorker = string.Equals(
    Environment.GetEnvironmentVariable("RL_MODULE_WORKER"), "1", StringComparison.Ordinal);
var workspace = new KernelWorkspace(paths.KernelWorkspace)
{
    AdditionalStoreRoots = KernelWorkspace.ParseStoreRoots(
        Environment.GetEnvironmentVariable("RL_KERNEL_STORE_ROOTS")),
    StoreCapacities = KernelWorkspace.ParseStoreCapacities(
        Environment.GetEnvironmentVariable("RL_KERNEL_STORE_CAPACITY")),
};
SqliteAppStore store;
try
{
    // A restore writes a validated sibling instead of replacing the live database under an open
    // process. Adopt it before any store, module or daemon can read the old file.
    ProductStoreRestore.AdoptPending(paths.Store);
    store = new SqliteAppStore(paths.Store);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
    or Microsoft.Data.Sqlite.SqliteException)
{
    // A read-only probe still answers when the store cannot be opened: schema version, integrity
    // and the next action. The refusal must never read as data loss when the bytes are intact.
    var inspection = SqliteAppStore.Inspect(paths.Store);
    var diagnostic = Diagnostic.Error(
        "RL1001",
        $"Could not open '{paths.Store}': {ex.Message} {inspection.Message} "
        + "The database was not modified. To use a separate profile, pass `--profile DIR`, "
        + "set RL_PROFILE, or point XDG_DATA_HOME at an empty directory.");
    var failed = new CommandLineApplication(new CommandRegistry(), new ApplicationOptions
    {
        Name = "rl",
        InitialDiagnostics = [diagnostic],
        FailOnCatalogErrors = true,
        Parser = CliArguments.ApplicationParser,
    });
    return await failed.RunAsync(args);
}
var jobs = new LocalJobs();
StartupTrace.Mark("store/jobs");
var secrets = new SecretServiceVault();
var promptBridge = HasFlag(args, "--json")
    && Environment.GetEnvironmentVariable("RL_PROMPT_STREAM") == "1";
var prompt = moduleWorker
    ? (IPrompt)new WorkerPrompt(WorkerPromptProtocol.IsInteractiveFromEnvironment())
    : promptBridge
        ? new JsonPrompt(Console.In, Console.Error)
        : TerminalPrompt.OnStandardError(args.TakeWhile(arg => arg != "--").Contains("--no-color"));
var host = new PluginHost(
    store,
    new AppEvents(),
    jobs,
    secrets,
    conflictDemand: new PromptConflictDemand(prompt),
    prompt: prompt);
using var fetcher = new HttpFetcher();
var reconciliation = new ReconciliationWorkflow(host, workspace, fetcher);
var playStats = new PlayStatsService(store);
// One durable session ledger for the CLI and the daemon. Leaving running children alive on
// disposal is what makes a detached launch outlive the process that started it; a supervised launch
// has already exited by then.
var processSessions = new LocalProcessSessions(
    Path.Combine(paths.RuntimeRoot, "processes"),
    leaveRunningOnDispose: true);
var processQuery = new SystemProcessQuery();
var launchOutputs = new LaunchSessionOutputStore(
    Path.Combine(paths.RuntimeRoot, "launch-outputs"));
var externalPlay = new ExternalPlaySessionRunner(
    playStats, playStats, processQuery,
    Path.Combine(paths.RuntimeRoot, "external-sessions"));
var managedProcesses = new ManagedProcessHost(processSessions);
var launchExtensions = new LaunchExtensionRegistry();
var launch = new LaunchWorkflow(
    host, workspace, reconciliation, playTracker: playStats, managedHost: managedProcesses,
    sessionOutputs: launchOutputs, extensions: launchExtensions);
using var http = new HttpClient();
// The pack-feed installer enforces its own redirect cap and scheme check, which needs a client
// that does not follow redirects behind its back. The shared client above keeps its defaults for
// the rest of the composition.
using var feedHttp = new HttpClient(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    ConnectTimeout = TimeSpan.FromSeconds(10),
});

var machineReadable = HasFlag(args, "--json");
// Machine progress goes to stderr. A pipeline (`rl --json ... | jq`) keeps stderr on the terminal,
// so silence there is a hang; emit by default when stdout is redirected, let RL_PROGRESS_STREAM
// choose explicitly in either direction.
var progressSetting = Environment.GetEnvironmentVariable("RL_PROGRESS_STREAM");
var progressStream = progressSetting == "1"
    || (progressSetting is null && Console.IsOutputRedirected);
IProgress<OperationProgress>? operationProgress = machineReadable
    ? progressStream ? new JsonOperationProgress(Console.Error) : null
    : new ConsoleOperationProgress(Console.Error);

static string LauncherVersion() =>
    $"{ProductVersion()} (module contract {ModuleContract.Version}; "
    + $"contracts {typeof(ModuleContract).Assembly.GetName().Version!.ToString(3)})";

// The assembly file version is numeric; the release identity may carry a prerelease suffix.
// Use the informational version and drop only the build metadata after '+'.
static string ProductVersion()
{
    var informational = typeof(Program).Assembly
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?
        .InformationalVersion;
    if (string.IsNullOrWhiteSpace(informational))
        return typeof(Program).Assembly.GetName().Version!.ToString(3);
    var plus = informational.IndexOf('+');
    return plus < 0 ? informational : informational[..plus];
}

void Add(PluginId id, IPlugin plugin, TrustLevel claimed, ModuleOrigin? origin = null)
    => host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed), origin);

Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
Add(
    ReCliPlugin.PluginId,
    new ReCliPlugin(
        host, workspace, fetcher, launch, processSessions, playStats, playStats, externalPlay),
    TrustLevel.Trusted);

var daemonGateway = new DaemonGateway(
    paths.DaemonSocket,
    paths.DaemonPid,
    new ProcessDaemonLauncher(
        Environment.ProcessPath ?? "rl",
        Path.Combine(paths.RuntimeRoot, "daemon.log"),
        portableRoot: paths.PortableRoot,
        profileRoot: paths.ProfileRoot));

// The daemon reloads this bag with every module generation: an old provider registry must not
// keep an old module assembly alive. A one-shot CLI builds it once and exits with the process.
ModuleServices CreateModuleServices(
    ProductSettingsService settings,
    bool daemonMode,
    ModuleTrustPolicy trust,
    ModuleRevocationList? revocations,
    string? revocationError,
    PluginHost? moduleHost = null,
    ReconciliationWorkflow? moduleReconciliation = null,
    LaunchWorkflow? moduleLaunch = null,
    LaunchExtensionRegistry? moduleLaunchExtensions = null)
{
    var services = new ModuleServices();
    if (moduleLaunchExtensions is not null)
        services.Provide(moduleLaunchExtensions);
    services.Provide(new ModuleHealthRegistry());
    services.Provide(new DynamicCommandSourceRegistry());
    services.Provide(new AccountProviderRegistry());
    services.Provide(new ShareGameRegistry());
    services.Provide(new ContentSortProviderRegistry());
    services.Provide(new PartyInviteRegistry());
    services.Provide(new ServerBrowserRegistry());
    services.Provide<IPackAdmission>(
        OfficialPackAdmission.Create(trust, revocations, revocationError));
    // One live registry per composition/generation. Modules register dynamic providers against it
    // during Register; the host seeds the static game contributions after the load succeeds.
    services.Provide<IGameStatusRegistry>(new GameStatusRegistry());
    services.Provide<IGameTargetRegistry>(
        new GameTargetRegistry(services.Require<IGameStatusRegistry>(), playStats));
    services.Provide<IGameTargetCheckpoints>(
        new GameTargetCheckpoints(
            services.Require<IGameTargetRegistry>(),
            services.Require<IGameStatusRegistry>(),
            Path.Combine(paths.Data, "target-checkpoints")));
    services.Provide(paths);
    services.Provide(workspace);
    services.Provide<IStore>((moduleHost ?? host).Store);
    services.Provide<IContentReferences>(
        new SaveContentReferences(() => (moduleHost ?? host).Store));
    services.Provide<ISettingsService>(settings);
    var updateWorkflow = new ContentUpdateWorkflow(
        services.Require<IGameStatusRegistry>(), settings);
    services.Provide(updateWorkflow);
    services.Provide<IContentUpdateGate>(updateWorkflow);
    var packWorkflow = new ContentPackWorkflow(services.Require<IGameStatusRegistry>());
    services.Provide(packWorkflow);
    var gameUpdates = new GameUpdateWorkflow(
        services.Require<IGameStatusRegistry>(), new GameUpdateSettings(settings));
    services.Provide(gameUpdates);
    services.Provide<IGameUpdateGate>(gameUpdates);
    services.Provide<IGameLaunchGate>(new LauncherLaunchGate(
        updateWorkflow,
        gameUpdates,
        new ContentDeploymentRecoveryGate(services.Require<IGameStatusRegistry>())));
    services.Provide<IJobs>(jobs);
    services.Provide(store);
    services.Provide(moduleReconciliation ?? reconciliation);
    services.Provide(moduleLaunch ?? launch);
    services.Provide<IPlayStats>(playStats);
    services.Provide<IPlayTracker>(playStats);
    services.Provide(daemonGateway);
    services.Provide(http);
    services.Provide(new ShareHttpClient(feedHttp));
    // Platform seams a game reads instead of calling System.Environment/Process directly. The
    // Re.Platform.Local adapters are host-owned and seeded once, like the store and job runner.
    services.Provide<TimeProvider>(TimeProvider.System);
    services.Provide<IPlatformEnvironment>(new SystemPlatformEnvironment());
    services.Provide<IPlatformPaths>(paths.ProfileRoot is not null
        ? SystemPlatformPaths.FromProfileRoot(paths)
        : paths.PortableRoot is null
            ? SystemPlatformPaths.FromEnvironment()
            : SystemPlatformPaths.FromPortableRoot(paths));
    services.Provide<IHostInfo>(
        new HostInfo(ResolveCommandExecutable(), paths, daemonMode));
    services.Provide<IProcessQuery>(processQuery);
    services.Provide<IProcessSessions>(processSessions);
    services.Provide<ILaunchSessionOutputs>(launchOutputs);
    services.Provide(launchOutputs);
    services.Provide<IExternalPlaySessions>(externalPlay);
    services.Provide(externalPlay);
    services.Provide<Re.Kernel.Contracts.IManagedProcessHost>(managedProcesses);
    services.Provide<IJavaRuntimeProbe>(new JavaVersionProbe());
    services.Provide(
        new ModuleOptions(
            daemonMode ? false : machineReadable,
            daemonMode ? null : operationProgress,
            ModuleConfiguration())
        {
            PromptBridge = daemonMode ? false : promptBridge,
            IsDaemon = daemonMode,
            GameProgress = operationProgress is null
                ? null
                : new GameProgressAdapter(operationProgress),
        });
    // Host-owned services are final before module code runs. A module may add a new key for another
    // module, but cannot replace paths, the product store, the job runner or account providers.
    services.Seal();
    return services;
}

// Bundled modules ride with the executable; user-installed modules live under durable data and
// survive a launcher upgrade. RL_MODULES remains a single-root development override.
var configuredModuleRoot = Environment.GetEnvironmentVariable("RL_MODULES");
var hasConfiguredModuleRoot = !string.IsNullOrWhiteSpace(configuredModuleRoot);
var moduleRoot = hasConfiguredModuleRoot
    ? Path.GetFullPath(configuredModuleRoot!)
    : paths.UserModules;
var bundledModuleRoot = Path.Combine(AppContext.BaseDirectory, "modules");
var productSettings = new ProductSettingsService(store, paths);
var settingsSnapshot = await productSettings.ListAsync(CancellationToken.None);
StartupTrace.Mark("settings");
string? Setting(string key) => settingsSnapshot.Settings
    .FirstOrDefault(item => string.Equals(item.Key, key, StringComparison.Ordinal))
    ?.Value;
var moduleTrust = ModuleTrustPolicy.FromEnvironment();
var storedTrustModeSetting = await productSettings.ReadStoredTrustModeAsync(CancellationToken.None);
ProductSettingsReadModel.WriteTrustMode(paths, storedTrustModeSetting);
if (Environment.GetEnvironmentVariable("RL_MODULE_TRUST_MODE") is null
    && storedTrustModeSetting is { Length: > 0 } storedTrustMode)
{
    moduleTrust = moduleTrust with
    {
        Mode = string.Equals(storedTrustMode, "pinned", StringComparison.OrdinalIgnoreCase)
            ? ModuleTrustMode.Pinned
            : ModuleTrustMode.Permissive,
    };
}
if (moduleTrust.PublicKeyPath is null)
    moduleTrust = moduleTrust with { PublicKeyPem = OfficialTrust.ModulePublicKeyPem };
if (moduleTrust.RevocationPublicKeyPath is null)
{
    moduleTrust = moduleTrust with
    {
        RevocationPublicKeyPem = OfficialTrust.RevocationPublicKeyPem,
    };
}
var registrySource = Setting(ProductSettingKeys.RegistryUrl);
// Revocation is an admission gate at startup and at every daemon generation reload, not only an
// audit command. Use the last verified document from the cache; never fetch on the hot path. Once
// a cache exists, a missing, stale or unreadable list refuses modules rather than silently running
// a withdrawn one.
var revocationCache = Path.Combine(paths.Cache, ModuleRevocationFeed.CacheFileName);
(ModuleRevocationList? List, string? Error) ReadRevocations()
{
    if (!File.Exists(revocationCache))
        return (null, null);

    ModuleTrustKeySet keys;
    string? keyError;
    if (moduleTrust.HasSeparateRevocationAnchor)
        keys = ModuleTrustVerifier.LoadRevocationKeys(moduleTrust, out keyError);
    else
        keys = ModuleTrustVerifier.LoadPolicyKeys(moduleTrust, out keyError);
    using (keys)
    {
        var list = ModuleRevocationList.LoadWithKeys(
            revocationCache,
            keys.Keys,
            keys.Error ?? keyError,
            TimeSpan.FromDays(moduleTrust.OfflineGraceDays),
            DateTimeOffset.UtcNow,
            out var error);
        return (list, error);
    }
}
var (startupRevocations, startupRevocationError) = ReadRevocations();
if (File.Exists(revocationCache) || moduleTrust.Mode == ModuleTrustMode.Pinned)
    moduleTrust = moduleTrust with { RequireRevocation = true };
if (startupRevocationError is not null)
    Console.Error.WriteLine($"module: revocation: {startupRevocationError}");

// One object owns the snapshot path, its freshness inputs and the live republish path. The shell
// frontend resolves the same profile from its environment; the revision marker covers catalog
// mutations (module install/trust mode) that leave no stable header input of their own.
var completionCache = new CompletionCache(
    paths, moduleRoot, bundledModuleRoot, moduleTrust, revocationCache);

var moduleDeployment = new ModuleDeployment(
    moduleRoot,
    moduleTrust,
    hasConfiguredModuleRoot ? [] : [bundledModuleRoot],
    string.IsNullOrWhiteSpace(registrySource) ? null : registrySource)
{
    RegistryTrustKeyPem = OfficialTrust.RegistryPublicKeyPem,
};

// A crash during a module mutation leaves a prepared delivery journal. Roll it back before any
// loader scans the roots, including game launches and daemon startup, so a half-moved set is never
// presented as installed.
var moduleRecovery = ModuleDelivery.Recover(moduleRoot, TimeSpan.FromSeconds(10));
if (moduleRecovery is not null)
{
    Console.Error.WriteLine(moduleRecovery);
    return 1;
}

// The daemon does not serve the CLI surface. It owns recovery, command children and module
// daemon handlers, so it enters its own loop before any module or product plugin is retained by
// this composition. That is what makes a generation swap able to unload the old assembly context.
if (DaemonInvocation.IsRun(args))
    return await RunDaemonAsync();

var moduleServices = CreateModuleServices(
    productSettings,
    daemonMode: false,
    moduleTrust,
    startupRevocations,
    startupRevocationError,
    moduleLaunchExtensions: launchExtensions);
StartupTrace.Mark("pre-load");
using var modules = LauncherModuleLoader.Load(
    moduleDeployment.LoadRoots,
    moduleServices,
    moduleTrust,
    revocations: startupRevocations,
    snapshotCacheRoot: Path.Combine(paths.Cache, "module-snapshots"),
    activeCommandRoot: ActiveCommandRoot(args));
StartupTrace.Mark("modules loaded");
// Passive readers pin the catalog generation derived only from admitted manifests. A failed
// publication leaves the previous generation in place and never blocks CLI startup.
var catalogSnapshot = ModuleCatalogProjection.Publish(paths, modules);
ModuleInventoryProjection.Publish(
    paths,
    moduleDeployment,
    modules,
    new ModuleInventoryProjectionInput(
        catalogSnapshot,
        startupRevocations,
        startupRevocationError));
moduleServices.Require<ModuleHealthRegistry>().Observe(modules);
ReportModuleDiagnostics(modules);
var accountProviders = moduleServices.Require<AccountProviderRegistry>();
foreach (var error in ModuleContributionApplication.ApplyAccountProviders(
    accountProviders, modules.AccountProviders, modules.Track))
{
    Console.Error.WriteLine($"module: {error}");
}
var shareGames = moduleServices.Require<ShareGameRegistry>();
foreach (var error in ModuleContributionApplication.ApplyShareGames(
    shareGames, modules.ShareGames, modules.Track))
{
    Console.Error.WriteLine($"module: {error}");
}
var contentSortProviders = moduleServices.Require<ContentSortProviderRegistry>();
foreach (var error in ModuleContributionApplication.ApplyContentSortProviders(
    contentSortProviders, modules.ContentSortProviders, modules.Track))
{
    Console.Error.WriteLine($"module: {error}");
}
ApplyLaunchExtensions(moduleServices, modules);
ApplyStoreIntegrations(moduleServices, modules);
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

// The platform-wide first-run surface: it reads every game status the modules contributed, so its
// table can tell a newcomer what to run next without the core naming a game.
Add(
    SettingsProductPlugin.Id,
    new SettingsProductPlugin(productSettings),
    TrustLevel.Trusted);

Add(
    UpdateProductPlugin.Id,
    new UpdateProductPlugin(
        new ProductUpdateService(
            http,
            paths,
            productSettings,
            currentVersion: ProductVersion(),
            daemonStatus: daemonGateway.StatusAsync,
            activeOperations: daemonGateway.ActiveOperationsAsync,
            restartDaemon: async token => await daemonGateway.RestartAsync(token)
                .ConfigureAwait(false),
            runningGameSessions: async token =>
                (await playStats.RunningAsync(token).ConfigureAwait(false)).Count)),
    TrustLevel.Trusted);

Add(
    PlatformStatusPlugin.Id,
    new PlatformStatusPlugin(
        gameStatuses,
        playStats,
        new PlatformStatusReadModelPublisher(
            PlatformStatusReadModelStore.ForPaths(paths),
            PlatformStatusReadModelPublisher.ActiveStatusOrigin,
            PlatformStatusReadModelStore.ScopeFor(paths),
            new PlatformStatusValidationContext(
                ProductVersion(),
                ModuleContract.Version.ToString(),
                catalogSnapshot?.Generation,
                moduleTrust.Mode.ToString()))),
    TrustLevel.Signed);

Add(
    OverviewProductPlugin.Id,
    new OverviewProductPlugin(
        gameStatuses,
        moduleServices.Find<IAccountDirectory>(),
        playStats),
    TrustLevel.Signed);
Add(
    GameTargetProductPlugin.Id,
    new GameTargetProductPlugin(
        moduleServices.Require<IGameTargetRegistry>(),
        moduleServices.Require<IGameTargetCheckpoints>()),
    TrustLevel.Signed);
Add(
    PlayStatsProductPlugin.Id,
    new PlayStatsProductPlugin(playStats, playStats, externalSessions: externalPlay),
    TrustLevel.Trusted);
Add(
    ServerBrowserProductPlugin.Id,
    new ServerBrowserProductPlugin(
        moduleServices.Require<ServerBrowserRegistry>()),
    TrustLevel.Signed);
Add(
    SaveProductPlugin.Id,
    new SaveProductPlugin(
        moduleServices.Require<IGameStatusRegistry>(),
        moduleServices.Require<IStore>(),
        moduleServices.Require<KernelWorkspace>()),
    TrustLevel.Trusted);
Add(
    ContentProductPlugin.Id,
    new ContentProductPlugin(
        moduleServices.Require<IGameStatusRegistry>(),
        moduleServices.Require<IGameTargetRegistry>(),
        moduleServices.Require<IGameTargetCheckpoints>(),
        operationProgress),
    TrustLevel.Signed);
Add(
    DiagnosticsProductPlugin.Id,
    new DiagnosticsProductPlugin(moduleServices.Require<IGameStatusRegistry>()),
    TrustLevel.Signed);
Add(
    CaptureProductPlugin.Id,
    new CaptureProductPlugin(moduleServices.Require<IGameStatusRegistry>()),
    TrustLevel.Signed);
Add(
    ContentCollectionProductPlugin.Id,
    new ContentCollectionProductPlugin(moduleServices.Require<IGameStatusRegistry>()),
    TrustLevel.Trusted);
Add(
    ContentArchiveProductPlugin.Id,
    new ContentArchiveProductPlugin(paths),
    TrustLevel.Trusted);
Add(
    ContentDownloadProductPlugin.Id,
    new ContentDownloadProductPlugin(
        new ContentDownloadQueue(Path.Combine(paths.Data, "downloads"), http)),
    TrustLevel.Trusted);
Add(
    ContentUpdatePolicyProductPlugin.Id,
    new ContentUpdatePolicyProductPlugin(moduleServices.Require<ContentUpdateWorkflow>()),
    TrustLevel.Signed);
Add(
    ContentPackProductPlugin.Id,
    new ContentPackProductPlugin(moduleServices.Require<ContentPackWorkflow>()),
    TrustLevel.Signed);
Add(
    GameUpdateProductPlugin.Id,
    new GameUpdateProductPlugin(moduleServices.Require<GameUpdateWorkflow>()),
    TrustLevel.Signed);
Add(
    DoctorProductPlugin.Id,
    DoctorProductPlugin.CreateProduction(
        workspace,
        paths.Store,
        [
            new GameCompositionDoctorProbe(gameStatuses),
            new ContentDeploymentDoctorProbe(gameStatuses),
            new CompletionCacheDoctorProbe(completionCache),
            .. modules.DoctorProbes,
        ],
        modules.Errors,
        modules.Modules.Count),
    TrustLevel.Signed);
Add(
    StorageProductPlugin.Id,
    new StorageProductPlugin(
        workspace.Store, workspace.AdditionalStoreRoots, workspace.StoreCapacities),
    TrustLevel.Trusted);
Add(
    BackupProductPlugin.Id,
    new BackupProductPlugin(paths, moduleServices.Require<IGameStatusRegistry>()),
    TrustLevel.Trusted);
Add(
    LegacyRootImportProductPlugin.Id,
    new LegacyRootImportProductPlugin(paths),
    TrustLevel.Trusted);
Add(
    RecipeFeedProductPlugin.Id,
    new RecipeFeedProductPlugin(
        paths,
        moduleServices.Find<IPackAdmission>(),
        feedHttp),
    TrustLevel.Trusted);
Add(
    TrustProductPlugin.Id,
    new TrustProductPlugin(),
    TrustLevel.Trusted);
Add(
    DaemonProductPlugin.Id,
    new DaemonProductPlugin(daemonGateway, machineReadable),
    TrustLevel.Signed);
Add(
    CommandCatalogPlugin.Id,
    new CommandCatalogPlugin(
        host,
        modules.AdmittedDynamicSources is { Count: > 0 } catalogSources
            ? catalogSources
            : null),
    TrustLevel.Signed);
Add(
    ModuleManagementPlugin.Id,
    new ModuleManagementPlugin(moduleDeployment, moduleServices, startupRevocations),
    TrustLevel.Trusted);
Add(
    AssetManagementPlugin.Id,
    new AssetManagementPlugin(moduleDeployment),
    TrustLevel.Trusted);
Add(
    CompletionCachePlugin.Id,
    new CompletionCachePlugin(completionCache),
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
        host.Attach(owner, handle);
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
        host.Attach(plugin, attachment);
    }
    catch (Exception exception) when (exception is InvalidOperationException
        or ArgumentException)
    {
        Console.Error.WriteLine(
            $"module: contribution owner '{plugin.Value}' rejected: {exception.Message}");
    }
}

await host.BuildAsync();
StartupTrace.Mark("host built");
moduleServices.Require<ModuleHealthRegistry>().ObserveHost(host, modules);
moduleServices.Require<ModuleHealthRegistry>().ObserveDiagnostics(host, modules);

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
var appOptions = new ApplicationOptions
{
    Name = "rl",
    Version = LauncherVersion(),
    Summary = PlatformStatusCommand.ApplicationSummary,
    Description = PlatformStatusCommand.ApplicationDescription,
    Parser = CliArguments.ApplicationParser,
    Help = HelpOptions.Compact with
    {
        Theme = new HelpTheme { Heading = "\u001b[1m", Term = "\u001b[1;34m", ShortForm = "\u001b[34m" },
        Renderer = LauncherGuide.CreateRenderer(modules.GameCommandRoots, modules.Modules.Count),
    },
};
if (moduleWorker)
{
    var worker = ReCliApplication.CreateIsolatedWorker(host, isolatedPluginIds, appOptions);
    return await worker.RunAsync();
}

// Platform groups come first: the surface keeps the first summary and rank for a duplicate
// name, so a module cannot relabel a host root by declaring the same group.
var groups = PlatformGroups()
    .Concat(modules.Groups.Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank)))
    .ToArray();
var isolatedInvoker = isolatedPluginIds.Count == 0 ? null : CreateIsolatedInvoker();

var app = ReCliApplication.Create(
    host,
    appOptions,
    groups,
    isolatedPluginIds,
    isolatedInvoker,
    dynamicSources);
completionCache.Attach(app);
// Passive help reads this bounded static surface without composing the host again. A failed
// capture or write leaves the active command and the previous snapshot untouched.
CommandSurfaceReadModelCapture.Publish(
    paths,
    host,
    groups,
    modules.GameCommandRoots,
    modules.Modules.Count,
    ProductVersion(),
    ModuleContract.Version.ToString(),
    catalogSnapshot?.Generation,
    moduleTrust.Mode.ToString());
StartupTrace.Mark("catalog");
var exitCode = await app.RunAsync(args);

// A shell completion request already paid to compose the catalog. If the installed snapshot is
// missing or stale, republish it from that same catalog so the next Tab uses the frontend. The
// cache owns its failure handling: a refresh must never change the completion already written.
if (CompletionCache.IsCompletionComplete(args))
{
    await completionCache.RefreshIfStaleAsync();
}

return exitCode;

// The framework's prescan stops at `--`; the composition must agree, or a token after `--`
// changes machine side effects without producing an envelope.
static bool HasFlag(string[] arguments, string flag) =>
    arguments.TakeWhile(arg => arg != "--").Contains(flag, StringComparer.Ordinal);

// The first positional token is the command root after the global switches have been removed.
// A module manifest can declare that root for lazy composition, allowing the loader to skip
// modules the command cannot reach. Home, help and host roots return null for the full set.
static string? ActiveCommandRoot(string[] arguments)
{
    foreach (var token in CliArguments.Scan(arguments).Remaining)
    {
        var argument = token.Text;
        if (string.Equals(argument, "--", StringComparison.Ordinal))
            break;
        if (argument.Length == 0 || argument[0] == '-')
            continue;
        return IsPlatformCommandRoot(argument) ? null : argument;
    }
    return null;
}

// Platform commands always compose every module: doctor probes, game cards and host surfaces
// must never be narrowed by a module-declared root. Module roots are the remaining names.
static bool IsPlatformCommandRoot(string root) =>
    PlatformCommandRoots.IsPlatform(root, PlatformGroups().Select(group => group.Name));

// A module reads its own deployment key from this bag; the composition root does not enumerate
// ecosystem names. Only launcher-owned prefixes are exposed, so unrelated shell secrets stay out.
static IReadOnlyDictionary<string, string> ModuleConfiguration()
{
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
    {
        if (entry.Key is not string key || entry.Value is not string value)
            continue;
        if (key.StartsWith("RELIB_", StringComparison.Ordinal)
            || key.StartsWith("RL_", StringComparison.Ordinal))
        {
            values[key] = value;
        }
    }
    return values;
}

// The daemon's operation kinds belong to modules. The core only owns the socket, journal and
// recovery; a submit with no claiming module is refused rather than guessed.
static IEnumerable<ReCliGroup> PlatformGroups() =>
[
    new("daemon", "Start, stop, and check the background operation daemon", 200),
    new("ops", "List the operations running in the daemon", 210),
    new("attach", "Follow a running background operation", 220),
    new("module", "List, install, verify, and remove launcher modules", 230),
    new("cache", "Inspect or rebuild launcher caches", 235),
    new("stats", "See play time, sessions and current activity", 240),
    new("storage", "Inspect and verify the kernel content store", 250),
    new("feed", "Install a signed game-pack feed", 260),
    new("backup", "Export or restore launcher data"),
    new("captures", "Browse game captures"),
    new("content", "Inspect game content and manage its updates"),
    new("saves", "Manage game saves"),
    new("session", "Inspect and control game sessions"),
    new("settings", "View and change launcher settings"),
    new("trust", "Inspect launcher trust policy"),
    new("update", "Check and manage launcher updates"),
    new("plan", "Inspect and apply a raw plan", 300),
    new("plugin", "Inspect loaded plugins", 310),
    new("journal", "Read the effect journal", 320),
    new("kernel", "Inspect the kernel workspace", 330),
];

async Task<int> RunDaemonAsync()
{
    Directory.CreateDirectory(paths.RuntimeRoot);
    if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(
            paths.RuntimeRoot,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    using var daemonCts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        daemonCts.Cancel();
    };
    using var sigterm = OperatingSystem.IsWindows()
        ? null
        : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            daemonCts.Cancel();
        });

    try
    {
        // Refuse before recovery touches the shared journal: a second `daemon run` must not echo the
        // live daemon's work and then discover the socket is taken.
        await DaemonServer.EnsureStartableAsync(
            paths.DaemonSocket, paths.DaemonPid, daemonCts.Token);
    }
    catch (DaemonAlreadyRunningException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 1;
    }

    // Recovery rewrites the shared ledger. Only the process that owns the startup lease may run
    // it, or a loser's recovery consumes the winner's in-flight rows before both bind the socket.
    using var startupLock = DaemonStartupLock.TryAcquire(
        paths.DaemonSocket, out var startupLockError);
    if (startupLock is null)
    {
        Console.Error.WriteLine(startupLockError);
        return 1;
    }

    // The daemon still needs the component-store shapes the ledger and command history write.
    // This plugin has no module or CLI dependency; registering it keeps the daemon composition
    // minimal without changing the store contract.
    Add(DaemonProductPlugin.Id, new DaemonProductPlugin(daemonGateway, machineReadable), TrustLevel.Signed);
    await host.BuildAsync();

    var ledger = new StoreOperationLedger(host.Store);
    var operations = new OperationEventHub();
    var sessionHost = new OperationSessionHost(ledger: ledger, events: operations);
    // Command execution lives here, in the one daemon that owns long work. The gRPC edge above only
    // forwards; it keeps no ledger and no child of its own. It shares the daemon's in-flight ledger so
    // an acknowledged session survives a crash as a row recovery can surface.
    await using var commandHost = CommandSessionHost.WithLedger(
        ResolveCommandExecutable(),
        operations,
        history: new StoreCommandHistory(host.Store),
        ledger: ledger);

    // Restore durable terminal command history before recovery seeds the ledger's interrupted rows:
    // a command that actually completed keeps its real outcome and is never resurrected as
    // recovery-required just because the crash landed between its history write and row delete.
    await commandHost.RestoreHistoryAsync(daemonCts.Token).ConfigureAwait(false);

    await DaemonRecovery.RunAsync(
        ledger,
        sessionHost,
        async token =>
        {
            await using var session = new KernelSession(workspace, []);
            var report = await session.RecoverAsync(token);
            if (report.Steps.Count == 0)
                return null;
            var summary = $"recovered {report.Steps.Count} step(s)";
            return report.Quarantined.Count > 0
                ? $"{summary}, {report.Quarantined.Count} need attention"
                : summary;
        },
        daemonCts.Token,
        commandHost);

    // Only daemon handlers matter here, but their plugins still need a host for components,
    // exports and workflow services. That host is generation-scoped: dropping it after
    // deactivation is what releases the module objects the unloaded load context roots.
    var initialGeneration = await LoadDaemonGenerationAsync();
    await using var generation = new DaemonModuleHost(initialGeneration, LoadDaemonGenerationAsync);

    while (true)
    {
        using var schedulerCts = CancellationTokenSource.CreateLinkedTokenSource(
            daemonCts.Token);
        var scheduler = RunScheduledUpdatesAsync(generation.Services, schedulerCts.Token);
        var server = new DaemonServer(
            sessionHost,
            (request, token) => ResolveSubmit(generation.Modules, request, token),
            operations,
            commandHost);
        try
        {
            await server.RunAsync(paths.DaemonSocket, daemonCts.Token, paths.DaemonPid);
        }
        catch (OperationCanceledException)
        {
            // A stop request or signal tore down the accept loop; that is the graceful shutdown.
        }
        catch (DaemonAlreadyRunningException ex)
        {
            // A live daemon owns the socket and its pid file; this process never touched either.
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        finally
        {
            // The scheduler holds the generation's services. Stop it before the generation is
            // released, or a reload would leave a timer reading unloaded module objects.
            schedulerCts.Cancel();
            try
            {
                await scheduler;
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (!server.ReloadRequested)
            break;

        // The old server has drained command and operation sessions and released the socket and
        // pid file. Load the next generation before swapping so a load failure leaves the old
        // handlers in place until this process exits.
        await generation.ReloadAsync();
        Console.Error.WriteLine(
            $"daemon: reloaded module generation ({generation.Modules.Modules.Count} module(s))");
    }
    return 0;
}

async Task RunScheduledUpdatesAsync(ModuleServices services, CancellationToken ct)
{
    // Give the daemon one minute to finish recovery and module activation, then evaluate the
    // durable policies. `always` is the only mode this loop picks up; high-priority also runs
    // here, while on-launch stays on the game's launch path.
    try
    {
        await Task.Delay(TimeSpan.FromMinutes(1), ct);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var updates = services.Require<ContentUpdateWorkflow>();
                await updates.RunDueAsync(confirmed: true, ct: ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (ContentUpdateException exception) when (
                exception.Code is ContentUpdateErrorCodes.NoCapability or ContentUpdateErrorCodes.NotOwned)
            {
                // No Rook-owned updater is installed; the periodic pass stays silent.
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"daemon: update policy: {exception.Message}");
            }

            await Task.Delay(TimeSpan.FromHours(6), ct);
        }
    }
    catch (OperationCanceledException) when (ct.IsCancellationRequested)
    {
    }
}

async Task<DaemonModuleHost.Generation> LoadDaemonGenerationAsync()
{
    var moduleHost = new PluginHost(
        store,
        new AppEvents(),
        jobs,
        secrets,
        conflictDemand: new PromptConflictDemand(prompt),
        prompt: prompt);
    // Every host gets the vocabulary points before module plugins: a daemon handler routes
    // launch and reconciliation through SubjectRouter, which asks for these extension points
    // unconditionally. Core plugins are registered first so a module that claims a core id is
    // the duplicate the module loop can reject, not an uncaught collision later.
    moduleHost.AddPlugin(
        PlatformVocabularyPlugin.PluginId,
        new PlatformVocabularyPlugin(),
        TrustLevel.Trusted);
    moduleHost.AddPlugin(
        PlayStatsProductPlugin.Id,
        new PlayStatsProductPlugin(
            playStats, playStats, daemon: true, externalSessions: externalPlay),
        TrustLevel.Trusted);
    var moduleReconciliation = new ReconciliationWorkflow(moduleHost, workspace, fetcher);
    var moduleLaunchExtensions = new LaunchExtensionRegistry();
    var moduleLaunch = new LaunchWorkflow(
        moduleHost,
        workspace,
        moduleReconciliation,
        playTracker: playStats,
        managedHost: managedProcesses,
        defaultDetach: true,
        sessionOutputs: launchOutputs,
        extensions: moduleLaunchExtensions);
    // A reload is a new admission decision. Re-read the verified revocation cache so a module
    // withdrawn since startup cannot enter the next generation on the startup snapshot.
    var (revocations, revocationError) = ReadRevocations();
    if (revocationError is not null)
        Console.Error.WriteLine($"module: revocation: {revocationError}");
    var generationTrust = File.Exists(revocationCache)
        || moduleTrust.Mode == ModuleTrustMode.Pinned
        ? moduleTrust with { RequireRevocation = true }
        : moduleTrust;
    var services = CreateModuleServices(
        productSettings,
        daemonMode: true,
        generationTrust,
        revocations,
        revocationError,
        moduleHost: moduleHost,
        moduleReconciliation: moduleReconciliation,
        moduleLaunch: moduleLaunch,
        moduleLaunchExtensions: moduleLaunchExtensions);
    var loaded = LauncherModuleLoader.Load(
        moduleDeployment.LoadRoots,
        services,
        generationTrust,
        revocations: revocations,
        snapshotCacheRoot: Path.Combine(paths.Cache, "module-snapshots"));
    // Each daemon generation is a fresh admission decision. Publish its data-only catalog too,
    // retaining the previous generation when the projection or write cannot complete.
    var catalogSnapshot = ModuleCatalogProjection.Publish(paths, loaded);
    ModuleInventoryProjection.Publish(
        paths,
        moduleDeployment,
        loaded,
        new ModuleInventoryProjectionInput(
            catalogSnapshot,
            revocations,
            revocationError));
    ReportModuleDiagnostics(loaded);
    try
    {
        var accountProviders = services.Require<AccountProviderRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyAccountProviders(
            accountProviders, loaded.AccountProviders, loaded.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
        var shareGames = services.Require<ShareGameRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyShareGames(
            shareGames, loaded.ShareGames, loaded.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
        var contentSortProviders = services.Require<ContentSortProviderRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyContentSortProviders(
            contentSortProviders, loaded.ContentSortProviders, loaded.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
        ApplyLaunchExtensions(services, loaded);
        ApplyStoreIntegrations(services, loaded);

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

        // Each daemon generation owns a fresh registry; a static game module contribution is
        // seeded alongside the providers its modules registered during Register.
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

        await moduleHost.BuildAsync();
        services.Require<ModuleHealthRegistry>().ObserveHost(moduleHost, loaded);
        services.Require<ModuleHealthRegistry>().ObserveDiagnostics(moduleHost, loaded);

        return new DaemonModuleHost.Generation(loaded, moduleHost, services);
    }
    catch
    {
        loaded.Dispose();
        throw;
    }
}

// The daemon re-enters itself for every command, exactly as the CLI invocation a person would type.
// ROOK_RL wins so a development build can point at a published binary; otherwise the running
// executable is the launcher core, except under `dotnet run`, where it is the host and not `rl`.
// A worker is the same binary or, under `dotnet run`, the driver plus this entry assembly.
// ROOK_RL wins so a development build can point both the daemon and the worker at a
// published binary.
ICommandInvoker CreateIsolatedInvoker()
{
    var rootArguments = paths.ProfileRoot is { } profileRoot
        ? new[] { "--profile", profileRoot }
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
            prompt.IsInteractive ? "1" : "0";
        return start;
    }

    ProcessInvoker CreateWorkerInvoker(string executable, IReadOnlyList<string> arguments)
        => new(ReCliApplication.IsolatedWorkerName, WorkerStart(executable, arguments))
        {
            HostCallHandler = (method, payload, ct) =>
                WorkerPromptProtocol.HandleAsync(prompt, method, payload, ct),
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

string ResolveCommandExecutable()
{
    var configured = Environment.GetEnvironmentVariable("ROOK_RL");
    if (!string.IsNullOrWhiteSpace(configured))
        return configured!;
    var process = Environment.ProcessPath;
    if (process is not null
        && !string.Equals(
            Path.GetFileNameWithoutExtension(process), "dotnet", StringComparison.OrdinalIgnoreCase))
        return process;
    return "rl";
}

void ReportModuleDiagnostics(LauncherModuleSet set)
{
    if (moduleWorker)
        return;
    foreach (var error in set.Errors)
        Console.Error.WriteLine($"module: {error}");
    foreach (var warning in set.Warnings)
        Console.Error.WriteLine($"module: warning: {warning}");
}

void ApplyLaunchExtensions(ModuleServices services, LauncherModuleSet modules)
{
    var registry = services.Require<LaunchExtensionRegistry>();
    foreach (var extension in modules.LaunchExtensions)
    {
        try
        {
            modules.Track(registry.AddWithOwner(extension));
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or ArgumentException)
        {
            Console.Error.WriteLine(
                $"module: launch extension '{extension.Id}' rejected: {exception.Message}");
        }
    }
}

void ApplyStoreIntegrations(ModuleServices services, LauncherModuleSet modules)
{
    var registry = services.Require<StoreIntegrationRegistry>();
    foreach (var integration in modules.StoreIntegrations)
    {
        try
        {
            modules.Track(registry.AddWithOwner(integration));
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or ArgumentException)
        {
            Console.Error.WriteLine(
                $"module: store integration '{integration.Kind}' rejected: {exception.Message}");
        }
    }
}

static async Task<SubmitResolution> ResolveSubmit(
    LauncherModuleSet modules, DaemonRequest request, CancellationToken token)
{
    if (string.IsNullOrWhiteSpace(request.Kind))
        return SubmitResolution.Refuse("a submit needs an operation kind");
    if (request.Kind == "probe")
    {
        var seconds = int.TryParse(request.Target, out var value)
            ? Math.Clamp(value, 1, 60)
            : 3;
        return SubmitResolution.Accept(new SubmitSpec(
            "daemon:probe",
            "Daemon attach probe",
            async (progress, token) =>
            {
                for (var second = 1; second <= seconds; second++)
                {
                    progress.Report(new OperationProgress(
                        "daemon:probe",
                        OperationStatus.Running,
                        $"probe {second}/{seconds}",
                        $"probe {second}/{seconds}",
                        second / (double)seconds,
                        0,
                        0,
                        0,
                        0));
                    await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                }
                return new OperationTerminal(OperationStatus.Succeeded);
            }));
    }
    return modules.DaemonHandlers.TryGetValue(request.Kind, out var handler)
        ? await handler(request, token)
        : SubmitResolution.Refuse($"no module provides operation kind '{request.Kind}'");
}


/// <summary>Maps a module's neutral progress snapshot onto the operation view the CLI and daemon
/// already render. The operation id is the module phase, not a fake kernel operation.</summary>
internal sealed class GameProgressAdapter(IProgress<OperationProgress> sink)
    : IProgress<GameProgress>
{
    private const string ModuleOperation = "module";

    public void Report(GameProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        sink.Report(new OperationProgress(
            ModuleOperation,
            OperationStatus.Running,
            value.StageKey,
            value.Stage,
            value.Fraction,
            value.CompletedItems,
            value.TotalItems,
            value.CompletedBytes,
            value.TotalBytes,
            value.CurrentItem,
            value.Summary));
    }
}
