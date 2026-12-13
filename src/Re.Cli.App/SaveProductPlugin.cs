using Re.Abi;
using Re.Application.Saving;
using Re.Contracts.Commands;
using Re.Kernel;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform-wide save surface. It discovers <see cref="ISaveGame"/> capabilities on
/// the game contributions the host already registered, so a game needs no second registration and
/// the platform never names one. Capture, restore, confirmation, retention and confinement are the
/// engine's; this plugin only resolves the game/instance and projects the result.</summary>
[Payload(typeof(LauncherSaveSetList))]
[Command("re.platform/saves.list", Summary = "List save sets and snapshots",
    Description =
        "Lists every installed game's save sets, or one game/instance with the filters. A save set "
        + "is read from local durable state; this command never captures or writes a file.",
    Examples = new[] { "rl saves list", "rl saves list --game eco:example --instance main" })]
internal sealed class SaveListCommand(ISaveOperations service)
    : ProductCommand<ISaveOperations, SaveListInput>(service, "saves.list");

internal sealed record SaveListInput(
    [property: Option("--game", help: "Only list save sets from this game.")]
    string? Game = null,
    [property: Option("--instance", help: "Only list this instance's save set.")]
    string? Instance = null);

[Payload(typeof(SaveSnapshot))]
[Command("re.platform/saves.create", Summary = "Snapshot an instance's save data",
    Description =
        "Captures the game's declared save roots into the content-addressed store and records a "
        + "restore point. The game declares the roots; the platform never guesses a save path.",
    Examples = new[] { "rl saves create --game eco:example --instance main --label pre-update" })]
internal sealed class SaveCreateCommand(ISaveOperations service)
    : ProductCommand<ISaveOperations, SaveCreateInput>(service, "saves.create");

internal sealed record SaveCreateInput(
    [property: Option("--game", help: "Game whose save set to capture; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose save data to capture.")]
    string? Instance = null,
    [property: Option("--label", help: "A short label to remember the snapshot by.")]
    string? Label = null);

[Payload(typeof(SaveRestore))]
[Command("re.platform/saves.restore", Summary = "Restore an instance from a save snapshot",
    Description =
        "Restores one snapshot into the roots the game declares now. A confirmed restore takes an "
        + "automatic safety snapshot first; it refuses without --yes and refuses a manifest whose "
        + "blobs or targets are no longer valid.",
    Examples = new[] { "rl saves restore 20261207-120000-abcd --game eco:example --instance main --yes" })]
internal sealed class SaveRestoreCommand(ISaveOperations service)
    : ProductCommand<ISaveOperations, SaveRestoreInput>(service, "saves.restore");

internal sealed record SaveRestoreInput(
    [property: Argument("snapshot", help: "The snapshot id as a listing shows it.")]
    string Snapshot,
    [property: Option("--game", help: "Game whose save set to restore; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose save data to restore.")]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm the restore; it overwrites current save data.",
        Effect = ParamEffect.Write)]
    bool Confirmed = false);

[Payload(typeof(SaveSnapshot))]
[Command("re.platform/saves.delete", Summary = "Delete a save snapshot manifest",
    Description =
        "Forgets one restore point. The captured bytes stay in the content store until a "
        + "collection reclaims those no manifest names. Refuses without --yes.",
    Examples = new[] { "rl saves delete 20261207-120000-abcd --game eco:example --instance main --yes" })]
internal sealed class SaveDeleteCommand(ISaveOperations service)
    : ProductCommand<ISaveOperations, SaveDeleteInput>(service, "saves.delete");

internal sealed record SaveDeleteInput(
    [property: Argument("snapshot", help: "The snapshot id as a listing shows it.")]
    string Snapshot,
    [property: Option("--game", help: "Game whose save set owns the snapshot.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance whose save set owns the snapshot.")]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm the deletion; it forgets a restore point.",
        Effect = ParamEffect.Delete)]
    bool Confirmed = false);

internal sealed class SaveProductPlugin(
    IGameStatusRegistry games,
    IStore store,
    KernelWorkspace workspace) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.saves");

    public void Configure(IPluginBuilder builder)
    {
        // The manifest is a platform component, not a game one: every game's snapshots share the
        // same versioned section and are distinguished by game and instance id.
        builder.Component<SaveSnapshot>();
        builder.Export<ISaveOperations>(_ =>
            new SaveOperationsAdapter(games, new SaveSnapshotWorkflow(() => store, workspace)));
        builder.AddCommand<SaveListCommand, SaveListInput, ProductCommandResult>();
        builder.AddCommand<SaveCreateCommand, SaveCreateInput, ProductCommandResult>();
        builder.AddCommand<SaveRestoreCommand, SaveRestoreInput, ProductCommandResult>();
        builder.AddCommand<SaveDeleteCommand, SaveDeleteInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class SaveOperationsAdapter(
    IGameStatusRegistry games,
    SaveSnapshotWorkflow workflow) : ISaveOperations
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
                ("saves.list", SaveListInput value) => await ListAsync(value, ct),
                ("saves.create", SaveCreateInput value) => await CreateAsync(value, ct),
                ("saves.restore", SaveRestoreInput value) => await RestoreAsync(value, ct),
                ("saves.delete", SaveDeleteInput value) => await DeleteAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Save operation '{operation}' is not available in this build."),
            };
        }
        catch (SaveException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(SaveListInput input, CancellationToken ct)
    {
        var candidates = await CandidatesAsync(input.Game, ct).ConfigureAwait(false);
        var rows = new List<LauncherSaveSetView>();
        var fields = new List<ResultField>();
        foreach (var game in candidates)
        {
            foreach (var set in await game.ListAsync(ct).ConfigureAwait(false) ?? [])
            {
                if (set is null)
                    continue;
                if (input.Instance is { Length: > 0 }
                    && !string.Equals(
                        set.InstanceId, input.Instance, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var snapshots = await workflow.ListAsync(game, set.InstanceId, ct)
                    .ConfigureAwait(false);
                rows.Add(new LauncherSaveSetView(
                    set.GameId,
                    set.InstanceId,
                    set.DisplayName,
                    set.GameVersion,
                    set.Roots.Count,
                    snapshots.Count,
                    snapshots.FirstOrDefault()?.CreatedUtc));
                fields.Add(new ResultField(
                    "Save set",
                    $"{set.DisplayName} ({set.GameId}/{set.InstanceId}) — "
                    + $"{snapshots.Count} snapshot(s)"));
            }
        }

        if (rows.Count == 0)
            return new RichProductResult(true, [new("Save sets", "none")],
                PresentationView.Detail("Save sets", [
                    PresentedField.Of("", "No save sets match this selection."),
                    PresentedField.Of("Next", "rl saves list --help"),
                ]), new LauncherSaveSetList([]));

        var view = ProductPresentation.Table(
            $"Save sets ({rows.Count})",
            ["Game", "Instance", "ID", "Roots", "Snapshots", "Latest"],
            rows.Select(row => new[]
            {
                ProductPresentation.Cell(row.GameId, Emphasis.Muted),
                ProductPresentation.Cell(row.DisplayName),
                ProductPresentation.Cell(row.InstanceId, Emphasis.Accent),
                ProductPresentation.Cell(row.Roots.ToString()),
                ProductPresentation.Cell(row.Snapshots.ToString()),
                ProductPresentation.Cell(row.LastSnapshotAt, Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view, new LauncherSaveSetList(rows));
    }

    private async Task<ProductCommandResult> CreateAsync(
        SaveCreateInput input,
        CancellationToken ct)
    {
        var (game, set) = await ResolveAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        var capture = await workflow.CaptureAsync(game, set.InstanceId, input.Label, ct: ct)
            .ConfigureAwait(false);
        var snapshot = capture.Snapshot;
        var fields = new[]
        {
            new ResultField("Snapshot", snapshot.SnapshotId),
            new ResultField("Game", snapshot.GameId),
            new ResultField("Instance", snapshot.InstanceId),
            new ResultField("Files", snapshot.Entries.Count.ToString()),
            new ResultField("Label", snapshot.Label ?? "—"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Save snapshot created", fields), snapshot);
    }

    private async Task<ProductCommandResult> RestoreAsync(
        SaveRestoreInput input,
        CancellationToken ct)
    {
        var (game, set) = await ResolveAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        var restore = await workflow.RestoreAsync(
            game, set.InstanceId, input.Snapshot, input.Confirmed, ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Restored", restore.SnapshotId),
            new ResultField("Game", restore.GameId),
            new ResultField("Instance", restore.InstanceId),
            new ResultField("Files", restore.Files.ToString()),
            new ResultField("Safety snapshot", restore.SafetySnapshot),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Save snapshot restored", fields), restore);
    }

    private async Task<ProductCommandResult> DeleteAsync(
        SaveDeleteInput input,
        CancellationToken ct)
    {
        var (game, set) = await ResolveAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        var snapshot = await workflow.DeleteAsync(
            game, set.InstanceId, input.Snapshot, input.Confirmed, ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Deleted", snapshot.SnapshotId),
            new ResultField("Game", snapshot.GameId),
            new ResultField("Instance", snapshot.InstanceId),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Save snapshot deleted", fields), snapshot);
    }

    private async Task<IReadOnlyList<ISaveGame>> CandidatesAsync(
        string? gameId,
        CancellationToken ct)
    {
        var candidates = (await games.ListAsync(ct).ConfigureAwait(false))
            .OfType<ISaveGame>()
            .Where(game => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(game => game.GameId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new SaveException(
                SaveErrorCodes.NoSaveSet,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes save data."
                    : $"No installed game exposes save data for '{gameId}'.");
        }

        return candidates;
    }

    private async Task<(ISaveGame Game, SaveSet Set)> ResolveAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new SaveException(
                SaveErrorCodes.InvalidSaveSet,
                "Pass --instance so the save set is never guessed.");
        }

        var matches = new List<(ISaveGame Game, SaveSet Set)>();
        foreach (var game in await CandidatesAsync(gameId, ct).ConfigureAwait(false))
        {
            var set = await game.GetAsync(instanceId, ct).ConfigureAwait(false);
            if (set is not null)
                matches.Add((game, set));
        }

        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new SaveException(
                SaveErrorCodes.NoSaveSet,
                $"No installed game has save data for instance '{instanceId}'."),
            _ => throw new SaveException(
                SaveErrorCodes.InvalidSaveSet,
                $"Several games expose instance '{instanceId}'; pass --game to choose one."),
        };
    }
}
