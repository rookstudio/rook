using System.Globalization;
using Re.Abi;
using Re.Application.ContentUpdates;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Every recorded generation the pack list returns.</summary>
public sealed record LauncherContentPackGenerationList(
    IReadOnlyList<ContentPackGeneration> Generations);

/// <summary>The platform content-pack lifecycle surface. It discovers
/// <see cref="IContentPackLifecycle"/> on the same game contributions as every other capability,
/// never invents generations and refuses every mutation until the caller confirms with
/// <c>--confirm</c>.</summary>
[Payload(typeof(LauncherContentPackGenerationList))]
[Command("re.platform/content.pack.list", Summary = "List recorded content pack generations",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists the pack generations the game recorded for an instance or for every instance. "
        + "This never writes or downloads anything.",
    Examples = new[]
    {
        "rl content pack list --game eco:example",
        "rl content pack list --game eco:example --instance main",
    })]
internal sealed class ContentPackListCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackListInput>(service, "content.pack.list");

internal sealed record ContentPackListInput(
    [property: Option("--game", help: "Game whose pack lifecycle to read; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Only list generations for this instance.")]
    string? Instance = null);

[Payload(typeof(ContentPackCheck))]
[Command("re.platform/content.pack.check", Summary = "Check whether a content pack can move",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Asks the game's pack lifecycle whether one pack can move to another available "
        + "generation. It writes nothing.",
    Examples = new[] { "rl content pack check --game eco:example --instance main --pack pack-a" })]
internal sealed class ContentPackCheckCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackCheckInput>(service, "content.pack.check");

internal sealed record ContentPackCheckInput(
    [property: Option("--game", help: "Game whose pack lifecycle to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the pack.")]
    string? Instance = null,
    [property: Option("--pack", help: "Pack id to check.", required: true)]
    string Pack = "");

[Payload(typeof(ContentPackResult))]
[Command("re.platform/content.pack.pin", Summary = "Pin or unpin a content pack",
    Description =
        "Pins or unpins one pack so automatic moves leave it alone. Refuses without --confirm; "
        + "use --unpin to release a pin.",
    Examples = new[]
    {
        "rl content pack pin --game eco:example --pack pack-a --confirm",
        "rl content pack pin --game eco:example --pack pack-a --unpin --confirm",
    })]
internal sealed class ContentPackPinCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackPinInput>(service, "content.pack.pin");

internal sealed record ContentPackPinInput(
    [property: Option("--game", help: "Game whose pack lifecycle to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the pack.")]
    string? Instance = null,
    [property: Option("--pack", help: "Pack id to pin or unpin.", required: true)]
    string Pack = "",
    [property: Flag("--unpin", help: "Release the pin instead of setting it.")]
    bool Unpin = false,
    [property: Flag("--confirm", help: "Confirm changing the pack pin.",
        Effect = ParamEffect.Write)]
    bool Confirm = false);

[Payload(typeof(ContentPackResult))]
[Command("re.platform/content.pack.apply", Summary = "Apply a content pack generation",
    Execution = CommandExecution.LongRunning,
    Description =
        "Asks the game's pack lifecycle to apply a recorded generation or the newest allowed "
        + "one. Refuses without --confirm. --no-network withholds the download grant; --allow-network "
        + "is the default and still lets the game enforce its own policy.",
    Examples = new[]
    {
        "rl content pack apply --game eco:example --instance main --pack pack-a --confirm",
        "rl content pack apply --game eco:example --instance main --pack pack-a --generation g2 "
            + "--confirm --no-network",
    })]
internal sealed class ContentPackApplyCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackApplyInput>(service, "content.pack.apply");

internal sealed record ContentPackApplyInput(
    [property: Option("--game", help: "Game whose pack lifecycle to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that receives the pack.")]
    string? Instance = null,
    [property: Option("--pack", help: "Pack id to apply.", required: true)]
    string Pack = "",
    [property: Option("--generation", help: "Exact recorded generation; omitted picks the newest.")]
    string? Generation = null,
    [property: Flag("--allow-network", help: "Allow network access for the apply (the default).",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = true,
    [property: Flag("--no-network", help: "Withhold the network grant for this apply.")]
    bool NoNetwork = false,
    [property: Flag("--confirm", help: "Confirm writing the pack content.",
        Effect = ParamEffect.Write)]
    bool Confirm = false);

[Payload(typeof(ContentPackResult))]
[Command("re.platform/content.pack.rollback", Summary = "Roll a content pack back",
    Execution = CommandExecution.LongRunning,
    Description =
        "Asks the game's pack lifecycle to roll one pack back to its previous or an explicit "
        + "generation. Refuses without --confirm.",
    Examples = new[]
    {
        "rl content pack rollback --game eco:example --instance main --pack pack-a --confirm",
        "rl content pack rollback --game eco:example --instance main --pack pack-a "
            + "--generation g1 --confirm",
    })]
internal sealed class ContentPackRollbackCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackRollbackInput>(service, "content.pack.rollback");

internal sealed record ContentPackRollbackInput(
    [property: Option("--game", help: "Game whose pack lifecycle to use; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance that owns the pack.")]
    string? Instance = null,
    [property: Option("--pack", help: "Pack id to roll back.", required: true)]
    string Pack = "",
    [property: Option("--generation", help: "Explicit generation; omitted uses the previous one.")]
    string? Generation = null,
    [property: Flag("--confirm", help: "Confirm writing the rolled-back pack content.",
        Effect = ParamEffect.Write)]
    bool Confirm = false);

internal sealed class ContentPackProductPlugin(ContentPackWorkflow workflow) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.pack");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new ContentPackProductOperations(workflow);
        builder.Export<IContentPackOperations>(_ => operations);
        builder.AddCommand<ContentPackListCommand, ContentPackListInput, ProductCommandResult>();
        builder.AddCommand<ContentPackCheckCommand, ContentPackCheckInput, ProductCommandResult>();
        builder.AddCommand<ContentPackPinCommand, ContentPackPinInput, ProductCommandResult>();
        builder.AddCommand<ContentPackApplyCommand, ContentPackApplyInput, ProductCommandResult>();
        builder.AddCommand<ContentPackRollbackCommand, ContentPackRollbackInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The content-pack use cases a thin CLI command can call.</summary>
internal interface IContentPackOperations : IProductOperations;

internal sealed class ContentPackProductOperations(ContentPackWorkflow workflow)
    : IContentPackOperations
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
                ("content.pack.list", ContentPackListInput value) =>
                    await ListAsync(value, ct).ConfigureAwait(false),
                ("content.pack.check", ContentPackCheckInput value) =>
                    await CheckAsync(value, ct).ConfigureAwait(false),
                ("content.pack.pin", ContentPackPinInput value) =>
                    await PinAsync(value, ct).ConfigureAwait(false),
                ("content.pack.apply", ContentPackApplyInput value) =>
                    await ApplyAsync(value, ct).ConfigureAwait(false),
                ("content.pack.rollback", ContentPackRollbackInput value) =>
                    await RollbackAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Pack operation '{operation}' is not available in this build."),
            };
        }
        catch (ContentPackException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        ContentPackListInput input,
        CancellationToken ct)
    {
        var generations = await workflow.ListGenerationsAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Generations", generations.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var generation in generations)
        {
            var flags = new List<string>();
            if (generation.Active) flags.Add("active");
            if (generation.Previous) flags.Add("previous");
            if (generation.Pinned) flags.Add("pinned");
            fields.Add(new ResultField(
                $"{generation.PackId}/{generation.Generation}",
                generation.Version
                + (generation.Source is null ? string.Empty : $" ({generation.Source})")
                + (flags.Count == 0 ? string.Empty : " — " + string.Join(", ", flags))));
        }

        return new ProductCommandResult(
            true, fields, new LauncherContentPackGenerationList(generations));
    }

    private async Task<ProductCommandResult> CheckAsync(
        ContentPackCheckInput input,
        CancellationToken ct)
    {
        var check = await workflow.CheckAsync(input.Game, input.Instance, input.Pack, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Game", check.GameId),
            new("Instance", check.InstanceId ?? "—"),
            new("Pack", check.PackId),
            new("Current", check.CurrentVersion ?? "—"),
            new("Available", check.AvailableVersion ?? "—"),
            new("CanUpdate", check.Available ? "yes" : "no"),
            new("Pinned", check.Pinned ? "yes" : "no"),
            new("Summary", check.Summary),
        };
        fields.AddRange(check.Changes.Select(change => new ResultField("Change", change)));
        return new ProductCommandResult(true, fields, check);
    }

    private async Task<ProductCommandResult> PinAsync(
        ContentPackPinInput input,
        CancellationToken ct)
    {
        var result = await workflow.PinAsync(
                new ContentPackPinRequest(
                    input.Game ?? string.Empty,
                    input.Instance,
                    input.Pack,
                    Pinned: !input.Unpin,
                    Confirmed: input.Confirm),
                ct)
            .ConfigureAwait(false);
        return Result(result);
    }

    private async Task<ProductCommandResult> ApplyAsync(
        ContentPackApplyInput input,
        CancellationToken ct)
    {
        var allowNetwork = !input.NoNetwork && input.AllowNetwork;
        var result = await workflow.ApplyAsync(
                new ContentPackApplyRequest(
                    input.Game ?? string.Empty,
                    input.Instance,
                    input.Pack,
                    Confirmed: input.Confirm,
                    AllowNetwork: allowNetwork,
                    Generation: input.Generation),
                null,
                ct)
            .ConfigureAwait(false);
        return Result(result);
    }

    private async Task<ProductCommandResult> RollbackAsync(
        ContentPackRollbackInput input,
        CancellationToken ct)
    {
        var result = await workflow.RollbackAsync(
                new ContentPackRollbackRequest(
                    input.Game ?? string.Empty,
                    input.Instance,
                    input.Pack,
                    Confirmed: input.Confirm,
                    input.Generation),
                null,
                ct)
            .ConfigureAwait(false);
        return Result(result);
    }

    private static ProductCommandResult Result(ContentPackResult result)
    {
        var fields = new List<ResultField>
        {
            new("Game", result.GameId),
            new("Instance", result.InstanceId ?? "—"),
            new("Pack", result.PackId),
            new("Succeeded", result.Succeeded ? "yes" : "no"),
            new("From", result.FromVersion ?? "—"),
            new("To", result.ToVersion ?? "—"),
            new("Summary", result.Summary),
        };
        fields.AddRange(result.Changes.Select(change => new ResultField("Change", change)));
        var response = new ProductCommandResult(result.Succeeded, fields, result);
        return result.Succeeded
            ? response
            : response with
            {
                Error = new ProductError(ContentPackErrorCodes.ApplyFailed, result.Summary),
            };
    }
}
