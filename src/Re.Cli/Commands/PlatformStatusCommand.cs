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
        var reports = Deduplicate(await Task.WhenAll(inspections).ConfigureAwait(false));
        if (reports.Length == 0)
        {
            return new RichProductResult(
                true,
                [
                    new ResultField("Games", "no game modules installed"),
                    new ResultField("Next", "rl module install <package>"),
                    new ResultField(
                        "Advice",
                        "Install a game package, then run 'rl status' again."),
                ],
                PresentationView.Detail("Game library", [
                    PresentedField.Of("Games", "no game modules installed"),
                    PresentedField.Of("Next", "rl module install <package>", Emphasis.Accent),
                    PresentedField.Of("Advice", "Install a game package, then run 'rl status' again.",
                        Emphasis.Muted),
                ]),
                new LauncherGameList([]));
        }

        var fields = new List<ResultField>(reports.Length * 4);
        var ready = new List<PresentedCard>();
        var needsSetup = new List<PresentedCard>();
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
                    step.Label, step.Done, step.Command)).ToArray())
            {
                Image = report.Image,
            });
            fields.Add(new ResultField("Ecosystem", report.DisplayName));
            fields.Add(new ResultField("Ready", report.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", report.Summary));
            fields.Add(new ResultField("Next", next));
            var facts = new List<PresentedField>
            {
                PresentedField.Of("Setup", report.Ready ? "ready" : "not ready",
                    report.Ready ? Emphasis.Positive : Emphasis.Warning),
                PresentedField.Of("Summary", report.Summary),
            };
            if (report.Steps.Count > 0)
                facts.Add(PresentedField.Of("Steps", $"{report.Steps.Count(step => step.Done)} of {report.Steps.Count} complete"));
            if (next != Ready)
                facts.Add(PresentedField.Of("Next", next, Emphasis.Accent));
            (report.Ready ? ready : needsSetup).Add(
                new PresentedCard(report.DisplayName, report.Image, facts));
        }

        // Only the human view puts unfinished setups first; the wire payload keeps module order.
        var sections = new List<PresentationSection>();
        if (needsSetup.Count > 0)
            sections.Add(new CardsSection(needsSetup) { Title = $"Needs attention ({needsSetup.Count})" });
        if (ready.Count > 0)
            sections.Add(new CardsSection(ready) { Title = $"Ready ({ready.Count})" });
        return new RichProductResult(
            true,
            fields,
            new PresentationView(sections),
            new LauncherGameList(gameViews));
    }

    /// <summary>A Steam card and a dedicated game module can describe the same installed game.
    /// Keep one card, preferring the game module; the external Steam surface remains reachable by
    /// its own command. The match is the display name, because the launcher has no cross-module
    /// app-id mapping and names are the user-visible identity here.</summary>
    private static EcosystemReadinessReport[] Deduplicate(
        EcosystemReadinessReport[] reports)
    {
        var result = new List<EcosystemReadinessReport>(reports.Length);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var report in reports)
        {
            if (!byName.TryGetValue(report.DisplayName, out var index))
            {
                byName[report.DisplayName] = result.Count;
                result.Add(report);
                continue;
            }

            var existing = result[index];
            if (IsExternal(existing) && !IsExternal(report))
                result[index] = report;
        }

        return result.ToArray();
    }

    private static bool IsExternal(EcosystemReadinessReport report) =>
        !string.IsNullOrWhiteSpace(report.Capabilities.ExternalStore);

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
                Image = state.Image,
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
