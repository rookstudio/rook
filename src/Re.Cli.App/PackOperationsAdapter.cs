using Re.Abi;
using Re.Application.Reconciliation;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Modpack operations backed by one Minecraft plugin. Inspection is always available and
/// mutates nothing; import and export ship only when this build wired a reconciliation workflow,
/// because an import records a pending desired revision and then materializes its declared downloads
/// as governed kernel fetches — never a direct-FS unpack.</summary>
internal sealed class PackProductPlugin(
    MinecraftPlugin minecraft,
    ReconciliationWorkflow? reconciliation = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.pack");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IPackOperations>(_ => new PackOperationsAdapter(
            new MinecraftInstanceRegistry(Store()),
            reconciliation is null ? null : minecraft.PackRegistry(),
            reconciliation));

        // Inspection reads an archive and reports what it declares, needing no store or workflow.
        // Import and export materialize or read a durable generation, which needs a reconciliation
        // workflow; without one only inspection ships, exactly as search does for mods.
        if (reconciliation is null)
            builder.AddAvailablePackCommands();
        else
            builder.AddPackCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The product pack store is not active.");
}

/// <summary>Adapts modpack inspection, import, and export to product command results. An import
/// inspects an archive purely, records a pending revision, applies the reconciliation that fetches
/// its declared files, and only on a full success promotes the exact pending generation to active —
/// a refused or partial apply leaves it pending, so a launch never trusts an unmaterialized pack. A
/// pack whose files it cannot yet fully materialize is refused with a typed diagnostic, never
/// silently narrowed.</summary>
internal sealed class PackOperationsAdapter(
    MinecraftInstanceRegistry instances,
    MinecraftPackRegistry? packs = null,
    ReconciliationWorkflow? reconciliation = null) : IPackOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("pack.inspect", PackInspectInput value) => await InspectAsync(value, ct),
                ("pack.import", PackImportInput value) => await ImportAsync(value, ct),
                ("pack.export", PackExportInput value) => await ExportAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Pack operation '{operation}' is not available in this build."),
            };
        }
        catch (PackResolutionException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.resolution"),
                new ResultField("Error", exception.Message),
            ]);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private static async Task<ProductCommandResult> InspectAsync(
        PackInspectInput input,
        CancellationToken ct)
    {
        var pack = await MrpackArchive.InspectAsync(Path.GetFullPath(input.File), ct);
        return new ProductCommandResult(true,
        [
            new ResultField("Format", pack.Format),
            new ResultField("Name", pack.Name),
            new ResultField("Version", pack.Version),
            new ResultField("Components", string.Join(", ", pack.ComponentRoots.Select(
                root => $"{root.Uid} {root.Version}"))),
            new ResultField("Downloads", pack.Downloads.Count.ToString()),
            new ResultField("Overrides", pack.Overrides.Count.ToString()),
            new ResultField("Conflicts", pack.Conflicts.Count == 0
                ? "none"
                : string.Join("; ", pack.Conflicts)),
        ]);
    }

    /// <summary>Inspects the archive, records a pending pack revision, applies it through
    /// reconciliation, and confirms the exact revision and generation active on a full success. A
    /// pack carrying overrides is refused before any of that: the reconciler stages a pack's
    /// downloads but not its overrides, and confirming a generation whose overrides never landed
    /// would be a silent skip.</summary>
    private async Task<ProductCommandResult> ImportAsync(
        PackImportInput input,
        CancellationToken ct)
    {
        var registry = Registry();
        if (reconciliation is null)
            return ProductCommandResult.Failure("Pack import is not available in this build.");

        var instance = await InstanceIdAsync(input.Instance, ct);
        var pack = await MrpackArchive.InspectAsync(Path.GetFullPath(input.File), ct);
        if (OverrideRefusal(pack) is { } refused)
            return refused;

        var options = new PackImportOptions(input.AllowUserData, input.Replace);
        var pending = await registry.ImportAsync(instance, pack, options, ct).ConfigureAwait(false);
        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            ReconciliationSourceConsent.All,
            []);
        var applied = await reconciliation.InstallAsync(request, ct).ConfigureAwait(false);
        if (!applied.Succeeded)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance),
                new ResultField("Operation", "pack import"),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", applied.Failed.Count == 0
                    ? "none"
                    : string.Join("; ", applied.Failed.Select(failure =>
                        $"{failure.Step.Value}: {failure.Code}"))),
            ]);
        }

        var active = await registry.ConfirmAppliedAsync(
            instance, pending.State.Revision, pending.Recipe.Generation, ct).ConfigureAwait(false);
        return new ProductCommandResult(true,
        [
            new ResultField("Instance", instance),
            new ResultField("Operation", "pack import"),
            new ResultField("Pack", $"{pack.Name} {pack.Version}"),
            new ResultField("Revision", active.Revision.ToString()),
            new ResultField("Generation", pending.Recipe.Generation),
            new ResultField("Downloads", pending.Recipe.Downloads.Count.ToString()),
            new ResultField("Applied", applied.Applied.ToString()),
        ]);
    }

    /// <summary>Exports the active generation of one instance as a deterministic modpack, read purely
    /// from durable state. Only a materialized generation an apply confirmed is exportable; a pending
    /// or absent one is refused.</summary>
    private async Task<ProductCommandResult> ExportAsync(
        PackExportInput input,
        CancellationToken ct)
    {
        var registry = Registry();
        var state = await registry.GetAsync(input.Instance, ct).ConfigureAwait(false);
        var recipe = state?.Active;
        if (state is null || recipe is null)
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.none"),
                new ResultField("Error",
                    $"Instance '{input.Instance}' has no active pack generation to export. Import a "
                    + "pack and let it apply before exporting."),
            ]);

        if (recipe.Overrides.Count != 0)
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.overrides.unsupported"),
                new ResultField("Error",
                    $"The active generation of '{input.Instance}' carries {recipe.Overrides.Count} "
                    + "override file(s) whose bytes are not held here, so an export would write a "
                    + "pack missing them. Refusing rather than writing an incomplete pack."),
            ]);

        var bytes = PackDesiredStatePlanner.Export(recipe, state.Provenance);
        var path = Path.GetFullPath(input.File);
        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        return new ProductCommandResult(true,
        [
            new ResultField("Instance", input.Instance),
            new ResultField("Operation", "pack export"),
            new ResultField("File", path),
            new ResultField("Generation", recipe.Generation),
            new ResultField("Downloads", recipe.Downloads.Count.ToString()),
        ]);
    }

    /// <summary>Refuses a pack whose archive carries override files, naming them.
    ///
    /// <para>An override's bytes exist only inside the <c>.mrpack</c> the person pointed at. Every
    /// instance target this platform materializes is either fetched from a declared host under a
    /// publisher digest or projected from bytes already verified in the realm, so admitting a file
    /// from the person's disk is a step kind the kernel does not have. Nothing here can stage an
    /// override, which is why the refusal names each file rather than narrowing the import to the
    /// downloads and reporting success over a pack that never fully arrived.</para>
    ///
    /// <para>The user-owned and replacement consents the import accepts are real consents to a
    /// staging path that does not exist yet; they are reported here so a person who granted one is
    /// told the grant could not be used rather than left to assume it was.</para></summary>
    private static ProductCommandResult? OverrideRefusal(InspectedPack pack)
    {
        if (pack.Overrides.Count == 0)
            return null;

        const int shown = 8;
        var names = pack.Overrides.Take(shown).Select(item =>
            $"{item.Target} ({(PackDesiredStatePlanner.Custody(item.Target) == PackOverrideCustody.UserOwned
                ? "user-owned" : "publisher-owned")}"
            + $"{(item.ExistingTarget ? ", already present" : string.Empty)})");
        var listed = string.Join(", ", names)
            + (pack.Overrides.Count > shown ? $", and {pack.Overrides.Count - shown} more" : string.Empty);
        var userOwned = pack.Overrides.Count(item =>
            PackDesiredStatePlanner.Custody(item.Target) == PackOverrideCustody.UserOwned);

        return new ProductCommandResult(false,
        [
            new ResultField("Error code", "pack.overrides.unsupported"),
            new ResultField("Error",
                $"Pack '{pack.Name}' carries {pack.Overrides.Count} override file(s); their bytes "
                + "live in this archive, and no step of this platform admits a local file into an "
                + "instance, so they cannot be staged. Importing only the downloads would drop them "
                + "silently. Refusing rather than half-applying."),
            new ResultField("Overrides", pack.Overrides.Count.ToString()),
            new ResultField("Override files", listed),
            new ResultField("User-owned overrides", userOwned == 0
                ? "none"
                : $"{userOwned} (consent cannot be applied until staging exists)"),
        ]);
    }

    private MinecraftPackRegistry Registry() => packs
        ?? throw new InvalidOperationException(
            "Pack management is not available in this build.");

    private async Task<string> InstanceIdAsync(string? requested, CancellationToken ct) =>
        requested ?? (await instances.SelectedAsync(ct))?.Id
        ?? throw new InvalidOperationException(
            "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");
}
