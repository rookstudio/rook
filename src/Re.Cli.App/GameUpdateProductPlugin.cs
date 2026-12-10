using System.Globalization;
using Re.Abi;
using Re.Application.GameUpdates;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform game-install surface. It discovers <see cref="IGameUpdate"/> and
/// <see cref="IGameVerify"/> on the game contributions the host already registered, so a game needs
/// no second registration. Checks are read-only; apply and repair require explicit consent and the
/// network grant the adapter asks for.</summary>
[Command("re.platform/game.update.list", Summary = "List games whose install can be updated",
    PayloadType = "LauncherGameUpdateList",
    Description =
        "Lists the installed games that expose a game-install update. --check asks each game's own "
        + "update source; without it the list is the capability, not an answer about versions.",
    Examples = new[]
    {
        "rl game update list",
        "rl game update list --check",
        "rl game update list --check --game eco:example",
    })]
internal sealed class GameUpdateListCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameUpdateListInput>(service, "game.update.list");

internal sealed record GameUpdateListInput(
    [property: Option("--game", help: "Only list this game.")]
    string? Game = null,
    [property: Option("--instance", help: "Check this instance instead of the game default.")]
    string? Instance = null,
    [property: Flag("--check", help: "Ask each game's update source.")]
    bool Check = false);

[Command("re.platform/game.update.check", Summary = "Check one game install for an update",
    PayloadType = "GameUpdateCheck",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Compares the installed client with the game's own update source. It writes nothing and "
        + "never downloads. A game whose server accepts one version reports Mandatory.",
    Examples = new[] { "rl game update check --game eco:example", "rl game update check --game eco:example --instance main" })]
internal sealed class GameUpdateCheckCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameUpdateCheckInput>(service, "game.update.check");

internal sealed record GameUpdateCheckInput(
    [property: Option("--game", help: "Game to check; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to check instead of the game default.")]
    string? Instance = null);

[Command("re.platform/game.versions.list", Summary = "List versions one game can install",
    PayloadType = "LauncherGameVersionList",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists the versions the game's own source offers, newest first when it has an order. A game "
        + "that can only install its current build returns an empty list; it never invents rows.",
    Examples = new[] { "rl game versions list --game eco:example", "rl game versions list --game eco:example --instance main" })]
internal sealed class GameVersionsListCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameVerifyInput>(service, "game.versions.list");

[Command("re.platform/game.update.apply", Summary = "Update one game install",
    PayloadType = "GameUpdateResult",
    Execution = CommandExecution.LongRunning,
    Description =
        "Applies the update the game's own check described. The game must expose IGameUpdate; the "
        + "command refuses without --yes, passes --allow-download to the game's network gate and "
        + "never touches an install an external store owns.",
    Examples = new[]
    {
        "rl game update apply --game eco:example --yes --allow-download",
        "rl game update apply --game eco:example --instance main --yes --allow-download",
    })]
internal sealed class GameUpdateApplyCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameUpdateApplyInput>(service, "game.update.apply");

internal sealed record GameUpdateApplyInput(
    [property: Option("--game", help: "Game to update; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to update instead of the game default.")]
    string? Instance = null,
    [property: Option("--install-version", help: "Install this exact version instead of the current one.")]
    string? Version = null,
    [property: Flag("--allow-download", help: "Allow the network access the game needs.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm writing the game install.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Command("re.platform/game.verify", Summary = "Verify one game install",
    PayloadType = "GameVerifyResult",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Checks the files the game itself declares and reports the missing, corrupt or extra ones. "
        + "It never writes, launches or reaches the network.",
    Examples = new[] { "rl game verify --game eco:example", "rl game verify --game eco:example --instance main" })]
internal sealed class GameVerifyCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameVerifyInput>(service, "game.verify");

internal sealed record GameVerifyInput(
    [property: Option("--game", help: "Game to verify; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to verify instead of the game default.")]
    string? Instance = null);

[Command("re.platform/game.repair", Summary = "Repair one game install",
    PayloadType = "GameVerifyResult",
    Execution = CommandExecution.LongRunning,
    Description =
        "Restores what the game's own verification found missing or corrupt, without moving the "
        + "install to another version. The game must expose IGameVerify; the command refuses "
        + "without --yes.",
    Examples = new[] { "rl game repair --game eco:example --yes --allow-download" })]
internal sealed class GameRepairCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameRepairInput>(service, "game.repair");

internal sealed record GameRepairInput(
    [property: Option("--game", help: "Game to repair; required when ambiguous.")]
    string? Game = null,
    [property: Option("--instance", help: "Instance to repair instead of the game default.")]
    string? Instance = null,
    [property: Flag("--allow-download", help: "Allow fetching the missing bytes.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--yes", help: "Confirm writing the game install.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

[Command("re.platform/game.update.policy", Summary = "Show or set the install-update policy",
    PayloadType = "LauncherGameUpdatePolicyView",
    Description =
        "The strict flag decides what a failed mandatory check means. By default a game that "
        + "requires its current client still launches on an unreachable update source, with a "
        + "warning; with strict on, the launch is blocked and the fixing command is named.",
    Examples = new[] { "rl game update policy", "rl game update policy --strict on", "rl game update policy --strict off" })]
internal sealed class GameUpdatePolicyCommand(IGameUpdateOperations service)
    : ProductCommand<IGameUpdateOperations, GameUpdatePolicyInput>(service, "game.update.policy");

internal sealed record GameUpdatePolicyInput(
    [property: Option("--strict", help: "on or off; omit to read the policy.")]
    string? Strict = null);

/// <summary>The command-facing service for the game-install surface.</summary>
internal interface IGameUpdateOperations : IProductOperations;

internal sealed class GameUpdateProductPlugin(GameUpdateWorkflow updates) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.game-updates");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new GameUpdateOperations(updates);
        builder.Export<IGameUpdateOperations>(_ => operations);
        builder.Export<IGameUpdateGate>(_ => updates);
        builder.AddCommand<GameUpdateListCommand, GameUpdateListInput, ProductCommandResult>();
        builder.AddCommand<GameUpdateCheckCommand, GameUpdateCheckInput, ProductCommandResult>();
        builder.AddCommand<GameVersionsListCommand, GameVerifyInput, ProductCommandResult>();
        builder.AddCommand<GameUpdatePolicyCommand, GameUpdatePolicyInput, ProductCommandResult>();
        builder.AddCommand<GameUpdateApplyCommand, GameUpdateApplyInput, ProductCommandResult>();
        builder.AddCommand<GameVerifyCommand, GameVerifyInput, ProductCommandResult>();
        builder.AddCommand<GameRepairCommand, GameRepairInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class GameUpdateOperations(GameUpdateWorkflow updates) : IGameUpdateOperations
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
                ("game.update.list", GameUpdateListInput value) => await ListAsync(value, ct),
                ("game.update.check", GameUpdateCheckInput value) => await CheckAsync(value, ct),
                ("game.update.apply", GameUpdateApplyInput value) => await ApplyAsync(value, ct),
                ("game.versions.list", GameVerifyInput value) => await VersionsAsync(value, ct),
                ("game.update.policy", GameUpdatePolicyInput value) => await PolicyAsync(value, ct),
                ("game.verify", GameVerifyInput value) => await VerifyAsync(value, ct),
                ("game.repair", GameRepairInput value) => await RepairAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Game update operation '{operation}' is not available in this build."),
            };
        }
        catch (GameUpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        GameUpdateListInput input,
        CancellationToken ct)
    {
        var checks = await updates.ListAsync(input.Check, input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField> { new("Games", checks.Count.ToString()) };
        fields.AddRange(checks.Select(check => new ResultField(
            check.GameId,
            check.Summary
            + (check.Available ? " — update available" : string.Empty)
            + (check.Mandatory ? " — mandatory" : string.Empty))));
        var view = ProductPresentation.Table(
            "Game installs",
            ["Game", "Installed", "Available", "Mandatory", "Summary"],
            checks.Select(check => new[]
            {
                ProductPresentation.Cell(check.GameId, Emphasis.Accent),
                ProductPresentation.Cell(check.InstalledVersion),
                ProductPresentation.Cell(check.AvailableVersion),
                ProductPresentation.Cell(check.Mandatory ? "yes" : "no",
                    check.Mandatory ? Emphasis.Accent : Emphasis.Muted),
                ProductPresentation.Cell(check.Summary, Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view, new LauncherGameUpdateList(checks));
    }

    private async Task<ProductCommandResult> CheckAsync(
        GameUpdateCheckInput input,
        CancellationToken ct)
    {
        var check = await updates.CheckAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        return CheckResult(check);
    }

    private static ProductCommandResult CheckResult(GameUpdateCheck check)
    {
        var fields = new List<ResultField>
        {
            new("Game", check.GameId),
            new("Installed", check.InstalledVersion ?? "unknown"),
            new("Available", check.AvailableVersion ?? "unknown"),
            new("Update", check.Available ? "available" : "none"),
            new("Mandatory", check.Mandatory ? "yes" : "no"),
            new("Summary", check.Summary),
        };
        if (check.Source is { Length: > 0 } source)
            fields.Add(new ResultField("Source", source));
        if (check.DownloadBytes is { } bytes)
            fields.Add(new ResultField(
                "Download",
                bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes"));
        if (check.Detail is { Length: > 0 } detail)
            fields.Add(new ResultField("Detail", detail));
        fields.AddRange(check.Changes.Select(change => new ResultField("Change", change)));
        var rows = new (string Field, string Value)[]
        {
            ("Installed", check.InstalledVersion ?? "unknown"),
            ("Available", check.AvailableVersion ?? "unknown"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                $"Install update for {check.GameId}",
                ["Field", "Value"],
                rows.Select(row => new[]
                {
                    ProductPresentation.Cell(row.Field, Emphasis.Muted),
                    ProductPresentation.Cell(row.Value),
                })),
            check);
    }

    private async Task<ProductCommandResult> ApplyAsync(
        GameUpdateApplyInput input,
        CancellationToken ct)
    {
        var result = await updates.ApplyAsync(
                new GameUpdateRequest(
                    input.Game ?? string.Empty,
                    input.Instance,
                    input.Yes,
                    input.AllowDownload)
                {
                    Version = string.IsNullOrWhiteSpace(input.Version) ? null : input.Version.Trim(),
                },
                progress: null,
                ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Game", result.GameId),
            new("Updated", result.Updated ? "yes" : "no"),
            new("From", result.FromVersion ?? "unknown"),
            new("To", result.ToVersion ?? "unknown"),
            new("Summary", result.Summary),
        };
        fields.AddRange(result.Steps.Select(step => new ResultField("Step", step)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                $"Install update for {result.GameId}",
                ["Step", "Outcome"],
                result.Steps.Count == 0
                    ? [new[] { ProductPresentation.Cell(result.Summary) }]
                    : result.Steps.Select(step => new[] { ProductPresentation.Cell(step) })),
            result);
    }

    private async Task<ProductCommandResult> VersionsAsync(
        GameVerifyInput input,
        CancellationToken ct)
    {
        var versions = await updates.ListVersionsAsync(input.Game, input.Instance, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField> { new("Versions", versions.Count.ToString()) };
        fields.AddRange(versions.Select(version => new ResultField(
            version.Version,
            string.Join(" · ", new[]
            {
                version.Label,
                version.Channel,
                version.Installed ? "installed" : null,
                version.Source,
            }.Where(part => !string.IsNullOrEmpty(part))))));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Selectable versions",
                ["Version", "Label", "Channel", "Installed", "Source"],
                versions.Select(version => new[]
                {
                    ProductPresentation.Cell(version.Version, Emphasis.Accent),
                    ProductPresentation.Cell(version.Label),
                    ProductPresentation.Cell(version.Channel, Emphasis.Muted),
                    ProductPresentation.Cell(version.Installed ? "yes" : null),
                    ProductPresentation.Cell(version.Source, Emphasis.Muted),
                })),
            new LauncherGameVersionList(versions));
    }

    private async Task<ProductCommandResult> PolicyAsync(
        GameUpdatePolicyInput input,
        CancellationToken ct)
    {
        if (input.Strict is { Length: > 0 } requested)
        {
            var strict = requested.Trim().ToLowerInvariant() switch
            {
                "on" or "true" or "1" => true,
                "off" or "false" or "0" => false,
                _ => throw new GameUpdateException(
                    GameUpdateErrorCodes.InvalidPolicy,
                    "--strict takes on or off."),
            };
            await updates.SetStrictAsync(strict, ct).ConfigureAwait(false);
        }

        var current = await updates.StrictAsync(ct).ConfigureAwait(false);
        var summary = current
            ? "Strict: a mandatory install check that fails blocks the launch."
            : "Lenient: a failed check warns and the launch continues.";
        var fields = new List<ResultField>
        {
            new("Strict", current ? "on" : "off"),
            new("Summary", summary),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Install update policy", fields),
            new LauncherGameUpdatePolicyView(current, summary));
    }

    private async Task<ProductCommandResult> VerifyAsync(
        GameVerifyInput input,
        CancellationToken ct)
    {
        var result = await updates.VerifyAsync(input.Game, input.Instance, ct).ConfigureAwait(false);
        return VerifyResult(result);
    }

    private async Task<ProductCommandResult> RepairAsync(
        GameRepairInput input,
        CancellationToken ct)
    {
        var result = await updates.RepairAsync(
                new GameRepairRequest(input.Game ?? string.Empty, input.Instance, input.Yes, input.AllowDownload),
                progress: null,
                ct)
            .ConfigureAwait(false);
        return VerifyResult(result);
    }

    private static ProductCommandResult VerifyResult(GameVerifyResult result)
    {
        var fields = new List<ResultField>
        {
            new("Game", result.GameId),
            new("Complete", result.Complete ? "yes" : "no"),
            new("Checked", result.Checked.ToString(CultureInfo.InvariantCulture)),
            new("Checked kind", result.ChecksKind),
            new("Missing", result.Missing.ToString(CultureInfo.InvariantCulture)),
            new("Repaired", result.Repaired.ToString(CultureInfo.InvariantCulture)),
            new("Summary", result.Summary),
        };
        fields.AddRange(result.Findings.Select(finding => new ResultField(
            finding.Kind,
            finding.Message + (finding.Path is null ? string.Empty : " — " + finding.Path))));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        var rows = result.Findings.Count == 0
            ?
            [
                new[]
                {
                    ProductPresentation.Cell(
                        result.Complete ? "clean" : "incomplete", Emphasis.Accent),
                    ProductPresentation.Cell(result.Summary),
                    ProductPresentation.Cell(null),
                    ProductPresentation.Cell(null),
                },
            ]
            : result.Findings.Select(finding => new[]
            {
                ProductPresentation.Cell(finding.Kind, Emphasis.Accent),
                ProductPresentation.Cell(finding.Message),
                ProductPresentation.Cell(finding.Path, Emphasis.Muted),
                ProductPresentation.Cell(finding.Repaired ? "yes" : null),
            }).ToArray();
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                $"Install integrity for {result.GameId}",
                ["Kind", "Message", "Path", "Repaired"],
                rows),
            result);
    }
}
