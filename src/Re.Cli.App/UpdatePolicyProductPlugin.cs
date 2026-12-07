using System.Globalization;
using Re.Abi;
using Re.Application.Updates;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The platform update-policy surface. It discovers <see cref="IGameUpdate"/> from the
/// same game contributions as every other capability, reads the durable policy and never invents
/// an updater for an external store.</summary>
[Command("re.platform/updates.list", Summary = "List game update policies",
    PayloadType = "LauncherGameUpdateList",
    Description =
        "Lists Rook-owned games that expose updates. --check asks each game's own update source; "
        + "without it only the durable policy is read.",
    Examples = new[] { "rl updates list", "rl updates list --game eco:example --check" })]
internal sealed class UpdatesListCommand(IProductOperations service)
    : ProductCommand<IProductOperations, UpdatesListInput>(service, "updates.list");

internal sealed record UpdatesListInput(
    [property: Option("--game", help: "Only list this game.")]
    string? Game = null,
    [property: Option("--instance", help: "Check this instance instead of the game default.")]
    string? Instance = null,
    [property: Flag("--check", help: "Ask each game's update source.")]
    bool Check = false);

[Command("re.platform/updates.policy", Summary = "Show or set a game's update policy",
    PayloadType = "LauncherGameUpdateView",
    Description =
        "Shows one game's mode and window, or sets them. Modes: manual, on-launch, always, "
        + "high-priority. A window is HH:mm-HH:mm in local time; 'none' clears it.",
    Examples = new[] {
        "rl updates policy eco:example",
        "rl updates policy eco:example --mode always --window 02:00-06:00",
        "rl updates policy eco:example --window none",
    })]
internal sealed class UpdatesPolicyCommand(IProductOperations service)
    : ProductCommand<IProductOperations, UpdatesPolicyInput>(
        service, "updates.policy");

internal sealed record UpdatesPolicyInput(
    [property: Argument("game", help: "The game whose policy to read or write.")]
    string Game,
    [property: Option("--mode", help: "manual, on-launch, always or high-priority.")]
    string? Mode = null,
    [property: Option("--window", help: "Allowed local time as HH:mm-HH:mm, or 'none'.")]
    string? Window = null);

[Command("re.platform/updates.apply", Summary = "Apply one game update",
    PayloadType = "LauncherGameUpdateApplyView",
    Description =
        "Checks and applies one Rook-owned game's update through its own adapter. Refuses without "
        + "--yes and never touches an external store.",
    Examples = new[] { "rl updates apply eco:example --instance main --yes" })]
internal sealed class UpdatesApplyCommand(IProductOperations service)
    : ProductCommand<IProductOperations, UpdatesApplyInput>(
        service, "updates.apply");

internal sealed record UpdatesApplyInput(
    [property: Argument("game", help: "The Rook-owned game to update.")]
    string Game,
    [property: Option("--instance", help: "Instance to update; omit for the game default.")]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm the write.", Effect = ParamEffect.Write)]
    bool Confirmed = false);

[Command("re.platform/updates.run", Summary = "Run due automatic updates",
    PayloadType = "LauncherGameUpdateList",
    Description =
        "Applies every game whose policy is always or high-priority and whose window is open. "
        + "Refuses without --yes.",
    Examples = new[] { "rl updates run --yes", "rl updates run --game eco:example --yes" })]
internal sealed class UpdatesRunCommand(IProductOperations service)
    : ProductCommand<IProductOperations, UpdatesRunInput>(service, "updates.run");

internal sealed record UpdatesRunInput(
    [property: Option("--game", help: "Only run this game's due policy.")]
    string? Game = null,
    [property: Flag("--yes", help: "Confirm the writes.", Effect = ParamEffect.Write)]
    bool Confirmed = false);

internal sealed class UpdatePolicyProductPlugin(UpdateWorkflow updates) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.updates");

    public void Configure(IPluginBuilder builder)
    {
        var operations = new UpdatePolicyProductOperations(
            new UpdatePolicyProductPluginService(updates));
        builder.Export<IProductOperations>(_ => operations);
        builder.Export<IUpdateGate>(_ => updates);
        builder.AddCommand<UpdatesListCommand, UpdatesListInput, ProductCommandResult>();
        builder.AddCommand<UpdatesPolicyCommand, UpdatesPolicyInput, ProductCommandResult>();
        builder.AddCommand<UpdatesApplyCommand, UpdatesApplyInput, ProductCommandResult>();
        builder.AddCommand<UpdatesRunCommand, UpdatesRunInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>One command-facing facade. It translates the workflow's typed rows into the stable
/// product payload and keeps policy parsing out of the individual command records.</summary>
internal sealed class UpdatePolicyProductPluginService(UpdateWorkflow updates)
{
    public async Task<IReadOnlyList<GameUpdateStatus>> ListAsync(
        UpdatesListInput input,
        CancellationToken ct) =>
        await updates.ListAsync(input.Game, input.Instance, input.Check, ct).ConfigureAwait(false);

    public async Task<GameUpdatePolicy> PolicyAsync(
        UpdatesPolicyInput input,
        CancellationToken ct)
    {
        var current = await updates.GetPolicyAsync(input.Game, ct).ConfigureAwait(false);
        if (input.Mode is null && input.Window is null)
            return current;

        var mode = input.Mode is null ? current.Mode : input.Mode;
        var (start, end) = input.Window is null
            ? (current.WindowStart, current.WindowEnd)
            : ParseWindow(input.Window);
        return await updates.SetPolicyAsync(
                input.Game, new GameUpdatePolicy(mode, start, end), ct)
            .ConfigureAwait(false);
    }

    public Task<GameUpdateResult> ApplyAsync(UpdatesApplyInput input, CancellationToken ct) =>
        updates.ApplyAsync(input.Game, input.Instance, input.Confirmed, null, ct);

    public Task<IReadOnlyList<GameUpdateResult>> RunAsync(
        UpdatesRunInput input,
        CancellationToken ct) =>
        updates.RunDueAsync(input.Game, input.Confirmed, null, ct);

    private static (string? Start, string? End) ParseWindow(string value)
    {
        if (string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            return (null, null);
        var parts = value.Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new UpdateException(
                UpdateErrorCodes.InvalidPolicy,
                "The window must look like HH:mm-HH:mm, or 'none'.");
        }

        return (parts[0], parts[1]);
    }
}

internal sealed class UpdatePolicyProductOperations(UpdatePolicyProductPluginService service)
    : IProductOperations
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
                ("updates.list", UpdatesListInput value) => await ListAsync(value, ct),
                ("updates.policy", UpdatesPolicyInput value) => await PolicyAsync(value, ct),
                ("updates.apply", UpdatesApplyInput value) => await ApplyAsync(value, ct),
                ("updates.run", UpdatesRunInput value) => await RunAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Update operation '{operation}' is not available in this build."),
            };
        }
        catch (UpdateException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        UpdatesListInput input,
        CancellationToken ct)
    {
        var rows = await service.ListAsync(input, ct).ConfigureAwait(false);
        var payload = new LauncherGameUpdateList(rows.Select(View).ToArray());
        if (rows.Count == 0)
            return new RichProductResult(
                true, [new ResultField("Updates", "none")],
                ProductPresentation.Panel("Game updates", [new ResultField("Updates", "none")]),
                payload);
        var fields = rows.Select(row => new ResultField(
            row.GameId,
            $"{row.Mode}; {row.Summary}"
            + (row.Available ? $" ({row.CurrentVersion ?? "?"} -> {row.AvailableVersion ?? "?"})" : "")
            + (row.Warning is null ? "" : $" — {row.Warning}"))).ToArray();
        var table = ProductPresentation.Table(
            "Game updates",
            ["Game", "Mode", "Current", "Available", "Due", "Summary"],
            rows.Select(row => new[]
            {
                ProductPresentation.Cell(row.GameId, Emphasis.Accent),
                ProductPresentation.Cell(row.Mode, Emphasis.Muted),
                ProductPresentation.Cell(row.CurrentVersion),
                ProductPresentation.Cell(row.AvailableVersion),
                ProductPresentation.Cell(row.Due ? "yes" : "no",
                    row.Due ? Emphasis.Warning : Emphasis.Muted),
                ProductPresentation.Cell(row.Warning ?? row.Summary),
            }));
        return new RichProductResult(true, fields, table, payload);
    }

    private async Task<ProductCommandResult> PolicyAsync(
        UpdatesPolicyInput input,
        CancellationToken ct)
    {
        var policy = await service.PolicyAsync(input, ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Game", input.Game),
            new ResultField("Mode", policy.Mode),
            new ResultField("Window", policy.WindowStart is null
                ? "any time"
                : $"{policy.WindowStart}-{policy.WindowEnd}"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Update policy", fields),
            new LauncherGameUpdateView(
                input.Game, null, policy.Mode, null, null, false, false,
                "policy", null));
    }

    private async Task<ProductCommandResult> ApplyAsync(
        UpdatesApplyInput input,
        CancellationToken ct)
    {
        var result = await service.ApplyAsync(input, ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Game", result.GameId),
            new ResultField("Instance", result.InstanceId ?? "—"),
            new ResultField("Updated", result.Updated ? "yes" : "no"),
            new ResultField("From", result.FromVersion ?? "—"),
            new ResultField("To", result.ToVersion ?? "—"),
            new ResultField("Applied", result.Applied.ToString(CultureInfo.InvariantCulture)),
            new ResultField("Summary", result.Summary),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Game update", fields),
            new LauncherGameUpdateApplyView(
                result.GameId, result.InstanceId, result.Updated, result.FromVersion,
                result.ToVersion, result.Applied, result.Summary));
    }

    private async Task<ProductCommandResult> RunAsync(
        UpdatesRunInput input,
        CancellationToken ct)
    {
        var results = await service.RunAsync(input, ct).ConfigureAwait(false);
        var fields = results.Select(result => new ResultField(
            result.GameId,
            result.Updated
                ? $"updated {result.FromVersion ?? "?"} -> {result.ToVersion ?? "?"}"
                : "no update")).ToArray();
        if (fields.Length == 0)
            fields = [new ResultField("Updates", "none due")];
        var payload = new LauncherGameUpdateList(
            results.Select(result => new LauncherGameUpdateView(
                result.GameId, result.InstanceId, UpdateModes.Always,
                result.FromVersion, result.ToVersion, result.Updated, true,
                result.Summary, null)).ToArray());
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Due updates", fields), payload);
    }

    private static LauncherGameUpdateView View(GameUpdateStatus row) => new(
        row.GameId, row.InstanceId, row.Mode, row.CurrentVersion, row.AvailableVersion,
        row.Available, row.Due, row.Summary, row.Warning);
}
