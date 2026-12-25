using System.Globalization;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.ContentUpdates;
using Re.Application.Diagnostics;
using Re.Application.Doctor;
using Re.Application.GameUpdates;
using Re.Cli;
using Re.Cli.Commands;
using Re.Cli.Commands.Product;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.GameKit;
using Re.Host;
using Re.Kernel;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules.Management;
using Re.Platform;
using Re.Platform.Local;
using Re.Product;

namespace Re.Cli.App;

/// <summary>Registers the CLI adapter's platform product plugin set against the host-owned
/// composition. The plugin declarations stay in <c>Re.Cli.App</c> until Slice S2/S3 moves them
/// into <c>Re.Cli</c>/<c>Re.Application</c>; the host still owns the store, service graph, module
/// loading, catalog publication, command surface and daemon generations.</summary>
internal static class PlatformComposition
{
    /// <summary>Starts the typed daemon process server over the composed host runtime.</summary>
    internal static Task<int> RunDaemonAsync(HostRuntime runtime, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return Re.Daemon.DaemonProcess.RunAsync(runtime, ct);
    }

    internal static void Register(LauncherComposition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        switch (composition.Kind)
        {
            case CompositionKind.ActiveCli:
                RegisterActive(composition);
                break;
            default:
                throw new InvalidOperationException(
                    $"Composition kind '{composition.Kind}' is daemon-owned; "
                    + "the daemon path must not register CLI platform plugins.");
        }
    }

    internal static async Task<ProductCommandResult> ReadDaemonStatusAsync(
        ProductPaths paths, IExecutionContext context, CancellationToken ct)
    {
        await using var daemon = CreateDaemonClient(paths);
        var command = new DaemonStatusCommand(new DaemonOperationsAdapter(daemon, daemon, machineReadable: false));
        return await command.HandleAsync(new DaemonStatusInput(), context, ct).ConfigureAwait(false);
    }

    private static DaemonClient CreateDaemonClient(ProductPaths paths) =>
        new(new DaemonClientOptions
        {
            Paths = paths.DaemonEndpointInfo,
            ClientId = "rl",
            ClientVersion = LauncherIdentity.Version(),
            ModuleContractVersion = ModuleContract.Version.ToString(CultureInfo.InvariantCulture),
            RequiredCapabilities = DaemonCapabilities.Operations
                | DaemonCapabilities.OperationWatch
                | DaemonCapabilities.DaemonControl
                | DaemonCapabilities.Drain
                | DaemonCapabilities.Reload,
            Launcher = new DaemonProcessLauncher(
                Environment.ProcessPath ?? "rl",
                Path.Combine(paths.RuntimeRoot, "daemon.log"),
                paths.PortableRoot,
                paths.ProfileRoot),
            AutoStart = false,
        });

    private static void RegisterActive(LauncherComposition composition)
    {
        var services = composition.Services
            ?? throw new InvalidOperationException("The active CLI composition has no module services.");
        var modules = composition.Modules
            ?? throw new InvalidOperationException("The active CLI composition has no loaded modules.");
        var paths = composition.Paths;
        var settings = composition.Settings;
        var playStats = composition.PlayStats;
        var http = composition.Http;
        var feedHttp = composition.FeedHttp;
        var daemon = CreateDaemonClient(paths);
        services.Provide<IDaemonReloadNotifier>(new DaemonReloadNotifier(daemon));
        var gameStatuses = services.Require<IGameStatusRegistry>();
        var operationProgress = composition.OperationProgress;
        var machineReadable = composition.MachineReadable;

        composition.AddPlugin(
            SettingsProductPlugin.Id,
            new SettingsProductPlugin(settings),
            TrustLevel.Trusted);
        composition.AddPlugin(
            UpdateProductPlugin.Id,
            new UpdateProductPlugin(
                new ProductUpdateService(
                    http,
                    paths,
                    settings,
                    currentVersion: composition.ProductVersion,
                    daemon: daemon,
                    runningGameSessions: async token =>
                        (await playStats.RunningAsync(token).ConfigureAwait(false)).Count)),
            TrustLevel.Trusted);
        composition.AddPlugin(
            PlatformStatusPlugin.Id,
            new PlatformStatusPlugin(
                gameStatuses,
                playStats,
                composition.StatusPublisher),
            TrustLevel.Signed);
        composition.AddPlugin(
            OverviewProductPlugin.Id,
            new OverviewProductPlugin(
                gameStatuses,
                services.Find<IAccountDirectory>(),
                playStats),
            TrustLevel.Signed);
        composition.AddPlugin(
            GameTargetProductPlugin.Id,
            new GameTargetProductPlugin(
                services.Require<IGameTargetRegistry>(),
                services.Require<IGameTargetCheckpoints>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            PlayStatsProductPlugin.Id,
            new PlayStatsProductPlugin(
                playStats, composition.PlayTracker, externalSessions: composition.ExternalPlay),
            TrustLevel.Trusted);
        composition.AddPlugin(
            ServerBrowserProductPlugin.Id,
            new ServerBrowserProductPlugin(services.Require<ServerBrowserRegistry>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            SaveProductPlugin.Id,
            new SaveProductPlugin(
                services.Require<IGameStatusRegistry>(),
                services.Require<IStore>(),
                services.Require<KernelWorkspace>()),
            TrustLevel.Trusted);
        composition.AddPlugin(
            ContentProductPlugin.Id,
            new ContentProductPlugin(
                services.Require<IGameStatusRegistry>(),
                services.Require<IGameTargetRegistry>(),
                services.Require<IGameTargetCheckpoints>(),
                operationProgress),
            TrustLevel.Signed);
        var packRevocation = composition.Revocations is { } verifiedRevocations
            && string.IsNullOrWhiteSpace(composition.RevocationError)
            ? new DiagnosticPackRevocation(verifiedRevocations.Match, verified: true)
            : new DiagnosticPackRevocation(
                null,
                verified: false,
                composition.RevocationError ?? "no verified revocation list is available");
        var packCatalog = new DiagnosticPackCatalog(
            composition.Deployment.AssetRoot,
            packRevocation);
        var launchOutputs = services.Find<ILaunchSessionOutputs>();
        var launchOutputRoot = Path.Combine(paths.RuntimeRoot, "launch-outputs");
        var diagnosticsWorkflow = new DiagnosticsWorkflow(
            gameStatuses,
            packCatalog,
            launchOutputs,
            launchOutputRoot);
        var snapshotStore = new DiagnosticSessionSnapshotStore(
            Path.Combine(paths.Data, "diagnostics", "last"));
        var diagnostics = new InstanceDiagnosticsService(
            diagnosticsWorkflow,
            packCatalog,
            snapshotStore,
            launchOutputs,
            launchOutputRoot);
        composition.Launch.ConfigureSessionStopObserver(
            (stop, token) => diagnostics.CaptureSessionStopAsync(stop, token),
            () => snapshotStore.ReserveCaptureOrdinal(TimeSpan.FromMilliseconds(250)));
        composition.AddPlugin(
            DiagnosticsProductPlugin.Id,
            new DiagnosticsProductPlugin(
                gameStatuses,
                packCatalog,
                launchOutputs,
                launchOutputRoot,
                diagnosticsWorkflow),
            TrustLevel.Signed);
        composition.AddPlugin(
            CaptureProductPlugin.Id,
            new CaptureProductPlugin(services.Require<IGameStatusRegistry>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            ContentCollectionProductPlugin.Id,
            new ContentCollectionProductPlugin(services.Require<IGameStatusRegistry>()),
            TrustLevel.Trusted);
        composition.AddPlugin(
            ContentArchiveProductPlugin.Id,
            new ContentArchiveProductPlugin(paths),
            TrustLevel.Trusted);
        composition.AddPlugin(
            ContentDownloadProductPlugin.Id,
            new ContentDownloadProductPlugin(
                new ContentDownloadQueue(Path.Combine(paths.Data, "downloads"), http)),
            TrustLevel.Trusted);
        composition.AddPlugin(
            ContentUpdatePolicyProductPlugin.Id,
            new ContentUpdatePolicyProductPlugin(services.Require<ContentUpdateWorkflow>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            ContentPackProductPlugin.Id,
            new ContentPackProductPlugin(services.Require<ContentPackWorkflow>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            GameUpdateProductPlugin.Id,
            new GameUpdateProductPlugin(services.Require<GameUpdateWorkflow>()),
            TrustLevel.Signed);
        composition.AddPlugin(
            DoctorProductPlugin.Id,
            DoctorProductPlugin.CreateProduction(
                composition.Workspace,
                paths.Store,
                [
                    new GameCompositionDoctorProbe(gameStatuses),
                    new ContentDeploymentDoctorProbe(gameStatuses),
                    new CompletionCacheDoctorProbe(composition.Completion),
                    new DiagnosticPackDoctorProbe(packCatalog),
                    .. modules.DoctorProbes,
                ],
                modules.Errors,
                modules.Modules.Count),
            TrustLevel.Signed);
        composition.AddPlugin(
            StorageProductPlugin.Id,
            new StorageProductPlugin(
                composition.Workspace.Store,
                composition.Workspace.AdditionalStoreRoots,
                composition.Workspace.StoreCapacities),
            TrustLevel.Trusted);
        composition.AddPlugin(
            BackupProductPlugin.Id,
            new BackupProductPlugin(paths, services.Require<IGameStatusRegistry>()),
            TrustLevel.Trusted);
        composition.AddPlugin(
            RecipeFeedProductPlugin.Id,
            new RecipeFeedProductPlugin(
                paths,
                services.Find<IPackAdmission>(),
                feedHttp),
            TrustLevel.Trusted);
        composition.AddPlugin(
            TrustProductPlugin.Id,
            new TrustProductPlugin(),
            TrustLevel.Trusted);
        composition.AddPlugin(
            DaemonProductPlugin.Id,
            new DaemonProductPlugin(daemon, daemon, machineReadable),
            TrustLevel.Signed);

        var commandCatalogPlugin = new CommandCatalogPlugin(
            composition.Host,
            modules.AdmittedDynamicSources is { Count: > 0 } catalogSources
                ? catalogSources
                : null);
        composition.AddPlugin(
            CommandCatalogPlugin.Id,
            commandCatalogPlugin,
            TrustLevel.Signed);
        composition.SurfaceBuilt += surface => commandCatalogPlugin.Surface = surface;
    }
}
