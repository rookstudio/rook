using System.Net.Http;
using System.Runtime.CompilerServices;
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
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Kernel;
using Re.Modules;
using Re.Platform.Local;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Minecraft;

/// <summary>Minecraft's product module: its ecosystem plugin, instances, Java, mods, packs,
/// snapshots, content-store maintenance, doctor probes and daemon submit handling. Accounts are
/// consumed through the shared broker and are owned by the account modules, not by this game.</summary>
public sealed class MinecraftModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "minecraft";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("minecraft", "Set up, install and play Minecraft; manage instances, mods and runtimes", 20),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var store = services.Require<IStore>();
        var paths = services.Require<ProductPaths>();
        var jobs = services.Require<IJobs>();
        var workspace = services.Require<KernelWorkspace>();
        var reconciliation = services.Require<ReconciliationWorkflow>();
        var launch = services.Require<LaunchWorkflow>();
        var daemon = services.Require<DaemonGateway>();
        var http = services.Require<HttpClient>();
        var options = services.Require<ModuleOptions>();

        var accounts = services.Require<IAccountDirectory>();
        var accountSessions = services.Require<IAccountSessionBroker>();
        var offlineAccounts = services.Find<IOfflineAccounts>();
        var metadataCache = Path.Combine(paths.Cache, "eco.minecraft", "meta");
        var minecraft = new MinecraftPlugin(
            http,
            metadata: null,
            metadataCache: metadataCache,
            curseForgeApiKey: options.Setting("RELIB_CURSEFORGE_API_KEY"));
        var icons = options.MachineReadable
            ? null
            : new InstanceIconStore(Path.Combine(paths.Cache, "instances", "icons"));

        builder.AddPlugin(MinecraftPlugin.Id, minecraft);
        builder.AddPlugin(VersionProductPlugin.Id, new VersionProductPlugin(minecraft));
        builder.AddPlugin(StatusProductPlugin.Id, new StatusProductPlugin(accounts, paths.Data));
        var instanceRegistry = new MinecraftInstanceRegistry(store);
        var readiness = new MinecraftReadiness(accounts, instanceRegistry);
        builder.AddReadiness(readiness);
        builder.AddLauncherGame(readiness);
        builder.AddPlugin(
            MinecraftProductPlugin.Id,
            new MinecraftProductPlugin(
                accounts,
                accountSessions,
                reconciliation,
                launch,
                java: storeArg => minecraft.JavaRuntimeFacade(storeArg),
                progress: options.Progress,
                icons: icons,
                daemon: daemon,
                machineReadable: options.MachineReadable,
                deleteStorage: (instance, ct) =>
                    InstanceStorageDeletion.DeleteAsync(workspace, instance, ct),
                offlineAccounts: offlineAccounts,
                versionCatalog: minecraft.CreateVersionCatalog));
        builder.AddPlugin(
            ModProductPlugin.Id,
            new ModProductPlugin(
                minecraft, reconciliation, options.Progress, daemon, options.MachineReadable));
        builder.AddPlugin(
            PackProductPlugin.Id,
            new PackProductPlugin(
                minecraft, reconciliation, workspace, options.Progress, icons, daemon,
                options.MachineReadable));
        builder.AddPlugin(
            SnapshotProductPlugin.Id,
            new SnapshotProductPlugin(minecraft, workspace));
        builder.AddPlugin(
            StoreProductPlugin.Id,
            new StoreProductPlugin(minecraft, workspace));

        var inventory = new MinecraftInstanceInventoryInspection(store);
        builder.AddDoctorProbe(
            new MetadataCacheDoctorProbe(new MinecraftMetadataCacheInspection(metadataCache)));
        builder.AddDoctorProbe(new InstanceStorageDoctorProbe(inventory));
        builder.AddDoctorProbe(new JavaRuntimeDoctorProbe(inventory));
        builder.AddDoctorProbe(new ContentGenerationDoctorProbe(inventory));

        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> submit =
            (request, ct) => SubmitAsync(
                request, minecraft, store, reconciliation, jobs, options.Progress, ct);
        builder.AddDaemonHandler("install", submit);
        builder.AddDaemonHandler("repair", submit);
        builder.AddDaemonHandler("mod", submit);
        builder.AddDaemonHandler("pack", submit);
        builder.AddDaemonHandler("java", submit);
    }

    private static async Task<SubmitResolution> SubmitAsync(
        DaemonRequest request,
        MinecraftPlugin minecraft,
        IStore store,
        ReconciliationWorkflow reconciliation,
        IJobs jobs,
        IProgress<OperationProgress>? progress,
        CancellationToken token)
    {
        var repair = request.Kind == "repair";
        var install = request.Kind == "install";
        var confirmKind = request.Kind is "mod" or "pack" or "java";
        if (!repair && !install && !confirmKind)
            return SubmitResolution.Refuse($"unknown operation kind '{request.Kind}'");
        if (string.IsNullOrWhiteSpace(request.Target))
            return SubmitResolution.Refuse("a submit needs a target instance");
        if (confirmKind && request is not { Revision: not null, Generation: not null })
            return SubmitResolution.Refuse(
                $"a {request.Kind} submit needs the pending revision and generation");

        var instances = new MinecraftInstanceRegistry(store);
        var subject = await instances.GetAsync(request.Target, token).ConfigureAwait(false);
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

        return SubmitResolution.Accept(new SubmitSpec(operationId, title, async (operationProgress, runToken) =>
        {
            var orchestrator = new OperationOrchestrator(jobs, progress: operationProgress);
            var workflow = new ReconciliationOperationWorkflow(orchestrator, reconciliation);
            var result = repair
                ? await workflow.RepairAsync(operationId, applyRequest, runToken).ConfigureAwait(false)
                : await workflow.InstallAsync(operationId, applyRequest, runToken).ConfigureAwait(false);

            if (confirmKind
                && result.IsSuccess
                && result.Value is { Succeeded: true }
                && request is { Revision: { } revision, Generation: { } generation })
            {
                switch (request.Kind)
                {
                    case "mod":
                        await minecraft.CreateModRegistry(store)
                            .ConfirmAppliedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        break;
                    case "pack":
                        await minecraft.PackRegistry()
                            .ConfirmAppliedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        break;
                    default:
                        await minecraft.JavaRuntimeFacade(store)
                            .ConfirmManagedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        break;
                }
            }

            var summary = result.Diagnostics.Count == 0
                ? null
                : string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));
            if ((install || repair) && result.IsSuccess && result.Value is { Succeeded: true })
            {
                await MinecraftInstallSeal
                    .StampAsync(store, subject.Id, runToken)
                    .ConfigureAwait(false);
            }
            return new OperationTerminal(result.Status, summary);
        }));
    }

    private static ReconciliationSourceConsent DaemonSourceConsent(string? value)
    {
        var prefixes = (value ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return prefixes.Any(prefix => string.Equals(prefix, "all", StringComparison.OrdinalIgnoreCase))
            ? ReconciliationSourceConsent.All
            : new ReconciliationSourceConsent(false, prefixes);
    }

}
