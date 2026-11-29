using Re.Abi;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what to do next across every installed game. The core owns the aggregation and
/// the words; each game contributes an <see cref="IEcosystemReadiness"/> report through its startup
/// module, so this command never names a game.</summary>
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
    PayloadType = "LauncherGameList",
    Description =
        "Inspect every installed game's first-run setup and name the next command for each, so a "
        + "newcomer can start without knowing which game is installed. Use --json for "
        + "machine-readable results.",
    Examples = new[] { "rl status" })]
public sealed class PlatformStatusCommand(
    IReadOnlyList<IEcosystemReadiness> readiness,
    IReadOnlyList<ILauncherGame> games)
    : ICommand<PlatformStatusInput, ProductCommandResult>
{
    /// <summary>Root-help one-line summary: a newcomer-facing description that names no game.</summary>
    public const string ApplicationSummary =
        "Convenient terminal launcher for installed games";

    /// <summary>Root-help description: the discovery path a first run points at.</summary>
    public const string ApplicationDescription =
        "New here? Run 'rl status' — it names the next command for each installed game. "
        + "Run 'rl overview' for accounts and every game in one snapshot. "
        + "Use --json for machine-readable results.";

    /// <inheritdoc />
    public async Task<ProductCommandResult> HandleAsync(
        PlatformStatusInput input, IExecutionContext context, CancellationToken ct)
    {
        // One broken module must not hide every other game's next step. A failed inspection is a
        // typed "unknown" row for that ecosystem, not a failed platform command. A module may
        // contribute readiness directly, a launcher game, or both; a game-only contribution is
        // inspected here instead of disappearing from `rl status`.
        var readinessIds = readiness
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var inspections = readiness
            .Select(item => InspectReadinessAsync(item, ct))
            .Concat(games
                .Where(game => !readinessIds.Contains(game.Id))
                .Select(game => InspectGameAsync(game, ct)));
        var reports = await Task.WhenAll(inspections).ConfigureAwait(false);
        if (reports.Length == 0)
        {
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Games", "no game modules installed"),
                    new ResultField("Next", "rl module install <package>"),
                    new ResultField(
                        "Advice",
                        "Install a game package, then run 'rl status' again."),
                ],
                    PresentedField.Of("Advice", "Install a game package, then run 'rl status' again.",
                        Emphasis.Muted),
                new LauncherGameList([]));
        }

        var fields = new List<ResultField>(reports.Length * 4);
        var rows = new List<IReadOnlyList<PresentedValue>>(reports.Length);
        var gameViews = new List<LauncherGameView>(reports.Length);
        foreach (var report in reports)
        {
            var next = Next(report);
            gameViews.Add(new LauncherGameView(
                report.EcosystemId,
                report.DisplayName,
                report.Ready,
                report.Summary,
                next,
                report.Steps.Select(step => new LauncherStepView(
                    step.Label, step.Done, step.Command)).ToArray()));
            fields.Add(new ResultField("Ecosystem", report.DisplayName));
            fields.Add(new ResultField("Ready", report.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", report.Summary));
            fields.Add(new ResultField("Next", next));
            rows.Add(
            [
                new PresentedValue(report.DisplayName, Emphasis.Accent),
                new PresentedValue(
                    report.Ready ? "ready" : "not ready",
                    report.Ready ? Emphasis.Positive : Emphasis.Warning),
                new PresentedValue(report.Summary),
                new PresentedValue(
                    next,
                    next == Ready ? Emphasis.Positive : Emphasis.Accent),
            ]);
        }

        return new RichProductResult(
            true,
            fields,
            new PresentationView(
            [
                new TableSection(["Ecosystem", "Ready", "Summary", "Next"], rows)
                {
                    Title = "What to do next",
                },
            ]),
            new LauncherGameList(gameViews));
    }

    /// <summary>The word shown when nothing is left to do.</summary>
    private const string Ready = "ready";

    private static async Task<EcosystemReadinessReport> InspectReadinessAsync(
        IEcosystemReadiness item,
        CancellationToken ct)
    {
        try
        {
            return await item.InspectAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new EcosystemReadinessReport(
                item.Id,
                item.DisplayName,
                Ready: false,
                Summary: $"inspection failed: {exception.Message}",
                Steps: []);
        }
    }

    private static async Task<EcosystemReadinessReport> InspectGameAsync(
        ILauncherGame game,
        CancellationToken ct)
    {
        try
        {
            var state = await game.InspectGameAsync(ct).ConfigureAwait(false);
            return new EcosystemReadinessReport(
                state.Id,
                state.DisplayName,
                state.Ready,
                state.Summary,
                state.Steps.Select(step => new ReadinessStep(step.Label, step.Done, step.Command))
                    .ToArray(),
                state.Next)
            {
                Capabilities = state.Capabilities,
                InstallState = state.InstallState,
                InstallDetail = state.InstallDetail,
                InstallEvidence = state.InstallEvidence,
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new EcosystemReadinessReport(
                game.Id,
                game.DisplayName,
                Ready: false,
                Summary: $"inspection failed: {exception.Message}",
                Steps: []);
        }
    }

    /// <summary>The next thing a person should run: the first undone step that names a command,
    /// otherwise the last step that names one, otherwise <c>ready</c>.</summary>
    internal static string Next(EcosystemReadinessReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!string.IsNullOrWhiteSpace(report.Next))
            return report.Next!;
        foreach (var step in report.Steps)
        {
            if (!step.Done && !string.IsNullOrWhiteSpace(step.Command))
                return step.Command;
        }

        for (var index = report.Steps.Count - 1; index >= 0; index--)
        {
            if (!string.IsNullOrWhiteSpace(report.Steps[index].Command))
                return report.Steps[index].Command!;
        }

        return Ready;
    }
}

/// <summary>Input for <see cref="PlatformStatusCommand"/>: it takes none.</summary>
public sealed record PlatformStatusInput();
