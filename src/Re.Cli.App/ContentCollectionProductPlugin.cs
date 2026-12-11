using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The schema-3 collection plan surface. It validates and orders a portable document
/// with explicit optional choices; it never resolves a provider, downloads bytes or writes a game
/// instance. A game adapter remains the apply boundary.</summary>
internal sealed class ContentCollectionProductPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.collections");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new ContentCollectionOperations();
        builder.Export<IContentCollectionOperations>(_ => operations);
        builder.AddCommand<ContentCollectionPlanCommand, ContentCollectionPlanInput,
            ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal interface IContentCollectionOperations : IProductOperations;

[Command("re.platform/content.collection.plan", Summary = "Validate and order a schema-3 collection",
    PayloadType = "ContentCollectionPlan",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reads a portable collection document, applies explicit optional --choice values and "
        + "returns the ordered phases with dependency, conflict, patch and phase diagnostics. It "
        + "writes no instance and fetches nothing.",
    Examples = new[]
    {
        "rl content collection plan collection.json --json",
        "rl content collection plan collection.json --choice optional.mod=yes --json",
    })]
internal sealed class ContentCollectionPlanCommand(IContentCollectionOperations service)
    : ProductCommand<IContentCollectionOperations, ContentCollectionPlanInput>(
        service, "content.collection.plan");

internal sealed record ContentCollectionPlanInput(
    [property: Argument("file", help: "Path to a schema-3 collection JSON document.")]
    string File,
    [property: Option("--choice", help: "Comma-separated optionalEntryId=value selections.")]
    string? Choice = null);

internal sealed class ContentCollectionOperations : IContentCollectionOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return operation switch
            {
                "content.collection.plan" when input is ContentCollectionPlanInput value =>
                    await PlanAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Collection operation '{operation}' is not available in this build."),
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

    private static async Task<ProductCommandResult> PlanAsync(
        ContentCollectionPlanInput input,
        CancellationToken ct)
    {
        var collection = await ContentCollectionPlanner.LoadAsync(input.File, ct)
            .ConfigureAwait(false);
        var plan = ContentCollectionPlanner.Plan(collection, Choices(input.Choice));
        var fields = new List<ResultField>
        {
            new("Collection", plan.CollectionId),
            new("Game", plan.GameId),
            new("Can apply", plan.CanApply ? "yes" : "no"),
            new("Phases", plan.Phases.Count.ToString()),
            new("Conflicts", plan.Conflicts.Count.ToString()),
        };
        fields.AddRange(plan.Phases.Select(phase =>
            new ResultField(phase.Phase, string.Join(", ", phase.EntryIds))));
        fields.AddRange(plan.Conflicts.Select(conflict =>
            new ResultField("Conflict", $"{conflict.Kind}: {conflict.Message}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Collection phases",
                ["Phase", "Entries"],
                plan.Phases.Select(phase => new[]
                {
                    ProductPresentation.Cell(phase.Phase, Emphasis.Accent),
                    ProductPresentation.Cell(
                        phase.EntryIds.Count == 0 ? "none" : string.Join(", ", phase.EntryIds),
                        Emphasis.Muted),
                })),
            plan);
    }

    private static ContentCollectionChoices Choices(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return new ContentCollectionChoices();
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries
            | StringSplitOptions.TrimEntries))
        {
            var split = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (split.Length != 2 || split[0].Length == 0)
            {
                throw new ContentCapabilityException(
                    ContentCollectionErrorCodes.InvalidDocument,
                    $"The choice '{part}' must look like entryId=value.");
            }
            choices[split[0]] = split[1];
        }
        return new ContentCollectionChoices(choices);
    }
}
