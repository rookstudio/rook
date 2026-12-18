using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Lists and activates the platform's canonical game targets. Sharing, content and
/// launch all address the same ids; this surface never parses a game's own files.</summary>
internal sealed class GameTargetProductPlugin(
    IGameTargetRegistry targets,
    IGameTargetCheckpoints checkpoints) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.targets");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new GameTargetSource(targets, checkpoints));
        builder.AddCommand<GameTargetListCommand, GameTargetListInput, ProductCommandResult>();
        builder.AddCommand<GameTargetUseCommand, GameTargetUseInput, ProductCommandResult>();
        builder.AddCommand<GameTargetCreateCommand, GameTargetCreateInput, ProductCommandResult>();
        builder.AddCommand<GameTargetDeleteCommand, GameTargetDeleteInput, ProductCommandResult>();
        builder.AddCommand<GameTargetCheckpointCommand, GameTargetCheckpointInput, ProductCommandResult>();
        builder.AddCommand<GameTargetCheckpointListCommand, GameTargetCheckpointListInput, ProductCommandResult>();
        builder.AddCommand<GameTargetRestoreCommand, GameTargetRestoreInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The registry one target command resolves from its plugin container.</summary>
internal sealed record GameTargetSource(
    IGameTargetRegistry Targets,
    IGameTargetCheckpoints Checkpoints);

/// <summary>Input for listing targets.</summary>
internal sealed record GameTargetListInput(
    [property: Argument("game", required: false, help: "Optional game id, for example eco:example.")]
    string? Game = null);

/// <summary>Input for activating one target.</summary>
internal sealed record GameTargetUseInput(
    [property: Argument("game", help: "Game id, for example eco:example.")]
    string Game,
    [property: Argument("target", help: "Target id from 'rl targets list'.")]
    string Target,
    [property: Flag("--yes", help: "Confirm switching the active game target.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Every canonical target, including profiles and global targets with no instance row.</summary>
[Payload(typeof(LauncherGameTargetList))]
[Command("re.platform/targets.list", Summary = "List local game targets and profiles", Execution = CommandExecution.ReadOnly,
    Description =
        "Reads the game-owned target catalog: instances, named profiles and single global states. "
        + "The same ids are used by sharing, content and launch.",
    Examples = new[] { "rl targets list", "rl targets list --game eco:example", "rl --json targets list" })]
internal sealed class GameTargetListCommand(GameTargetSource source)
    : ICommand<GameTargetListInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetListInput input, IExecutionContext context, CancellationToken ct)
    {
        var targets = await source.Targets.ListAsync(input.Game, ct).ConfigureAwait(false);
        var fields = new List<ResultField>();
        foreach (var target in targets)
        {
            fields.Add(new ResultField(
                $"{target.GameName} / {target.Name}",
                $"{GameTargetTokens.Kind(target.Kind)} · {GameTargetTokens.Isolation(target.Isolation)}"
                + (target.Active ? " · active" : string.Empty)
                + (target.Installed ? string.Empty : " · not installed")));
        }
        if (targets.Count == 0)
            fields.Add(new ResultField("Targets", "none"));
        fields.Add(new ResultField("Next", "rl targets use <game> <target> --yes"));
        var view = targets.Count == 0 ? PresentationView.Detail("Game targets", [
            PresentedField.Of("", "No profiles or installations match this selection."),
            PresentedField.Of("Next", "rl status"),
        ]) : new PresentationView(targets.GroupBy(target => (target.GameId, target.GameName))
            .Select(group => (PresentationSection)new TableSection(
                ["Target", "ID", "Kind", "Isolation", "Content", "State"],
                group.Select(target => (IReadOnlyList<PresentedValue>)[
                    new(target.Name), new(target.Id, Emphasis.Accent),
                    new(GameTargetTokens.Kind(target.Kind)),
                    new(GameTargetTokens.Isolation(target.Isolation), Emphasis.Muted),
                    new(target.ContentCount.ToString(CultureInfo.InvariantCulture)),
                    new(target.Active ? "active" : target.Installed ? "ready" : "not installed",
                        target.Active ? Emphasis.Positive : target.Installed ? Emphasis.Neutral : Emphasis.Warning),
                ]).ToArray()) { Title = $"{group.Key.GameName} ({group.Key.GameId})" }).ToArray());
        return new RichProductResult(true, fields, view,
            new LauncherGameTargetList(targets.Select(GameTargetTokens.View).ToArray()));
    }
}

/// <summary>Switches one game's active target through the rule the game declares.</summary>
[Payload(typeof(LauncherGameTargetView))]
[Command("re.platform/targets.use", Summary = "Switch a game's active target or profile", Execution = CommandExecution.Standard,
    Description =
        "Asks the game contribution to activate one published target. A global target that has no "
        + "selection rule refuses; the game's own command remains the only path for that target.",
    Examples = new[]
    {
        "rl targets use eco:example default --yes",
        "rl targets use eco:example profile --yes",
        "rl --json targets use eco:example global --yes",
    })]
internal sealed class GameTargetUseCommand(GameTargetSource source)
    : ICommand<GameTargetUseInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetUseInput input, IExecutionContext context, CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.Confirmation,
                "Switching a target can change the game's active build. Re-run with --yes.");
        }
        try
        {
            var existing = await source.Targets.FindAsync(input.Game, input.Target, ct)
                .ConfigureAwait(false);
            if (existing?.HasCapability(GameTargetCapabilities.Backup) == true)
            {
                await source.Checkpoints.CreateAsync(
                    input.Game, existing.Id, "before target switch", ct).ConfigureAwait(false);
            }
            var target = await source.Targets.SelectAsync(input.Game, input.Target, ct)
                .ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Game", target.GameName),
                new("Target", target.Name),
                new("Id", target.Id),
                new("Kind", GameTargetTokens.Kind(target.Kind)),
                new("Isolation", GameTargetTokens.Isolation(target.Isolation)),
                new("Active", target.Active ? "yes" : "no"),
            };
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel($"Active target: {target.Name}", fields),
                GameTargetTokens.View(target));
        }
        catch (GameTargetException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.CheckpointFailed, exception.Message);
        }
    }
}

/// <summary>Input for creating a target through the game's lifecycle contribution.</summary>
internal sealed record GameTargetCreateInput(
    [property: Argument("game", help: "Game id, for example eco:example.")]
    string Game,
    [property: Option("--name", required: true, help: "New target name.")]
    string Name,
    [property: Option("--kind", help: "Target kind: profile (default), instance or global.")]
    string? Kind = null,
    [property: Option("--options", help: "Comma-separated key=value pairs the game understands.")]
    string? Options = null,
    [property: Flag("--yes", help: "Confirm creating a new game target.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Input for deleting a target through the game's lifecycle contribution.</summary>
internal sealed record GameTargetDeleteInput(
    [property: Argument("game", help: "Game id, for example eco:example.")]
    string Game,
    [property: Argument("target", help: "Target id from 'rl targets list'.")]
    string Target,
    [property: Flag("--yes", help: "Confirm deleting the target and its owned state.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Input for capturing one target checkpoint.</summary>
internal sealed record GameTargetCheckpointInput(
    [property: Argument("game", help: "Game id, for example eco:example.")]
    string Game,
    [property: Argument("target", help: "Target id from 'rl targets list'.")]
    string Target,
    [property: Option("--reason", help: "Why the checkpoint is being made.")]
    string? Reason = null,
    [property: Flag("--yes", help: "Confirm writing a local checkpoint.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Input for listing target checkpoints.</summary>
internal sealed record GameTargetCheckpointListInput(
    [property: Argument("game", required: false, help: "Optional game id.")]
    string? Game = null,
    [property: Option("--target", help: "Optional target id.")]
    string? Target = null);

/// <summary>Input for restoring one checkpoint.</summary>
internal sealed record GameTargetRestoreInput(
    [property: Argument("checkpoint", help: "Checkpoint id from 'rl targets checkpoints'.")]
    string Checkpoint,
    [property: Flag("--yes", help: "Confirm restoring game files from the checkpoint.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Payload(typeof(LauncherGameTargetView))]
[Command("re.platform/targets.create", Summary = "Create a game target or profile", Execution = CommandExecution.Standard,
    Description =
        "Routes creation to the game module's target lifecycle. The platform owns confirmation, "
        + "naming and the neutral descriptor; the game owns what --options mean.",
    Examples = new[]
    {
        "rl targets create eco:example --name Coop --yes",
        "rl targets create eco:example --name Coop --kind profile --options version=1.21.1 --yes",
    })]
internal sealed class GameTargetCreateCommand(GameTargetSource source)
    : ICommand<GameTargetCreateInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetCreateInput input, IExecutionContext context, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.Confirmation,
                "Creating a target writes game-owned state. Re-run with --yes.");
        var kindText = string.IsNullOrWhiteSpace(input.Kind) ? "profile" : input.Kind;
        if (!Enum.TryParse<GameTargetKind>(kindText, ignoreCase: true, out var kind))
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.CreateFailed,
                "--kind must be profile, instance or global.");
        try
        {
            var options = ParseOptions(input.Options);
            var target = await source.Targets.CreateAsync(
                input.Game,
                new GameTargetCreateRequest(input.Name.Trim(), kind, options),
                ct).ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Game", target.GameName),
                new("Target", target.Name),
                new("Id", target.Id),
                new("Kind", GameTargetTokens.Kind(target.Kind)),
                new("Active", target.Active ? "yes" : "no"),
            };
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel($"Target created: {target.Name}", fields),
                GameTargetTokens.View(target));
        }
        catch (GameTargetException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
    }

    private static IReadOnlyDictionary<string, string> ParseOptions(string? text)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return options;
        foreach (var pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
                throw new GameTargetException(
                    GameTargetErrorCodes.CreateFailed,
                    $"Option '{pair}' must be key=value.");
            options[pair[..separator].Trim()] = pair[(separator + 1)..].Trim();
        }
        return options;
    }
}

[Payload(typeof(LauncherGameTargetView))]
[Command("re.platform/targets.delete", Summary = "Delete a game target or profile", Execution = CommandExecution.Standard,
    Description =
        "Routes deletion to the game module's target lifecycle after explicit confirmation. The "
        + "platform never removes a game's files itself.",
    Examples = new[] { "rl targets delete eco:example old-profile --yes" })]
internal sealed class GameTargetDeleteCommand(GameTargetSource source)
    : ICommand<GameTargetDeleteInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetDeleteInput input, IExecutionContext context, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.Confirmation,
                "Deleting a target removes game-owned state. Re-run with --yes.");
        try
        {
            var target = await source.Targets.FindAsync(input.Game, input.Target, ct)
                .ConfigureAwait(false)
                ?? throw new GameTargetException(
                    GameTargetErrorCodes.NoTarget,
                    $"'{input.Game}' has no target '{input.Target}'.");
            if (target.HasCapability(GameTargetCapabilities.Backup))
            {
                await source.Checkpoints.CreateAsync(
                    input.Game, target.Id, "before target delete", ct).ConfigureAwait(false);
            }
            await source.Targets.DeleteAsync(input.Game, input.Target, ct).ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Game", target.GameName),
                new("Target", target.Name),
                new("Id", target.Id),
                new("Deleted", "yes"),
            };
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel($"Target deleted: {target.Name}", fields),
                GameTargetTokens.View(target));
        }
        catch (GameTargetException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.CheckpointFailed, exception.Message);
        }
    }
}

[Payload(typeof(LauncherGameTargetCheckpointView))]
[Command("re.platform/targets.checkpoint", Summary = "Checkpoint one game target", Execution = CommandExecution.Standard,
    Description =
        "Copies the game's declared backup sets, verifies every byte and records a local restore "
        + "point before a mutation. The game supplies the sets; the platform owns the checkpoint.",
    Examples = new[] { "rl targets checkpoint eco:example default --reason before-share --yes" })]
internal sealed class GameTargetCheckpointCommand(GameTargetSource source)
    : ICommand<GameTargetCheckpointInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetCheckpointInput input, IExecutionContext context, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.Confirmation,
                "A checkpoint writes durable launcher data. Re-run with --yes.");
        try
        {
            var checkpoint = await source.Checkpoints.CreateAsync(
                input.Game, input.Target, input.Reason ?? "manual", ct).ConfigureAwait(false);
            return new RichProductResult(
                true,
                CheckpointFields(checkpoint),
                ProductPresentation.Panel($"Checkpoint: {checkpoint.TargetName}", CheckpointFields(checkpoint)),
                GameTargetTokens.CheckpointView(checkpoint));
        }
        catch (GameTargetException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.CheckpointFailed, exception.Message);
        }
    }

    internal static List<ResultField> CheckpointFields(GameTargetCheckpoint checkpoint) =>
    [
        new("Game", checkpoint.GameName),
        new("Target", checkpoint.TargetName),
        new("Checkpoint", checkpoint.Id),
        new("Reason", checkpoint.Reason),
        new("Files", checkpoint.Files.ToString(CultureInfo.InvariantCulture)),
        new("Bytes", checkpoint.Bytes.ToString(CultureInfo.InvariantCulture)),
        new("Warnings", checkpoint.Warnings.Count.ToString(CultureInfo.InvariantCulture)),
    ];
}

[Payload(typeof(LauncherGameTargetCheckpointList))]
[Command("re.platform/targets.checkpoints", Summary = "List game target checkpoints", Execution = CommandExecution.ReadOnly,
    Description = "Lists the local checkpoints the platform owns, newest first.",
    Examples = new[] { "rl targets checkpoints", "rl targets checkpoints --game eco:example" })]
internal sealed class GameTargetCheckpointListCommand(GameTargetSource source)
    : ICommand<GameTargetCheckpointListInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetCheckpointListInput input, IExecutionContext context, CancellationToken ct)
    {
        var checkpoints = await source.Checkpoints.ListAsync(
            input.Game, input.Target, ct).ConfigureAwait(false);
        var fields = checkpoints.Select(checkpoint => new ResultField(
            checkpoint.Id,
            $"{checkpoint.GameName} / {checkpoint.TargetName} · {checkpoint.Files} files · "
            + $"{checkpoint.Bytes} bytes · {checkpoint.Reason}")).ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Checkpoints", "none"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Target checkpoints",
                ["Id", "Game", "Target", "Created", "Files", "Bytes", "Reason"],
                checkpoints.Select(checkpoint => new[]
                {
                    ProductPresentation.Cell(checkpoint.Id),
                    ProductPresentation.Cell(checkpoint.GameName),
                    ProductPresentation.Cell(checkpoint.TargetName),
                    ProductPresentation.Cell(checkpoint.CreatedAt.ToString("u", CultureInfo.InvariantCulture)),
                    ProductPresentation.Cell(checkpoint.Files.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Cell(checkpoint.Bytes.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Cell(checkpoint.Reason),
                })),
            new LauncherGameTargetCheckpointList(
                checkpoints.Select(GameTargetTokens.CheckpointView).ToArray()));
    }
}

[Payload(typeof(GameTargetCheckpointRestore))]
[Command("re.platform/targets.restore", Summary = "Restore a game target checkpoint", Execution = CommandExecution.Standard,
    Description =
        "Verifies a checkpoint, restores its files through the confined writer and asks the game "
        + "module to repair its metadata. Restore is local and never fetches remote content.",
    Examples = new[] { "rl targets restore cp-20261210T120000000Z-deadbeef --yes" })]
internal sealed class GameTargetRestoreCommand(GameTargetSource source)
    : ICommand<GameTargetRestoreInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        GameTargetRestoreInput input, IExecutionContext context, CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.Confirmation,
                "Restoring a checkpoint overwrites game files. Re-run with --yes.");
        try
        {
            var restored = await source.Checkpoints.RestoreAsync(input.Checkpoint, ct)
                .ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Checkpoint", restored.CheckpointId),
                new("Files", restored.Files.ToString(CultureInfo.InvariantCulture)),
                new("Bytes", restored.Bytes.ToString(CultureInfo.InvariantCulture)),
                new("Warnings", restored.Warnings.Count.ToString(CultureInfo.InvariantCulture)),
                new("Failures", restored.Failures.Count.ToString(CultureInfo.InvariantCulture)),
            };
            if (restored.Failures.Count > 0)
            {
                return new RichProductResult(
                    false,
                    fields,
                    ProductPresentation.Panel("Checkpoint restored with failures", fields),
                    restored)
                {
                    Error = new ProductError(
                        GameTargetErrorCodes.CheckpointFailed,
                        $"Checkpoint '{restored.CheckpointId}' restored with "
                        + $"{restored.Failures.Count.ToString(CultureInfo.InvariantCulture)} "
                        + "failure(s): " + string.Join("; ", restored.Failures.Take(3))),
                };
            }
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("Checkpoint restored", fields),
                restored);
        }
        catch (GameTargetException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Refusal(
                GameTargetErrorCodes.CheckpointFailed, exception.Message);
        }
    }
}
