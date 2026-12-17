using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Host;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;

namespace Re.LauncherHost;

internal enum CompositionKind
{
    ActiveCli,
    DaemonHost,
    DaemonGeneration,
}

/// <summary>The host-composed runtime surface exposed to the CLI adapter's platform plugin
/// registration callback. It carries no presentation and no second composition path: the host
/// owns the store, services, module loader, catalog publication and surface.</summary>
internal sealed class LauncherComposition
{
    private readonly PluginHost _host;

    internal LauncherComposition(
        CompositionKind kind,
        PluginHost host,
        ProductPaths paths,
        KernelWorkspace workspace,
        ProductSettingsService settings,
        IPlayStats playStats,
        IExternalPlaySessions externalPlay,
        LaunchWorkflow launch,
        LaunchExtensionRegistry launchExtensions,
        ReconciliationWorkflow reconciliation,
        IFetcher fetcher,
        HttpClient http,
        HttpClient feedHttp,
        DaemonGateway? daemonGateway,
        CompletionReadModel completion,
        ModuleDeployment deployment,
        ModuleTrustPolicy trust,
        bool machineReadable,
        IProgress<OperationProgress>? operationProgress,
        ModuleServices? services = null,
        LauncherModuleSet? modules = null,
        ModuleRevocationList? revocations = null,
        string? revocationError = null,
        PlatformStatusReadModelPublisher? statusPublisher = null)
    {
        Kind = kind;
        _host = host;
        Paths = paths;
        Workspace = workspace;
        Settings = settings;
        PlayStats = playStats;
        ExternalPlay = externalPlay;
        Launch = launch;
        LaunchExtensions = launchExtensions;
        Reconciliation = reconciliation;
        Fetcher = fetcher;
        Http = http;
        FeedHttp = feedHttp;
        DaemonGateway = daemonGateway;
        Completion = completion;
        Deployment = deployment;
        Trust = trust;
        MachineReadable = machineReadable;
        OperationProgress = operationProgress;
        Services = services;
        Modules = modules;
        Revocations = revocations;
        RevocationError = revocationError;
        StatusPublisher = statusPublisher;
    }

    internal CompositionKind Kind { get; }
    internal PluginHost Host => _host;
    internal ProductPaths Paths { get; }
    internal KernelWorkspace Workspace { get; }
    internal ProductSettingsService Settings { get; }
    internal IPlayStats PlayStats { get; }
    internal IPlayTracker PlayTracker => PlayStats as IPlayTracker
        ?? throw new InvalidOperationException("The host play stats service is not a tracker.");
    internal IExternalPlaySessions ExternalPlay { get; }
    internal LaunchWorkflow Launch { get; }
    internal LaunchExtensionRegistry LaunchExtensions { get; }
    internal ReconciliationWorkflow Reconciliation { get; }
    internal IFetcher Fetcher { get; }
    internal HttpClient Http { get; }
    internal HttpClient FeedHttp { get; }
    internal DaemonGateway? DaemonGateway { get; }
    internal CompletionReadModel Completion { get; }
    internal ModuleDeployment Deployment { get; }
    internal ModuleTrustPolicy Trust { get; }
    internal bool MachineReadable { get; }
    internal IProgress<OperationProgress>? OperationProgress { get; }
    internal ModuleServices? Services { get; }
    internal LauncherModuleSet? Modules { get; }
    internal ModuleRevocationList? Revocations { get; }
    internal string? RevocationError { get; }
    internal PlatformStatusReadModelPublisher? StatusPublisher { get; }
    internal string ProductVersion { get; } = LauncherIdentity.ProductVersion();

    internal Action<ReCliSurface>? SurfaceBuilt { get; set; }

    internal void AddPlugin(PluginId id, IPlugin plugin, TrustLevel claimed, ModuleOrigin? origin = null)
        => _host.AddPlugin(id, plugin, PlatformTrust.Clamp(id, claimed), origin);

    internal void NotifySurfaceBuilt(ReCliSurface surface) => SurfaceBuilt?.Invoke(surface);
}
