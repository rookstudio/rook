using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.App;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Host;
using Re.Kernel;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Respect.CommandLine;

// Production composition root. Product state, jobs and credentials are durable platform services;
// samples remain test fixtures and are deliberately absent from the shipping executable.
var paths = ProductPaths.FromEnvironment();
var workspace = new KernelWorkspace(paths.KernelWorkspace);
var store = new SqliteAppStore(paths.Store);
var host = new PluginHost(
    store,
    new AppEvents(),
    new LocalJobs(),
    new SecretServiceVault(),
    prompt: new TerminalPrompt(Console.In, Console.Error));
var context = new GameContextResolver(store, paths.Config);
var accounts = new MinecraftAccountRepository(store);
var instances = new MinecraftInstanceRegistry(store);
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
Add(
    VersionProductPlugin.Id,
    new VersionProductPlugin(minecraft),
    TrustLevel.Signed);
Add(
    StatusProductPlugin.Id,
    new StatusProductPlugin(accounts, paths.Data),
    TrustLevel.Signed);
// A live speed/ETA view is drawn on standard error while an operation runs. Under --json the
// envelope owns standard output and nothing human is drawn, so the view is simply not attached; the
// same typed result still travels through the machine-readable path.
var machineReadable = args.Contains("--json", StringComparer.Ordinal);
var operationProgress = machineReadable
    ? null
    : new ConsoleOperationProgress(Console.Error);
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
Add(
    ModProductPlugin.Id,
    new ModProductPlugin(minecraft, reconciliation, operationProgress),
    TrustLevel.Signed);
Add(
    PackProductPlugin.Id,
    new PackProductPlugin(minecraft, reconciliation, workspace, operationProgress, icons),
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
        minecraft.JavaRuntimeFacade, operationProgress, skins, icons),
    TrustLevel.Signed);
await host.BuildAsync();

var app = ReCliApplication.Create(
    host, new ApplicationOptions { Name = "rl", Help = HelpOptions.Compact });
return await app.RunAsync(args);
