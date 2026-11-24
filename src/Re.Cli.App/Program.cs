using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Application.Doctor;
using Re.Application.Execution;
using Re.Application.Operations;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.App;
using Re.Eco.Horizon;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Respect.CommandLine;
using System.Runtime.InteropServices;

// Production composition root. Product state, jobs and credentials are durable platform services;
// samples remain test fixtures and are deliberately absent from the shipping executable.
var paths = ProductPaths.FromEnvironment();
var workspace = new KernelWorkspace(paths.KernelWorkspace);
var store = new SqliteAppStore(paths.Store);
var jobs = new LocalJobs();
var host = new PluginHost(
    store,
    new AppEvents(),
    jobs,
    new SecretServiceVault(),
    prompt: new TerminalPrompt(Console.In, Console.Error));
var context = new GameContextResolver(store, paths.Config);
var accounts = new MinecraftAccountRepository(store);
// The daemon resolves instance names to ids out of band, so it must read them through the host's
// migration-aware store — the same enveloped rows the Minecraft plugin writes. Built on the raw
// store the lookup finds nothing, because every component is persisted under a StoredComponent
// envelope. The registry only reads at submit time, long after BuildAsync has registered the
// instance component on this store.
var instances = new MinecraftInstanceRegistry(host.Store);
using var fetcher = new HttpFetcher();
var reconciliation = new ReconciliationWorkflow(host, workspace, fetcher);
var launch = new LaunchWorkflow(host, workspace, reconciliation);
using var authHttp = new HttpClient();
// Public device-code client identifiers, not secrets: they name the launcher to the identity
// provider, carry no credential, and ship in every desktop launcher's binary. Baked in so login
// works out of the box; an env var overrides for a deployment that registered its own client. The
// CurseForge key below stays env-only by contrast, because it is an actual secret.
var microsoftClientId = Environment.GetEnvironmentVariable("RELIB_MICROSOFT_CLIENT_ID") is { Length: > 0 } microsoftEnv
    ? microsoftEnv
    : "6da3e803-e7d0-4b38-bc0b-e452d542fe46";
var elyByClientId = Environment.GetEnvironmentVariable("RELIB_ELYBY_CLIENT_ID") is { Length: > 0 } elyByEnv
    ? elyByEnv
    : "relauncher2";
var microsoft = new MicrosoftAccountLoginProvider(authHttp, microsoftClientId);
var microsoftRefresh = new MicrosoftAccountRefreshProvider(authHttp, microsoftClientId);
var elyBy = new ElyByAccountLoginProvider(authHttp, elyByClientId);
var elyByRefresh = new ElyByAccountRefreshProvider(authHttp, elyByClientId);
// A live speed/ETA view is drawn on standard error while an operation runs. Under --json the
// envelope owns standard output and nothing human is drawn, so the view is simply not attached; the
// same typed result still travels through the machine-readable path.
var machineReadable = args.Contains("--json", StringComparer.Ordinal);
var operationProgress = machineReadable
    ? null
    : new ConsoleOperationProgress(Console.Error);

// Every registration goes through PlatformTrust.Clamp: the host takes the caller's word for a trust
// tier, so the root is the last place a wrong claim is bounded.
void Add(PluginId id, IPlugin plugin, TrustLevel claimed)
    => host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed));

Add(PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
Add(
    ReCliPlugin.PluginId,
    new ReCliPlugin(host, context, workspace, fetcher),
    TrustLevel.Trusted);
Add(
    DoctorProductPlugin.Id,
    DoctorProductPlugin.CreateProduction(
        workspace, paths.Store, paths.MinecraftMetadataCache,
        // Ecosystem probes read the same durable store the product opens; the platform doctor stays
        // ignorant of Minecraft's descriptor shape and receives only neutral instance health facts.
        [
            new InstanceStorageDoctorProbe(new MinecraftInstanceInventoryInspection(store)),
            new JavaRuntimeDoctorProbe(new MinecraftInstanceInventoryInspection(store)),
            new ContentGenerationDoctorProbe(new MinecraftInstanceInventoryInspection(store)),
        ]),
    TrustLevel.Signed);
var minecraft = new MinecraftPlugin(
    http: null,
    metadata: null,
    metadataCache: paths.MinecraftMetadataCache,
    // CurseForge's API refuses an unkeyed caller, so the provider ships only when a deployment
    // configured a key — the same deployment-configured shape Microsoft login uses.
    curseForgeApiKey: Environment.GetEnvironmentVariable("RELIB_CURSEFORGE_API_KEY"));
Add(MinecraftPlugin.Id, minecraft, TrustLevel.Signed);

// Horizon is a second real ecosystem, not another Minecraft surface. rl owns its installation,
// public-file preparation, instances and session projection; no horizon-launcher is needed.
var horizonLayout = new HorizonLayout(Path.Combine(paths.Data, "sunrise"));
var horizonState = new HorizonState(horizonLayout);
using var horizonHttp = new HttpClient();
var horizonInstaller = new HorizonInstaller(horizonLayout, horizonHttp);
var horizonPreparation = new HorizonPreparation(horizonLayout, horizonHttp);
var horizonLauncher = new HorizonLocalLauncher(
    horizonLayout, horizonState, horizonInstaller);
var horizonSessions = new HorizonPlatformSessions(
    accounts,
    () => host.SecretsFor(AccountProductPlugin.Id),
    microsoftRefresh);
var horizon = new HorizonPlugin(
    horizonLauncher,
    new HorizonGameLocator(horizonLayout.Root, horizonLayout.GameHome),
    horizonSessions);
Add(HorizonPlugin.Id, horizon, TrustLevel.Signed);
Add(
    HorizonProductPlugin.Id,
    new HorizonProductPlugin(
        horizonLauncher,
        launch,
        horizonSessions,
        horizonInstaller,
        horizonPreparation,
        horizonState,
        operationProgress),
    TrustLevel.Signed);

Add(
    VersionProductPlugin.Id,
    new VersionProductPlugin(minecraft),
    TrustLevel.Signed);
Add(
    StatusProductPlugin.Id,
    new StatusProductPlugin(accounts, paths.Data),
    TrustLevel.Signed);
// Skin previews are a human affordance: under --json the envelope owns stdout and nothing is drawn,
// so the cache is simply not wired and account listings never touch the texture network.
using var skinHttp = new HttpClient();
var skins = machineReadable
    ? null
    : new MinecraftSkinCache(skinHttp, paths.AccountSkinCache);
// Instance icons are the same human affordance: under --json nothing is drawn, so the store is not
// wired and neither a listing nor an import synthesizes or extracts an icon.
var icons = machineReadable
    ? null
    : new InstanceIconStore(paths.InstanceIconCache);
// The daemon is the launcher's own helper process, addressed over a Unix domain socket. The
// gateway is the client side (start/stop/status/attach and the --background submit); the same
// socket is served by the hidden `daemon run` subcommand below. It is built before the product
// plugins so the mod and pack surfaces can offer their own --background submit.
var daemonGateway = new DaemonGateway(
    paths.DaemonSocket,
    paths.DaemonPid,
    new ProcessDaemonLauncher(Environment.ProcessPath ?? "rl"));
Add(
    ModProductPlugin.Id,
    new ModProductPlugin(minecraft, reconciliation, operationProgress, daemonGateway, machineReadable),
    TrustLevel.Signed);
Add(
    PackProductPlugin.Id,
    new PackProductPlugin(
        minecraft, reconciliation, workspace, operationProgress, icons, daemonGateway, machineReadable),
    TrustLevel.Signed);
Add(
    SnapshotProductPlugin.Id,
    new SnapshotProductPlugin(minecraft, workspace),
    TrustLevel.Signed);
Add(
    StoreProductPlugin.Id,
    new StoreProductPlugin(minecraft, workspace),
    TrustLevel.Signed);
Add(
    AccountProductPlugin.Id,
    new AccountProductPlugin(
        accounts, reconciliation, launch, microsoft, microsoftRefresh, elyBy, elyByRefresh,
        minecraft.JavaRuntimeFacade, operationProgress, skins, icons, daemonGateway, machineReadable,
        deleteStorage: (instance, ct) =>
            InstanceStorageDeletion.DeleteAsync(workspace, instance, ct)),
    TrustLevel.Signed);
Add(
    DaemonProductPlugin.Id,
    new DaemonProductPlugin(daemonGateway, machineReadable),
    TrustLevel.Signed);
await host.BuildAsync();

// Hidden subcommand: `rl daemon run` is the daemon itself. It shares this composition root, then
// serves the socket instead of running a one-shot command, so the daemon is the same rl binary.
if (args is ["daemon", "run", ..])
    return await RunDaemonAsync();

var app = ReCliApplication.Create(
    host, new ApplicationOptions { Name = "rl", Help = HelpOptions.Compact });
return await app.RunAsync(args);

// Serves long operations over the socket until a stop request or a termination signal. Reconciliation
// is resolved fresh per submit against a session-scoped progress sink, so every attached view sees
// the same stream the running work reports.
async Task<int> RunDaemonAsync()
{
    Directory.CreateDirectory(paths.RuntimeRoot);
    if (!OperatingSystem.IsWindows())
        File.SetUnixFileMode(
            paths.RuntimeRoot,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    await File.WriteAllTextAsync(paths.DaemonPid, Environment.ProcessId.ToString());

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

    var ledger = new StoreOperationLedger(host.Store);
    var sessionHost = new OperationSessionHost(ledger: ledger);

    // Before serving, close out whatever the previous daemon left in flight: run the kernel's
    // effect-level recovery once, then surface each interrupted operation as needing attention. This
    // reconciles the interrupted effects; it does not resume a reconcile from its middle.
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
        await server.RunAsync(paths.DaemonSocket, daemonCts.Token);
    }
    catch (OperationCanceledException)
    {
        // A stop request or signal tore down the accept loop; that is the graceful shutdown.
    }
    finally
    {
        try
        {
            File.Delete(paths.DaemonPid);
        }
        catch (IOException)
        {
            // The pid file may already be gone; nothing depends on its removal succeeding.
        }
    }
    return 0;
}

// Turns a neutral submit (kind + target instance) into real reconciliation work, resolving the
// instance name to an id before the operation is acked. install/repair reconcile the whole instance
// and carry no post-apply confirm; mod/pack/java reconcile the same target and, on a full success,
// promote the pending revision the CLI recorded during its local prepare — the same confirm the
// foreground adapters issue in-process, moved across the socket unchanged.
async Task<SubmitResolution> ResolveSubmit(DaemonRequest request, CancellationToken token)
{
    var repair = request.Kind == "repair";
    var install = request.Kind == "install";
    var confirmKind = request.Kind is "mod" or "pack" or "java";
    if (!repair && !install && !confirmKind)
        return SubmitResolution.Refuse($"unknown operation kind '{request.Kind}'");
    if (string.IsNullOrWhiteSpace(request.Target))
        return SubmitResolution.Refuse("a submit needs a target instance");
    // A confirm kind cannot promote a generation it was not told, so refuse an ill-formed submit
    // before it is acked rather than reconciling and then failing to confirm.
    if (confirmKind && request is not { Revision: not null, Generation: not null })
        return SubmitResolution.Refuse(
            $"a {request.Kind} submit needs the pending revision and generation");

    var subject = await instances.GetAsync(request.Target, token);
    if (subject is null)
        return SubmitResolution.Refuse($"no instance '{request.Target}'");

    var applyRequest = new ReconciliationApplyRequest(
        new ReconciliationTarget(subject.Id, MinecraftPlugin.Kind),
        DaemonSourceConsent(request.AllowSources),
        []);
    var (operationId, title) = request.Kind switch
    {
        "repair" => ($"instance:repair:{subject.Id}", "Repair " + subject.DisplayName),
        "install" => ($"instance:install:{subject.Id}", "Install " + subject.DisplayName),
        "mod" => ($"mod:apply:{subject.Id}", "Update mods on " + subject.DisplayName),
        "pack" => ($"pack:import:{subject.Id}", "Import pack into " + subject.DisplayName),
        _ => ($"java:install:{subject.Id}", "Install Java for " + subject.DisplayName),
    };

    return SubmitResolution.Accept(new SubmitSpec(operationId, title, async (progress, runToken) =>
    {
        var orchestrator = new OperationOrchestrator(jobs, progress: progress);
        var workflow = new ReconciliationOperationWorkflow(orchestrator, reconciliation);
        var result = repair
            ? await workflow.RepairAsync(operationId, applyRequest, runToken)
            : await workflow.InstallAsync(operationId, applyRequest, runToken);

        // Promote the pending revision only on a fully-applied reconcile, exactly as the foreground
        // adapters do; a refused or partial apply leaves the pending untouched so a launch still
        // refuses an unmaterialized generation. A throwing confirm surfaces as a failed terminal.
        if (confirmKind
            && result.IsSuccess
            && result.Value is { Succeeded: true }
            && request is { Revision: { } revision, Generation: { } generation })
        {
            switch (request.Kind)
            {
                case "mod":
                    await minecraft.CreateModRegistry(host.Store)
                        .ConfirmAppliedAsync(subject.Id, revision, generation, runToken);
                    break;
                case "pack":
                    await minecraft.PackRegistry()
                        .ConfirmAppliedAsync(subject.Id, revision, generation, runToken);
                    break;
                default:
                    await minecraft.JavaRuntimeFacade(host.Store)
                        .ConfirmManagedAsync(subject.Id, revision, generation, runToken);
                    break;
            }
        }

        var summary = result.Diagnostics.Count == 0
            ? null
            : string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));
        return new OperationTerminal(result.Status, summary);
    }));
}

// Mirrors the CLI's --allow-sources parsing: 'all' consents to every declared source, otherwise a
// comma-separated allowlist of host prefixes; empty consents to nothing.
static ReconciliationSourceConsent DaemonSourceConsent(string? value)
{
    var prefixes = (value ?? string.Empty).Split(
        ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    return prefixes.Any(prefix => string.Equals(prefix, "all", StringComparison.OrdinalIgnoreCase))
        ? ReconciliationSourceConsent.All
        : new ReconciliationSourceConsent(false, prefixes);
}
