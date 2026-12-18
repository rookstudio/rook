using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The generic archive-install surface. It is deliberately mapping-driven: a caller names
/// a root, archive prefix mappings and headless choice data; it never guesses a FOMOD or a game's
/// folder layout. The deployment engine owns target files, backups and recovery.</summary>
internal sealed class ContentArchiveProductPlugin(ProductPaths paths) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.archive-install");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new ContentArchiveOperations(paths);
        builder.Export<IContentArchiveOperations>(_ => operations);
        builder.AddCommand<ContentArchivePlanCommand, ContentArchivePlanInput, ProductCommandResult>();
        builder.AddCommand<ContentArchiveApplyCommand, ContentArchiveApplyInput, ProductCommandResult>();
        builder.AddCommand<ContentFomodPlanCommand, ContentFomodPlanInput, ProductCommandResult>();
        builder.AddCommand<ContentFomodApplyCommand, ContentFomodApplyInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal interface IContentArchiveOperations : IProductOperations;

[Payload(typeof(ContentArchiveInstallPlan))]
[Command("re.platform/content.archive.plan", Summary = "Plan a mapped archive install",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists the archive entries selected by --map, applies headless --choice checks and returns "
        + "the exact plan hash. It extracts nothing and writes no target.",
    Examples = new[]
    {
        "rl content archive plan mod.zip --root /games/example --map Data=mods --json",
        "rl content archive plan mod.zip --root /games/example --choice variant=a --json",
    })]
internal sealed class ContentArchivePlanCommand(IContentArchiveOperations service)
    : ProductCommand<IContentArchiveOperations, ContentArchivePlanInput>(
        service, "content.archive.plan");

internal sealed record ContentArchivePlanInput(
    [property: Argument("archive", help: "Zip or tar archive to plan.")]
    string Archive,
    [property: Option("--root", help: "Absolute deployment root.")]
    string Root,
    [property: Option("--instance", help: "Instance id used by the ownership record.")]
    string Instance = "archive",
    [property: Option("--map", help: "Comma-separated archivePrefix=targetPrefix entries; empty maps the root.")]
    string? Map = null,
    [property: Option("--choice", help: "Comma-separated key=value headless choices.")]
    string? Choice = null);

[Payload(typeof(ContentDeploymentResult))]
[Command("re.platform/content.archive.apply", Summary = "Apply a mapped archive install",
    Execution = CommandExecution.LongRunning,
    Description =
        "Extracts the reviewed archive plan, verifies each file and applies it through the "
        + "deployment engine with backups. Refuses without --yes and a matching --plan-hash.",
    Examples = new[]
    {
        "rl content archive apply mod.zip --root /games/example --map Data=mods --plan-hash <hash> --yes",
    })]
internal sealed class ContentArchiveApplyCommand(IContentArchiveOperations service)
    : ProductCommand<IContentArchiveOperations, ContentArchiveApplyInput>(
        service, "content.archive.apply");

internal sealed record ContentArchiveApplyInput(
    [property: Argument("archive", help: "Zip or tar archive to install.")]
    string Archive,
    [property: Option("--root", help: "Absolute deployment root.")]
    string Root,
    [property: Option("--instance", help: "Instance id used by the ownership record.")]
    string Instance = "archive",
    [property: Option("--map", help: "Comma-separated archivePrefix=targetPrefix entries; empty maps the root.")]
    string? Map = null,
    [property: Option("--choice", help: "Comma-separated key=value headless choices.")]
    string? Choice = null,
    [property: Option("--plan-hash", help: "Apply only this reviewed plan hash.")]
    string? PlanHash = null,
    [property: Flag("--yes", help: "Confirm extracting and writing the mapped files.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Payload(typeof(ContentFomodPlan))]
[Command("re.platform/content.archive.fomod", Summary = "Plan a FOMOD archive headlessly",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reads fomod/ModuleConfig.xml, applies explicit --choice group=plugin selections and "
        + "evaluates flag and game-version dependencies. It lists exact source/destination files "
        + "and never writes a game target. File dependencies are reported, not guessed.",
    Examples = new[]
    {
        "rl content archive fomod mod.zip --choice Variant=A --game-version 1.20 --json",
    })]
internal sealed class ContentFomodPlanCommand(IContentArchiveOperations service)
    : ProductCommand<IContentArchiveOperations, ContentFomodPlanInput>(
        service, "content.archive.fomod");

internal sealed record ContentFomodPlanInput(
    [property: Argument("archive", help: "Zip or tar archive with fomod/ModuleConfig.xml.")]
    string Archive,
    [property: Option("--game-version", help: "Game version for gameDependency conditions.")]
    string? GameVersion = null,
    [property: Option("--choice", help: "Comma-separated group=plugin headless choices.")]
    string? Choice = null);

[Payload(typeof(ContentDeploymentResult))]
[Command("re.platform/content.archive.fomod-apply", Summary = "Apply a reviewed FOMOD selection",
    Execution = CommandExecution.LongRunning,
    Description =
        "Re-reads the FOMOD config, verifies the approved plan hash, extracts only the selected "
        + "sources and applies them through the deployment engine. Refuses without --yes.",
    Examples = new[]
    {
        "rl content archive fomod-apply mod.zip --root /games/example --choice Variant=A --plan-hash <hash> --yes",
    })]
internal sealed class ContentFomodApplyCommand(IContentArchiveOperations service)
    : ProductCommand<IContentArchiveOperations, ContentFomodApplyInput>(
        service, "content.archive.fomod-apply");

internal sealed record ContentFomodApplyInput(
    [property: Argument("archive", help: "Zip or tar archive with fomod/ModuleConfig.xml.")]
    string Archive,
    [property: Option("--root", help: "Absolute deployment root.")]
    string Root,
    [property: Option("--instance", help: "Instance id used by the ownership record.")]
    string Instance = "fomod",
    [property: Option("--game-version", help: "Game version for gameDependency conditions.")]
    string? GameVersion = null,
    [property: Option("--choice", help: "Comma-separated group=plugin headless choices.")]
    string? Choice = null,
    [property: Option("--plan-hash", help: "Apply only this reviewed plan hash.")]
    string? PlanHash = null,
    [property: Flag("--yes", help: "Confirm extracting and writing the selected files.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed class ContentArchiveOperations(ProductPaths paths) : IContentArchiveOperations
{
    private const string GameId = "platform:archive";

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
                ("content.archive.plan", ContentArchivePlanInput value) =>
                    await PlanAsync(value, ct).ConfigureAwait(false),
                ("content.archive.apply", ContentArchiveApplyInput value) =>
                    await ApplyAsync(value, ct).ConfigureAwait(false),
                ("content.archive.fomod", ContentFomodPlanInput value) =>
                    await FomodAsync(value, ct).ConfigureAwait(false),
                ("content.archive.fomod-apply", ContentFomodApplyInput value) =>
                    await FomodApplyAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Archive operation '{operation}' is not available in this build."),
            };
        }
        catch (ContentCapabilityException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> PlanAsync(
        ContentArchivePlanInput input,
        CancellationToken ct)
    {
        var installer = Installer(input.Root, input.Instance);
        var plan = await installer.PlanAsync(
                input.Instance,
                input.Archive,
                Mappings(input.Map),
                Choices(input.Choice),
                ct)
            .ConfigureAwait(false);
        return PlanResult(plan);
    }

    private async Task<ProductCommandResult> FomodAsync(
        ContentFomodPlanInput input,
        CancellationToken ct)
    {
        var plan = await ContentFomodPlanner.PlanAsync(
                input.Archive,
                input.GameVersion,
                Choices(input.Choice),
                ct)
            .ConfigureAwait(false);
        return FomodResult(plan);
    }

    private async Task<ProductCommandResult> FomodApplyAsync(
        ContentFomodApplyInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.ConsentRequired,
                "Installing a FOMOD writes files. Re-run with --yes.");
        }

        var plan = await ContentFomodPlanner.PlanAsync(
                input.Archive,
                input.GameVersion,
                Choices(input.Choice),
                ct)
            .ConfigureAwait(false);
        var engine = Engine(input.Root, input.Instance);
        var installer = new ContentFomodInstaller(
            GameId,
            engine,
            Path.Combine(paths.Cache, "fomod-install", SafeInstance(input.Instance)));
        var result = await installer.ApplyAsync(
                input.Instance,
                plan,
                confirmed: true,
                expectedPlanHash: input.PlanHash,
                progress: null,
                ct)
            .ConfigureAwait(false);
        return DeploymentResult(MergeWarnings(result.Deployment!, result.Warnings));
    }

    private async Task<ProductCommandResult> ApplyAsync(
        ContentArchiveApplyInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.ConsentRequired,
                "Installing an archive writes files. Re-run with --yes.");
        }
        var installer = Installer(input.Root, input.Instance);
        var result = await installer.ApplyAsync(
                new ContentArchiveInstallRequest(
                    GameId,
                    input.Instance,
                    input.Archive,
                    Mappings(input.Map),
                    Choices(input.Choice),
                    Confirmed: true,
                    ExpectedPlanHash: input.PlanHash),
                progress: null,
                ct)
            .ConfigureAwait(false);
        var deployment = MergeWarnings(
            result.Deployment
                ?? throw new ContentCapabilityException(
                    ContentInstallErrorCodes.SourceMissing, "The installer returned no deployment."),
            result.Warnings);
        var fields = new List<ResultField>
        {
            new("Installed", result.Installed.ToString()),
            new("Operation", deployment.OperationId),
            new("Revision", deployment.Revision ?? "none"),
            new("Linked or written", deployment.Linked.ToString()),
            new("Backed up", deployment.BackedUp.ToString()),
        };
        fields.AddRange((deployment.Warnings ?? []).Select(warning =>
            new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Archive install",
                ["Effect", "Count"],
                [
                    [
                        ProductPresentation.Cell("Installed", Emphasis.Accent),
                        ProductPresentation.Cell(result.Installed.ToString()),
                    ],
                    [
                        ProductPresentation.Cell("Backed up", Emphasis.Accent),
                        ProductPresentation.Cell(deployment.BackedUp.ToString()),
                    ],
                ]),
            deployment);
    }

    private ContentArchiveInstaller Installer(string root, string instance) =>
        new(
            GameId,
            Engine(root, instance),
            Path.Combine(paths.Cache, "archive-install", SafeInstance(instance)));

    private ContentDeploymentEngine Engine(string root, string instance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return new ContentDeploymentEngine(
            Path.Combine(paths.Data, "archive-install", SafeInstance(instance)),
            new ContentDeploymentLayout(
                [new ContentRoot("root", Path.GetFullPath(root))],
                [],
                CaseInsensitive: null,
                ContentDeploymentMethods.Copy));
    }

    private static string SafeInstance(string instance)
    {
        if (!PathSafety.TryFileStem(instance, 64, out var reason))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The instance id '{instance}' is not a safe state directory name: {reason}");
        }
        return instance;
    }

    private static IReadOnlyList<ContentArchiveMapping> Mappings(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [new ContentArchiveMapping(string.Empty, string.Empty, "root")];
        var mappings = new List<ContentArchiveMapping>();
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries
            | StringSplitOptions.TrimEntries))
        {
            var split = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (split.Length != 2)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.PathEscape,
                    $"The mapping '{part}' must look like archivePrefix=targetPrefix.");
            }
            mappings.Add(new ContentArchiveMapping(split[0], split[1], "root"));
        }
        return mappings;
    }

    private static ContentInstallChoices Choices(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new ContentInstallChoices();
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries
            | StringSplitOptions.TrimEntries))
        {
            var split = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (split.Length != 2 || split[0].Length == 0)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.ChoiceRequired,
                    $"The choice '{part}' must look like key=value.");
            }
            choices[split[0]] = split[1];
        }
        return new ContentInstallChoices(choices);
    }

    private static ContentDeploymentResult MergeWarnings(
        ContentDeploymentResult deployment,
        IReadOnlyList<string>? warnings)
    {
        if (warnings is null || warnings.Count == 0)
            return deployment;
        var existing = deployment.Warnings ?? [];
        var extra = warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning) && !existing.Contains(warning))
            .ToArray();
        return extra.Length == 0
            ? deployment
            : deployment with { Warnings = [.. existing, .. extra] };
    }

    private static ProductCommandResult DeploymentResult(ContentDeploymentResult deployment)
    {
        var fields = new List<ResultField>
        {
            new("Operation", deployment.OperationId),
            new("Revision", deployment.Revision ?? "none"),
            new("Linked or written", deployment.Linked.ToString()),
            new("Backed up", deployment.BackedUp.ToString()),
        };
        fields.AddRange((deployment.Warnings ?? []).Select(warning =>
            new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("FOMOD install", fields),
            deployment);
    }

    private static ProductCommandResult FomodResult(ContentFomodPlan plan)
    {
        var fields = new List<ResultField>
        {
            new("Module", plan.ModuleName),
            new("Plan hash", plan.PlanHash),
            new("Can apply", plan.CanApply ? "yes" : "no"),
            new("Selected plugins", plan.SelectedPlugins.Count.ToString()),
            new("Files", plan.Files.Count.ToString()),
            new("Flags", plan.Flags.Count.ToString()),
            new("Conflicts", plan.Conflicts.Count.ToString()),
        };
        fields.AddRange(plan.SelectedPlugins.Select(plugin =>
            new ResultField("Plugin", $"{plugin.Group}/{plugin.Name}")));
        fields.AddRange(plan.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "FOMOD plan",
                ["Source", "Destination"],
                plan.Files.Select(file => new[]
                {
                    ProductPresentation.Cell(file.Source, Emphasis.Muted),
                    ProductPresentation.Cell(file.Destination, Emphasis.Accent),
                })),
            plan);
    }

    private static ProductCommandResult PlanResult(ContentArchiveInstallPlan plan)
    {
        var fields = new List<ResultField>
        {
            new("Archive", plan.ArchivePath),
            new("Archive SHA-256", plan.ArchiveSha256),
            new("Plan hash", plan.PlanHash),
            new("Can apply", plan.CanApply ? "yes" : "no"),
            new("Files", plan.Files.Count.ToString()),
            new("Conflicts", plan.Conflicts.Count.ToString()),
        };
        fields.AddRange(plan.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Archive install plan",
                ["Archive entry", "Target", "Bytes"],
                plan.Files.Select(file => new[]
                {
                    ProductPresentation.Cell(file.ArchivePath, Emphasis.Muted),
                    ProductPresentation.Cell(
                        $"{file.Target.RootId}/{file.Target.RelativePath}", Emphasis.Accent),
                    ProductPresentation.Cell(file.Size.ToString()),
                })),
            plan);
    }
}
