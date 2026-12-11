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
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal interface IContentArchiveOperations : IProductOperations;

[Command("re.platform/content.archive.plan", Summary = "Plan a mapped archive install",
    PayloadType = "ContentArchiveInstallPlan",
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

[Command("re.platform/content.archive.apply", Summary = "Apply a mapped archive install",
    PayloadType = "ContentDeploymentResult",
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
        var deployment = result.Deployment
            ?? throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing, "The installer returned no deployment.");
        var fields = new List<ResultField>
        {
            new("Installed", result.Installed.ToString()),
            new("Operation", deployment.OperationId),
            new("Revision", deployment.Revision ?? "none"),
            new("Linked or written", deployment.Linked.ToString()),
            new("Backed up", deployment.BackedUp.ToString()),
        };
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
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

    private ContentArchiveInstaller Installer(string root, string instance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root);
        var engine = new ContentDeploymentEngine(
            Path.Combine(paths.Data, "archive-install", instance),
            new ContentDeploymentLayout(
                [new ContentRoot("root", full)],
                [],
                CaseInsensitive: null,
                ContentDeploymentMethods.Copy));
        return new ContentArchiveInstaller(
            GameId,
            engine,
            Path.Combine(paths.Cache, "archive-install", instance));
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
