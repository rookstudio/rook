using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.ContentUpdates;
using Re.Application.Doctor;
using Re.Application.Execution;
using Re.Application.GameUpdates;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Play;
using Re.Application.Reconciliation;
using Re.Application.Saving;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Re.Product;
using Re.Product.Sharing;
using Re.Sharing;

namespace Re.LauncherHost;

internal sealed record HostRuntimeCreation(HostRuntime? Runtime, string? RecoveryError);

internal sealed record OfficialAddonRuntimeState(
    OfficialAddonAuthority? Authority,
    string? Error,
    string? Warning,
    string Channel)
{
    /// <summary>Ids in the verified cached snapshot, even when enrollment or revocation evidence
    /// prevents building the official authority. Registry installs use this to refuse falling
    /// back to a guest install for a snapshot add-on whose authority did not approve it.</summary>
    internal IReadOnlySet<string>? InventoryIds { get; init; }
}

/// <summary>The process-scoped launcher services shared by the active CLI, the daemon host and
/// every daemon module generation. Constructing it never loads module code; compositions build
/// their own plugin hosts and module services over these one-per-process services.</summary>
internal sealed class HostRuntime : IDisposable
{
    private int _disposed;
    private int _resourcesDisposed;
    private bool _teardownSealed;
    private readonly object _teardownGate = new();
    private readonly List<Task> _teardownTasks = [];
    private readonly SemaphoreSlim _daemonHostGate = new(1, 1);
    private readonly SemaphoreSlim _moduleRecoveryGate = new(1, 1);
    private readonly SemaphoreSlim _moduleMutationGate = new(1, 1);
    private bool _daemonHostPrepared;
    private bool _moduleRecoveryAttempted;
    private string? _moduleRecoveryResult;
    private readonly object _installDetectorGate = new();
    private ApplicationInstallDetector? _applicationInstallDetector;
    private readonly object _sandboxDispatcherGate = new();
    private LinuxSandboxModuleDispatcher? _sandboxModuleDispatcher;

    internal required string[] Args { get; init; }
    internal required LauncherHostOptions Options { get; init; }
    internal Action<LauncherComposition>? ConfigurePlatformPlugins { get; init; }
    internal required ProductPaths Paths { get; init; }
    internal required KernelWorkspace Workspace { get; init; }
    internal required SqliteAppStore Store { get; init; }
    internal required LocalJobs Jobs { get; init; }
    internal required SecretServiceVault Secrets { get; init; }
    internal required IPrompt Prompt { get; init; }
    internal bool PromptBridge { get; init; }
    internal required PluginHost Host { get; init; }
    internal required HttpFetcher Fetcher { get; init; }
    internal required ReconciliationWorkflow Reconciliation { get; init; }
    internal required PlayStatsService PlayStats { get; init; }
    internal required LocalProcessSessions ProcessSessions { get; init; }
    internal required SystemProcessQuery ProcessQuery { get; init; }
    internal required LaunchSessionOutputStore LaunchOutputs { get; init; }
    internal required ExternalPlaySessionRunner ExternalPlay { get; init; }
    internal required ManagedProcessHost ManagedProcesses { get; init; }
    internal required LaunchExtensionRegistry LaunchExtensions { get; init; }
    internal required LaunchWorkflow Launch { get; init; }
    internal required HttpClient Http { get; init; }
    internal required HttpClient FeedHttp { get; init; }
    internal required ProductSettingsService ProductSettings { get; init; }
    internal required ModuleTrustPolicy ModuleTrust { get; init; }

    /// <summary>Profile-scoped durable store for explicit unsandboxed execution grants. It lives
    /// in the product component store, never under a module directory, and is shared by the
    /// loader placement evaluation, CLI management commands and the typed application API.</summary>
    internal required ModuleUnsandboxedGrantStore ModuleUnsandboxedGrants { get; init; }

    /// <summary>Process-scoped production sandbox dispatcher. The platform host observes the
    /// real Linux x86-64 controls, release-owned helper and closed worker runtime only when a
    /// sandboxed operation is dispatched; durable broker state lives under the profile data root.</summary>
    internal LinuxSandboxModuleDispatcher SandboxModuleDispatcher
    {
        get
        {
            var existing = Volatile.Read(ref _sandboxModuleDispatcher);
            if (existing is not null)
                return existing;
            lock (_sandboxDispatcherGate)
            {
                return _sandboxModuleDispatcher ??= LinuxSandboxModuleDispatcher.Create(
                    Path.Combine(Paths.Data, "sandbox"),
                    AppContext.BaseDirectory);
            }
        }
    }

    /// <summary>Process-wide gate serializing typed module install mutations across generations so
    /// a re-plan/consent check, durable package commit and generation reload never interleave with
    /// another install.</summary>
    internal SemaphoreSlim ModuleMutationGate => _moduleMutationGate;
    internal required string ModuleRoot { get; init; }
    internal bool HasConfiguredModuleRoot { get; init; }
    internal required string BundledModuleRoot { get; init; }
    internal required string RevocationCache { get; init; }
    internal required CompletionReadModel Completion { get; init; }
    internal required ModuleDeployment ModuleDeployment { get; init; }
    internal ModuleReleaseAuthority? ReleaseAuthority { get; init; }
    internal bool AllowAuthorityFreeRegistryModules { get; init; }
    internal string? ReleaseInventoryError { get; init; }
    internal ModuleRevocationList? StartupRevocations { get; init; }
    internal IModuleRevocationAdmissionGate? RevocationGate { get; init; }
    internal string? StartupRevocationError { get; init; }
    internal ModuleDomainEnrollmentDocument? StartupEnrollment { get; init; }
    internal OfficialAddonAuthority? OfficialAddons { get; init; }
    internal string? OfficialAddonError { get; init; }
    internal string? OfficialAddonWarning { get; init; }
    internal OfficialAddonUpdateAnchors? OfficialAddonAnchors { get; init; }
    internal string OfficialAddonChannel { get; init; } = "stable";
    internal string? OfficialAddonSource { get; init; }
    internal IReadOnlySet<string> OfficialAddonReservedIds { get; init; } =
        new HashSet<string>(StringComparer.Ordinal);
    internal IOfficialAddonRefresh? OfficialAddonRefresh { get; init; }
    internal bool MachineReadable { get; init; }
    internal IProgress<OperationProgress>? OperationProgress { get; init; }
    internal required Func<PluginId, TrustLevel, TrustLevel> ClampTrust { get; init; }

    internal static LauncherModuleSet RefusedModuleSet(string error)
    {
        var set = new LauncherModuleSet();
        set.Errors.Add(error);
        return set;
    }

    internal static async Task<HostRuntimeCreation> CreateAsync(
        string[] args,
        ProductPaths paths,
        KernelWorkspace workspace,
        SqliteAppStore store,
        LauncherHostOptions options,
        Action<LauncherComposition>? configurePlatformPlugins,
        IReadOnlyList<string>? bundledRoots = null,
        bool allowDevelopmentWithoutInventory = false)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);

        var environment = HostRuntimeEnvironmentFactory.For(args);
        var jobs = new LocalJobs();
        StartupTrace.Mark("store/jobs");
        var secrets = new SecretServiceVault();
        var prompt = environment.Prompt;
        var promptBridge = environment.PromptBridge;
        var host = new PluginHost(
            store,
            new AppEvents(),
            jobs,
            secrets,
            conflictDemand: environment.ConflictDemand,
            prompt: prompt);
        var fetcher = new HttpFetcher();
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
        var http = new HttpClient();
        // The pack-feed installer enforces its own redirect cap and scheme check, which needs a client
        // that does not follow redirects behind its back. The shared client above keeps its defaults for
        // the rest of the composition.
        var feedHttp = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        });

        var machineReadable = environment.MachineReadable;
        var operationProgress = environment.OperationProgress;

        // Process-scoped neutral vocabulary only. CLI hooks (the built-in CLI plugin and daemon
        // control composition) belong to the active CLI composition, never to the daemon path.
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId,
            new PlatformVocabularyPlugin(),
            environment.ClampTrust(PlatformVocabularyPlugin.PluginId, TrustLevel.Trusted));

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
        StaticReadModelStore.WriteTrustMode(paths, storedTrustModeSetting);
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
            moduleTrust = moduleTrust with
            {
                RevocationPublicKeyPem = OfficialTrust.RevocationPublicKeyPem,
            };
        if (moduleTrust.EnrollmentPublicKeyPath is null
            && string.IsNullOrWhiteSpace(moduleTrust.EnrollmentPublicKeyPem))
        {
            moduleTrust = moduleTrust with
            {
                EnrollmentPublicKeyPem = OfficialTrust.EnrollmentPublicKeyPem,
            };
        }
        var registrySource = Setting(ProductSettingKeys.RegistryUrl);
        // Revocation is an admission gate at startup and at every daemon generation reload, not only an
        // audit command. Use the last verified document from the cache; never fetch on the hot path. Once
        // a cache exists, a missing, stale or unreadable list refuses modules rather than silently running
        // a withdrawn one.
        var revocationCache = Path.Combine(paths.Cache, ModuleRevocationFeed.CacheFileName);
        var (startupRevocations, startupRevocationGate, startupEnrollment, startupRevocationError) =
            ReadRevocationAdmission(moduleTrust, revocationCache);
        if (File.Exists(revocationCache) || moduleTrust.Mode == ModuleTrustMode.Pinned)
            moduleTrust = moduleTrust with { RequireRevocation = true };
        if (startupRevocationError is not null)
            Console.Error.WriteLine($"module: revocation: {startupRevocationError}");

        // One object owns the snapshot path, its freshness inputs and the live republish path. The shell
        // frontend resolves the same profile from its environment; the revision marker covers catalog
        // mutations (module install/trust mode) that leave no stable header input of their own.
        var completionReadModel = new CompletionReadModel(
            paths, moduleRoot, bundledModuleRoot, moduleTrust, revocationCache);

        var moduleDeployment = new ModuleDeployment(
            moduleRoot,
            moduleTrust,
            hasConfiguredModuleRoot ? [] : bundledRoots ?? [bundledModuleRoot],
            string.IsNullOrWhiteSpace(registrySource) ? null : registrySource)
        {
            RegistryTrustKeyPem = OfficialTrust.RegistryPublicKeyPem,
        };

        // Production admission binds in-process release members to the protected inventory shipped
        // beside the launcher image. A configured inventory that cannot be verified fails closed; a
        // source-tree debug layout without an inventory keeps the explicit test/development path.
        ModuleReleaseAuthority? releaseAuthority = null;
        string? releaseInventoryError = null;
        var releaseInventorySetting = Environment.GetEnvironmentVariable("RL_RELEASE_INVENTORY");
        var releaseRootSetting = Environment.GetEnvironmentVariable("RL_RELEASE_ROOT");
        var releaseInventoryPath = !string.IsNullOrWhiteSpace(releaseInventorySetting)
            ? Path.GetFullPath(releaseInventorySetting!)
            : Path.Combine(AppContext.BaseDirectory, ModuleReleaseInventory.FileName);
        var releaseRoot = !string.IsNullOrWhiteSpace(releaseRootSetting)
            ? Path.GetFullPath(releaseRootSetting!)
            : Path.Combine(AppContext.BaseDirectory, "modules");
        var developmentOptIn = allowDevelopmentWithoutInventory
            || string.Equals(
                Environment.GetEnvironmentVariable("RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY"),
                "1",
                StringComparison.Ordinal);
        if (File.Exists(releaseInventoryPath))
        {
            if (!ModuleReleaseAuthority.TryLoad(
                    releaseInventoryPath,
                    releaseRoot,
                    out releaseAuthority,
                    out releaseInventoryError))
            {
                releaseAuthority = null;
            }
        }
        else if (!string.IsNullOrWhiteSpace(releaseInventorySetting))
        {
            releaseInventoryError =
                $"Configured release inventory '{releaseInventoryPath}' is missing.";
        }
        else if (!developmentOptIn)
        {
            releaseInventoryError =
                $"Protected release inventory '{releaseInventoryPath}' is missing; "
                + "the launcher refuses modules instead of falling back to an authority-free path. "
                + "Set RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY=1 only for an explicit "
                + "development/test run.";
        }

        var officialChannelText = Environment.GetEnvironmentVariable(
            OfficialAddonEnvironment.ChannelVariable);
        if (string.IsNullOrWhiteSpace(officialChannelText))
            officialChannelText = Setting(ProductSettingKeys.UpdateChannel) ?? "stable";
        var officialChannel = officialChannelText.Trim().ToLowerInvariant();
        var officialChannelValid = OfficialAddonInventory.IsChannel(officialChannel);
        var officialSource = ResolveOfficialAddonSource(officialChannelValid ? officialChannel : "stable");
        var officialAnchors = OfficialAddonUpdateAnchors.Load();
        var officialReservedIds = releaseAuthority?.Inventory.Entries
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        var officialState = officialChannelValid
            ? ComputeOfficialAddonState(
                paths,
                moduleDeployment.Root,
                officialChannel,
                officialReservedIds,
                officialAnchors,
                startupEnrollment,
                startupRevocationGate,
                DateTimeOffset.UtcNow)
            : new OfficialAddonRuntimeState(
                null,
                $"Official add-on channel '{officialChannelText}' is not a canonical channel token.",
                null,
                officialChannel);
        moduleDeployment = moduleDeployment with
        {
            OfficialAddons = officialState.Authority,
            OfficialInventoryIds = officialState.InventoryIds,
        };
        OfficialAddonRefreshService? officialRefresh = null;
        if (officialChannelValid)
        {
            officialRefresh = new OfficialAddonRefreshService(
                paths.Data,
                officialChannel,
                officialSource,
                OfficialAddonHost.Rid,
                OfficialAddonHost.ContractVersion,
                officialReservedIds,
                officialAnchors.Keys,
                officialAnchors.Error,
                feedHttp);
        }

        var runtime = new HostRuntime
        {
            Args = args,
            Options = options,
            ConfigurePlatformPlugins = configurePlatformPlugins,
            Paths = paths,
            Workspace = workspace,
            Store = store,
            Jobs = jobs,
            Secrets = secrets,
            Prompt = prompt,
            PromptBridge = promptBridge,
            Host = host,
            Fetcher = fetcher,
            Reconciliation = reconciliation,
            PlayStats = playStats,
            ProcessSessions = processSessions,
            ProcessQuery = processQuery,
            LaunchOutputs = launchOutputs,
            ExternalPlay = externalPlay,
            ManagedProcesses = managedProcesses,
            LaunchExtensions = launchExtensions,
            Launch = launch,
            Http = http,
            FeedHttp = feedHttp,
            ProductSettings = productSettings,
            ModuleTrust = moduleTrust,
            ModuleUnsandboxedGrants = CreateUnsandboxedGrantStore(store),
            ModuleRoot = moduleRoot,
            HasConfiguredModuleRoot = hasConfiguredModuleRoot,
            BundledModuleRoot = bundledModuleRoot,
            RevocationCache = revocationCache,
            Completion = completionReadModel,
            ModuleDeployment = moduleDeployment,
            ReleaseAuthority = releaseAuthority,
            AllowAuthorityFreeRegistryModules = developmentOptIn
                && releaseAuthority is null
                && officialState.Authority is null,
            ReleaseInventoryError = releaseInventoryError,
            StartupRevocations = startupRevocations,
            RevocationGate = startupRevocationGate,
            StartupRevocationError = startupRevocationError,
            StartupEnrollment = startupEnrollment,
            OfficialAddons = officialState.Authority,
            OfficialAddonError = officialState.Error,
            OfficialAddonWarning = officialState.Warning,
            OfficialAddonAnchors = officialAnchors,
            OfficialAddonChannel = officialChannel,
            OfficialAddonSource = officialSource,
            OfficialAddonReservedIds = officialReservedIds,
            OfficialAddonRefresh = officialRefresh,
            MachineReadable = machineReadable,
            OperationProgress = operationProgress,
            ClampTrust = environment.ClampTrust,
        };

        // A crash during a module mutation leaves a prepared delivery journal. Roll it back before
        // any loader scans the roots, including game launches and daemon startup, so a half-moved
        // set is never presented as installed. The daemon defers this one deterministic startup
        // recovery pass until it holds its startup lease and creates LauncherRuntime, so a losing
        // second daemon process never rewrites the shared module tree.
        if (!DaemonInvocation.IsRun(args))
        {
            var (moduleRecovery, _) = runtime.RecoverModuleDelivery();
            if (moduleRecovery is not null)
            {
                feedHttp.Dispose();
                http.Dispose();
                fetcher.Dispose();
                return new HostRuntimeCreation(null, moduleRecovery);
            }
        }

        return new HostRuntimeCreation(runtime, null);
    }

    /// <summary>Runs the module-delivery journal recovery once for this process. Active CLI calls it
    /// during host creation; the daemon calls it from <see cref="LauncherRuntime"/> while holding its
    /// startup lease, before the initial generation scans module roots.</summary>
    internal (string? Error, bool Ran) RecoverModuleDelivery()
    {
        _moduleRecoveryGate.Wait();
        try
        {
            if (_moduleRecoveryAttempted)
                return (_moduleRecoveryResult, Ran: true);
            _moduleRecoveryAttempted = true;
            _moduleRecoveryResult = ModuleDelivery.Recover(ModuleRoot, TimeSpan.FromSeconds(10));
            return (_moduleRecoveryResult, Ran: true);
        }
        finally
        {
            _moduleRecoveryGate.Release();
        }
    }

    private static bool HasFlag(string[] arguments, string flag) =>
        arguments.TakeWhile(arg => arg != "--").Contains(flag, StringComparer.Ordinal);

    private static (ModuleRevocationList? List, IModuleRevocationAdmissionGate? Gate,
        ModuleDomainEnrollmentDocument? Enrollment, string? Error)
        ReadRevocationAdmission(ModuleTrustPolicy moduleTrust, string revocationCache)
    {
        var configured = moduleTrust.RevocationPath;
        var source = !string.IsNullOrWhiteSpace(configured)
            ? configured!
            : File.Exists(revocationCache) ? revocationCache : null;
        if (source is null)
        {
            if (!string.IsNullOrWhiteSpace(moduleTrust.EnrollmentPath))
            {
                const string orphan =
                    "A module enrollment document is configured without a revocation document.";
                return (null, new ModuleRevocationDeniedGate(orphan), null, orphan);
            }
            return (null, null, null, null);
        }

        if (!File.Exists(source))
        {
            var missing = $"Module revocation document '{source}' is missing.";
            return (null, new ModuleRevocationDeniedGate(missing), null, missing);
        }

        var cacheDirectory = Path.GetDirectoryName(revocationCache)!;
        var watermarkPath = Path.Combine(cacheDirectory, ModuleRevocationFeed.WatermarkFileName);
        var enrollmentPath = !string.IsNullOrWhiteSpace(moduleTrust.EnrollmentPath)
            ? moduleTrust.EnrollmentPath
            : ResolveDefaultEnrollment(source, cacheDirectory);
        if (!ModuleRevocationStartupLoad.TryLoadWithEnrollment(
                source,
                enrollmentPath,
                moduleTrust,
                watermarkPath,
                DateTimeOffset.UtcNow,
                out var list,
                out var gate,
                out var enrollment,
                out var error))
        {
            var detail = error ?? "Module revocation admission evidence could not be built.";
            return (null, new ModuleRevocationDeniedGate(detail), null, detail);
        }

        return (list, gate, enrollment, null);
    }

    private static string ResolveOfficialAddonSource(string channel)
    {
        var local = Environment.GetEnvironmentVariable(
            OfficialAddonEnvironment.InventoryPathVariable);
        if (!string.IsNullOrWhiteSpace(local))
            return local.Trim();
        var url = Environment.GetEnvironmentVariable(OfficialAddonEnvironment.UrlVariable);
        if (!string.IsNullOrWhiteSpace(url))
            return url.Trim();
        return OfficialAddonEnvironment.DefaultInventoryUrl(channel, OfficialAddonHost.Rid);
    }

    private static OfficialAddonRuntimeState ComputeOfficialAddonState(
        ProductPaths paths,
        string moduleRoot,
        string channel,
        IReadOnlySet<string> reservedIds,
        OfficialAddonUpdateAnchors anchors,
        ModuleDomainEnrollmentDocument? enrollment,
        IModuleRevocationAdmissionGate? revocationGate,
        DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(anchors.Error))
        {
            return new OfficialAddonRuntimeState(
                null,
                anchors.Error,
                null,
                channel);
        }
        var cache = OfficialAddonCache.ReadCached(
            paths.Data,
            channel,
            OfficialAddonHost.Rid,
            OfficialAddonHost.ContractVersion,
            reservedIds,
            anchors.Keys,
            now);
        if (cache.State == OfficialAddonCacheState.Missing)
        {
            return new OfficialAddonRuntimeState(
                null,
                null,
                $"No cached official add-on inventory exists for channel '{channel}'; "
                + "official add-ons are disabled while the bundled launcher continues.",
                channel);
        }
        if (!cache.IsValid || cache.Inventory is null)
        {
            var detail = cache.Error ?? "Cached official add-on inventory is invalid.";
            if (!string.IsNullOrWhiteSpace(anchors.Error))
                detail += " " + anchors.Error;
            return new OfficialAddonRuntimeState(null, detail, null, channel);
        }
        var inventoryIds = cache.Inventory.Entries
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal);
        if (enrollment is null)
        {
            return new OfficialAddonRuntimeState(
                null,
                "Official add-ons require a verified official domain enrollment statement; "
                + "the add-on branch is disabled.",
                null,
                channel)
            {
                InventoryIds = inventoryIds,
            };
        }
        if (revocationGate is null)
        {
            return new OfficialAddonRuntimeState(
                null,
                "Official add-ons require verified revocation admission evidence; the add-on "
                + "branch is disabled.",
                null,
                channel)
            {
                InventoryIds = inventoryIds,
            };
        }
        if (!OfficialAddonAuthority.TryCreate(
                cache.Inventory,
                moduleRoot,
                enrollment,
                reservedIds,
                out var authority,
                out var authorityError))
        {
            return new OfficialAddonRuntimeState(
                null,
                authorityError ?? "Official add-on authority could not be built.",
                null,
                channel)
            {
                InventoryIds = inventoryIds,
            };
        }
        return new OfficialAddonRuntimeState(authority, null, null, channel)
        {
            InventoryIds = inventoryIds,
        };
    }

    internal OfficialAddonRuntimeState LoadOfficialAddons(
        ModuleTrustPolicy trust,
        DateTimeOffset now,
        ModuleDomainEnrollmentDocument? enrollment,
        IModuleRevocationAdmissionGate? revocationGate)
    {
        _ = trust;
        if (OfficialAddonAnchors is null)
        {
            return new OfficialAddonRuntimeState(
                null,
                "Official add-on update anchors are unavailable; the add-on branch is disabled.",
                null,
                OfficialAddonChannel);
        }
        if (!OfficialAddonInventory.IsChannel(OfficialAddonChannel))
        {
            return new OfficialAddonRuntimeState(
                null,
                $"Official add-on channel '{OfficialAddonChannel}' is not a canonical channel token.",
                null,
                OfficialAddonChannel);
        }
        return ComputeOfficialAddonState(
            Paths,
            ModuleDeployment.Root,
            OfficialAddonChannel,
            OfficialAddonReservedIds,
            OfficialAddonAnchors,
            enrollment,
            revocationGate,
            now);
    }

    internal Task<OfficialAddonRefreshResult> RefreshOfficialAddonsAsync(
        CancellationToken ct = default) =>
        OfficialAddonRefresh is { } refresh
            ? refresh.RefreshAsync(ct)
            : Task.FromResult(new OfficialAddonRefreshResult(
                false,
                null,
                false,
                OfficialAddonError ?? "Official add-on refresh is not configured."));

    private static string? ResolveDefaultEnrollment(string revocationSource, string cacheDirectory)
    {
        foreach (var candidate in new[]
                 {
                     Path.Combine(Path.GetDirectoryName(revocationSource) ?? string.Empty, OfficialTrust.EnrollmentFileName),
                     Path.Combine(cacheDirectory, OfficialTrust.EnrollmentFileName),
                     Path.Combine(AppContext.BaseDirectory, OfficialTrust.EnrollmentFileName),
                 })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    internal (ModuleRevocationList? List, string? Error) ReadRevocations() =>
        ReadRevocations(ModuleTrust);

    internal (ModuleRevocationList? List, string? Error) ReadRevocations(ModuleTrustPolicy trust)
    {
        var (list, _, _, error) = ReadRevocationAdmission(trust, RevocationCache);
        return (list, error);
    }

    internal (ModuleRevocationList? List, IModuleRevocationAdmissionGate? Gate,
        ModuleDomainEnrollmentDocument? Enrollment, string? Error)
        ReadRevocationAdmission(ModuleTrustPolicy trust) =>
        ReadRevocationAdmission(trust, RevocationCache);

    /// <summary>Registers and builds the process-scoped host plugins the typed daemon needs: the
    /// durable operation-store components (typed operation rows, idempotency index and scheduled
    /// dedup). The transitional legacy wire stack is not part of this typed composition.</summary>
    internal async Task<PluginHost> EnsureDaemonHostAsync(CancellationToken ct = default)
    {
        await _daemonHostGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_daemonHostPrepared)
            {
                Host.AddPlugin(
                    OperationStoreHostPlugin.Id,
                    new OperationStoreHostPlugin(),
                    ClampTrust(OperationStoreHostPlugin.Id, TrustLevel.Trusted));
                _daemonHostPrepared = true;
            }
            await Host.BuildAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _daemonHostGate.Release();
        }
        foreach (var componentId in StoreOperationStore.ComponentIds
                     .Concat([ScheduledOperationDedupRecord.ComponentId]))
        {
            if (!Host.IsComponentRegistered(componentId))
            {
                throw new InvalidOperationException(
                    $"The daemon host composition did not register required component '{componentId}'.");
            }
        }
        return Host;
    }

    internal ModuleServices CreateModuleServices(
        ProductSettingsService settings,
        bool daemonMode,
        ModuleTrustPolicy trust,
        ModuleRevocationList? revocations,
        string? revocationError,
        PluginHost? moduleHost = null,
        ReconciliationWorkflow? moduleReconciliation = null,
        LaunchWorkflow? moduleLaunch = null,
        LaunchExtensionRegistry? moduleLaunchExtensions = null,
        Action<ModuleServices>? configureServices = null,
        TimeProvider? timeProvider = null)
    {
        var services = new ModuleServices();
        if (AllowAuthorityFreeRegistryModules)
            services.Provide(ModuleDevelopmentAdmission.Instance);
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
            new GameTargetRegistry(services.Require<IGameStatusRegistry>(), PlayStats));
        services.Provide<IGameTargetCheckpoints>(
            new GameTargetCheckpoints(
                services.Require<IGameTargetRegistry>(),
                services.Require<IGameStatusRegistry>(),
                Path.Combine(Paths.Data, "target-checkpoints")));
        services.Provide(Paths);
        services.Provide(Workspace);
        services.Provide<IExtensionContractRuntime>((moduleHost ?? Host).ExtensionContracts);
        services.Provide<IStore>((moduleHost ?? Host).Store);
        services.Provide<IModuleUnsandboxedGrantStore>(ModuleUnsandboxedGrants);
        services.Provide<IContentReferences>(
            new SaveContentReferences(() => (moduleHost ?? Host).Store));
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
        services.Provide<IJobs>(Jobs);
        services.Provide(Store);
        services.Provide(moduleReconciliation ?? Reconciliation);
        services.Provide<IReconciliationWorkflow>(moduleReconciliation ?? Reconciliation);
        services.Provide(moduleLaunch ?? Launch);
        services.Provide<ILaunchWorkflow>(moduleLaunch ?? Launch);
        services.Provide<IAccountLaunchWorkflow>(new HostAccountLaunchWorkflow(services));
        services.Provide<IPlayStats>(PlayStats);
        services.Provide<IPlayTracker>(PlayStats);
        configureServices?.Invoke(services);
        services.Provide(Http);
        services.Provide(new ShareHttpClient(FeedHttp));
        // Platform seams a game reads instead of calling System.Environment/Process directly. The
        // Re.Platform.Local adapters are host-owned and seeded once, like the store and job runner.
        var hostTime = timeProvider ?? TimeProvider.System;
        var platformEnvironment = new SystemPlatformEnvironment();
        var platformPaths = Paths.ProfileRoot is not null
            ? SystemPlatformPaths.FromProfileRoot(Paths)
            : Paths.PortableRoot is null
                ? SystemPlatformPaths.FromEnvironment()
                : SystemPlatformPaths.FromPortableRoot(Paths);
        services.Provide<TimeProvider>(hostTime);
        services.Provide<IPlatformEnvironment>(platformEnvironment);
        services.Provide<IPlatformPaths>(platformPaths);
        // One lazy, read-only detector per host runtime. It probes only when the typed trigger
        // query runs; constructing the service performs no filesystem or process probe.
        var installDetector = GetOrCreateApplicationInstallDetector(
            platformEnvironment, platformPaths, hostTime);
        services.Provide<IApplicationInstallDetector>(installDetector);
        services.Provide<IApplicationTriggerSource>(
            new ApplicationInstallTriggerSource(installDetector));
        services.Provide<IHostInfo>(
            new HostInfo(ResolveCommandExecutable(), Paths, daemonMode));
        services.Provide<IProcessQuery>(ProcessQuery);
        services.Provide<IProcessSessions>(ProcessSessions);
        services.Provide<ILaunchSessionOutputs>(LaunchOutputs);
        services.Provide(LaunchOutputs);
        services.Provide<IExternalPlaySessions>(ExternalPlay);
        services.Provide(ExternalPlay);
        services.Provide<IExternalHandoff>(new LocalExternalHandoff());
        services.Provide<ISelectedFileAccess>(
            new HostSelectedFileAccess(Paths.Data, Paths.Cache));
        services.Provide<Re.Kernel.Contracts.IManagedProcessHost>(ManagedProcesses);
        services.Provide<IJavaRuntimeProbe>(new JavaVersionProbe());
        if (OfficialAddonRefresh is { } officialAddonRefresh)
            services.Provide<IOfficialAddonRefresh>(officialAddonRefresh);
        services.Provide(
            new ModuleOptions(
                daemonMode ? false : MachineReadable,
                daemonMode ? null : OperationProgress,
                ModuleConfiguration())
            {
                PromptBridge = daemonMode ? false : PromptBridge,
                IsDaemon = daemonMode,
                GameProgress = OperationProgress is null
                    ? null
                    : new GameProgressAdapter(OperationProgress),
            });
        // Host-owned services are final before module code runs. A module may add a new key for another
        // module, but cannot replace paths, the product store, the job runner or account providers.
        services.Seal();
        return services;
    }

    private static ModuleUnsandboxedGrantStore CreateUnsandboxedGrantStore(IStore store)
    {
        var components = new ComponentStore(store);
        components.Register(new ComponentRegistration<ModuleUnsandboxedGrantRecord>());
        return new ModuleUnsandboxedGrantStore(components);
    }

    private ApplicationInstallDetector GetOrCreateApplicationInstallDetector(
        IPlatformEnvironment environment,
        IPlatformPaths paths,
        TimeProvider time)
    {
        lock (_installDetectorGate)
        {
            return _applicationInstallDetector ??= new ApplicationInstallDetector(
                environment, paths, time);
        }
    }

    // A module reads its own deployment key from this bag; the composition root does not enumerate
    // ecosystem names. Only launcher-owned prefixes are exposed, so unrelated shell secrets stay out.
    private static IReadOnlyDictionary<string, string> ModuleConfiguration()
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

    internal static void ApplyModuleContributions(ModuleServices services, LauncherModuleSet modules)
    {
        var accountProviders = services.Require<AccountProviderRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyAccountProviders(
            accountProviders, modules.AccountProviders, modules.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
        var shareGames = services.Require<ShareGameRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyShareGames(
            shareGames, modules.ShareGames, modules.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
        var contentSortProviders = services.Require<ContentSortProviderRegistry>();
        foreach (var error in ModuleContributionApplication.ApplyContentSortProviders(
            contentSortProviders, modules.ContentSortProviders, modules.Track))
        {
            Console.Error.WriteLine($"module: {error}");
        }
    }

    internal static void ApplyLaunchExtensions(ModuleServices services, LauncherModuleSet moduleSet)
    {
        var registry = services.Require<LaunchExtensionRegistry>();
        foreach (var extension in moduleSet.LaunchExtensions)
        {
            try
            {
                moduleSet.Track(registry.AddWithOwner(extension));
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                Console.Error.WriteLine(
                    $"module: launch extension '{extension.Id}' rejected: {exception.Message}");
            }
        }
    }

    internal static void ApplyStoreIntegrations(ModuleServices services, LauncherModuleSet moduleSet)
    {
        var registry = services.Require<StoreIntegrationRegistry>();
        foreach (var integration in moduleSet.StoreIntegrations)
        {
            try
            {
                moduleSet.Track(registry.AddWithOwner(integration));
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or ArgumentException)
            {
                Console.Error.WriteLine(
                    $"module: store integration '{integration.Kind}' rejected: {exception.Message}");
            }
        }
    }

    internal static void ReportModuleDiagnostics(
        LauncherModuleSet set,
        string? userModuleRoot = null,
        TextWriter? error = null)
    {
        error ??= Console.Error;
        // User-root directories refused by the protected release inventory are expected after an
        // upgrade: old packages stay on disk but never load. Collapse that wall into one actionable
        // notice and leave `rl module cleanup` to review/move them. Refusals elsewhere (for example
        // a tampered bundled tree) are still reported individually.
        var ignored = ModuleReleaseRefusalSummary.InUserRoot(set, userModuleRoot);
        var ignoredErrors = ignored
            .Select(refusal => refusal.Error)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var message in set.Errors)
        {
            if (!ignoredErrors.Contains(message))
                error.WriteLine($"module: {message}");
        }
        if (ignored.Count > 0)
            error.WriteLine($"module: warning: {ModuleReleaseRefusalSummary.Warning(ignored.Count)}");
        foreach (var warning in set.Warnings)
            error.WriteLine($"module: warning: {warning}");
    }

    internal static void RecordOfficialAddonState(
        LauncherModuleSet set,
        OfficialAddonRuntimeState state)
    {
        var message = state.Error is { Length: > 0 } error
            ? $"Official add-ons are disabled: {error}"
            : state.Warning is { Length: > 0 } warning
                ? warning
                : null;
        if (message is null)
            return;
        set.Warnings.Add(message);
        set.OfficialAddonWarnings.Add(message);
    }

    internal string ResolveCommandExecutable()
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            Launch.CancelSessionStopObservers();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        bool startTeardown;
        lock (_teardownGate)
        {
            _teardownSealed = true;
            PruneCompletedTeardownsLocked();
            startTeardown = _teardownTasks.Count > 0
                || Launch.ActiveSessionStopObservers > 0;
        }
        if (startTeardown)
            _ = DisposeResourcesAfterTeardownAsync();
        else
            DisposeResources();
    }

    internal bool ResourcesDisposed => Volatile.Read(ref _resourcesDisposed) != 0;

    /// <summary>Number of registered teardown tasks still retained for runtime disposal. Completed
    /// tasks are pruned on registration and by their completion continuation.</summary>
    internal int PendingTeardownCount
    {
        get
        {
            lock (_teardownGate)
                return _teardownTasks.Count;
        }
    }

    /// <summary>Registers an asynchronous teardown (module cleanup or deferred generation unload)
    /// that must complete before process runtime resources such as Http/Fetcher are disposed.
    /// Registration seals once <see cref="Dispose"/> begins; late registrations are rejected.</summary>
    internal bool RegisterTeardown(Task completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        lock (_teardownGate)
        {
            PruneCompletedTeardownsLocked();
            if (_teardownSealed)
                throw new InvalidOperationException("The host runtime teardown has already started.");
            if (completion.IsCompleted)
                return false;
            _teardownTasks.Add(completion);
            _ = completion.ContinueWith(
                static (_, state) => ((HostRuntime)state!).PruneCompletedTeardowns(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return true;
        }
    }

    private void PruneCompletedTeardowns()
    {
        lock (_teardownGate)
            PruneCompletedTeardownsLocked();
    }

    private void PruneCompletedTeardownsLocked()
    {
        for (var index = _teardownTasks.Count - 1; index >= 0; index--)
        {
            var task = _teardownTasks[index];
            if (!task.IsCompleted)
                continue;
            _teardownTasks.RemoveAt(index);
            ObserveTeardownTask(task);
        }
    }

    private static void ObserveTeardownTask(Task task)
    {
        if (!task.IsFaulted)
            return;
        var aggregate = task.Exception;
        if (aggregate is null)
            return;
        Console.Error.WriteLine(
            $"runtime: deferred teardown failed: {aggregate.GetBaseException().Message}");
    }

    private async Task DisposeResourcesAfterTeardownAsync()
    {
        try
        {
            Launch.CancelSessionStopObservers();
            await Launch.WaitForActiveSessionStopObserversAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
        await WaitForRegisteredTeardownAsync().ConfigureAwait(false);
        DisposeResources();
    }

    private async Task WaitForRegisteredTeardownAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (_teardownGate)
            {
                PruneCompletedTeardownsLocked();
                pending = _teardownTasks.ToArray();
            }
            if (pending.Length == 0)
                return;
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
    }

    private void DisposeResources()
    {
        if (Interlocked.Exchange(ref _resourcesDisposed, 1) != 0)
            return;
        if (OfficialAddonRefresh is IDisposable refresh)
        {
            try
            {
                refresh.Dispose();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }
        OfficialAddonAnchors?.Dispose();
        FeedHttp.Dispose();
        Http.Dispose();
        Fetcher.Dispose();
    }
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
