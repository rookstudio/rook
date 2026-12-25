using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Kernel.Contracts;
using Re.Platform;
using Re.Platform.Local;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest;

/// <summary>Options for one guest module runtime. The host assigns trust; a module never claims
/// it.</summary>
public sealed record GuestModuleRuntimeOptions
{
    /// <summary>Trust tier assigned to every plugin the module registers. Defaults to
    /// <see cref="TrustLevel.Signed"/>.</summary>
    public TrustLevel PluginTrust { get; init; } = TrustLevel.Signed;

    /// <summary>Optional logger for plugin host and guest service diagnostics.</summary>
    public ILogger? Logger { get; init; }

    /// <summary>Per-request HTTP timeout enforced by the host-proxied handler for the initial
    /// response headers/first chunk and for each subsequent streamed chunk.</summary>
    public TimeSpan HttpRequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum request body bytes accepted for one proxied HTTP request.</summary>
    public int HttpMaxRequestBodyBytes { get; init; } = 24 * 1024;

    /// <summary>Hard cumulative response body cap for one proxied HTTP request (2 GiB). A
    /// streamed response is rejected once it would exceed this bound.</summary>
    public const long MaximumHttpResponseBodyBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Maximum response body bytes accepted from one proxied HTTP request.</summary>
    public long HttpMaxResponseBodyBytes { get; init; } = MaximumHttpResponseBodyBytes;
}

/// <summary>A loaded guest module: its services, configured plugins and command/game status
/// operations. Start it from a host bootstrap document and talk to the host only through the
/// supplied <see cref="IGuestHostTransport"/>.</summary>
public sealed class GuestModuleRuntime : IAsyncDisposable
{
    private const int MaxCommandInputBytes = 48 * 1024;
    // Keep the result bound below the reply envelope bound so a successful result always fits.
    private const int MaxResultBytes = GuestHostReplyCodec.MaxReplyBytes - 16 * 1024;
    private const int MaxCapabilityArguments = 16;

    private const int MaxProviderTypeNameLength = 128;

    private readonly string _moduleId;
    private readonly IReadOnlyList<ModuleCommandGroup> _groups;
    private readonly IReadOnlyDictionary<string, IGameStatus> _games;
    private readonly IReadOnlyList<GuestGameSummary> _gameSummaries;
    private readonly IReadOnlyList<IGameStatusProvider> _statusProviders;
    private readonly IReadOnlyList<GuestStatusProviderSummary> _statusProviderSummaries;
    private readonly IReadOnlyList<IDoctorProbe> _doctorProbes;
    private readonly IReadOnlyList<GuestDoctorProbeSummary> _doctorProbeSummaries;
    private readonly IReadOnlyList<IContentSortProvider> _contentSortProviders;
    private readonly IReadOnlyList<GuestContentSortProviderSummary> _contentSortProviderSummaries;
    private readonly IReadOnlyList<GuestLaunchExtensionSummary> _launchExtensionSummaries;
    private readonly IReadOnlyList<IShareGame> _shareGames;
    private readonly IReadOnlyList<GuestShareGameSummary> _shareGameSummaries;
    private readonly IReadOnlyList<IServerBrowser> _serverBrowsers;
    private readonly IReadOnlyList<GuestServerBrowserSummary> _serverBrowserSummaries;
    private readonly IReadOnlyList<INetplayGame> _netplayGames;
    private readonly IReadOnlyList<GuestNetplayGameSummary> _netplayGameSummaries;
    private readonly IReadOnlyList<GuestAttachmentSummary> _attachmentSummaries;
    private readonly IExecutionContext _executionContext;
    private readonly GuestModuleConfiguration _configuration;
    private readonly PluginHost _host;
    private readonly List<(PluginId Id, IPlugin Plugin)> _plugins;
    private readonly IReadOnlyList<GuestPluginSnapshot> _pluginSnapshots;
    private readonly GuestHostCaller _caller;
    private readonly GuestExtensionPointRuntime _extensionContracts;
    private readonly TrustLevel _pluginTrust;
    private readonly ILogger _logger;
    private readonly HttpClient _httpClient;
    private readonly GuestModuleLoadContext _loadContext;
    private readonly object _gate = new();
    private bool _deactivated;

    private GuestModuleRuntime(
        string moduleId,
        IReadOnlyList<ModuleCommandGroup> groups,
        IReadOnlyDictionary<string, IGameStatus> games,
        IReadOnlyList<GuestGameSummary> gameSummaries,
        IReadOnlyList<IGameStatusProvider> statusProviders,
        IReadOnlyList<GuestStatusProviderSummary> statusProviderSummaries,
        IReadOnlyList<IDoctorProbe> doctorProbes,
        IReadOnlyList<GuestDoctorProbeSummary> doctorProbeSummaries,
        IReadOnlyList<IContentSortProvider> contentSortProviders,
        IReadOnlyList<GuestContentSortProviderSummary> contentSortProviderSummaries,
        IReadOnlyList<GuestLaunchExtensionSummary> launchExtensionSummaries,
        IReadOnlyList<IShareGame> shareGames,
        IReadOnlyList<GuestShareGameSummary> shareGameSummaries,
        IReadOnlyList<IServerBrowser> serverBrowsers,
        IReadOnlyList<GuestServerBrowserSummary> serverBrowserSummaries,
        IReadOnlyList<INetplayGame> netplayGames,
        IReadOnlyList<GuestNetplayGameSummary> netplayGameSummaries,
        IReadOnlyList<GuestAttachmentSummary> attachmentSummaries,
        IExecutionContext executionContext,
        GuestModuleConfiguration configuration,
        PluginHost host,
        IReadOnlyList<GuestPluginSnapshot> pluginSnapshots,
        GuestHostCaller caller,
        GuestExtensionPointRuntime extensionContracts,
        HttpClient httpClient,
        GuestModuleLoadContext loadContext,
        TrustLevel pluginTrust,
        ILogger logger)
    {
        _moduleId = moduleId;
        _groups = groups;
        _games = games;
        _gameSummaries = gameSummaries;
        _statusProviders = statusProviders;
        _statusProviderSummaries = statusProviderSummaries;
        _doctorProbes = doctorProbes;
        _doctorProbeSummaries = doctorProbeSummaries;
        _contentSortProviders = contentSortProviders;
        _contentSortProviderSummaries = contentSortProviderSummaries;
        _launchExtensionSummaries = launchExtensionSummaries;
        _shareGames = shareGames;
        _shareGameSummaries = shareGameSummaries;
        _serverBrowsers = serverBrowsers;
        _serverBrowserSummaries = serverBrowserSummaries;
        _netplayGames = netplayGames;
        _netplayGameSummaries = netplayGameSummaries;
        _attachmentSummaries = attachmentSummaries;
        _executionContext = executionContext;
        _configuration = configuration;
        _host = host;
        _plugins = configuration.Plugins;
        _pluginSnapshots = pluginSnapshots;
        _caller = caller;
        _extensionContracts = extensionContracts;
        _httpClient = httpClient;
        _loadContext = loadContext;
        _pluginTrust = pluginTrust;
        _logger = logger;
    }

    /// <summary>The module identity loaded from bootstrap.</summary>
    public string ModuleId => _moduleId;

    /// <summary>Resolve/invoke runtime for contract extension points. Guest consumers call host
    /// broker resolution and invocation over bounded host calls; provider operations run from the
    /// local worker snapshot.</summary>
    public IExtensionContractRuntime ExtensionContracts => _extensionContracts;

    /// <summary>The command groups the loaded module declares.</summary>
    public IReadOnlyList<ModuleCommandGroup> Groups => _groups;

    /// <summary>Plugin identities the module registered, in registration order.</summary>
    public IReadOnlyList<PluginId> PluginIds => [.. _plugins.Select(plugin => plugin.Id)];

    /// <summary>Contributions recorded into guest-owned registries.</summary>
    public IReadOnlyList<GuestContributionSummary> RecordedContributions =>
        [.. _configuration.Recorded];

    /// <summary>Contributions the guest recorded but cannot execute (daemon handlers).</summary>
    public IReadOnlyList<GuestContributionSummary> UnsupportedContributions =>
        [.. _configuration.Unsupported];

    /// <summary>Starts a runtime from a strict bootstrap JSON document.</summary>
    public static Task<GuestModuleRuntime> StartAsync(
        string bootstrapJson,
        IGuestHostTransport transport,
        CancellationToken ct = default) =>
        StartAsync(bootstrapJson, transport, options: null, ct);

    /// <summary>Starts a runtime from a strict bootstrap JSON document with explicit runtime
    /// options.</summary>
    public static Task<GuestModuleRuntime> StartAsync(
        string bootstrapJson,
        IGuestHostTransport transport,
        GuestModuleRuntimeOptions? options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var config = GuestBootstrapConfig.Parse(bootstrapJson);
        return StartAsync(config, transport, options, ct);
    }

    /// <summary>Starts a runtime from an already-constructed bootstrap configuration.</summary>
    public static async Task<GuestModuleRuntime> StartAsync(
        GuestBootstrapConfig bootstrap,
        IGuestHostTransport transport,
        GuestModuleRuntimeOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bootstrap);
        ArgumentNullException.ThrowIfNull(transport);
        options ??= new GuestModuleRuntimeOptions();
        var config = bootstrap.ValidateAndNormalize();
        var logger = options.Logger ?? NullLogger.Instance;
        var assemblyPath = config.ResolveAssemblyPath();
        var context = new GuestModuleLoadContext(config.ModulePath, assemblyPath, config.ModuleId);
        HttpClient? httpClient = null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            var module = LoadModule(assembly, config, assemblyPath);
            var (runtime, client) = await CreateRuntimeAsync(
                config, transport, options, logger, context, module, ct).ConfigureAwait(false);
            httpClient = client;
            return runtime;
        }
        catch
        {
            httpClient?.Dispose();
            context.Unload();
            throw;
        }
    }

    private static ILauncherModule LoadModule(
        Assembly assembly,
        GuestBootstrapConfig config,
        string assemblyPath)
    {
        var contract = assembly.GetCustomAttribute<LauncherModuleContractAttribute>();
        if (contract is null)
        {
            throw new GuestModuleLoadException(
                $"Module assembly '{Path.GetFileName(assemblyPath)}' has no "
                + $"[assembly: LauncherModuleContract(ModuleContract.Version)] stamp; this host "
                + $"speaks contract {ModuleContract.Version}.");
        }

        if (contract.Version != ModuleContract.Version)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' speaks module contract version {contract.Version}; "
                + $"this host speaks {ModuleContract.Version}.");
        }

        var entry = assembly.GetType(config.Entry, throwOnError: false);
        if (entry is null)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' entry type '{config.Entry}' was not found in "
                + $"'{Path.GetFileName(assemblyPath)}'.");
        }

        if (!entry.IsClass || entry.IsAbstract || entry.IsInterface
            || !typeof(ILauncherModule).IsAssignableFrom(entry))
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' entry '{config.Entry}' is not a constructible "
                + $"{nameof(ILauncherModule)}.");
        }

        if (entry.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' entry '{config.Entry}' needs a public parameterless constructor.");
        }

        ILauncherModule? module;
        try
        {
            module = Activator.CreateInstance(entry) as ILauncherModule;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var inner = exception is TargetInvocationException { InnerException: { } invocation }
                ? invocation.Message
                : exception.Message;
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' entry '{config.Entry}' could not be constructed: {inner}",
                exception);
        }

        if (module is null)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' entry '{config.Entry}' did not produce an "
                + $"{nameof(ILauncherModule)}.");
        }

        if (!string.Equals(module.Id, config.ModuleId, StringComparison.Ordinal))
        {
            throw new GuestModuleLoadException(
                $"Module manifest id '{config.ModuleId}' does not match loaded module id '{module.Id}'.");
        }

        return module;
    }

    private static async Task<(GuestModuleRuntime Runtime, HttpClient Client)> CreateRuntimeAsync(
        GuestBootstrapConfig config,
        IGuestHostTransport transport,
        GuestModuleRuntimeOptions options,
        ILogger logger,
        GuestModuleLoadContext context,
        ILauncherModule module,
        CancellationToken ct)
    {
        GuestProcessEnvironment.Apply(config);
        if (options.HttpRequestTimeout <= TimeSpan.Zero
            || options.HttpRequestTimeout == Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "HTTP timeout must be positive.");
        }
        if (options.HttpMaxResponseBodyBytes <= 0
            || options.HttpMaxResponseBodyBytes > GuestModuleRuntimeOptions.MaximumHttpResponseBodyBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"HTTP response body cap must be between 1 and {GuestModuleRuntimeOptions.MaximumHttpResponseBodyBytes} bytes.");
        }

        var caller = new GuestHostCaller(transport);
        var extensionContracts = new GuestExtensionPointRuntime(caller);
        var store = new GuestStore(config.StateRoot);
        var events = new GuestEvents(logger);
        var jobs = new GuestJobs();
        var secrets = new GuestSecretVault();
        var prompt = new GuestPrompt(caller, config.ModuleOptions.PromptBridge);
        var conflictDemand = new GuestConflictDemand();
        var handler = new GuestHttpMessageHandler(
            caller,
            options.HttpRequestTimeout,
            options.HttpMaxRequestBodyBytes,
            options.HttpMaxResponseBodyBytes);
        var httpClient = new HttpClient(handler, disposeHandler: true);
        try
        {
        var services = new ModuleServices();
        var accountProviders = new AccountProviderRegistry();
        var shareGames = services.Find<ShareGameRegistry>() ?? new ShareGameRegistry();
        if (services.Find<ShareGameRegistry>() is null)
            services.Provide(shareGames);
        var contentSortProviders = new ContentSortProviderRegistry();
        var launchExtensions = services.Find<LaunchExtensionRegistry>() ?? new LaunchExtensionRegistry();
        if (services.Find<LaunchExtensionRegistry>() is null)
            services.Provide(launchExtensions);
        var storeIntegrations = services.Find<StoreIntegrationRegistry>() ?? new StoreIntegrationRegistry();
        if (services.Find<StoreIntegrationRegistry>() is null)
            services.Provide(storeIntegrations);
        if (config.StoreInstalls.Count != 0)
            services.Provide<IReadOnlyList<StoreApp>>(config.StoreInstalls);
        var partyInvites = new PartyInviteRegistry();
        var serverBrowsers = services.Find<ServerBrowserRegistry>() ?? new ServerBrowserRegistry();
        if (services.Find<ServerBrowserRegistry>() is null)
            services.Provide(serverBrowsers);
        var netplayGames = services.Find<NetplayGameRegistry>() ?? new NetplayGameRegistry();
        if (services.Find<NetplayGameRegistry>() is null)
            services.Provide(netplayGames);
        var dynamicSources = new DynamicCommandSourceRegistry();
        var gameStatuses = new GuestGameStatusRegistry();

        var moduleOptions = new ModuleOptions(
            config.ModuleOptions.MachineReadable,
            Progress: null,
            config.ModuleOptions.Configuration)
        {
            PromptBridge = config.ModuleOptions.PromptBridge,
            IsDaemon = config.ModuleOptions.IsDaemon,
            GameProgress = null,
        }.WithSettings(config.ModuleOptions.DeclaredSettings);

        services.Provide<IStore>(store);
        if (config.Workspace is { } workspace)
        {
            services.Provide(new Re.Kernel.KernelWorkspace(workspace.Root)
            {
                StoreRoot = workspace.StoreRoot,
                AdditionalStoreRoots = workspace.AdditionalStoreRoots.Count == 0
                    ? null
                    : workspace.AdditionalStoreRoots,
                StoreCapacities = workspace.StoreCapacities.Count == 0
                    ? null
                    : workspace.StoreCapacities
                        .Select(capacity => new Re.Kernel.ContentStoreRootCapacity(
                            capacity.Root,
                            capacity.CapacityBytes))
                        .ToArray(),
            });
        }
        if (config.ProductPaths is { } productPaths)
        {
            services.Provide(ProductPaths.RestoreForGuest(
                productPaths.Data,
                productPaths.Config,
                productPaths.Cache,
                productPaths.RuntimeRoot,
                productPaths.PortableRoot,
                productPaths.InstallRoot,
                productPaths.ProfileRoot,
                productPaths.ResolveEndpointFromEnvironment));
        }
        services.Provide<IEvents>(events);
        services.Provide<IJobs>(jobs);
        services.Provide<ISecretVault>(secrets);
        services.Provide<IPrompt>(prompt);
        services.Provide<IConflictDemand>(conflictDemand);
        services.Provide<ILogger>(logger);
        services.Provide<ModuleOptions>(moduleOptions);
        services.Provide<HttpClient>(httpClient);
        services.Provide<IPlatformEnvironment>(new GuestPlatformEnvironment(config.Platform));
        services.Provide<IPlatformPaths>(new GuestPlatformPaths(config.Paths));
        services.Provide<IHostInfo>(new GuestHostInfo(config.HostInfo));
        services.Provide<TimeProvider>(TimeProvider.System);
        if (config.HasService("process-query"))
            services.Provide<IProcessQuery>(new GuestProcessQuery(caller));
        if (config.HasService("process-sessions"))
            services.Provide<IProcessSessions>(new GuestProcessSessions(caller));
        if (config.HasService("play-stats"))
            services.Provide<IPlayStats>(new GuestPlayStats(caller));
        if (config.HasService("settings"))
            services.Provide<ISettingsService>(new GuestSettingsService(caller));
        if (config.HasService("launch-session-outputs"))
            services.Provide<ILaunchSessionOutputs>(new GuestLaunchSessionOutputs(caller));
        if (config.HasService("content-references"))
            services.Provide<IContentReferences>(new GuestContentReferences(caller));
        if (config.HasService("game-launch-gate"))
            services.Provide<IGameLaunchGate>(new GuestLaunchGate(caller));
        if (config.HasService("game-update-gate"))
            services.Provide<IGameUpdateGate>(new GuestUpdateGate(caller));
        if (config.HasService("content-update-gate"))
            services.Provide<IContentUpdateGate>(new GuestContentUpdateGate(caller));
        if (config.HasService("launch-workflow"))
            services.Provide<ILaunchWorkflow>(new GuestLaunchWorkflow(caller));
        if (config.HasService("account-launch-workflow"))
            services.Provide<IAccountLaunchWorkflow>(new GuestAccountLaunchWorkflow(caller));
        if (config.HasService("reconciliation-workflow"))
            services.Provide<IReconciliationWorkflow>(new GuestReconciliationWorkflow(caller));
        if (config.HasService("external-play-sessions"))
            services.Provide<IExternalPlaySessions>(new GuestExternalPlaySessions(caller));
        if (config.HasService("external-handoff"))
            services.Provide<IExternalHandoff>(new GuestExternalHandoff(caller));
        if (config.HasService("account.directory"))
            services.Provide<IAccountDirectory>(new GuestAccountDirectory(caller));
        if (config.HasService("account.session-broker"))
            services.Provide<IAccountSessionBroker>(new GuestAccountSessionBroker(caller));
        if (config.HasService("account.session-file"))
            services.Provide<IAccountSessionFileProjection>(new GuestAccountSessionFileProjection(caller));
        if (config.HasService("import-staging"))
            services.Provide<IImportStaging>(new GuestImportStaging(caller));
        if (config.HasService("selected-file"))
            services.Provide<ISelectedFileAccess>(new GuestSelectedFileAccess(caller));
        if (config.HasService("java-runtime-probe"))
        {
            var javaProbe = new GuestJavaRuntimeProbe(caller);
            services.Provide<IJavaRuntimeProbe>(javaProbe);
            services.Provide<IJavaHomeProbe>(javaProbe);
        }
        services.Provide(accountProviders);
        services.Provide(contentSortProviders);
        services.Provide(partyInvites);
        services.Provide(dynamicSources);
        services.Provide<IGameStatusRegistry>(gameStatuses);
        services.Provide<IExtensionContractRuntime>(extensionContracts);

        var host = new PluginHost(
            store, events, jobs, secrets, conflictDemand, logger, prompt,
            extensionContracts: extensionContracts);
        host.AddPlugin(GuestVocabularyPlugin.PluginId, new GuestVocabularyPlugin(), TrustLevel.Trusted);
        var origin = new ModuleOrigin(
            config.ModuleId,
            config.Origin?.ManifestVersion ?? "0.0.0",
            config.Origin?.SchemaVersion ?? ModuleContract.Version,
            config.Origin?.GenerationId ?? "guest",
            config.ModulePath,
            config.Origin?.Verification ?? "Guest");

        var configuration = new GuestModuleConfiguration(services);
        try
        {
            module.Configure(configuration);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' configure failed: {exception.Message}",
                exception);
        }

        var contentSortProviderList = configuration.ContentSortProviders;
        if (contentSortProviderList.Count > GuestContributionLimits.MaxContentSortProviders)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' registers more than "
                + $"{GuestContributionLimits.MaxContentSortProviders} content-sort providers.");
        }
        var contentSortProviderSummaries = new List<GuestContentSortProviderSummary>(
            contentSortProviderList.Count);
        var contentSortGameIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < contentSortProviderList.Count; index++)
        {
            var gameId = contentSortProviderList[index]?.GameId;
            if (string.IsNullOrWhiteSpace(gameId)
                || gameId.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(gameId))
            {
                throw new GuestModuleLoadException(
                    $"Module '{config.ModuleId}' content-sort provider {index} has an invalid game id.");
            }
            if (!contentSortGameIds.Add(gameId))
            {
                throw new GuestModuleLoadException(
                    $"Module '{config.ModuleId}' registers content-sort provider game '{gameId}' "
                    + "more than once.");
            }
            contentSortProviderSummaries.Add(new GuestContentSortProviderSummary(index, gameId));
        }

        var launchExtensionSummaries = BuildLaunchExtensionSummaries(
            config.ModuleId,
            configuration.LaunchExtensions);

        try
        {
            foreach (var (id, plugin) in configuration.Plugins)
                host.AddPlugin(id, plugin, options.PluginTrust, origin);

            foreach (var provider in configuration.AccountProviders)
                accountProviders.Register(provider);
            foreach (var game in configuration.ShareGames)
                shareGames.Add(game);
            foreach (var provider in contentSortProviderList)
                contentSortProviders.Add(provider);
            foreach (var extension in configuration.LaunchExtensions)
                launchExtensions.Add(extension);
            foreach (var integration in configuration.StoreIntegrations)
                storeIntegrations.Add(integration);
            foreach (var (game, _) in configuration.Games)
                gameStatuses.Add(game);
            foreach (var (pluginId, attachment) in configuration.Attachments)
                host.Attach(pluginId, attachment);
        }
        catch (Exception exception)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' registration failed: {exception.Message}",
                exception);
        }

        await host.BuildAsync(ct).ConfigureAwait(false);

        var failures = new List<string>();
        foreach (var (id, _) in configuration.Plugins)
        {
            var state = host.State(id);
            if (state is not (PluginState.Failed or PluginState.Quarantined))
                continue;
            var reasons = host.Diagnostics(id)
                .Where(status => status.Verdict == ContributionVerdict.Misconfigured)
                .Select(status => status.Reason ?? status.Point.Value)
                .ToArray();
            failures.Add(
                $"plugin '{id.Value}' is {state}"
                + (reasons.Length > 0 ? $" ({string.Join("; ", reasons)})" : string.Empty));
        }

        if (failures.Count > 0)
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' plugin activation failed: {string.Join("; ", failures)}.");

        var installedPlugins = host.InstalledPlugins.ToDictionary(plugin => plugin.Id);
        var hostSnapshot = host.SnapshotRegistration();
        var localContractPoints = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var localContractContributions = new List<GuestLocalContractContribution>();
        var pluginSnapshots = new List<GuestPluginSnapshot>(configuration.Plugins.Count);
        var subjectKindContributions = host
            .ExtensionPoint<SubjectKindDeclaration>(VocabularyPoints.SubjectKinds)
            .Contributions;
        var sourceContributions = host
            .ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions;
        foreach (var (id, _) in configuration.Plugins)
        {
            var pluginRegistration = hostSnapshot.Plugins
                .FirstOrDefault(registration => registration.Id == id)
                ?? throw new GuestModuleLoadException(
                    $"Module '{config.ModuleId}' has no registration record for plugin '{id.Value}'.");

            var contractPoints = new List<GuestContractPointDeclaration>();
            foreach (var declared in pluginRegistration.DeclaredExtensionPoints)
            {
                if (declared.Contract is null)
                {
                    throw new GuestModuleLoadException(
                        $"guest.legacy-extension-point: module '{config.ModuleId}' plugin "
                        + $"'{id.Value}' declares legacy CLR extension point '{declared.Id.Value}'; "
                        + "guest modules must declare contract extension points with bounded JSON "
                        + "operations.");
                }
                if (declared.Operations is null)
                {
                    throw new GuestModuleLoadException(
                        $"Module '{config.ModuleId}' plugin '{id.Value}' declares contract point "
                        + $"'{declared.Id.Value}' without a bounded operation list.");
                }
                var pointDeclaration = new GuestContractPointDeclaration(
                    declared.Contract.Point.Value,
                    declared.Contract.Id,
                    declared.Contract.Version,
                    declared.Contract.Digest,
                    [.. declared.Operations],
                    declared.Policy);
                if (GuestExtensionPointValidation.ValidatePoint(pointDeclaration) is { } pointError)
                {
                    throw new GuestModuleLoadException(
                        $"Module '{config.ModuleId}' plugin '{id.Value}' declares invalid contract "
                        + $"point '{declared.Contract.Point.Value}': {pointError}.");
                }
                if (!localContractPoints.TryAdd(pointDeclaration.Point, pointDeclaration.Operations))
                {
                    throw new GuestModuleLoadException(
                        $"Module '{config.ModuleId}' declares contract point "
                        + $"'{pointDeclaration.Point}' more than once.");
                }
                contractPoints.Add(pointDeclaration);
            }

            var contractContributions = new List<GuestContractContribution>();
            foreach (var contribution in pluginRegistration.StaticContributions)
            {
                if (contribution.ContributionType != typeof(ExtensionContractContribution))
                    continue;
                if (contribution.IsLazy
                    || contribution.Value is not ExtensionContractContribution contractContribution)
                {
                    throw new GuestModuleLoadException(
                        $"Module '{config.ModuleId}' plugin '{id.Value}' declares a contract "
                        + $"contribution on point '{contribution.Point.Value}' that is not a static "
                        + "bounded descriptor and handler.");
                }
                var contributionSummary = new GuestContractContribution(
                    contribution.Point.Value,
                    contribution.Meta.Id ?? string.Empty,
                    contractContribution.Descriptor,
                    contribution.Meta.Priority,
                    contribution.Meta.Description);
                if (GuestExtensionPointValidation.ValidateContribution(contributionSummary)
                    is { } contributionError)
                {
                    throw new GuestModuleLoadException(
                        $"Module '{config.ModuleId}' plugin '{id.Value}' declares invalid contract "
                        + $"contribution on '{contribution.Point.Value}': {contributionError}.");
                }
                contractContributions.Add(contributionSummary);
                localContractContributions.Add(new GuestLocalContractContribution(
                    id.Value,
                    contribution.Point.Value,
                    contributionSummary.Key,
                    contractContribution.Handler));
            }

            var trust = installedPlugins.TryGetValue(id, out var descriptor)
                ? descriptor.Trust
                : options.PluginTrust;
            var kinds = new List<GuestSubjectKindContribution>();
            foreach (var contribution in subjectKindContributions)
            {
                if (contribution.Source != id || contribution.Value is null)
                    continue;
                kinds.Add(new GuestSubjectKindContribution(
                    contribution.Value.Kind,
                    [.. contribution.Value.Aspects.Select(aspect => aspect.Value)],
                    contribution.Value.DisplayName));
            }
            var sources = new List<GuestSourceContribution>();
            foreach (var contribution in sourceContributions)
            {
                if (contribution.Source != id || contribution.Value is null)
                    continue;
                sources.Add(new GuestSourceContribution(
                    contribution.Value.Kind,
                    contribution.Value.Prefix,
                    contribution.Value.Purpose));
            }

            var pluginServices = host.Services(id);
            var exports = new List<string>(GuestPluginExportNames.All.Count);
            if (HasExport<IStorageBoundaryProvider>(pluginServices))
                exports.Add(GuestPluginExportNames.StorageBoundary);
            if (HasExport<IReconcilable>(pluginServices))
                exports.Add(GuestPluginExportNames.Reconcilable);
            if (HasExport<ILaunchable>(pluginServices))
                exports.Add(GuestPluginExportNames.Launchable);
            if (HasExport<ISnapshotable>(pluginServices))
                exports.Add(GuestPluginExportNames.Snapshotable);
            if (HasExport<IPresentable>(pluginServices))
                exports.Add(GuestPluginExportNames.Presentable);

            var snapshot = new GuestPluginSnapshot(
                id.Value,
                host.State(id),
                trust,
                [.. host.Declarations(id)])
            {
                SubjectKinds = kinds,
                Sources = sources,
                Exports = exports,
                ContractPoints = contractPoints,
                ContractContributions = contractContributions,
            };
            if (GuestPluginExportValidation.ValidatePluginSnapshot(snapshot) is { } validationError)
            {
                throw new GuestModuleLoadException(
                    $"Module '{config.ModuleId}' plugin '{id.Value}' has invalid vocabulary, "
                    + $"contract or export metadata: {validationError}.");
            }
            pluginSnapshots.Add(snapshot);
        }
        if (GuestExtensionPointValidation.ValidateModule(pluginSnapshots) is { } moduleError)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' has invalid contract metadata: {moduleError}.");
        }
        try
        {
            extensionContracts.InitializeLocal(localContractPoints, localContractContributions);
        }
        catch (GuestModuleLoadException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new GuestModuleLoadException(
                $"Module '{config.ModuleId}' contract snapshot is invalid: {exception.Message}",
                exception);
        }

        var games = new Dictionary<string, IGameStatus>(StringComparer.Ordinal);
        var summaries = new List<GuestGameSummary>(configuration.Games.Count);
        foreach (var (game, owner) in configuration.Games)
        {
            games[game.Id] = game;
            summaries.Add(GuestGameSummaryBuilder.Create(game, owner?.Value));
        }

        var statusProviders = gameStatuses.Providers;
        var statusProviderSummaries = new List<GuestStatusProviderSummary>(
            Math.Min(statusProviders.Count, GuestContributionLimits.MaxStatusProviders));
        for (var index = 0;
             index < statusProviders.Count && index < GuestContributionLimits.MaxStatusProviders;
             index++)
        {
            statusProviderSummaries.Add(new GuestStatusProviderSummary(
                index,
                BoundProviderTypeName(statusProviders[index].GetType().Name)));
        }

        var doctorProbes = configuration.DoctorProbes;
        var doctorProbeSummaries = new List<GuestDoctorProbeSummary>(
            Math.Min(doctorProbes.Count, GuestContributionLimits.MaxDoctorProbes));
        for (var index = 0;
             index < doctorProbes.Count && index < GuestContributionLimits.MaxDoctorProbes;
             index++)
        {
            doctorProbeSummaries.Add(new GuestDoctorProbeSummary(
                index,
                doctorProbes[index].Id,
                doctorProbes[index].Area));
        }

        var shareGameList = shareGames.Games;
        var serverBrowserList = serverBrowsers.List();
        var netplayGameList = netplayGames.Games;
        var shareGameSummaries = BuildShareGameSummaries(config.ModuleId, shareGameList);
        var serverBrowserSummaries = BuildServerBrowserSummaries(
            config.ModuleId,
            serverBrowserList);
        var netplayGameSummaries = BuildNetplayGameSummaries(
            config.ModuleId,
            netplayGameList);
        var attachmentSummaries = BuildAttachmentSummaries(
            config.ModuleId,
            configuration,
            shareGameList,
            serverBrowserList,
            netplayGameList);
        var executionContext = new GuestExecutionContext(
            new PluginId(config.ModuleId),
            logger,
            jobs,
            prompt,
            new GuestModuleServiceProvider(services));

        var groups = module.Groups is null
            ? Array.Empty<ModuleCommandGroup>()
            : [.. module.Groups];
        var runtime = new GuestModuleRuntime(
            config.ModuleId,
            groups,
            games,
            summaries,
            statusProviders,
            statusProviderSummaries,
            doctorProbes,
            doctorProbeSummaries,
            contentSortProviderList,
            contentSortProviderSummaries,
            launchExtensionSummaries,
            shareGameList,
            shareGameSummaries,
            serverBrowserList,
            serverBrowserSummaries,
            netplayGameList,
            netplayGameSummaries,
            attachmentSummaries,
            executionContext,
            configuration,
            host,
            pluginSnapshots,
            caller,
            extensionContracts,
            httpClient,
            context,
            options.PluginTrust,
            logger);
        return (runtime, httpClient);
        }
        catch
        {
            httpClient.Dispose();
            throw;
        }
    }

    /// <summary>Builds the registration snapshot with the module identity, groups, game metadata,
    /// plugin states and each active plugin's command declarations.</summary>
    public GuestRegistrationSnapshot GetRegistrationSnapshot()
    {
        var plugins = new List<GuestPluginSnapshot>(_pluginSnapshots.Count);
        foreach (var snapshot in _pluginSnapshots)
        {
            var state = _host.State(new PluginId(snapshot.Id));
            plugins.Add(state == snapshot.State ? snapshot : snapshot with { State = state });
        }

        return new GuestRegistrationSnapshot(
            _moduleId,
            _groups,
            _gameSummaries,
            plugins,
            [.. _configuration.Recorded],
            [.. _configuration.Unsupported])
        {
            StatusProviders = _statusProviderSummaries,
            DoctorProbes = _doctorProbeSummaries,
            ContentSortProviders = _contentSortProviderSummaries,
            LaunchExtensions = _launchExtensionSummaries,
            ShareGames = _shareGameSummaries,
            ServerBrowsers = _serverBrowserSummaries,
            NetplayGames = _netplayGameSummaries,
            Attachments = _attachmentSummaries,
        };
    }

    private static List<GuestLaunchExtensionSummary> BuildLaunchExtensionSummaries(
        string moduleId,
        IReadOnlyList<ILaunchExtension> extensions)
    {
        if (extensions.Count > GuestContributionLimits.MaxLaunchExtensions)
        {
            throw new GuestModuleLoadException(
                $"Module '{moduleId}' registers more than "
                + $"{GuestContributionLimits.MaxLaunchExtensions} launch extensions.");
        }
        var summaries = new List<GuestLaunchExtensionSummary>(extensions.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < extensions.Count; index++)
        {
            var extension = extensions[index]
                ?? throw new GuestModuleLoadException(
                    $"Module '{moduleId}' registered a null launch extension at ordinal {index}.");
            string id;
            try
            {
                id = extension.Id;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' launch extension metadata at ordinal {index} is invalid: "
                    + exception.Message,
                    exception);
            }

            if (string.IsNullOrWhiteSpace(id)
                || id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(id))
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' launch extension at ordinal {index} has an invalid id.");
            }
            if (!seenIds.Add(id))
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' registers launch extension '{id}' more than once.");
            }
            summaries.Add(new GuestLaunchExtensionSummary(index, id));
        }
        return summaries;
    }

    private static List<GuestShareGameSummary> BuildShareGameSummaries(
        string moduleId,
        IReadOnlyList<IShareGame> games)
    {
        if (games.Count > GuestContributionLimits.MaxShareGames)
        {
            throw new GuestModuleLoadException(
                $"Module '{moduleId}' registers more than "
                + $"{GuestContributionLimits.MaxShareGames} share adapters.");
        }
        var summaries = new List<GuestShareGameSummary>(games.Count);
        for (var index = 0; index < games.Count; index++)
        {
            var game = games[index]
                ?? throw new GuestModuleLoadException(
                    $"Module '{moduleId}' registered a null share adapter at ordinal {index}.");
            string gameId;
            string displayName;
            GuestSharePayloadContractSummary? contract = null;
            try
            {
                gameId = game.GameId;
                displayName = game.DisplayName;
                if (game is IShareGamePayloadContract holder
                    && holder.PayloadContract is { } payloadContract)
                {
                    contract = new GuestSharePayloadContractSummary(
                        payloadContract.NormalizedReferences,
                        payloadContract.AcceptedGap);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' share adapter metadata at ordinal {index} is invalid: "
                    + exception.Message,
                    exception);
            }

            var summary = new GuestShareGameSummary(index, gameId, displayName, contract);
            if (GuestContributionValidation.ValidateShareGameSummary(summary) is { } error)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' share adapter descriptor is invalid: {error}");
            }
            summaries.Add(summary);
        }
        return summaries;
    }

    private static List<GuestServerBrowserSummary> BuildServerBrowserSummaries(
        string moduleId,
        IReadOnlyList<IServerBrowser> browsers)
    {
        if (browsers.Count > GuestContributionLimits.MaxServerBrowsers)
        {
            throw new GuestModuleLoadException(
                $"Module '{moduleId}' registers more than "
                + $"{GuestContributionLimits.MaxServerBrowsers} server browsers.");
        }
        var summaries = new List<GuestServerBrowserSummary>(browsers.Count);
        for (var index = 0; index < browsers.Count; index++)
        {
            var browser = browsers[index]
                ?? throw new GuestModuleLoadException(
                    $"Module '{moduleId}' registered a null server browser at ordinal {index}.");
            string gameId;
            bool supportsJoin;
            try
            {
                gameId = browser.GameId;
                supportsJoin = browser is IServerBrowserJoin;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' server browser metadata at ordinal {index} is invalid: "
                    + exception.Message,
                    exception);
            }

            var summary = new GuestServerBrowserSummary(index, gameId, supportsJoin);
            if (GuestContributionValidation.ValidateServerBrowserSummary(summary)
                is { } error)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' server browser descriptor is invalid: {error}");
            }
            summaries.Add(summary);
        }
        return summaries;
    }

    private static List<GuestNetplayGameSummary> BuildNetplayGameSummaries(
        string moduleId,
        IReadOnlyList<INetplayGame> games)
    {
        if (games.Count > GuestContributionLimits.MaxNetplayGames)
        {
            throw new GuestModuleLoadException(
                $"Module '{moduleId}' registers more than "
                + $"{GuestContributionLimits.MaxNetplayGames} netplay adapters.");
        }
        var summaries = new List<GuestNetplayGameSummary>(games.Count);
        for (var index = 0; index < games.Count; index++)
        {
            var game = games[index]
                ?? throw new GuestModuleLoadException(
                    $"Module '{moduleId}' registered a null netplay adapter at ordinal {index}.");
            string gameId;
            try
            {
                gameId = game.GameId;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' netplay adapter metadata at ordinal {index} is invalid: "
                    + exception.Message,
                    exception);
            }

            var summary = new GuestNetplayGameSummary(index, gameId);
            if (GuestContributionValidation.ValidateNetplayGameSummary(summary)
                is { } error)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' netplay adapter descriptor is invalid: {error}");
            }
            summaries.Add(summary);
        }
        return summaries;
    }

    private static List<GuestAttachmentSummary> BuildAttachmentSummaries(
        string moduleId,
        GuestModuleConfiguration configuration,
        IReadOnlyList<IShareGame> shareGames,
        IReadOnlyList<IServerBrowser> browsers,
        IReadOnlyList<INetplayGame> netplayGames)
    {
        var attachments = configuration.Attachments;
        if (attachments.Count > GuestContributionLimits.MaxAttachments)
        {
            throw new GuestModuleLoadException(
                $"Module '{moduleId}' registers more than "
                + $"{GuestContributionLimits.MaxAttachments} plugin attachments.");
        }
        var pluginIds = configuration.Plugins
            .Select(plugin => plugin.Id.Value)
            .ToHashSet(StringComparer.Ordinal);
        var summaries = new List<GuestAttachmentSummary>(attachments.Count);
        for (var index = 0; index < attachments.Count; index++)
        {
            var (pluginId, attachment) = attachments[index];
            if (!pluginIds.Contains(pluginId.Value))
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' attachment names plugin '{pluginId.Value}', "
                    + "which the module did not declare.");
            }
            if (attachment is null)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' attachment at ordinal {index} is null.");
            }

            string kind;
            string? targetId;
            try
            {
                (kind, targetId) = DescribeAttachment(
                    attachment,
                    shareGames,
                    browsers,
                    netplayGames);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' attachment metadata at ordinal {index} is invalid: "
                    + exception.Message,
                    exception);
            }

            var summary = new GuestAttachmentSummary(index, pluginId.Value, kind, targetId);
            if (GuestContributionValidation.ValidateAttachmentSummary(summary) is { } error)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' attachment descriptor is invalid: {error}");
            }
            var exists = kind switch
            {
                GuestAttachmentKinds.ShareGame => shareGames.Any(
                    game => string.Equals(game.GameId, targetId, StringComparison.Ordinal)),
                GuestAttachmentKinds.ServerBrowser => browsers.Any(
                    browser => string.Equals(browser.GameId, targetId, StringComparison.Ordinal)),
                GuestAttachmentKinds.NetplayGame => netplayGames.Any(
                    game => string.Equals(game.GameId, targetId, StringComparison.OrdinalIgnoreCase)),
                _ => true,
            };
            if (!exists)
            {
                throw new GuestModuleLoadException(
                    $"Module '{moduleId}' attachment at ordinal {index} targets '"
                    + $"{targetId}', which is not a registered {kind}.");
            }
            summaries.Add(summary);
        }
        return summaries;
    }

    private static (string Kind, string? TargetId) DescribeAttachment(
        IPluginAttachment attachment,
        IReadOnlyList<IShareGame> shareGames,
        IReadOnlyList<IServerBrowser> browsers,
        IReadOnlyList<INetplayGame> netplayGames)
    {
        if (attachment is ProviderRegistration<string, IServerBrowser> browserRegistration)
        {
            var browser = browsers.FirstOrDefault(
                candidate => ReferenceEquals(candidate, browserRegistration.Provider));
            if (browser is not null)
                return (GuestAttachmentKinds.ServerBrowser, browser.GameId);
        }
        if (attachment is ProviderRegistration<string, INetplayGame> netplayRegistration)
        {
            var game = netplayGames.FirstOrDefault(
                candidate => ReferenceEquals(candidate, netplayRegistration.Provider));
            if (game is not null)
                return (GuestAttachmentKinds.NetplayGame, game.GameId);
        }
        if (attachment is ProviderRegistration<string, IShareGame> shareRegistration)
        {
            var game = shareGames.FirstOrDefault(
                candidate => ReferenceEquals(candidate, shareRegistration.Provider));
            if (game is not null)
                return (GuestAttachmentKinds.ShareGame, game.GameId);
        }
        return (GuestAttachmentKinds.Custom, null);
    }

    private static bool HasExport<TService>(IServiceProvider services)
    {
        if (services is IServiceProviderIsService isService)
            return isService.IsService(typeof(TService));
        try
        {
            return services.GetService(typeof(TService)) is not null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static string BoundProviderTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
            return "provider";
        var bounded = typeName.Length > MaxProviderTypeNameLength
            ? typeName[..MaxProviderTypeNameLength]
            : typeName;
        return GuestJson.HasControl(bounded) ? "provider" : bounded;
    }

    /// <summary>Serializes the registration snapshot as camelCase JSON. Command declarations use
    /// the contract shape from <see cref="CommandDeclaration"/> so the host deserializes them
    /// with the same options.</summary>
    public string GetRegistrationSnapshotJson() =>
        JsonSerializer.Serialize(GetRegistrationSnapshot(), GuestJson.Options);

    /// <summary>Invokes a registered command and returns a reply envelope JSON string
    /// (<c>ok</c>/<c>value</c> or <c>ok</c>/<c>errorCode</c>/<c>errorMessage</c>).</summary>
    public async Task<string> InvokeCommandAsync(
        GuestCommandRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var (pluginId, commandId, descriptor) = ResolveCommand(request.CommandId, request.PluginId);
            object input;
            if (request.Values.HasValue)
            {
                if (!string.IsNullOrWhiteSpace(request.InputJson))
                {
                    return ErrorReply("request.invalid", "Command request cannot carry both 'input' and 'values'.");
                }

                if (!GuestCommandInputBinder.TryBind(
                        request.Values.Value,
                        request.RawTokens,
                        descriptor.TIn,
                        descriptor.Declaration,
                        out var bound,
                        out var bindError))
                {
                    throw new GuestCommandFailure("input.invalid", bindError ?? "Command values could not be bound.");
                }

                input = bound!;
            }
            else
            {
                if (request.RawTokens is { Count: > 0 })
                {
                    return ErrorReply("request.invalid", "Command request 'rawTokens' requires 'values'.");
                }

                input = DeserializeInput(request.InputJson, descriptor.TIn);
            }

            object? output;
            try
            {
                output = await _host.DispatchObjectAsync(pluginId, commandId, input, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestHostCallException exception)
            {
                return ErrorReply("host.call-failed", exception.Message);
            }
            catch (Exception exception)
            {
                return ErrorReply("command.failed", exception.Message);
            }

            JsonElement value;
            try
            {
                value = GuestResultJson.BuildCommandOutput(commandId.Value, pluginId.Value, output);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            return SuccessReply(value);
        }
        catch (GuestCommandFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
    }

    /// <summary>Invokes a command from a JSON request object
    /// <c>{"commandId":"...","pluginId":"...","input":{...}}</c> or the dynamic-command form
    /// <c>{"commandId":"...","pluginId":"...","values":{"game-dir":"...","allow-launch":true},"rawTokens":["..."]}</c>.
    /// <c>pluginId</c>, <c>input</c>/<c>values</c> and <c>rawTokens</c> are optional; <c>input</c> and <c>values</c> are mutually exclusive.</summary>
    public async Task<string> InvokeCommandJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        if (!TryReadCommandRequest(requestJson, out var request, out var error))
            return ErrorReply("request.invalid", error ?? "The command request is invalid.");
        return await InvokeCommandAsync(request!, ct).ConfigureAwait(false);
    }

    /// <summary>Invokes one exported guest plugin capability from a strict request object:
    /// <c>{"pluginId":"...","capability":"...","method":"...","subject":{"kind":"...","id":"..."}, ...}</c>.
    /// The reply value is the validated contract JSON for the invoked capability.</summary>
    public async Task<string> InvokePluginExportJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            GuestPluginExportInvocation invocation;
            try
            {
                using var document = GuestJson.ParseStrict(
                    requestJson,
                    GuestHostReplyCodec.MaxRequestBytes,
                    maxDepth: 32);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new GuestRequestFailure(
                        "The plugin export request must be a JSON object.");
                }
                if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
                {
                    throw new GuestRequestFailure(
                        "The plugin export request contains duplicate properties.");
                }
                invocation = document.RootElement.Deserialize<GuestPluginExportInvocation>(
                        GuestJson.StrictOptions)
                    ?? throw new GuestRequestFailure("The plugin export request is incomplete.");
            }
            catch (JsonException)
            {
                throw new GuestRequestFailure(
                    "The plugin export request is not valid strict JSON or has an invalid shape.");
            }

            if (GuestPluginExportValidation.ValidatePluginExportInvocation(invocation) is { } error)
                throw new GuestRequestFailure(error);

            var pluginId = new PluginId(invocation.PluginId);
            if (!_plugins.Any(plugin => plugin.Id == pluginId))
                throw new GuestPluginExportFailure(
                    "plugin.not-found",
                    $"Plugin '{invocation.PluginId}' is not registered by module '{_moduleId}'.");
            if (_host.State(pluginId) != PluginState.Active)
                throw new GuestPluginExportFailure(
                    "plugin.unavailable",
                    $"Plugin '{invocation.PluginId}' is not active.");

            var result = await InvokePluginExportCoreAsync(
                    _host.Services(pluginId),
                    invocation,
                    ct)
                .ConfigureAwait(false);

            JsonElement value;
            try
            {
                value = invocation.Capability == GuestPluginExportNames.Snapshotable
                    && result is SnapshotPlan plan
                        ? JsonSerializer.SerializeToElement(
                            GuestSnapshotPlanDto.From(plan),
                            GuestJson.Options)
                        : JsonSerializer.SerializeToElement(
                            result,
                            result.GetType(),
                            GuestJson.Options);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    "Plugin export result exceeds the bounded reply size.");
            }
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestPluginExportFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (GuestHostCallException exception)
        {
            return ErrorReply("host.call-failed", exception.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("plugin-export.failed", exception.Message);
        }
    }

    /// <summary>Invokes one registered launch extension from a strict request object
    /// <c>{"index":0,"method":"extend|prepare","context":{...},"description":{...}}</c>.
    /// <c>extend</c> returns the validated <see cref="LaunchDescription"/>; <c>prepare</c>
    /// returns <c>true</c> after the effectful preparation phase succeeds.</summary>
    public async Task<string> InvokeLaunchExtensionJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            GuestLaunchExtensionInvocation invocation;
            try
            {
                using var document = GuestJson.ParseStrict(
                    requestJson,
                    GuestHostReplyCodec.MaxRequestBytes,
                    maxDepth: 32);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new GuestRequestFailure(
                        "The launch extension request must be a JSON object.");
                }
                if (GuestJson.FindDuplicateProperty(document.RootElement) is not null)
                {
                    throw new GuestRequestFailure(
                        "The launch extension request contains duplicate properties.");
                }
                invocation = document.RootElement.Deserialize<GuestLaunchExtensionInvocation>(
                        GuestJson.StrictOptions)
                    ?? throw new GuestRequestFailure("The launch extension request is incomplete.");
            }
            catch (JsonException)
            {
                throw new GuestRequestFailure(
                    "The launch extension request is not valid strict JSON or has an invalid shape.");
            }

            if (GuestPluginExportValidation.ValidateLaunchExtensionInvocation(invocation)
                is { } requestError)
            {
                throw new GuestRequestFailure(requestError);
            }
            if (invocation.Index >= GuestContributionLimits.MaxLaunchExtensions
                || invocation.Index >= _configuration.LaunchExtensions.Count)
            {
                throw new GuestLaunchExtensionFailure(
                    "launch-extension.not-found",
                    $"Launch extension {invocation.Index} is not registered by module '{_moduleId}'.");
            }

            var extension = _configuration.LaunchExtensions[invocation.Index];
            JsonElement value;
            try
            {
                if (string.Equals(invocation.Method, "extend", StringComparison.Ordinal))
                {
                    LaunchDescription extended;
                    try
                    {
                        extended = await extension
                            .ExtendAsync(invocation.Context, invocation.Description, ct)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        throw new GuestLaunchExtensionFailure(
                            "launch-extension.failed",
                            exception.Message);
                    }

                    if (extended is null)
                    {
                        throw new GuestLaunchExtensionFailure(
                            "launch-extension.failed",
                            $"Launch extension '{invocation.Index}' returned no launch description.");
                    }

                    int serializedBytes;
                    try
                    {
                        serializedBytes = JsonSerializer
                            .SerializeToUtf8Bytes(extended, GuestJson.Options)
                            .Length;
                    }
                    catch (Exception exception) when (
                        exception is JsonException or NotSupportedException or InvalidOperationException)
                    {
                        throw new GuestLaunchExtensionFailure(
                            "guest.invalid-result",
                            $"The launch extension result could not be serialized: {exception.Message}");
                    }
                    if (serializedBytes > MaxResultBytes)
                    {
                        throw new GuestLaunchExtensionFailure(
                            "result.too-large",
                            $"Launch extension result exceeds {MaxResultBytes} bytes.");
                    }
                    if (GuestPluginExportValidation.ValidateLaunchDescription(extended)
                        is { } resultError)
                    {
                        throw new GuestLaunchExtensionFailure("guest.invalid-result", resultError);
                    }

                    value = JsonSerializer.SerializeToElement(extended, GuestJson.Options);
                    EnsureResultSize(value);
                }
                else
                {
                    try
                    {
                        await extension
                            .PrepareAsync(invocation.Context, invocation.Description, ct)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        throw new GuestLaunchExtensionFailure(
                            "launch-extension.failed",
                            exception.Message);
                    }

                    value = JsonSerializer.SerializeToElement(true, GuestJson.Options);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("guest.invalid-result", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    "Launch extension result exceeds the bounded reply size.");
            }
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestLaunchExtensionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("launch-extension.failed", exception.Message);
        }
    }

    private async Task<object> InvokePluginExportCoreAsync(
        IServiceProvider services,
        GuestPluginExportInvocation invocation,
        CancellationToken ct)
    {
        switch (invocation.Capability)
        {
            case GuestPluginExportNames.StorageBoundary:
            {
                var provider = services.GetService(typeof(IStorageBoundaryProvider))
                        as IStorageBoundaryProvider
                    ?? throw MissingExport(GuestPluginExportNames.StorageBoundary);
                var declaration = await provider.DescribeAsync(invocation.Subject, ct)
                    .ConfigureAwait(false);
                EnsureValid(
                    GuestPluginExportValidation.ValidateStorageBoundaryDeclaration(
                        declaration, _configuration.Services.Find<Re.Kernel.KernelWorkspace>() is not null));
                return declaration!;
            }
            case GuestPluginExportNames.Reconcilable:
            {
                var planner = services.GetService(typeof(IReconcilable)) as IReconcilable
                    ?? throw MissingExport(GuestPluginExportNames.Reconcilable);
                var steps = await planner.PlanAsync(invocation.Subject, ct).ConfigureAwait(false);
                if (steps.Count > GuestReconciliationPlan.MaxSteps)
                    throw new GuestPluginExportFailure("result.too-large", "Too many installation steps.");
                var plan = new GuestReconciliationPlan(steps);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, GuestJson.Options);
                if (bytes.Length <= MaxResultBytes)
                    return plan;
                return await GuestRegistrationTransport.StageAsync(
                    _caller, bytes, GuestReconciliationPlan.MaxBytes, ct).ConfigureAwait(false);
            }
            case GuestPluginExportNames.Launchable:
            {
                var launchable = services.GetService(typeof(ILaunchable)) as ILaunchable
                    ?? throw MissingExport(GuestPluginExportNames.Launchable);
                if (string.Equals(invocation.Method, "describe", StringComparison.Ordinal))
                {
                    var description = await launchable
                        .DescribeAsync(invocation.Subject, invocation.Request!, ct)
                        .ConfigureAwait(false);
                    EnsureValid(GuestPluginExportValidation.ValidateLaunchDescription(description));
                    return description!;
                }
                var starter = new GuestProcessStarter(_caller, invocation.StarterToken!);
                var outcome = await launchable
                    .StartAsync(
                        invocation.Subject,
                        invocation.Request!,
                        invocation.Approved!,
                        starter,
                        ct)
                    .ConfigureAwait(false);
                EnsureValid(GuestPluginExportValidation.ValidateProcessOutcome(outcome));
                return outcome!;
            }
            case GuestPluginExportNames.Snapshotable:
            {
                var snapshotable = services.GetService(typeof(ISnapshotable)) as ISnapshotable
                    ?? throw MissingExport(GuestPluginExportNames.Snapshotable);
                var plan = await snapshotable.DescribeAsync(invocation.Subject, ct)
                    .ConfigureAwait(false);
                EnsureValid(GuestPluginExportValidation.ValidateSnapshotPlan(plan));
                return plan!;
            }
            case GuestPluginExportNames.Presentable:
            {
                var presentable = services.GetService(typeof(IPresentable)) as IPresentable
                    ?? throw MissingExport(GuestPluginExportNames.Presentable);
                var fields = await presentable.DescribeAsync(invocation.Subject, ct)
                    .ConfigureAwait(false);
                EnsureValid(GuestPluginExportValidation.ValidateSettingFields(fields));
                return fields!;
            }
            default:
                throw new GuestPluginExportFailure(
                    "plugin.export-unsupported",
                    "The plugin export capability is not supported.");
        }
    }

    private GuestPluginExportFailure MissingExport(string capability) =>
        new(
            "plugin.export-missing",
            $"The guest plugin does not export the '{capability}' capability.");

    private static void EnsureValid(string? error)
    {
        if (error is not null)
        {
            throw new GuestPluginExportFailure("guest.invalid-result", error);
        }
    }

    /// <summary>Reads one registered game's status through its <see cref="IGameStatus.InspectAsync"/>.</summary>
    public Task<GameStatus> InspectGameAsync(string gameId, CancellationToken ct = default) =>
        InspectGameCoreAsync(gameId, providerIndex: null, ct);

    /// <summary>Reads one game's status; when <paramref name="providerIndex"/> is supplied the
    /// module's status provider at that ordinal is re-run and the first matching game is used.</summary>
    public Task<GameStatus> InspectGameAsync(
        string gameId,
        int? providerIndex,
        CancellationToken ct = default) =>
        InspectGameCoreAsync(gameId, providerIndex, ct);

    private async Task<GameStatus> InspectGameCoreAsync(
        string gameId,
        int? providerIndex,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(gameId)
            || gameId.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(gameId))
        {
            throw new ArgumentException("Game id is invalid.", nameof(gameId));
        }

        IGameStatus? game;
        if (providerIndex is { } index)
        {
            if (index < 0
                || index >= GuestContributionLimits.MaxStatusProviders
                || index >= _statusProviders.Count)
            {
                throw new KeyNotFoundException(
                    $"Game status provider {index} is not registered by module '{_moduleId}'.");
            }

            IReadOnlyList<IGameStatus> listed;
            try
            {
                listed = await _statusProviders[index].ListAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new InvalidOperationException(
                    $"Game status provider {index} failed: {exception.Message}",
                    exception);
            }

            if (listed is null)
            {
                throw new InvalidOperationException(
                    $"Game status provider {index} returned null from ListAsync.");
            }
            if (listed.Count > GuestContributionLimits.MaxStatusProviderRawGames)
            {
                throw new InvalidOperationException(
                    $"Game status provider {index} returned more than "
                    + $"{GuestContributionLimits.MaxStatusProviderRawGames} games.");
            }

            game = null;
            foreach (var candidate in listed)
            {
                if (candidate is not null
                    && string.Equals(candidate.Id, gameId, StringComparison.Ordinal))
                {
                    game = candidate;
                    break;
                }
            }
        }
        else if (!_games.TryGetValue(gameId, out game))
        {
            throw new KeyNotFoundException(
                $"Game status '{gameId}' is not registered by module '{_moduleId}'.");
        }

        if (game is null)
        {
            throw new KeyNotFoundException(
                $"Game status '{gameId}' is not returned by module '{_moduleId}'.");
        }

        var status = await game.InspectAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"Game status '{gameId}' returned null from InspectAsync.");
        return status;
    }

    /// <summary>Returns a reply envelope JSON string whose value is the serialized
    /// <see cref="GameStatus"/>.</summary>
    public Task<string> InvokeGameStatusAsync(string gameId, CancellationToken ct = default) =>
        InvokeGameStatusCoreAsync(gameId, providerIndex: null, ct);

    /// <summary>Returns a reply envelope for one game status, optionally re-running the
    /// provider at <paramref name="providerIndex"/> to resolve a dynamic game.</summary>
    public Task<string> InvokeGameStatusAsync(
        string gameId,
        int? providerIndex,
        CancellationToken ct = default) =>
        InvokeGameStatusCoreAsync(gameId, providerIndex, ct);

    private async Task<string> InvokeGameStatusCoreAsync(
        string gameId,
        int? providerIndex,
        CancellationToken ct)
    {
        try
        {
            var status = await InspectGameCoreAsync(gameId, providerIndex, ct).ConfigureAwait(false);
            var value = JsonSerializer.SerializeToElement(status, GuestJson.Options);
            EnsureResultSize(value);
            return SuccessReply(value);
        }
        catch (KeyNotFoundException exception)
        {
            return ErrorReply("game.not-found", exception.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestResultTooLargeException exception)
        {
            return ErrorReply("result.too-large", exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ErrorReply("game.inspect-failed", exception.Message);
        }
    }

    /// <summary>Reads one game status from a JSON request object
    /// <c>{"gameId":"..."}</c> or <c>{"gameId":"...","providerIndex":0}</c>.</summary>
    public async Task<string> InvokeGameStatusJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        if (!TryReadGameStatusRequest(requestJson, out var gameId, out var providerIndex, out var error))
            return ErrorReply("request.invalid", error ?? "The game status request is invalid.");
        return await InvokeGameStatusCoreAsync(gameId!, providerIndex, ct).ConfigureAwait(false);
    }

    /// <summary>Lists the games one registered status provider returns, together with each game's
    /// current status and capability metadata. The strict request object is
    /// <c>{"providerIndex":0}</c>; providers are re-run on every call and the result is a reply
    /// envelope whose value is a <see cref="GuestStatusProviderListResult"/>.</summary>
    public async Task<string> InvokeStatusProviderListJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var providerIndex = ParseIndexRequest(
                requestJson,
                "providerIndex",
                "Status provider");
            ct.ThrowIfCancellationRequested();
            if (providerIndex < 0
                || providerIndex >= GuestContributionLimits.MaxStatusProviders
                || providerIndex >= _statusProviders.Count)
            {
                throw new GuestStatusProviderFailure(
                    "status-provider.not-found",
                    $"Game status provider {providerIndex} is not registered by module '{_moduleId}'.");
            }

            IReadOnlyList<IGameStatus> listed;
            try
            {
                listed = await _statusProviders[providerIndex].ListAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestStatusProviderFailure(
                    "status-provider.failed",
                    exception.Message);
            }

            if (listed is null)
            {
                throw new GuestStatusProviderFailure(
                    "status-provider.invalid",
                    $"Game status provider {providerIndex} returned null from ListAsync.");
            }
            if (listed.Count > GuestContributionLimits.MaxStatusProviderRawGames)
            {
                throw new GuestStatusProviderFailure(
                    "result.too-large",
                    $"Game status provider {providerIndex} returned more than "
                    + $"{GuestContributionLimits.MaxStatusProviderRawGames} games.");
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var games = new List<GuestStatusProviderGame>();
            foreach (var game in listed)
            {
                if (game is null)
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.invalid",
                        $"Game status provider {providerIndex} returned a null game.");
                }

                var id = game.Id;
                if (string.IsNullOrWhiteSpace(id)
                    || id.Length > GuestContributionLimits.MaxIdentityLength
                    || GuestJson.HasControl(id))
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.invalid",
                        $"Game status provider {providerIndex} returned a game with an invalid id.");
                }

                if (!seen.Add(id))
                    continue;
                if (games.Count >= GuestContributionLimits.MaxStatusProviderGames)
                {
                    throw new GuestStatusProviderFailure(
                        "result.too-large",
                        $"Game status provider {providerIndex} returned more than "
                        + $"{GuestContributionLimits.MaxStatusProviderGames} games.");
                }

                var displayName = game.DisplayName;
                if (displayName is null
                    || displayName.Length > GuestContributionLimits.MaxDisplayNameLength
                    || GuestJson.HasControl(displayName))
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.invalid",
                        $"Game status provider {providerIndex} returned game '{id}' with an invalid "
                        + "display name.");
                }

                var summary = GuestGameSummaryBuilder.Create(game, ownerPluginId: null);
                GameStatus? status;
                try
                {
                    status = await game.InspectAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.failed",
                        $"InspectAsync for provider game '{id}' failed: {exception.Message}");
                }

                if (status is null)
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.invalid",
                        $"Game status '{id}' returned null from InspectAsync.");
                }
                if (!string.Equals(status.Id, id, StringComparison.Ordinal))
                {
                    throw new GuestStatusProviderFailure(
                        "status-provider.invalid",
                        $"Game status '{id}' returned a status with a mismatched identity.");
                }

                games.Add(new GuestStatusProviderGame(summary, status));
            }

            JsonElement value;
            try
            {
                value = JsonSerializer.SerializeToElement(
                    new GuestStatusProviderListResult(providerIndex, games),
                    GuestJson.Options);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    "Status provider result exceeds the bounded reply size.");
            }
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestStatusProviderFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("status-provider.failed", exception.Message);
        }
    }

    /// <summary>Invokes one registered doctor probe from the strict request object
    /// <c>{"probeIndex":0}</c>. The reply value is a JSON array of
    /// <see cref="Re.Application.Doctor.DoctorFinding"/> entries with string enums.</summary>
    public async Task<string> InvokeDoctorProbeJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var probeIndex = ParseIndexRequest(requestJson, "probeIndex", "Doctor probe");
            ct.ThrowIfCancellationRequested();
            if (probeIndex < 0
                || probeIndex >= GuestContributionLimits.MaxDoctorProbes
                || probeIndex >= _doctorProbes.Count)
            {
                throw new GuestDoctorFailure(
                    "doctor.not-found",
                    $"Doctor probe {probeIndex} is not registered by module '{_moduleId}'.");
            }

            IReadOnlyList<Re.Application.Doctor.DoctorFinding> findings;
            try
            {
                findings = await _doctorProbes[probeIndex].InspectAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestDoctorFailure("doctor.failed", exception.Message);
            }

            if (findings is null)
            {
                throw new GuestDoctorFailure(
                    "doctor.invalid-result",
                    $"Doctor probe {probeIndex} returned null findings.");
            }
            if (findings.Count > GuestContributionLimits.MaxDoctorFindings)
            {
                throw new GuestDoctorFailure(
                    "result.too-large",
                    $"Doctor probe {probeIndex} returned more than "
                    + $"{GuestContributionLimits.MaxDoctorFindings} findings.");
            }

            foreach (var finding in findings)
                ValidateDoctorFinding(finding);

            JsonElement value;
            try
            {
                value = JsonSerializer.SerializeToElement(findings, GuestJson.Options);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    "Doctor probe result exceeds the bounded reply size.");
            }
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestDoctorFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("doctor.failed", exception.Message);
        }
    }

    /// <summary>Invokes one registered content-sort provider from the strict request object
    /// <c>{"providerIndex":n,"request":{"instanceId":"...","entries":[...],"confirmed":false}}</c>.
    /// The reply value is the provider's validated <see cref="ContentSortPlan"/> JSON.</summary>
    public async Task<string> InvokeContentSortProviderPlanJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var (providerIndex, request) = ParseContentSortRequest(requestJson);
            ct.ThrowIfCancellationRequested();
            if (providerIndex >= GuestContributionLimits.MaxContentSortProviders
                || providerIndex >= _contentSortProviders.Count)
            {
                throw new GuestContentSortFailure(
                    "request.invalid",
                    $"Content-sort provider {providerIndex} is not registered by module '{_moduleId}'.");
            }

            ContentSortPlan? plan;
            try
            {
                plan = await _contentSortProviders[providerIndex].PlanAsync(request, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new GuestContentSortFailure("content-sort.failed", exception.Message);
            }

            ValidateContentSortPlan(plan, request);

            JsonElement value;
            try
            {
                value = JsonSerializer.SerializeToElement(plan!, GuestJson.Options);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    "Content-sort plan result exceeds the bounded reply size.");
            }
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestContentSortFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("content-sort.failed", exception.Message);
        }
    }

    /// <summary>Invokes the share adapter's <c>ListTargetsAsync</c> from the strict request
    /// object <c>{"index":n,"gameId":"..."}</c>.</summary>
    public async Task<string> InvokeShareListTargetsJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ShareOperationRequest>(
                requestJson, "Share list-targets", "index", "gameId");
            var game = ResolveShareGame(request.Index, request.GameId, "Share list-targets");
            ct.ThrowIfCancellationRequested();
            var result = await game.ListTargetsAsync(ct).ConfigureAwait(false);
            return ContributionSuccess(
                result,
                () => GuestContributionValidation.ValidateShareLocalTargets(
                    result as IReadOnlyList<ShareLocalTarget>),
                "share list-targets");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ShareException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("share.failed", exception.Message);
        }
    }

    /// <summary>Invokes the share adapter's <c>CaptureAsync</c> from the strict request object
    /// carrying the descriptor identity and a <see cref="ShareCaptureRequest"/>.</summary>
    public async Task<string> InvokeShareCaptureJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ShareCaptureOperationRequest>(
                requestJson, "Share capture", "index", "gameId", "request");
            if (request.Request is null)
                throw new GuestRequestFailure("The share capture request is missing.");
            if (GuestContributionValidation.ValidateShareCaptureRequest(request.Request)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var game = ResolveShareGame(request.Index, request.GameId, "Share capture");
            ct.ThrowIfCancellationRequested();
            var result = await game.CaptureAsync(request.Request, ct).ConfigureAwait(false);
            return await ShareContributionSuccessAsync(
                    result,
                    () => GuestContributionValidation.ValidateShareCapture(result),
                    "share capture",
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ShareException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("share.failed", exception.Message);
        }
    }

    /// <summary>Invokes the share adapter's <c>PreviewAsync</c> from the strict request object
    /// carrying the descriptor identity and a <see cref="SharePreviewRequest"/>.</summary>
    public async Task<string> InvokeSharePreviewJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<SharePreviewOperationRequest>(
                requestJson, "Share preview", "index", "gameId", "request");
            var shareRequest = await ResolveSharePreviewRequestAsync(request, ct).ConfigureAwait(false);
            if (GuestContributionValidation.ValidateSharePreviewRequest(shareRequest)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var game = ResolveShareGame(request.Index, request.GameId, "Share preview");
            ct.ThrowIfCancellationRequested();
            var result = await game.PreviewAsync(shareRequest, ct).ConfigureAwait(false);
            return await ShareContributionSuccessAsync(
                    result,
                    () => GuestContributionValidation.ValidateSharePreview(result),
                    "share preview",
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ShareException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("share.failed", exception.Message);
        }
    }

    /// <summary>Invokes the share adapter's <c>ApplyAsync</c> from the strict request object
    /// carrying the descriptor identity and a <see cref="ShareApplyRequest"/>.</summary>
    public async Task<string> InvokeShareApplyJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ShareApplyOperationRequest>(
                requestJson, "Share apply", "index", "gameId", "request");
            var shareRequest = await ResolveShareApplyRequestAsync(request, ct).ConfigureAwait(false);
            if (GuestContributionValidation.ValidateShareApplyRequest(shareRequest)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var game = ResolveShareGame(request.Index, request.GameId, "Share apply");
            ct.ThrowIfCancellationRequested();
            var result = await game.ApplyAsync(shareRequest, ct).ConfigureAwait(false);
            return await ShareContributionSuccessAsync(
                    result,
                    () => GuestContributionValidation.ValidateShareApplyResult(result),
                    "share apply",
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ShareException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("share.failed", exception.Message);
        }
    }

    /// <summary>Invokes the share adapter's <c>FingerprintAsync</c> from the strict request object
    /// <c>{"index":n,"gameId":"...","localTargetId":"..."}</c>.</summary>
    public async Task<string> InvokeShareFingerprintJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ShareFingerprintOperationRequest>(
                requestJson, "Share fingerprint", "index", "gameId", "localTargetId");
            if (GuestContributionValidation.ValidateFingerprintTargetId(request.LocalTargetId)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var game = ResolveShareGame(request.Index, request.GameId, "Share fingerprint");
            ct.ThrowIfCancellationRequested();
            var result = await game.FingerprintAsync(request.LocalTargetId!, ct)
                .ConfigureAwait(false);
            if (GuestContributionValidation.ValidateShareFingerprint(result) is { } error)
                throw new GuestContributionFailure("guest.invalid-result", error);
            return ContributionSuccess(
                result,
                () => null,
                "share fingerprint",
                allowNull: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ShareException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("share.failed", exception.Message);
        }
    }

    private async Task<SharePreviewRequest> ResolveSharePreviewRequestAsync(
        SharePreviewOperationRequest request,
        CancellationToken ct)
    {
        if (request.Staging is null)
        {
            return request.Request
                ?? throw new GuestRequestFailure("The share preview request is missing.");
        }
        if (request.Request is not null)
        {
            throw new GuestRequestFailure(
                "The share preview request cannot carry both inline and staged values.");
        }
        if (GuestContributionValidation.ValidateShareRequestStaging(request.Staging)
            is { } stagingError)
        {
            throw new GuestRequestFailure(stagingError);
        }
        var document = await ReadStagedShareDocumentAsync<SharePreviewRequest>(
                request.Staging,
                "share preview",
                ct)
            .ConfigureAwait(false);
        if (document.Profile is null)
            throw new GuestRequestFailure("The staged share preview request has no profile.");
        var profile = await HydrateStagedShareProfileAsync(
                document.Profile,
                request.Staging.Attachments,
                "share preview",
                ct)
            .ConfigureAwait(false);
        return document with { Profile = profile };
    }

    private async Task<ShareApplyRequest> ResolveShareApplyRequestAsync(
        ShareApplyOperationRequest request,
        CancellationToken ct)
    {
        if (request.Staging is null)
        {
            return request.Request
                ?? throw new GuestRequestFailure("The share apply request is missing.");
        }
        if (request.Request is not null)
        {
            throw new GuestRequestFailure(
                "The share apply request cannot carry both inline and staged values.");
        }
        if (GuestContributionValidation.ValidateShareRequestStaging(request.Staging)
            is { } stagingError)
        {
            throw new GuestRequestFailure(stagingError);
        }
        var document = await ReadStagedShareDocumentAsync<ShareApplyRequest>(
                request.Staging,
                "share apply",
                ct)
            .ConfigureAwait(false);
        if (document.Profile is null)
            throw new GuestRequestFailure("The staged share apply request has no profile.");
        var profile = await HydrateStagedShareProfileAsync(
                document.Profile,
                request.Staging.Attachments,
                "share apply",
                ct)
            .ConfigureAwait(false);
        return document with { Profile = profile };
    }

    private async Task<T> ReadStagedShareDocumentAsync<T>(
        GuestShareRequestStaging staging,
        string label,
        CancellationToken ct)
        where T : class
    {
        if (staging.Document is null)
            throw new GuestRequestFailure($"The staged {label} document is missing.");
        var bytes = await ReadStagedShareBlobAsync(
                staging.Document.Sha256,
                staging.Document.Size,
                GuestContributionLimits.MaxShareStagedDocumentBytes,
                ct)
            .ConfigureAwait(false);
        string json;
        try
        {
            json = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new GuestRequestFailure($"The staged {label} document is not valid UTF-8.");
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                json,
                GuestContributionLimits.MaxShareStagedDocumentBytes,
                maxDepth: 32);
        }
        catch (JsonException)
        {
            throw new GuestRequestFailure(
                $"The staged {label} document is not valid strict JSON or exceeds the bounded size.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestRequestFailure(
                    $"The staged {label} document must be a strict JSON object without duplicate fields.");
            }
            T? value;
            try
            {
                value = root.Deserialize<T>(GuestJson.StrictOptions);
            }
            catch (JsonException exception)
            {
                throw new GuestRequestFailure(
                    $"The staged {label} document has an invalid shape: {exception.Message}");
            }
            return value
                ?? throw new GuestRequestFailure($"The staged {label} document is invalid.");
        }
    }

    private async Task<ShareProfileDocument> HydrateStagedShareProfileAsync(
        ShareProfileDocument profile,
        IReadOnlyList<GuestShareStagedAttachment>? descriptors,
        string label,
        CancellationToken ct)
    {
        if (profile.Attachments is null)
            throw new GuestRequestFailure($"The staged {label} profile has no attachments collection.");
        if (profile.Attachments.Count > GuestContributionLimits.MaxShareAttachments)
            throw new GuestRequestFailure($"The staged {label} profile carries too many attachments.");
        var attachments = profile.Attachments.ToArray();
        if (descriptors is null)
            throw new GuestRequestFailure($"The staged {label} request has no staging attachment list.");
        foreach (var descriptor in descriptors)
        {
            if (descriptor is null
                || descriptor.Index < 0
                || descriptor.Index >= attachments.Length)
            {
                throw new GuestRequestFailure(
                    $"The staged {label} attachment index is out of range.");
            }
            var attachment = attachments[descriptor.Index]
                ?? throw new GuestRequestFailure($"The staged {label} profile contains a null attachment.");
            if (attachment.Data is not null)
            {
                throw new GuestRequestFailure(
                    $"The staged {label} attachment unexpectedly carries inline data.");
            }
            if (!GuestContributionValidation.TryNormalizeSha256(attachment.Sha256, out var inlineSha)
                || !GuestContributionValidation.TryNormalizeSha256(descriptor.Sha256, out var stagedSha)
                || !string.Equals(inlineSha, stagedSha, StringComparison.Ordinal)
                || attachment.Size != descriptor.Size)
            {
                throw new GuestRequestFailure(
                    $"The staged {label} attachment descriptor does not match the profile.");
            }
            var bytes = await ReadStagedShareBlobAsync(
                    descriptor.Sha256,
                    descriptor.Size,
                    GuestContributionLimits.MaxShareAttachmentBytes,
                    ct)
                .ConfigureAwait(false);
            attachments[descriptor.Index] = attachment with
            {
                Data = Convert.ToBase64String(bytes),
            };
        }
        return profile with { Attachments = attachments };
    }

    private async Task<byte[]> ReadStagedShareBlobAsync(
        string? sha256,
        long size,
        long maxBytes,
        CancellationToken ct)
    {
        if (size < 0 || size > maxBytes || size > int.MaxValue)
        {
            throw new GuestRequestFailure(
                "The staged share blob size is outside the bounded staging size.");
        }
        if (!GuestContributionValidation.TryNormalizeSha256(sha256, out var normalizedSha))
            throw new GuestRequestFailure("The staged share blob digest is invalid.");
        if (size == 0)
        {
            var emptySha = Convert.ToHexStringLower(SHA256.HashData([]));
            if (!string.Equals(emptySha, normalizedSha, StringComparison.Ordinal))
                throw new GuestRequestFailure("The staged share blob does not match its checksum.");
            return [];
        }

        var bytes = new byte[(int)size];
        long offset = 0;
        while (offset < size)
        {
            GuestShareStageReadReply reply;
            try
            {
                reply = await _caller.CallValueAsync<GuestShareStageReadReply>(
                        GuestShareStagingProtocol.ReadOperation,
                        null,
                        new GuestShareStageReadRequest(normalizedSha, offset),
                        ct)
                    .ConfigureAwait(false);
            }
            catch (GuestHostCallException exception)
            {
                throw StagingFailure(exception);
            }
            if (reply is null || string.IsNullOrEmpty(reply.Data))
            {
                throw new GuestRequestFailure(
                    "The host returned an invalid staged share blob chunk.");
            }
            byte[] chunk;
            try
            {
                chunk = Convert.FromBase64String(reply.Data);
            }
            catch (FormatException)
            {
                throw new GuestRequestFailure(
                    "The host returned an invalid staged share blob chunk.");
            }
            if (chunk.Length == 0
                || chunk.Length > GuestContributionLimits.MaxShareStageChunkBytes
                || offset + chunk.Length > size)
            {
                throw new GuestRequestFailure(
                    "The host returned an out-of-bounds staged share blob chunk.");
            }
            Buffer.BlockCopy(chunk, 0, bytes, (int)offset, chunk.Length);
            offset += chunk.Length;
            if (reply.More != (offset < size))
            {
                throw new GuestRequestFailure(
                    "The host returned an inconsistent staged share blob continuation flag.");
            }
        }
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, normalizedSha, StringComparison.Ordinal))
            throw new GuestRequestFailure("The staged share blob does not match its checksum.");
        return bytes;
    }

    private async Task<string> ShareContributionSuccessAsync(
        object? result,
        Func<string?> validate,
        string label,
        CancellationToken ct)
    {
        if (result is null)
        {
            throw new GuestContributionFailure(
                "guest.invalid-result",
                $"The guest {label} returned no result.");
        }
        if (validate() is { } error)
            throw new GuestContributionFailure("guest.invalid-result", error);

        JsonElement value;
        byte[] bytes;
        try
        {
            value = JsonSerializer.SerializeToElement(result, result.GetType(), GuestJson.Options);
            bytes = JsonSerializer.SerializeToUtf8Bytes(value, GuestJson.Options);
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return ErrorReply("result.serialization-failed", exception.Message);
        }

        if (bytes.Length <= MaxResultBytes)
        {
            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    $"The guest {label} result exceeds the bounded reply size.");
            }
        }
        if (bytes.LongLength > GuestContributionLimits.MaxShareStagedDocumentBytes)
        {
            return ErrorReply(
                "result.too-large",
                $"The guest {label} result exceeds the bounded staged size.");
        }

        try
        {
            var staged = await UploadStagedShareResultAsync(bytes, ct).ConfigureAwait(false);
            var marker = JsonSerializer.SerializeToElement(
                new Dictionary<string, object?>
                {
                    [GuestShareStagingProtocol.StagedResultProperty] = staged,
                },
                GuestJson.Options);
            return SuccessReply(marker);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (GuestHostCallException exception)
        {
            var failure = StagingFailure(exception);
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (ArgumentException exception)
        {
            return ErrorReply(
                "result.too-large",
                $"The guest {label} result could not be staged: {exception.Message}");
        }
    }

    private async Task<GuestShareStagedResult> UploadStagedShareResultAsync(
        byte[] bytes,
        CancellationToken ct)
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var size = bytes.LongLength;
        try
        {
            await _caller.CallDiscardAsync(
                    GuestShareStagingProtocol.BeginOperation,
                    null,
                    new GuestShareStageBeginRequest(sha256, size),
                    ct)
                .ConfigureAwait(false);
            var offset = 0;
            while (offset < bytes.Length)
            {
                ct.ThrowIfCancellationRequested();
                var length = Math.Min(
                    GuestContributionLimits.MaxShareStageChunkBytes,
                    bytes.Length - offset);
                var data = Convert.ToBase64String(bytes, offset, length);
                await _caller.CallDiscardAsync(
                        GuestShareStagingProtocol.ChunkOperation,
                        null,
                        new GuestShareStageChunkRequest(sha256, offset, data),
                        ct)
                    .ConfigureAwait(false);
                offset += length;
            }
            var commit = await _caller.CallValueAsync<GuestShareStageCommitReply>(
                    GuestShareStagingProtocol.CommitOperation,
                    null,
                    new GuestShareStageCommitRequest(sha256),
                    ct)
                .ConfigureAwait(false);
            if (commit is null || commit.Size != size)
            {
                throw new GuestContributionFailure(
                    "share.staging-failed",
                    "The host share staging commit returned an invalid size.");
            }
        }
        catch (GuestHostCallException exception)
        {
            throw StagingFailure(exception);
        }
        return new GuestShareStagedResult(
            GuestShareStagingProtocol.SchemaVersion,
            sha256,
            size);
    }

    private static GuestContributionFailure StagingFailure(GuestHostCallException exception) =>
        new(
            string.IsNullOrWhiteSpace(exception.ErrorCode)
                ? "share.staging-failed"
                : exception.ErrorCode,
            exception.ErrorMessage);

    /// <summary>Invokes the server browser's <c>ListAsync</c> from the strict request object
    /// carrying the descriptor identity and a <see cref="ServerBrowserQuery"/>.</summary>
    public async Task<string> InvokeServerBrowserListJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ServerBrowserListOperationRequest>(
                requestJson, "Server browser list", "index", "gameId", "query");
            if (request.Query is null)
                throw new GuestRequestFailure("The server browser query is missing.");
            if (GuestContributionValidation.ValidateServerBrowserQuery(request.Query)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var browser = ResolveServerBrowser(
                request.Index, request.GameId, "Server browser list");
            ct.ThrowIfCancellationRequested();
            var result = await browser.ListAsync(request.Query, ct).ConfigureAwait(false);
            return ContributionSuccess(
                result,
                () => GuestContributionValidation.ValidateServerBrowserList(result),
                "server browser list");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ServerBrowserException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("servers.failed", exception.Message);
        }
    }

    /// <summary>Invokes the optional server join resolver's <c>ResolveJoinAsync</c> from the
    /// strict request object carrying the descriptor identity and a
    /// <see cref="ServerBrowserJoinRequest"/>.</summary>
    public async Task<string> InvokeServerBrowserResolveJoinJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<ServerBrowserJoinOperationRequest>(
                requestJson, "Server browser join", "index", "gameId", "request");
            if (request.Request is null)
                throw new GuestRequestFailure("The server browser join request is missing.");
            if (GuestContributionValidation.ValidateServerBrowserJoinRequest(request.Request)
                is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var browser = ResolveServerBrowser(
                request.Index, request.GameId, "Server browser join");
            if (browser is not IServerBrowserJoin join)
            {
                throw new GuestContributionFailure(
                    ServerBrowserErrorCodes.JoinUnavailable,
                    $"Server browser '{request.GameId}' cannot resolve a server join command.");
            }
            ct.ThrowIfCancellationRequested();
            var result = await join.ResolveJoinAsync(request.Request, ct).ConfigureAwait(false);
            return ContributionSuccess(
                result,
                () => GuestContributionValidation.ValidateLauncherServerJoin(result),
                "server browser join");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (ServerBrowserException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("servers.join-refused", exception.Message);
        }
    }

    /// <summary>Invokes the netplay adapter's <c>DiscoverHostAsync</c> from the strict request
    /// object <c>{"index":n,"gameId":"..."}</c>.</summary>
    public async Task<string> InvokeNetplayDiscoverHostJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<NetplayDiscoverOperationRequest>(
                requestJson, "Netplay discover", "index", "gameId");
            var game = ResolveNetplayGame(request.Index, request.GameId, "Netplay discover");
            ct.ThrowIfCancellationRequested();
            var result = await game.DiscoverHostAsync(ct).ConfigureAwait(false);
            if (GuestContributionValidation.ValidateNetplayHostEndpoint(result) is { } error)
                throw new GuestContributionFailure("guest.invalid-result", error);
            return ContributionSuccess(
                result,
                () => null,
                "netplay discover",
                allowNull: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("netplay.failed", exception.Message);
        }
    }

    /// <summary>Invokes the netplay adapter's <c>LaunchJoinAsync</c> from the strict request
    /// object carrying the descriptor identity plus bounded instance, host and port inputs. The
    /// adapter receives a real guest <see cref="IExecutionContext"/> bound to the guest services
    /// and prompt; host process consent is supplied only by the host-owned netplay launch proxy.</summary>
    public async Task<string> InvokeNetplayLaunchJoinJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ReadContributionRequest<NetplayLaunchOperationRequest>(
                requestJson,
                "Netplay launch-join",
                "index",
                "gameId",
                "host",
                "port");
            if (GuestContributionValidation.ValidateNetplayLaunchInputs(
                    request.Instance, request.Host, request.Port) is { } invalid)
            {
                throw new GuestRequestFailure(invalid);
            }
            var game = ResolveNetplayGame(
                request.Index, request.GameId, "Netplay launch-join");
            ct.ThrowIfCancellationRequested();
            var result = await game.LaunchJoinAsync(
                    request.Instance,
                    request.Host!,
                    request.Port,
                    _executionContext,
                    ct)
                .ConfigureAwait(false);
            return ContributionSuccess(
                result,
                () => GuestContributionValidation.ValidateNetplayJoinResult(result),
                "netplay launch-join");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return ErrorReply("request.invalid", failure.Message);
        }
        catch (GuestContributionFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("netplay.failed", exception.Message);
        }
    }

    /// <summary>Runs a guest attachment's <c>Suspend</c> or <c>Resume</c> lifecycle method by
    /// ordinal and returns the attachment's declared suspended state.</summary>
    public Task<string> InvokeAttachmentSuspendJsonAsync(
        string requestJson,
        CancellationToken ct = default) =>
        InvokeAttachmentLifecycleAsync(requestJson, suspend: true, ct);

    /// <summary>Runs a guest attachment's <c>Resume</c> lifecycle method by ordinal.</summary>
    public Task<string> InvokeAttachmentResumeJsonAsync(
        string requestJson,
        CancellationToken ct = default) =>
        InvokeAttachmentLifecycleAsync(requestJson, suspend: false, ct);

    private Task<string> InvokeAttachmentLifecycleAsync(
        string requestJson,
        bool suspend,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var request = ReadContributionRequest<AttachmentOperationRequest>(
                requestJson,
                suspend ? "Attachment suspend" : "Attachment resume",
                "index",
                "pluginId");
            var attachment = ResolveAttachment(
                request.Index,
                request.PluginId,
                suspend ? "Attachment suspend" : "Attachment resume");
            if (suspend)
                attachment.Suspend();
            else
                attachment.Resume();
            return Task.FromResult(ContributionSuccess(
                attachment.IsSuspended,
                () => null,
                suspend ? "attachment suspend" : "attachment resume"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestRequestFailure failure)
        {
            return Task.FromResult(ErrorReply("request.invalid", failure.Message));
        }
        catch (GuestContributionFailure failure)
        {
            return Task.FromResult(ErrorReply(failure.Code, failure.Message));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Task.FromResult(ErrorReply("attachment.failed", exception.Message));
        }
    }

    private IShareGame ResolveShareGame(int index, string? gameId, string subject)
    {
        if (index < 0 || index >= _shareGames.Count)
        {
            throw new GuestRequestFailure(
                $"{subject} share adapter index is out of range.");
        }
        if (!string.Equals(gameId, _shareGameSummaries[index].GameId, StringComparison.Ordinal))
        {
            throw new GuestRequestFailure(
                $"{subject} share adapter identity does not match the registration snapshot.");
        }
        return _shareGames[index];
    }

    private IServerBrowser ResolveServerBrowser(int index, string? gameId, string subject)
    {
        if (index < 0 || index >= _serverBrowsers.Count)
        {
            throw new GuestRequestFailure(
                $"{subject} server browser index is out of range.");
        }
        if (!string.Equals(gameId, _serverBrowserSummaries[index].GameId, StringComparison.Ordinal))
        {
            throw new GuestRequestFailure(
                $"{subject} server browser identity does not match the registration snapshot.");
        }
        return _serverBrowsers[index];
    }

    private INetplayGame ResolveNetplayGame(int index, string? gameId, string subject)
    {
        if (index < 0 || index >= _netplayGames.Count)
        {
            throw new GuestRequestFailure(
                $"{subject} netplay adapter index is out of range.");
        }
        if (!string.Equals(
                gameId,
                _netplayGameSummaries[index].GameId,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new GuestRequestFailure(
                $"{subject} netplay adapter identity does not match the registration snapshot.");
        }
        return _netplayGames[index];
    }

    private IPluginAttachment ResolveAttachment(int index, string? pluginId, string subject)
    {
        if (index < 0 || index >= _configuration.Attachments.Count)
        {
            throw new GuestRequestFailure($"{subject} attachment index is out of range.");
        }
        var (expectedPluginId, attachment) = _configuration.Attachments[index];
        if (attachment is null)
            throw new GuestRequestFailure($"{subject} attachment is no longer registered.");
        if (!string.Equals(pluginId, expectedPluginId.Value, StringComparison.Ordinal))
        {
            throw new GuestRequestFailure(
                $"{subject} attachment owner does not match the registration snapshot.");
        }
        return attachment;
    }

    private static T ReadContributionRequest<T>(
        string requestJson,
        string subject,
        params string[] requiredFields)
        where T : class
    {
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                requestJson,
                GuestContributionLimits.MaxContributionRequestBytes,
                maxDepth: 32);
        }
        catch (JsonException)
        {
            throw new GuestRequestFailure(
                $"{subject} request is not valid strict JSON or exceeds the bounded size.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestRequestFailure(
                    $"{subject} request must be a JSON object without duplicate fields.");
            }
            foreach (var requiredField in requiredFields)
            {
                if (!root.TryGetProperty(requiredField, out _))
                {
                    throw new GuestRequestFailure(
                        $"{subject} request requires '{requiredField}'.");
                }
            }
            if (!GuestContributionValidation.TryDeserializeStrict<T>(
                    root,
                    out var value,
                    out var error))
            {
                throw new GuestRequestFailure(
                    $"{subject} request has an invalid shape: {error}");
            }
            return value!;
        }
    }

    private static string ContributionSuccess(
        object? result,
        Func<string?> validate,
        string label,
        bool allowNull = false)
    {
        if (result is null && !allowNull)
        {
            throw new GuestContributionFailure(
                "guest.invalid-result",
                $"The guest {label} returned no result.");
        }
        if (result is not null && validate() is { } error)
            throw new GuestContributionFailure("guest.invalid-result", error);

        JsonElement value;
        try
        {
            value = result is null
                ? JsonSerializer.SerializeToElement<object?>(null, GuestJson.Options)
                : JsonSerializer.SerializeToElement(result, result.GetType(), GuestJson.Options);
            EnsureResultSize(value);
        }
        catch (GuestResultTooLargeException exception)
        {
            return ErrorReply("result.too-large", exception.Message);
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return ErrorReply("result.serialization-failed", exception.Message);
        }

        try
        {
            return SuccessReply(value);
        }
        catch (ArgumentException)
        {
            return ErrorReply(
                "result.too-large",
                $"The guest {label} result exceeds the bounded reply size.");
        }
    }

    private sealed record ShareOperationRequest(int Index, string? GameId);

    private sealed record ShareFingerprintOperationRequest(
        int Index,
        string? GameId,
        string? LocalTargetId);

    private sealed record ShareCaptureOperationRequest(
        int Index,
        string? GameId,
        ShareCaptureRequest? Request);

    private sealed record SharePreviewOperationRequest(
        int Index,
        string? GameId,
        SharePreviewRequest? Request,
        GuestShareRequestStaging? Staging = null);

    private sealed record ShareApplyOperationRequest(
        int Index,
        string? GameId,
        ShareApplyRequest? Request,
        GuestShareRequestStaging? Staging = null);

    private sealed record ServerBrowserListOperationRequest(
        int Index,
        string? GameId,
        ServerBrowserQuery? Query);

    private sealed record ServerBrowserJoinOperationRequest(
        int Index,
        string? GameId,
        ServerBrowserJoinRequest? Request);

    private sealed record NetplayDiscoverOperationRequest(int Index, string? GameId);

    private sealed record NetplayLaunchOperationRequest(
        int Index,
        string? GameId,
        string? Instance,
        string? Host,
        int Port);

    private sealed record AttachmentOperationRequest(int Index, string? PluginId);

    private static (int ProviderIndex, ContentSortProviderRequest Request) ParseContentSortRequest(
        string requestJson)
    {
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(
                requestJson,
                GuestContributionLimits.MaxContentSortRequestBytes,
                maxDepth: 16);
        }
        catch (JsonException)
        {
            throw new GuestRequestFailure("Content-sort request is not valid strict JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestRequestFailure(
                    "Content-sort request must be a JSON object without duplicate fields.");
            }

            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, "providerIndex", StringComparison.Ordinal)
                    && !string.Equals(property.Name, "request", StringComparison.Ordinal))
                {
                    throw new GuestRequestFailure(
                        $"Content-sort request contains unknown field '{property.Name}'.");
                }
            }

            if (!root.TryGetProperty("providerIndex", out var indexElement)
                || indexElement.ValueKind != JsonValueKind.Number
                || !indexElement.TryGetInt32(out var providerIndex)
                || providerIndex < 0)
            {
                throw new GuestRequestFailure(
                    "Content-sort request requires a non-negative integer 'providerIndex'.");
            }
            if (!root.TryGetProperty("request", out var requestElement)
                || requestElement.ValueKind != JsonValueKind.Object)
            {
                throw new GuestRequestFailure(
                    "Content-sort request requires a 'request' object.");
            }

            ValidateContentSortRequestShape(requestElement);
            ContentSortProviderRequest? request;
            try
            {
                request = requestElement.Deserialize<ContentSortProviderRequest>(GuestJson.Options);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                throw new GuestRequestFailure($"Content-sort request is invalid: {exception.Message}");
            }
            if (request is null)
                throw new GuestRequestFailure("Content-sort request is missing.");

            ValidateContentSortRequest(request);
            return (providerIndex, request);
        }
    }

    private static void ValidateContentSortRequestShape(JsonElement requestElement)
    {
        foreach (var property in requestElement.EnumerateObject())
        {
            if (!string.Equals(property.Name, "instanceId", StringComparison.Ordinal)
                && !string.Equals(property.Name, "entries", StringComparison.Ordinal)
                && !string.Equals(property.Name, "confirmed", StringComparison.Ordinal))
            {
                throw new GuestRequestFailure(
                    $"Content-sort request contains unknown field '{property.Name}'.");
            }
        }
        if (!requestElement.TryGetProperty("instanceId", out var instanceId)
            || instanceId.ValueKind != JsonValueKind.String)
        {
            throw new GuestRequestFailure("Content-sort request requires a string 'instanceId'.");
        }
        if (!requestElement.TryGetProperty("entries", out var entries)
            || entries.ValueKind != JsonValueKind.Array)
        {
            throw new GuestRequestFailure("Content-sort request requires an 'entries' array.");
        }
        if (entries.GetArrayLength() > GuestContributionLimits.MaxContentSortEntries)
        {
            throw new GuestRequestFailure(
                $"Content-sort request carries more than "
                + $"{GuestContributionLimits.MaxContentSortEntries} entries.");
        }
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw new GuestRequestFailure("Content-sort request entries must be objects.");
            }
            foreach (var property in entry.EnumerateObject())
            {
                if (!IsKnownContentSortEntryField(property.Name))
                {
                    throw new GuestRequestFailure(
                        $"Content-sort entry contains unknown field '{property.Name}'.");
                }
            }
        }
        if (requestElement.TryGetProperty("confirmed", out var confirmed)
            && confirmed.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new GuestRequestFailure("Content-sort request 'confirmed' must be a boolean.");
        }
    }

    private static bool IsKnownContentSortEntryField(string name) => name is
        "id" or "masters" or "after" or "before" or "enabled" or "tier"
        or "forceAfter" or "forceBefore" or "incompatibleWith" or "framework";

    private static void ValidateContentSortRequest(ContentSortProviderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.InstanceId)
            || request.InstanceId.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(request.InstanceId))
        {
            throw new GuestRequestFailure(
                "Content-sort request instance id is empty, too long or contains control characters.");
        }
        if (request.Entries is null)
        {
            throw new GuestRequestFailure("Content-sort request has no entries collection.");
        }
        if (request.Entries.Count > GuestContributionLimits.MaxContentSortEntries)
        {
            throw new GuestRequestFailure(
                $"Content-sort request carries more than "
                + $"{GuestContributionLimits.MaxContentSortEntries} entries.");
        }
        foreach (var entry in request.Entries)
        {
            if (entry is null)
                throw new GuestRequestFailure("Content-sort request contains a null entry.");
            if (entry.Id is null
                || entry.Id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(entry.Id))
            {
                throw new GuestRequestFailure("Content-sort request contains an invalid entry id.");
            }
            ValidateContentSortReferences(entry.Masters, "masters");
            ValidateContentSortReferences(entry.After, "after");
            ValidateContentSortReferences(entry.Before, "before");
            ValidateContentSortReferences(entry.ForceAfter, "forceAfter");
            ValidateContentSortReferences(entry.ForceBefore, "forceBefore");
            ValidateContentSortReferences(entry.IncompatibleWith, "incompatibleWith");
        }
    }

    private static void ValidateContentSortReferences(
        IReadOnlyList<string>? references,
        string name)
    {
        if (references is null)
            return;
        if (references.Count > GuestContributionLimits.MaxContentSortReferences)
        {
            throw new GuestRequestFailure(
                $"Content-sort entry '{name}' carries more than "
                + $"{GuestContributionLimits.MaxContentSortReferences} references.");
        }
        foreach (var reference in references)
        {
            if (reference is null
                || reference.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(reference))
            {
                throw new GuestRequestFailure(
                    $"Content-sort entry '{name}' contains an invalid reference.");
            }
        }
    }

    private static void ValidateContentSortPlan(
        ContentSortPlan? plan,
        ContentSortProviderRequest request)
    {
        if (plan is null)
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort provider returned a null plan.");
        }
        if (!string.Equals(plan.InstanceId, request.InstanceId, StringComparison.Ordinal))
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort plan instance id does not match the request.");
        }

        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in request.Entries)
        {
            if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Id))
                expected.Add(entry.Id);
        }
        if (plan.Order is null)
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort plan has no order collection.");
        }
        if (plan.Order.Count != expected.Count)
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort plan order does not account for the active request entries.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in plan.Order)
        {
            if (id is null
                || id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(id)
                || !seen.Add(id)
                || !expected.Contains(id))
            {
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "The content-sort plan order contains a duplicate, invalid or unknown entry id.");
            }
        }

        if (plan.Conflicts is null)
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort plan has no conflicts collection.");
        }
        if (plan.Conflicts.Count > GuestContributionLimits.MaxContentSortConflicts)
        {
            throw new GuestContentSortFailure(
                "result.too-large",
                $"The content-sort plan reports more than "
                + $"{GuestContributionLimits.MaxContentSortConflicts} conflicts.");
        }
        foreach (var conflict in plan.Conflicts)
        {
            if (conflict is null)
            {
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "The content-sort plan contains a null conflict.");
            }
            var kind = conflict.Kind;
            if (string.IsNullOrWhiteSpace(kind)
                || kind.Length > GuestContributionLimits.MaxConflictKindLength
                || GuestJson.HasControl(kind)
                || !ContentSortConflictKinds.IsKnown(kind))
            {
                if (kind is not null && kind.Length > GuestContributionLimits.MaxConflictKindLength)
                {
                    throw new GuestContentSortFailure(
                        "result.too-large",
                        "A content-sort conflict kind exceeds the bounded length.");
                }
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "The content-sort plan contains an invalid conflict kind.");
            }
            if (conflict.EntryIds is null)
            {
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "A content-sort conflict has no entry ids collection.");
            }
            if (conflict.EntryIds.Count > GuestContributionLimits.MaxContentSortConflictEntryIds)
            {
                throw new GuestContentSortFailure(
                    "result.too-large",
                    "A content-sort conflict references too many entries.");
            }
            foreach (var entryId in conflict.EntryIds)
            {
                if (entryId is null
                    || entryId.Length > GuestContributionLimits.MaxIdentityLength
                    || GuestJson.HasControl(entryId))
                {
                    if (entryId is not null && entryId.Length > GuestContributionLimits.MaxIdentityLength)
                    {
                        throw new GuestContentSortFailure(
                            "result.too-large",
                            "A content-sort conflict entry id exceeds the bounded length.");
                    }
                    throw new GuestContentSortFailure(
                        "guest.invalid-result",
                        "The content-sort plan contains an invalid conflict entry id.");
                }
            }
            var message = conflict.Message;
            if (message is null)
            {
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "A content-sort conflict has no message.");
            }
            if (message.Length > GuestContributionLimits.MaxContentSortMessageLength
                || GuestJson.HasControl(message))
            {
                if (message.Length > GuestContributionLimits.MaxContentSortMessageLength)
                {
                    throw new GuestContentSortFailure(
                        "result.too-large",
                        "A content-sort conflict message exceeds the bounded length.");
                }
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "A content-sort conflict message contains control characters.");
            }
        }

        if (plan.Warnings is null)
        {
            throw new GuestContentSortFailure(
                "guest.invalid-result",
                "The content-sort plan has no warnings collection.");
        }
        if (plan.Warnings.Count > GuestContributionLimits.MaxContentSortWarnings)
        {
            throw new GuestContentSortFailure(
                "result.too-large",
                $"The content-sort plan reports more than "
                + $"{GuestContributionLimits.MaxContentSortWarnings} warnings.");
        }
        foreach (var warning in plan.Warnings)
        {
            if (warning is null)
            {
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "The content-sort plan contains a null warning.");
            }
            if (warning.Length > GuestContributionLimits.MaxContentSortMessageLength
                || GuestJson.HasControl(warning))
            {
                if (warning.Length > GuestContributionLimits.MaxContentSortMessageLength)
                {
                    throw new GuestContentSortFailure(
                        "result.too-large",
                        "A content-sort warning exceeds the bounded length.");
                }
                throw new GuestContentSortFailure(
                    "guest.invalid-result",
                    "The content-sort plan contains a warning with control characters.");
            }
        }

        if (GuestContentSortPlanVerifier.FindViolation(request, plan) is { } violation)
        {
            throw new GuestContentSortFailure("guest.invalid-result", violation);
        }
    }

    private static void ValidateDoctorFinding(Re.Application.Doctor.DoctorFinding? finding)
    {
        if (finding is null)
        {
            throw new GuestDoctorFailure(
                "doctor.invalid-result",
                "A doctor probe returned a null finding.");
        }

        var code = finding.Code;
        if (string.IsNullOrWhiteSpace(code)
            || code.Length > GuestContributionLimits.MaxFindingCodeLength
            || GuestJson.HasControl(code))
        {
            if (code is null || code.Length <= GuestContributionLimits.MaxFindingCodeLength)
                throw new GuestDoctorFailure(
                    "doctor.invalid-result",
                    "A doctor finding has an invalid code.");
            throw new GuestDoctorFailure(
                "result.too-large",
                "A doctor finding code exceeds the bounded length.");
        }

        if (finding.Remediation is { } remediation
            && (remediation.Length > GuestContributionLimits.MaxFindingCodeLength
                || GuestJson.HasControl(remediation)))
        {
            if (remediation.Length > GuestContributionLimits.MaxFindingCodeLength)
                throw new GuestDoctorFailure(
                    "result.too-large",
                    "A doctor finding remediation exceeds the bounded length.");
            throw new GuestDoctorFailure(
                "doctor.invalid-result",
                "A doctor finding remediation contains control characters.");
        }

        if (finding.Message is { } message
            && (message.Length > GuestContributionLimits.MaxFindingMessageLength
                || GuestJson.HasControl(message)))
        {
            if (message.Length > GuestContributionLimits.MaxFindingMessageLength)
                throw new GuestDoctorFailure(
                    "result.too-large",
                    "A doctor finding message exceeds the bounded length.");
            throw new GuestDoctorFailure(
                "doctor.invalid-result",
                "A doctor finding message contains control characters.");
        }

        if (finding.Details is { Count: > 0 } details)
        {
            if (details.Count > GuestContributionLimits.MaxFindingDetails)
            {
                throw new GuestDoctorFailure(
                    "result.too-large",
                    "A doctor finding has too many detail entries.");
            }

            foreach (var pair in details)
            {
                if (string.IsNullOrWhiteSpace(pair.Key)
                    || pair.Key.Length > GuestContributionLimits.MaxFindingDetailKeyLength
                    || GuestJson.HasControl(pair.Key))
                {
                    throw new GuestDoctorFailure(
                        "doctor.invalid-result",
                        "A doctor finding detail has an invalid key.");
                }
                if (pair.Value is null)
                {
                    throw new GuestDoctorFailure(
                        "doctor.invalid-result",
                        "A doctor finding detail has a null value.");
                }
                if (pair.Value.Length > GuestContributionLimits.MaxFindingDetailValueLength
                    || GuestJson.HasControl(pair.Value))
                {
                    if (pair.Value.Length > GuestContributionLimits.MaxFindingDetailValueLength)
                        throw new GuestDoctorFailure(
                            "result.too-large",
                            "A doctor finding detail value exceeds the bounded length.");
                    throw new GuestDoctorFailure(
                        "doctor.invalid-result",
                        "A doctor finding detail value contains control characters.");
                }
            }
        }
    }

    private static int ParseIndexRequest(string requestJson, string propertyName, string subject)
    {
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(requestJson, 4096, maxDepth: 8);
        }
        catch (JsonException)
        {
            throw new GuestRequestFailure(
                $"{subject} request is not valid strict JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestRequestFailure(
                    $"{subject} request must be a JSON object without duplicate fields.");
            }

            foreach (var property in root.EnumerateObject())
            {
                if (!string.Equals(property.Name, propertyName, StringComparison.Ordinal))
                {
                    throw new GuestRequestFailure(
                        $"{subject} request contains unknown field '{property.Name}'.");
                }
            }

            if (!root.TryGetProperty(propertyName, out var indexElement)
                || indexElement.ValueKind != JsonValueKind.Number
                || !indexElement.TryGetInt32(out var index)
                || index < 0)
            {
                throw new GuestRequestFailure(
                    $"{subject} request requires a non-negative integer '{propertyName}'.");
            }

            return index;
        }
    }

    /// <summary>Invokes one optional game capability method from a strict JSON request object
    /// <c>{"gameId":"...","providerIndex":0,"capability":"update|verify|diagnostics|capture|externalStore","method":"...","arguments":[...]}</c>.
    /// <c>providerIndex</c> is optional and resolves a game returned by a dynamic status
    /// provider. Only the known capability interfaces and methods are dispatched; typed product
    /// exceptions cross the boundary with their stable error code and message.</summary>
    public async Task<string> InvokeGameCapabilityJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        try
        {
            var request = ParseGameCapabilityRequest(requestJson);
            ct.ThrowIfCancellationRequested();
            var result = await InvokeGameCapabilityAsync(
                    request.GameId,
                    request.ProviderIndex,
                    request.Capability,
                    request.Method,
                    request.Arguments,
                    ct)
                .ConfigureAwait(false);

            JsonElement value;
            try
            {
                value = result is null
                    ? JsonSerializer.SerializeToElement<object?>(null, GuestJson.Options)
                    : JsonSerializer.SerializeToElement(
                        result,
                        result.GetType(),
                        GuestJson.Options);
                EnsureResultSize(value);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (GuestResultTooLargeException exception)
            {
                return ErrorReply("result.too-large", exception.Message);
            }
            catch (Exception exception) when (
                exception is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ErrorReply("result.serialization-failed", exception.Message);
            }

            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "result.too-large",
                    $"Game capability '{request.Capability}.{request.Method}' result exceeds "
                    + "the bounded reply size.");
            }
        }
        catch (GuestGameCapabilityFailure failure)
        {
            return ErrorReply(failure.Code, failure.Message);
        }
        catch (GameUpdateException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (DiagnosticException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (CaptureException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (ContentCapabilityException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (ContentUpdateException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (ContentPackException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (SaveException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GameTargetException exception)
        {
            return ErrorReply(exception.Code, exception.Message);
        }
        catch (GuestHostCallException exception)
        {
            return ErrorReply(exception.ErrorCode, exception.ErrorMessage);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("game.capability-failed", exception.Message);
        }
    }

    /// <summary>Invokes one local contract provider contribution from the strict worker request
    /// object <c>{"pluginId":"...","point":"...","contributionKey":"...","operation":"...",
    /// "request":{...}}</c>. The handler runs only from the worker's own Configure-time snapshot;
    /// input and output are validated as bounded strict JSON.</summary>
    public async Task<string> InvokeExtensionOperationJsonAsync(
        string requestJson,
        CancellationToken ct = default)
    {
        if (GuestExtensionPointJson.TryParse<GuestExtensionOperationWorkerRequest>(
                requestJson,
                GuestHostReplyCodec.MaxRequestBytes,
                out var parseError) is not { } request
            || string.IsNullOrWhiteSpace(request.PluginId)
            || string.IsNullOrWhiteSpace(request.Point)
            || string.IsNullOrWhiteSpace(request.ContributionKey)
            || string.IsNullOrWhiteSpace(request.Operation)
            || request.Request.ValueKind == JsonValueKind.Undefined)
        {
            return ErrorReply(
                "request.invalid",
                parseError ?? "The extension operation request is invalid.");
        }

        try
        {
            var reply = await _extensionContracts.InvokeLocalOperationAsync(request, ct)
                .ConfigureAwait(false);
            if (!reply.Ok)
            {
                return ErrorReply(
                    reply.ErrorCode ?? "extension.failed",
                    reply.ErrorMessage ?? "The guest contract contribution refused the operation.");
            }
            if (GuestExtensionPointJson.TryParseStrictElement(
                    reply.Value,
                    ExtensionContractRules.MaxReplyBytes,
                    out var replyError) is not { } value
                || value.ValueKind == JsonValueKind.Null)
            {
                return ErrorReply(
                    "extension.reply-invalid",
                    replyError ?? "The guest contract contribution returned a null JSON reply.");
            }
            try
            {
                return SuccessReply(value);
            }
            catch (ArgumentException)
            {
                return ErrorReply(
                    "extension.reply-too-large",
                    "The guest contract contribution reply exceeds the bounded reply size.");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ErrorReply("extension.failed", exception.Message);
        }
    }

    /// <summary>Deactivates every activated plugin. Idempotent.</summary>
    public async Task DeactivateAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_deactivated)
                return;
            _deactivated = true;
        }

        await _host.DeactivateAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await DeactivateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _httpClient.Dispose();
            _loadContext.Unload();
        }
    }

    private (PluginId PluginId, CommandId CommandId, Re.Host.CommandDescriptor Descriptor) ResolveCommand(
        string commandId,
        string? pluginId)
    {
        if (string.IsNullOrWhiteSpace(commandId) || commandId.Length > 256 || GuestJson.HasControl(commandId))
            throw new GuestCommandFailure("command.invalid", "Command id is empty, too long or contains control characters.");

        var id = new CommandId(commandId);
        if (!string.IsNullOrWhiteSpace(pluginId))
        {
            if (pluginId.Length > 256 || GuestJson.HasControl(pluginId))
                throw new GuestCommandFailure("plugin.not-found", "Plugin id is invalid.");
            var found = false;
            var registered = default((PluginId Id, IPlugin Plugin));
            foreach (var candidate in _plugins)
            {
                if (!string.Equals(candidate.Id.Value, pluginId, StringComparison.Ordinal))
                    continue;
                registered = candidate;
                found = true;
                break;
            }

            if (!found)
                throw new GuestCommandFailure("plugin.not-found", $"Plugin '{pluginId}' is not registered by this module.");
            if (_host.State(registered.Id) != PluginState.Active)
            {
                throw new GuestCommandFailure(
                    "plugin.not-active",
                    $"Plugin '{pluginId}' is {_host.State(registered.Id)}; commands only route while active.");
            }

            try
            {
                var descriptor = _host.CommandDescriptor(registered.Id, id);
                return (registered.Id, id, descriptor);
            }
            catch (KeyNotFoundException exception)
            {
                throw new GuestCommandFailure("command.not-found", exception.Message);
            }
        }

        var matches = new List<(PluginId Id, Re.Host.CommandDescriptor Descriptor)>();
        foreach (var (idCandidate, _) in _plugins)
        {
            if (_host.State(idCandidate) != PluginState.Active)
                continue;
            if (!_host.CommandIds(idCandidate).Any(candidate => string.Equals(candidate.Value, commandId, StringComparison.Ordinal)))
                continue;
            try
            {
                matches.Add((idCandidate, _host.CommandDescriptor(idCandidate, id)));
            }
            catch (KeyNotFoundException exception)
            {
                throw new GuestCommandFailure("command.not-found", exception.Message);
            }
        }

        if (matches.Count == 0)
            throw new GuestCommandFailure("command.not-found", $"Command '{commandId}' is not registered by an active plugin.");
        if (matches.Count > 1)
        {
            throw new GuestCommandFailure(
                "command.ambiguous",
                $"Command '{commandId}' is registered by multiple plugins ({string.Join(", ", matches.Select(match => match.Id.Value))}); specify pluginId.");
        }

        return (matches[0].Id, id, matches[0].Descriptor);
    }

    private static object DeserializeInput(string? inputJson, Type inputType)
    {
        if (inputType is null)
            throw new GuestCommandFailure("input.invalid", "The command has no input type.");
        var json = string.IsNullOrWhiteSpace(inputJson) ? "{}" : inputJson;
        if (!GuestJson.TryGetUtf8ByteCount(json, out var bytes) || bytes > MaxCommandInputBytes)
            throw new GuestCommandFailure("input.invalid", $"Command input exceeds {MaxCommandInputBytes} bytes.");
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(json, MaxCommandInputBytes, maxDepth: 32);
        }
        catch (JsonException exception)
        {
            throw new GuestCommandFailure("input.invalid", $"Command input is not valid strict JSON: {exception.Message}");
        }

        using (document)
        {
            var element = document.RootElement.ValueKind == JsonValueKind.Null
                ? default
                : document.RootElement.Clone();
            object? input;
            try
            {
                input = element.ValueKind == JsonValueKind.Undefined
                    ? JsonSerializer.Deserialize("{}", inputType, GuestJson.Options)
                    : JsonSerializer.Deserialize(element, inputType, GuestJson.Options);
            }
            catch (JsonException exception)
            {
                throw new GuestCommandFailure("input.invalid", $"Command input is not valid for {inputType.Name}: {exception.Message}");
            }

            if (input is null)
            {
                if (!inputType.IsValueType)
                    throw new GuestCommandFailure("input.invalid", $"Command input for {inputType.Name} must be a JSON object.");
                input = Activator.CreateInstance(inputType)
                    ?? throw new GuestCommandFailure("input.invalid", $"Command input for {inputType.Name} could not be created.");
            }

            return input;
        }
    }

    private static bool TryReadCommandRequest(
        string? requestJson,
        out GuestCommandRequest? request,
        out string? error)
    {
        request = null;
        error = null;
        if (requestJson is null)
        {
            error = "Command request JSON is missing.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(requestJson, MaxCommandInputBytes + 4096, maxDepth: 32);
        }
        catch (JsonException)
        {
            error = "Command request is not valid strict JSON or exceeds the bounded size.";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Command request must be a JSON object.";
                return false;
            }

            if (GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "Command request contains a duplicate property.";
                return false;
            }

            foreach (var property in root.EnumerateObject())
            {
                if (property.Name is not ("commandId" or "pluginId" or "input" or "values" or "rawTokens"))
                {
                    error = $"Command request contains unknown field '{property.Name}'.";
                    return false;
                }
            }

            if (!root.TryGetProperty("commandId", out var commandIdElement)
                || commandIdElement.ValueKind != JsonValueKind.String)
            {
                error = "Command request requires a string 'commandId'.";
                return false;
            }

            var commandId = commandIdElement.GetString()!;
            if (string.IsNullOrWhiteSpace(commandId) || commandId.Length > 256 || GuestJson.HasControl(commandId))
            {
                error = "Command request 'commandId' is invalid.";
                return false;
            }

            string? pluginId = null;
            if (root.TryGetProperty("pluginId", out var pluginIdElement)
                && pluginIdElement.ValueKind != JsonValueKind.Null)
            {
                if (pluginIdElement.ValueKind != JsonValueKind.String)
                {
                    error = "Command request 'pluginId' must be a string or null.";
                    return false;
                }

                pluginId = pluginIdElement.GetString();
                if (string.IsNullOrWhiteSpace(pluginId) || pluginId.Length > 256 || GuestJson.HasControl(pluginId))
                {
                    error = "Command request 'pluginId' is invalid.";
                    return false;
                }
            }

            string? inputJson = null;
            var hasInput = false;
            if (root.TryGetProperty("input", out var inputElement)
                && inputElement.ValueKind != JsonValueKind.Null)
            {
                hasInput = true;
                inputJson = inputElement.GetRawText();
                if (!GuestJson.TryGetUtf8ByteCount(inputJson, out var bytes) || bytes > MaxCommandInputBytes)
                {
                    error = $"Command request 'input' exceeds {MaxCommandInputBytes} bytes.";
                    return false;
                }
            }

            JsonElement? values = null;
            if (root.TryGetProperty("values", out var valuesElement)
                && valuesElement.ValueKind != JsonValueKind.Null)
            {
                if (valuesElement.ValueKind != JsonValueKind.Object)
                {
                    error = "Command request 'values' must be a JSON object or null.";
                    return false;
                }

                var valuesJson = valuesElement.GetRawText();
                if (!GuestJson.TryGetUtf8ByteCount(valuesJson, out var bytes) || bytes > MaxCommandInputBytes)
                {
                    error = $"Command request 'values' exceeds {MaxCommandInputBytes} bytes.";
                    return false;
                }

                values = valuesElement.Clone();
            }

            List<string>? rawTokens = null;
            if (root.TryGetProperty("rawTokens", out var tokensElement)
                && tokensElement.ValueKind != JsonValueKind.Null)
            {
                if (tokensElement.ValueKind != JsonValueKind.Array)
                {
                    error = "Command request 'rawTokens' must be a JSON array of strings or null.";
                    return false;
                }

                if (tokensElement.GetArrayLength() > GuestCommandInputBinder.MaxRawTokens)
                {
                    error = $"Command request 'rawTokens' has more than {GuestCommandInputBinder.MaxRawTokens} entries.";
                    return false;
                }

                rawTokens = [];
                var total = 0;
                foreach (var tokenElement in tokensElement.EnumerateArray())
                {
                    if (tokenElement.ValueKind != JsonValueKind.String)
                    {
                        error = "Command request 'rawTokens' entries must be strings.";
                        return false;
                    }

                    var token = tokenElement.GetString()!;
                    if (token.Length > GuestCommandInputBinder.MaxRawTokenChars
                        || token.Contains('\0', StringComparison.Ordinal)
                        || !GuestJson.TryGetUtf8ByteCount(token, out var bytes)
                        || total + bytes > GuestCommandInputBinder.MaxRawTokenBytes)
                    {
                        error = "Command request contains an invalid or oversized raw token.";
                        return false;
                    }

                    total += bytes;
                    rawTokens.Add(token);
                }
            }

            if (hasInput && values.HasValue)
            {
                error = "Command request cannot carry both 'input' and 'values'.";
                return false;
            }

            if (rawTokens is { Count: > 0 } && !values.HasValue)
            {
                error = "Command request 'rawTokens' requires 'values'.";
                return false;
            }

            request = new GuestCommandRequest(commandId, inputJson, pluginId)
            {
                Values = values,
                RawTokens = rawTokens,
            };
            return true;
        }
    }

    private static bool TryReadGameStatusRequest(
        string? requestJson,
        out string? gameId,
        out int? providerIndex,
        out string? error)
    {
        gameId = null;
        providerIndex = null;
        error = null;
        if (requestJson is null)
        {
            error = "Game status request JSON is missing.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(requestJson, 4096, maxDepth: 8);
        }
        catch (JsonException)
        {
            error = "Game status request is not valid strict JSON.";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || GuestJson.FindDuplicateProperty(root) is not null)
            {
                error = "Game status request must be a JSON object without duplicate fields.";
                return false;
            }

            foreach (var property in root.EnumerateObject())
            {
                if (property.Name is not ("gameId" or "providerIndex"))
                {
                    error = $"Game status request contains unknown field '{property.Name}'.";
                    return false;
                }
            }

            if (!root.TryGetProperty("gameId", out var idElement)
                || idElement.ValueKind != JsonValueKind.String)
            {
                error = "Game status request requires a string 'gameId'.";
                return false;
            }

            var value = idElement.GetString()!;
            if (string.IsNullOrWhiteSpace(value)
                || value.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(value))
            {
                error = "Game status request 'gameId' is invalid.";
                return false;
            }

            if (root.TryGetProperty("providerIndex", out var providerElement))
            {
                if (providerElement.ValueKind != JsonValueKind.Number
                    || !providerElement.TryGetInt32(out var provider)
                    || provider < 0
                    || provider >= GuestContributionLimits.MaxStatusProviders)
                {
                    error = "Game status request 'providerIndex' is invalid.";
                    return false;
                }

                providerIndex = provider;
            }

            gameId = value;
            return true;
        }
    }

    private static ParsedGameCapabilityRequest ParseGameCapabilityRequest(string? requestJson)
    {
        if (requestJson is null)
            throw new GuestGameCapabilityFailure("request.invalid", "Game capability request JSON is missing.");
        JsonDocument document;
        try
        {
            document = GuestJson.ParseStrict(requestJson, MaxCommandInputBytes, maxDepth: 32);
        }
        catch (JsonException)
        {
            throw new GuestGameCapabilityFailure(
                "request.invalid",
                "Game capability request is not valid strict JSON or exceeds the bounded size.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request must be a JSON object.");
            }

            if (GuestJson.FindDuplicateProperty(root) is not null)
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request contains a duplicate property.");
            }

            foreach (var property in root.EnumerateObject())
            {
                if (property.Name is not ("gameId" or "providerIndex" or "capability" or "method" or "arguments"))
                {
                    throw new GuestGameCapabilityFailure(
                        "request.invalid",
                        $"Game capability request contains unknown field '{property.Name}'.");
                }
            }

            int? providerIndex = null;
            if (root.TryGetProperty("providerIndex", out var providerElement))
            {
                if (providerElement.ValueKind != JsonValueKind.Number
                    || !providerElement.TryGetInt32(out var provider)
                    || provider < 0
                    || provider >= GuestContributionLimits.MaxStatusProviders)
                {
                    throw new GuestGameCapabilityFailure(
                        "request.invalid",
                        "Game capability request 'providerIndex' is invalid.");
                }

                providerIndex = provider;
            }

            if (!root.TryGetProperty("gameId", out var gameIdElement)
                || gameIdElement.ValueKind != JsonValueKind.String)
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request requires a string 'gameId'.");
            }

            var gameId = gameIdElement.GetString()!;
            if (string.IsNullOrWhiteSpace(gameId) || gameId.Length > 256 || GuestJson.HasControl(gameId))
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request 'gameId' is invalid.");
            }

            if (!root.TryGetProperty("capability", out var capabilityElement)
                || capabilityElement.ValueKind != JsonValueKind.String)
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request requires a string 'capability'.");
            }

            var capability = capabilityElement.GetString()!;
            if (!GuestCapabilityNames.IsKnown(capability))
            {
                throw new GuestGameCapabilityFailure(
                    "game.capability-unknown",
                    $"Game capability '{capability}' is not supported.");
            }

            if (!root.TryGetProperty("method", out var methodElement)
                || methodElement.ValueKind != JsonValueKind.String)
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request requires a string 'method'.");
            }

            var method = methodElement.GetString()!;
            if (string.IsNullOrWhiteSpace(method) || method.Length > 128 || GuestJson.HasControl(method))
            {
                throw new GuestGameCapabilityFailure(
                    "request.invalid",
                    "Game capability request 'method' is invalid.");
            }

            var arguments = new List<JsonElement>();
            if (root.TryGetProperty("arguments", out var argumentsElement))
            {
                if (argumentsElement.ValueKind != JsonValueKind.Array)
                {
                    throw new GuestGameCapabilityFailure(
                        "request.invalid",
                        "Game capability request 'arguments' must be a JSON array.");
                }

                if (argumentsElement.GetArrayLength() > MaxCapabilityArguments)
                {
                    throw new GuestGameCapabilityFailure(
                        "request.invalid",
                        "Game capability request has too many arguments.");
                }

                foreach (var argument in argumentsElement.EnumerateArray())
                    arguments.Add(argument.Clone());
            }

            return new ParsedGameCapabilityRequest(
                gameId,
                providerIndex,
                capability,
                method,
                arguments);
        }
    }

    private async Task<object?> InvokeGameCapabilityAsync(
        string gameId,
        int? providerIndex,
        string capability,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        var game = await ResolveCapabilityGameAsync(gameId, providerIndex, ct).ConfigureAwait(false);

        return capability switch
        {
            GuestCapabilityNames.Update =>
                await InvokeUpdateCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.Verify =>
                await InvokeVerifyCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.Diagnostics =>
                await InvokeDiagnosticsCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.Capture =>
                await InvokeCaptureCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ExternalStore => InvokeExternalStoreCapability(game, method, arguments),
            GuestCapabilityNames.Backup =>
                await InvokeBackupCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.Save =>
                await InvokeSaveCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.Content =>
                await InvokeContentCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentApply =>
                await InvokeContentApplyCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentEdit =>
                await InvokeContentEditCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentConflict =>
                InvokeContentConflictCapability(game, method, arguments),
            GuestCapabilityNames.ContentUpdate =>
                await InvokeContentUpdateCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentDeployment =>
                await InvokeContentDeploymentCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentDeploymentIngest =>
                await InvokeContentDeploymentIngestCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentInstaller =>
                await InvokeContentInstallerCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.ContentPack =>
                await InvokeContentPackCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.TargetSwitch =>
                await InvokeTargetSwitchCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.TargetLifecycle =>
                await InvokeTargetLifecycleCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            GuestCapabilityNames.GameVersions =>
                await InvokeGameVersionsCapabilityAsync(game, method, arguments, ct).ConfigureAwait(false),
            _ => throw new GuestGameCapabilityFailure(
                "game.capability-unknown",
                $"Game capability '{capability}' is not supported."),
        };
    }

    private async Task<IGameStatus> ResolveCapabilityGameAsync(
        string gameId,
        int? providerIndex,
        CancellationToken ct)
    {
        if (providerIndex is not { } index)
        {
            if (!_games.TryGetValue(gameId, out var staticGame))
            {
                throw new GuestGameCapabilityFailure(
                    "game.not-found",
                    $"Game status '{gameId}' is not registered by module '{_moduleId}'.");
            }

            return staticGame;
        }

        if (index < 0
            || index >= GuestContributionLimits.MaxStatusProviders
            || index >= _statusProviders.Count)
        {
            throw new GuestGameCapabilityFailure(
                "game.not-found",
                $"Game status provider {index} is not registered by module '{_moduleId}'.");
        }

        IReadOnlyList<IGameStatus> listed;
        try
        {
            listed = await _statusProviders[index].ListAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new GuestGameCapabilityFailure(
                "game.capability-failed",
                $"Game status provider {index} failed: {exception.Message}");
        }

        if (listed is null)
        {
            throw new GuestGameCapabilityFailure(
                "game.capability-failed",
                $"Game status provider {index} returned null from ListAsync.");
        }
        if (listed.Count > GuestContributionLimits.MaxStatusProviderRawGames)
        {
            throw new GuestGameCapabilityFailure(
                "game.capability-failed",
                $"Game status provider {index} returned more than "
                + $"{GuestContributionLimits.MaxStatusProviderRawGames} games.");
        }

        foreach (var candidate in listed)
        {
            if (candidate is not null
                && string.Equals(candidate.Id, gameId, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        throw new GuestGameCapabilityFailure(
            "game.not-found",
            $"Game status '{gameId}' is not returned by module '{_moduleId}'.");
    }

    private static async Task<object?> InvokeUpdateCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IGameUpdate update)
            throw MissingCapability(game.Id, GuestCapabilityNames.Update);
        switch (method)
        {
            case "check":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Update, method);
                var instanceId = ReadNullableString(arguments[0], method, "instanceId");
                return await update.CheckAsync(instanceId, ct).ConfigureAwait(false);
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Update, method);
                var request = ReadRequired<GameUpdateRequest>(arguments[0], method, "request");
                return await update.ApplyAsync(request, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Update, method);
        }
    }

    private static async Task<object?> InvokeVerifyCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IGameVerify verify)
            throw MissingCapability(game.Id, GuestCapabilityNames.Verify);
        switch (method)
        {
            case "verify":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Verify, method);
                var instanceId = ReadNullableString(arguments[0], method, "instanceId");
                return await verify.VerifyAsync(instanceId, ct).ConfigureAwait(false);
            case "repair":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Verify, method);
                var request = ReadRequired<GameRepairRequest>(arguments[0], method, "request");
                return await verify.RepairAsync(request, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Verify, method);
        }
    }

    private static async Task<object?> InvokeDiagnosticsCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IDiagnostics diagnostics)
            throw MissingCapability(game.Id, GuestCapabilityNames.Diagnostics);
        switch (method)
        {
            case "listSources":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Diagnostics, method);
                var instanceId = ReadRequiredString(arguments[0], method, "instanceId");
                return await diagnostics.ListSourcesAsync(instanceId, ct).ConfigureAwait(false);
            case "diagnose":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Diagnostics, method);
                var request = ReadRequired<DiagnosticRequest>(arguments[0], method, "request");
                return await diagnostics.DiagnoseAsync(request, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Diagnostics, method);
        }
    }

    private static async Task<object?> InvokeCaptureCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not ICaptureSource capture)
            throw MissingCapability(game.Id, GuestCapabilityNames.Capture);
        switch (method)
        {
            case "listRoots":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Capture, method);
                var request = ReadRequired<CaptureSourceRequest>(arguments[0], method, "request");
                return await capture.ListRootsAsync(request, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Capture, method);
        }
    }

    private static object? InvokeExternalStoreCapability(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments)
    {
        if (game is not IExternalStoreGame externalStore)
            throw MissingCapability(game.Id, GuestCapabilityNames.ExternalStore);
        switch (method)
        {
            case "stores":
                RequireArgumentCount(arguments, 0, GuestCapabilityNames.ExternalStore, method);
                return GuestGameSummaryBuilder.BoundStores(externalStore.ExternalStores);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ExternalStore, method);
        }
    }

    private static async Task<object?> InvokeBackupCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IBackupGame backup)
            throw MissingCapability(game.Id, GuestCapabilityNames.Backup);
        switch (method)
        {
            case "describe":
                RequireArgumentCount(arguments, 0, GuestCapabilityNames.Backup, method);
                return await backup.DescribeBackupAsync(ct).ConfigureAwait(false);
            case "restore":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Backup, method);
                var context = ReadRequired<BackupRestoreContext>(arguments[0], method, "context");
                return await backup.RestoreAsync(context, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Backup, method);
        }
    }

    private static async Task<object?> InvokeSaveCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not ISaveGame save)
            throw MissingCapability(game.Id, GuestCapabilityNames.Save);
        switch (method)
        {
            case "list":
                RequireArgumentCount(arguments, 0, GuestCapabilityNames.Save, method);
                return await save.ListAsync(ct).ConfigureAwait(false);
            case "get":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Save, method);
                var instanceId = ReadRequiredString(arguments[0], method, "instanceId");
                return await save.GetAsync(instanceId, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Save, method);
        }
    }

    private static async Task<object?> InvokeContentCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentGame content)
            throw MissingCapability(game.Id, GuestCapabilityNames.Content);
        switch (method)
        {
            case "listProfiles":
                RequireArgumentCount(arguments, 0, GuestCapabilityNames.Content, method);
                return await content.ListProfilesAsync(ct).ConfigureAwait(false);
            case "search":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Content, method);
                var query = ReadRequired<ContentQuery>(arguments[0], method, "query");
                return await content.SearchAsync(query, ct).ConfigureAwait(false);
            case "resolve":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.Content, method);
                var request = ReadRequired<ContentPlanRequest>(arguments[0], method, "request");
                return await content.ResolveAsync(request, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.Content, method);
        }
    }

    private static async Task<object?> InvokeContentApplyCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentApply apply)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentApply);
        switch (method)
        {
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentApply, method);
                var request = ReadRequired<ContentApplyRequest>(arguments[0], method, "request");
                return await apply.ApplyAsync(request, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentApply, method);
        }
    }

    private static async Task<object?> InvokeContentEditCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentEdit edit)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentEdit);
        switch (method)
        {
            case "setEnabled":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentEdit, method);
                var toggle = ReadRequired<ContentToggleRequest>(arguments[0], method, "request");
                return await edit.SetEnabledAsync(toggle, ct).ConfigureAwait(false);
            case "reorder":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentEdit, method);
                var order = ReadRequired<ContentOrderRequest>(arguments[0], method, "request");
                return await edit.ReorderAsync(order, ct).ConfigureAwait(false);
            case "sort":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentEdit, method);
                var sort = ReadRequired<ContentSortRequest>(arguments[0], method, "request");
                return await edit.SortAsync(sort, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentEdit, method);
        }
    }

    private static object? InvokeContentConflictCapability(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments)
    {
        if (game is not IContentConflictKindSource)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentConflict);
        // The conflict map is synchronous metadata carried by the registration summary; this
        // capability exposes no dispatch methods of its own.
        _ = arguments;
        throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentConflict, method);
    }

    private static async Task<object?> InvokeContentUpdateCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentUpdate update)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentUpdate);
        switch (method)
        {
            case "check":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentUpdate, method);
                var instanceId = ReadNullableString(arguments[0], method, "instanceId");
                return await update.CheckAsync(instanceId, ct).ConfigureAwait(false);
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentUpdate, method);
                var request = ReadRequired<ContentUpdateApplyRequest>(arguments[0], method, "request");
                return await update.ApplyAsync(request, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentUpdate, method);
        }
    }

    private static async Task<object?> InvokeContentDeploymentCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentDeployment deployment)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentDeployment);
        switch (method)
        {
            case "inspect":
                RequireArgumentCount(arguments, 2, GuestCapabilityNames.ContentDeployment, method);
                var inspectInstanceId = ReadRequiredString(arguments[0], method, "instanceId");
                var deep = ReadRequiredBool(arguments[1], method, "deep");
                return await deployment.InspectAsync(inspectInstanceId, deep, ct).ConfigureAwait(false);
            case "plan":
                RequireArgumentCount(arguments, 2, GuestCapabilityNames.ContentDeployment, method);
                var planInstanceId = ReadRequiredString(arguments[0], method, "instanceId");
                var planMethod = ReadRequiredString(arguments[1], method, "method");
                return await deployment.PlanAsync(planInstanceId, planMethod, ct).ConfigureAwait(false);
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentDeployment, method);
                var applyRequest = ReadRequired<ContentDeploymentRequest>(arguments[0], method, "request");
                return await deployment.ApplyAsync(applyRequest, progress: null, ct).ConfigureAwait(false);
            case "recover":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentDeployment, method);
                var recoverInstanceId = ReadRequiredString(arguments[0], method, "instanceId");
                return await deployment.RecoverAsync(recoverInstanceId, ct).ConfigureAwait(false);
            case "purge":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentDeployment, method);
                var purgeRequest = ReadRequired<ContentDeploymentPurgeRequest>(arguments[0], method, "request");
                return await deployment.PurgeAsync(purgeRequest, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentDeployment, method);
        }
    }

    private static async Task<object?> InvokeContentDeploymentIngestCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentDeploymentIngest ingest)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentDeploymentIngest);
        switch (method)
        {
            case "ingest":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentDeploymentIngest, method);
                var request = ReadRequired<ContentDeploymentIngestRequest>(arguments[0], method, "request");
                return await ingest.IngestAsync(request, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentDeploymentIngest, method);
        }
    }

    private static async Task<object?> InvokeContentInstallerCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentInstaller installer)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentInstaller);
        switch (method)
        {
            case "plan":
                RequireArgumentCount(arguments, 4, GuestCapabilityNames.ContentInstaller, method);
                var instanceId = ReadRequiredString(arguments[0], method, "instanceId");
                var archivePath = ReadRequiredString(arguments[1], method, "archivePath");
                var mappings = ReadRequiredArray<ContentArchiveMapping>(arguments[2], method, "mappings");
                var choices = ReadRequired<ContentInstallChoices>(arguments[3], method, "choices");
                return await installer.PlanAsync(instanceId, archivePath, mappings, choices, ct)
                    .ConfigureAwait(false);
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentInstaller, method);
                var request = ReadRequired<ContentArchiveInstallRequest>(arguments[0], method, "request");
                return await installer.ApplyAsync(request, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentInstaller, method);
        }
    }

    private static async Task<object?> InvokeContentPackCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IContentPackLifecycle pack)
            throw MissingCapability(game.Id, GuestCapabilityNames.ContentPack);
        switch (method)
        {
            case "listGenerations":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentPack, method);
                var listInstanceId = ReadNullableString(arguments[0], method, "instanceId");
                return await pack.ListGenerationsAsync(listInstanceId, ct).ConfigureAwait(false);
            case "check":
                RequireArgumentCount(arguments, 2, GuestCapabilityNames.ContentPack, method);
                var checkInstanceId = ReadNullableString(arguments[0], method, "instanceId");
                var packId = ReadRequiredString(arguments[1], method, "packId");
                return await pack.CheckAsync(checkInstanceId, packId, ct).ConfigureAwait(false);
            case "pin":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentPack, method);
                var pinRequest = ReadRequired<ContentPackPinRequest>(arguments[0], method, "request");
                return await pack.PinAsync(pinRequest, ct).ConfigureAwait(false);
            case "apply":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentPack, method);
                var applyRequest = ReadRequired<ContentPackApplyRequest>(arguments[0], method, "request");
                return await pack.ApplyAsync(applyRequest, progress: null, ct).ConfigureAwait(false);
            case "rollback":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.ContentPack, method);
                var rollbackRequest = ReadRequired<ContentPackRollbackRequest>(arguments[0], method, "request");
                return await pack.RollbackAsync(rollbackRequest, progress: null, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.ContentPack, method);
        }
    }

    private static async Task<object?> InvokeTargetSwitchCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IGameTargetSwitch targetSwitch)
            throw MissingCapability(game.Id, GuestCapabilityNames.TargetSwitch);
        switch (method)
        {
            case "select":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.TargetSwitch, method);
                var targetId = ReadRequiredString(arguments[0], method, "targetId");
                return await targetSwitch.SelectTargetAsync(targetId, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.TargetSwitch, method);
        }
    }

    private static async Task<object?> InvokeTargetLifecycleCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IGameTargetLifecycle lifecycle)
            throw MissingCapability(game.Id, GuestCapabilityNames.TargetLifecycle);
        switch (method)
        {
            case "create":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.TargetLifecycle, method);
                var request = ReadRequired<GameTargetCreateRequest>(arguments[0], method, "request");
                if (request.ImportPath is not null || request.AllowDownload)
                {
                    throw new GuestGameCapabilityFailure(
                        "game.argument-invalid",
                        "Sandboxed game modules cannot import local archive paths.");
                }
                return await lifecycle.CreateTargetAsync(request, ct).ConfigureAwait(false);
            case "delete":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.TargetLifecycle, method);
                var targetId = ReadRequiredString(arguments[0], method, "targetId");
                await lifecycle.DeleteTargetAsync(targetId, ct).ConfigureAwait(false);
                return null;
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.TargetLifecycle, method);
        }
    }

    private static async Task<object?> InvokeGameVersionsCapabilityAsync(
        IGameStatus game,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct)
    {
        if (game is not IGameVersions versions)
            throw MissingCapability(game.Id, GuestCapabilityNames.GameVersions);
        switch (method)
        {
            case "list":
                RequireArgumentCount(arguments, 1, GuestCapabilityNames.GameVersions, method);
                var instanceId = ReadNullableString(arguments[0], method, "instanceId");
                return await versions.ListAsync(instanceId, ct).ConfigureAwait(false);
            default:
                throw UnsupportedCapabilityMethod(GuestCapabilityNames.GameVersions, method);
        }
    }

    private static GuestGameCapabilityFailure MissingCapability(string gameId, string capability) =>
        new(
            "game.capability-missing",
            $"Game '{gameId}' does not implement the '{capability}' capability.");

    private static GuestGameCapabilityFailure UnsupportedCapabilityMethod(
        string capability,
        string method) =>
        new(
            "game.capability-method",
            $"Game capability '{capability}' has no method '{method}'.");

    private static void RequireArgumentCount(
        IReadOnlyList<JsonElement> arguments,
        int expected,
        string capability,
        string method)
    {
        if (arguments.Count != expected)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability '{capability}.{method}' expects {expected} argument(s), got {arguments.Count}.");
        }
    }

    private static string? ReadNullableString(JsonElement element, string method, string name)
    {
        if (element.ValueKind == JsonValueKind.Null)
            return null;
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' must be a string or null.");
        }

        var value = element.GetString()!;
        if (value.Length > 256 || GuestJson.HasControl(value))
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' is invalid.");
        }

        return value;
    }

    private static string ReadRequiredString(JsonElement element, string method, string name)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' must be a string.");
        }

        var value = element.GetString()!;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' is invalid.");
        }

        return value;
    }

    private static T ReadRequired<T>(JsonElement element, string method, string name)
        where T : class
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' must be a JSON object.");
        }

        T? value;
        try
        {
            value = element.Deserialize<T>(GuestJson.Options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' is invalid: {exception.Message}");
        }

        return value ?? throw new GuestGameCapabilityFailure(
            "game.argument-invalid",
            $"Game capability method '{method}' argument '{name}' is missing.");
    }

    private static bool ReadRequiredBool(JsonElement element, string method, string name)
    {
        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' must be a boolean.");
        }

        return element.GetBoolean();
    }

    private static IReadOnlyList<T> ReadRequiredArray<T>(
        JsonElement element,
        string method,
        string name)
        where T : class
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' must be a JSON array.");
        }

        List<T>? value;
        try
        {
            value = element.Deserialize<List<T>>(GuestJson.Options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' is invalid: {exception.Message}");
        }

        if (value is null || value.Any(item => item is null))
        {
            throw new GuestGameCapabilityFailure(
                "game.argument-invalid",
                $"Game capability method '{method}' argument '{name}' contains an invalid entry.");
        }

        return value;
    }

    private static string SuccessReply(JsonElement value) =>
        GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, value));

    private static string ErrorReply(string code, string? message)
    {
        var boundedCode = BoundErrorCode(code);
        var boundedMessage = TruncateUtf8(message ?? string.Empty, GuestHostReplyCodec.MaxErrorMessageBytes);
        return GuestHostReplyCodec.Serialize(new GuestHostCallReply(false, null, boundedCode, boundedMessage));
    }

    private static string BoundErrorCode(string? code)
    {
        var candidate = TruncateUtf8(
            string.IsNullOrWhiteSpace(code) ? "operation.failed" : code,
            GuestHostReplyCodec.MaxErrorCodeBytes);
        return GuestHostReplyCodec.IsValidToken(candidate, GuestHostReplyCodec.MaxErrorCodeBytes)
            ? candidate
            : "operation.failed";
    }

    private static string TruncateUtf8(string value, int maxBytes)
    {
        if (GuestJson.TryGetUtf8ByteCount(value, out var bytes) && bytes <= maxBytes)
            return value;
        var builder = new System.Text.StringBuilder(value.Length);
        var used = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            var runeBytes = rune.Utf8SequenceLength;
            if (used + runeBytes > maxBytes)
                break;
            builder.Append(rune.ToString());
            used += runeBytes;
        }

        return builder.ToString();
    }

    private static void EnsureResultSize(JsonElement value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, GuestJson.Options);
        if (bytes.Length > MaxResultBytes)
            throw new GuestResultTooLargeException(
                $"Command result exceeds {MaxResultBytes} bytes.");
    }

    private sealed class GuestCommandFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestGameCapabilityFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestStatusProviderFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestDoctorFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestContentSortFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestPluginExportFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestLaunchExtensionFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestContributionFailure(string code, string message) : Exception(message)
    {
        public string Code { get; } = code;
    }

    private sealed class GuestRequestFailure(string message) : Exception(message);

    private sealed record ParsedGameCapabilityRequest(
        string GameId,
        int? ProviderIndex,
        string Capability,
        string Method,
        IReadOnlyList<JsonElement> Arguments);

    private sealed class GuestResultTooLargeException(string message) : Exception(message);
}

/// <summary>One command invocation request. <see cref="InputJson"/> is the raw JSON input value
/// (null or empty means <c>{}</c>); <see cref="Values"/> is the host dynamic-command map keyed by
/// wire parameter name and is mutually exclusive with <see cref="InputJson"/>.</summary>
public sealed record GuestCommandRequest(
    string CommandId,
    string? InputJson = null,
    string? PluginId = null)
{
    /// <summary>Dynamic-command values keyed by wire parameter name, in JSON object form.</summary>
    public JsonElement? Values { get; init; }

    /// <summary>Unparsed tail tokens after <c>--</c> for a command with a passthrough property.</summary>
    public IReadOnlyList<string>? RawTokens { get; init; }
}
