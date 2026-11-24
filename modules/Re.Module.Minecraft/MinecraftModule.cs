using System.Net.Http;
using System.Runtime.CompilerServices;
using Re.Abi;
using Re.Accounts.Minecraft;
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

/// <summary>Minecraft's product module: its ecosystem plugin, instances, accounts, Java, mods,
/// packs, snapshots, content-store maintenance, doctor probes and daemon submit handling. None of
/// this is compiled into the launcher core; the module is discovered from the modules directory.</summary>
public sealed class MinecraftModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "minecraft";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("minecraft", "Manage Minecraft accounts, instances, mods and runtimes", 20),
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

        var accounts = new MinecraftAccountRepository(store);
        var clients = CreateAccountClients(http, options);
        var metadataCache = Path.Combine(paths.Cache, "eco.minecraft", "meta");
        var minecraft = new MinecraftPlugin(
            http,
            metadata: null,
            metadataCache: metadataCache,
            curseForgeApiKey: options.CurseForgeApiKey);
        var skins = options.MachineReadable
            ? null
            : new MinecraftSkinCache(http, Path.Combine(paths.Cache, "accounts", "skins"));
        var icons = options.MachineReadable
            ? null
            : new InstanceIconStore(Path.Combine(paths.Cache, "instances", "icons"));

        builder.AddPlugin(MinecraftPlugin.Id, minecraft);
        builder.AddPlugin(VersionProductPlugin.Id, new VersionProductPlugin(minecraft));
        builder.AddPlugin(StatusProductPlugin.Id, new StatusProductPlugin(accounts, paths.Data));
        builder.AddPlugin(
            AccountProductPlugin.Id,
            new AccountProductPlugin(
                accounts,
                reconciliation,
                launch,
                clients.Microsoft,
                clients.MicrosoftRefresh,
                clients.ElyBy,
                clients.ElyByRefresh,
                java: storeArg => minecraft.JavaRuntimeFacade(storeArg),
                progress: options.Progress,
                skins: skins,
                icons: icons,
                daemon: daemon,
                machineReadable: options.MachineReadable,
                deleteStorage: (instance, ct) =>
                    InstanceStorageDeletion.DeleteAsync(workspace, instance, ct)));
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

    private static AccountClients CreateAccountClients(HttpClient http, ModuleOptions options)
    {
        var microsoftClientId = string.IsNullOrWhiteSpace(options.MicrosoftClientId)
            ? "6da3e803-e7d0-4b38-bc0b-e452d542fe46"
            : options.MicrosoftClientId;
        var elyByClientId = string.IsNullOrWhiteSpace(options.ElyByClientId)
            ? "relauncher2"
            : options.ElyByClientId;
        return new AccountClients(
            new MicrosoftAccountLoginProvider(http, microsoftClientId),
            new MicrosoftAccountRefreshProvider(http, microsoftClientId),
            new ElyByAccountLoginProvider(http, elyByClientId),
            new ElyByAccountRefreshProvider(http, elyByClientId));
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

    private sealed record AccountClients(
        MicrosoftAccountLoginProvider Microsoft,
        IMinecraftAccountProviderAdapter MicrosoftRefresh,
        ElyByAccountLoginProvider ElyBy,
        IMinecraftAccountProviderAdapter ElyByRefresh);
}
