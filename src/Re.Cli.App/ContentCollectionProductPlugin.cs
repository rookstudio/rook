using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The schema-3 collection plan surface. It validates and orders a portable document
/// with explicit optional choices; it never resolves a provider, downloads bytes or writes a game
/// instance. A game adapter remains the apply boundary.</summary>
internal sealed class ContentCollectionProductPlugin(IGameStatusRegistry games) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.collections");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new ContentCollectionOperations(games);
        builder.Export<IContentCollectionOperations>(_ => operations);
        builder.AddCommand<ContentCollectionPlanCommand, ContentCollectionPlanInput,
            ProductCommandResult>();
        builder.AddCommand<ContentCollectionApplyCommand, ContentCollectionApplyInput,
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

[Command("re.platform/content.collection.apply", Summary = "Apply a schema-3 collection through a game",
    PayloadType = "ContentApplyResult",
    Execution = CommandExecution.LongRunning,
    Description =
        "Plans the collection, then asks the named game to resolve and apply each phase in order. "
        + "Cumulative selections preserve earlier phases at every barrier. Refuses without --yes; "
        + "--allow-download grants the game's network consent. It never interprets a patch itself.",
    Examples = new[]
    {
        "rl content collection apply collection.json --game eco:test --instance main --yes",
        "rl content collection apply collection.json --game eco:test --instance main --allow-download --yes",
    })]
internal sealed class ContentCollectionApplyCommand(IContentCollectionOperations service)
    : ProductCommand<IContentCollectionOperations, ContentCollectionApplyInput>(
        service, "content.collection.apply");

internal sealed record ContentCollectionApplyInput(
    [property: Argument("file", help: "Path to a schema-3 collection JSON document.")]
    string File,
    [property: Option("--game", help: "Game whose content adapter applies the collection.")]
    string Game,
    [property: Option("--instance", help: "Instance that receives the content.")]
    string Instance,
    [property: Option("--choice", help: "Comma-separated optionalEntryId=value selections.")]
    string? Choice = null,
    [property: Option("--policy", help: "exact, latest or latest-compatible.")]
    string Policy = ContentVersionPolicies.LatestCompatible,
    [property: Flag("--allow-download", help: "Grant the game network consent for the apply.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm the content writes.", Effect = ParamEffect.Write)]
    bool Yes = false);

internal sealed class ContentCollectionOperations(IGameStatusRegistry games)
    : IContentCollectionOperations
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
                "content.collection.apply" when input is ContentCollectionApplyInput value =>
                    await ApplyAsync(value, ct).ConfigureAwait(false),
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

    private async Task<ProductCommandResult> ApplyAsync(
        ContentCollectionApplyInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Applying a collection writes content. Re-run with --yes.");
        }
        if (string.IsNullOrWhiteSpace(input.Game) || string.IsNullOrWhiteSpace(input.Instance))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "Pass --game and --instance; the collection never guesses an instance.");
        }

        var collection = await ContentCollectionPlanner.LoadAsync(input.File, ct)
            .ConfigureAwait(false);
        if (!string.Equals(collection.GameId, input.Game, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentCollectionErrorCodes.InvalidDocument,
                $"The collection targets '{collection.GameId}', not '{input.Game}'.");
        }
        var plan = ContentCollectionPlanner.Plan(collection, Choices(input.Choice));
        if (!plan.CanApply)
        {
            throw new ContentCapabilityException(
                plan.Conflicts[0].Kind, plan.Conflicts[0].Message);
        }

        var statuses = await games.ListAsync(ct).ConfigureAwait(false);
        var status = statuses.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, input.Game, StringComparison.OrdinalIgnoreCase))
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoGame, $"No installed game matches '{input.Game}'.");
        if (status is not IContentGame content || status is not IContentApply apply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                $"'{input.Game}' exposes no resolve/apply content capability.");
        }
        if (!string.Equals(content.GameId, input.Game, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(apply.GameId, input.Game, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoGame,
                $"'{input.Game}' publishes content under a different game id.");
        }

        var byId = collection.Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var cumulative = new List<ContentSelection>();
        var applied = new List<ContentPackage>();
        var warnings = new List<string>();
        string? next = null;
        foreach (var phase in plan.Phases)
        {
            if (phase.EntryIds.Count == 0)
                continue;
            foreach (var id in phase.EntryIds)
            {
                var entry = byId[id];
                cumulative.Add(new ContentSelection(entry.Source, entry.Version));
            }
            var resolution = await content.ResolveAsync(
                    new ContentPlanRequest(input.Instance, cumulative.ToArray(), input.Policy),
                    ct)
                .ConfigureAwait(false)
                ?? throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable,
                    $"{content.GameId} returned no collection phase plan.");
            if (!resolution.CanApply)
            {
                var conflict = (resolution.Conflicts ?? []).FirstOrDefault();
                throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable,
                    conflict is null
                        ? $"The game refused the '{phase.Phase}' phase."
                        : $"{conflict.Kind}: {conflict.Message}");
            }
            var result = await apply.ApplyAsync(
                    new ContentApplyRequest(
                        input.Instance,
                        cumulative.ToArray(),
                        input.Policy,
                        AllowDownload: input.AllowDownload,
                        Confirmed: true),
                    progress: null,
                    ct)
                .ConfigureAwait(false)
                ?? throw new ContentCapabilityException(
                    ContentErrorCodes.NoApply,
                    $"{apply.GameId} returned no collection phase apply result.");
            if (!result.Applied)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable,
                    $"The game did not apply the '{phase.Phase}' phase.");
            }
            applied = (result.Packages ?? []).Where(package => package is not null).ToList();
            warnings.AddRange((result.Warnings ?? [])
                .Where(warning => !string.IsNullOrWhiteSpace(warning)));
            next = result.Next;
        }

        var payload = new ContentApplyResult(true, applied, warnings, next);
        var fields = new[]
        {
            new ResultField("Collection", plan.CollectionId),
            new ResultField("Game", plan.GameId),
            new ResultField("Phases", plan.Phases.Count.ToString()),
            new ResultField("Packages", applied.Count.ToString()),
            new ResultField("Next", next ?? "none"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Collection applied", fields),
            payload);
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
