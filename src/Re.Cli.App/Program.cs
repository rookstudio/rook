using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.App;
using Re.Cli.Commands;
using Re.Host;
using Re.Kernel;
using Re.Modules;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Re.Product;
using Re.Product.Sharing;
using Respect.CommandLine;
using System.Runtime.InteropServices;

// The platform composition root. It knows the host, the kernel, the daemon and the module contract;
// it knows no game. Game commands and ecosystems arrive as startup modules discovered under
// `modules/`, or through RL_MODULES for a development build.
var paths = ProductPaths.FromEnvironment();
var workspace = new KernelWorkspace(paths.KernelWorkspace);
var store = new SqliteAppStore(paths.Store);
var jobs = new LocalJobs();
var secrets = new SecretServiceVault();
var promptBridge = args.Contains("--json", StringComparer.Ordinal)
    && Environment.GetEnvironmentVariable("RL_PROMPT_STREAM") == "1";
var host = new PluginHost(
    store,
    new AppEvents(),
    jobs,
    secrets,
    prompt: promptBridge
        ? new JsonPrompt(Console.In, Console.Error)
        : new TerminalPrompt(Console.In, Console.Error));
var context = new GameContextResolver(store, paths.Config);
using var fetcher = new HttpFetcher();
var reconciliation = new ReconciliationWorkflow(host, workspace, fetcher);
var launch = new LaunchWorkflow(host, workspace, reconciliation);
using var http = new HttpClient();

var machineReadable = args.Contains("--json", StringComparer.Ordinal);
var progressStream = Environment.GetEnvironmentVariable("RL_PROGRESS_STREAM") == "1";
IProgress<OperationProgress>? operationProgress = machineReadable
    ? progressStream ? new Re.Product.JsonOperationProgress(Console.Error) : null
    : new ConsoleOperationProgress(Console.Error);

void Add(PluginId id, IPlugin plugin, TrustLevel claimed)
    => host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed));

Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
Add(
    ReCliPlugin.PluginId,
    new ReCliPlugin(host, context, workspace, fetcher),
    TrustLevel.Trusted);

var daemonGateway = new DaemonGateway(
    paths.DaemonSocket,
    paths.DaemonPid,
    new ProcessDaemonLauncher(
        Environment.ProcessPath ?? "rl",
        Path.Combine(paths.RuntimeRoot, "daemon.log")));

var moduleServices = new ModuleServices();
moduleServices.Provide(new AccountProviderRegistry());
moduleServices.Provide(new ShareGameRegistry());
moduleServices.Provide(paths);
moduleServices.Provide(workspace);
moduleServices.Provide<IStore>(host.Store);
moduleServices.Provide<IJobs>(jobs);
moduleServices.Provide(store);
moduleServices.Provide(reconciliation);
moduleServices.Provide(launch);
moduleServices.Provide(daemonGateway);
moduleServices.Provide(http);
moduleServices.Provide(
    new ModuleOptions(machineReadable, operationProgress, ModuleConfiguration())
    {
        PromptBridge = promptBridge,
        IsDaemon = args is ["daemon", "run", ..],
    });
// Host-owned services are final before module code runs. A module may add a new key for another
// module, but cannot replace paths, the product store, the job runner or account providers.
moduleServices.Seal();

// Bundled modules ride with the executable; user-installed modules live under durable data and
// survive a launcher upgrade. RL_MODULES remains a single-root development override.
var configuredModuleRoot = Environment.GetEnvironmentVariable("RL_MODULES");
var hasConfiguredModuleRoot = !string.IsNullOrWhiteSpace(configuredModuleRoot);
var moduleRoot = hasConfiguredModuleRoot
    ? Path.GetFullPath(configuredModuleRoot!)
    : paths.UserModules;
var bundledModuleRoot = Path.Combine(AppContext.BaseDirectory, "modules");
var moduleTrust = ModuleTrustPolicy.FromEnvironment();
var moduleDeployment = new ModuleDeployment(
    moduleRoot,
    moduleTrust,
    hasConfiguredModuleRoot ? [] : [bundledModuleRoot]);
var modules = LauncherModuleLoader.Load(
    moduleDeployment.LoadRoots,
    moduleServices,
    moduleTrust);
foreach (var error in modules.Errors)
    Console.Error.WriteLine($"module: {error}");
try
{
    var accountProviders = moduleServices.Require<AccountProviderRegistry>();
    foreach (var provider in modules.AccountProviders)
        accountProviders.Register(provider);
}
catch (Exception exception) when (exception is InvalidOperationException
    or ArgumentException)
{
    Console.Error.WriteLine($"module: account provider rejected: {exception.Message}");
}
try
{
    var shareGames = moduleServices.Require<ShareGameRegistry>();
    foreach (var game in modules.ShareGames)
        shareGames.Add(game);
}
catch (Exception exception) when (exception is InvalidOperationException
    or ArgumentException)
{
    Console.Error.WriteLine($"module: share adapter rejected: {exception.Message}");
}
foreach (var (id, plugin) in modules.Plugins)
    Add(id, plugin, TrustLevel.Signed);

// The platform-wide first-run surface: it reads every readiness report the modules contributed,
// so its table can tell a newcomer what to run next without the core naming a game.
Add(
    PlatformStatusPlugin.Id,
    new PlatformStatusPlugin(modules.Readiness, modules.LauncherGames),
    TrustLevel.Signed);

Add(
    OverviewProductPlugin.Id,
    new OverviewProductPlugin(
        modules.LauncherGames,
        modules.Readiness,
        moduleServices.Find<IAccountDirectory>()),
    TrustLevel.Signed);
Add(
    DoctorProductPlugin.Id,
    DoctorProductPlugin.CreateProduction(
        workspace,
        paths.Store,
        modules.DoctorProbes,
        modules.Errors,
        modules.Modules.Count),
    TrustLevel.Signed);
Add(
    DaemonProductPlugin.Id,
    new DaemonProductPlugin(daemonGateway, machineReadable),
    TrustLevel.Signed);
Add(
    CommandCatalogPlugin.Id,
    new CommandCatalogPlugin(host),
    TrustLevel.Signed);
Add(
    ModuleManagementPlugin.Id,
    new ModuleManagementPlugin(moduleDeployment, moduleServices),
    TrustLevel.Trusted);

await host.BuildAsync();

// Hidden subcommand: `rl daemon run` is the daemon itself. It shares this composition root, then
// serves the socket instead of running a one-shot command.
if (args is ["daemon", "run", ..])
    return await RunDaemonAsync();

var groups = modules.Groups
    .Select(group => new ReCliGroup(group.Name, group.Summary, group.Rank))
    .Concat(PlatformGroups())
    .ToArray();
var app = ReCliApplication.Create(
    host,
    new ApplicationOptions
    {
        Name = "rl",
        Summary = PlatformStatusCommand.ApplicationSummary,
        Description = PlatformStatusCommand.ApplicationDescription,
        Help = HelpOptions.Compact,
    },
    groups);
return await app.RunAsync(args);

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
    new("plan", "Low-level: inspect and apply a raw plan (diagnostic)", 300),
    new("plugin", "Low-level: list loaded plugins (diagnostic)", 310),
    new("journal", "Low-level: read the effect journal (diagnostic)", 320),
    new("kernel", "Low-level: kernel workspace tools (diagnostic)", 330),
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
    using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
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

    var ledger = new StoreOperationLedger(host.Store);
    var sessionHost = new OperationSessionHost(ledger: ledger);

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
        daemonCts.Token);

    var server = new DaemonServer(sessionHost, ResolveSubmit);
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
    return 0;
}

async Task<SubmitResolution> ResolveSubmit(DaemonRequest request, CancellationToken token)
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
