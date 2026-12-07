using System.Globalization;
using Re.Abi;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what to do next across every installed game. The core owns the aggregation and
/// the words; each game contributes one <see cref="IGameStatus"/> through its startup module, so
/// this command never names a game.</summary>
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
    PayloadType = "LauncherGameList",
    Description =
        "Inspect every installed game's first-run setup and name the next command for each, so a "
        + "newcomer can start without knowing which game is installed. Use --json for "
        + "machine-readable results.",
    Examples = new[] { "rl status" })]
public sealed class PlatformStatusCommand(PlatformStatusSource source)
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
        // One broken module must not hide every other game's next step: the shared projection
        // isolates a failed inspection as a typed "unknown" row and reads each game exactly once.
        var views = await GameStatusProjection.InspectAsync(
            source.Games, source.Stats, ct).ConfigureAwait(false);
        if (views.Length == 0)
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

        var fields = new List<ResultField>(views.Length * 4);
        var ready = new List<PresentedCard>();
        var needsSetup = new List<PresentedCard>();
        foreach (var view in views)
        {
            var next = view.Next ?? GameStatusProjection.Ready;
            fields.Add(new ResultField("Ecosystem", view.DisplayName));
            fields.Add(new ResultField("Ready", view.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", view.Summary));
            fields.Add(new ResultField("Next", next));
            var facts = new List<PresentedField>
            {
                PresentedField.Of("Setup", view.Ready ? "ready" : "not ready",
                    view.Ready ? Emphasis.Positive : Emphasis.Warning),
                PresentedField.Of("Summary", view.Summary),
            };
            if (view.Steps.Count > 0)
                facts.Add(PresentedField.Of("Steps", $"{view.Steps.Count(step => step.Done)} of {view.Steps.Count} complete"));
            if (view.Stats is { } stats)
            {
                fields.Add(new ResultField("Playtime", GameStatusProjection.Playtime(stats.TotalSeconds)));
                if (stats.LastPlayedAt is { } last)
                    fields.Add(new ResultField("Last played", GameStatusProjection.When(last)));
                facts.Add(PresentedField.Of(
                    "Playtime", GameStatusProjection.Playtime(stats.TotalSeconds), Emphasis.Muted));
            }
            if (next != GameStatusProjection.Ready)
                facts.Add(PresentedField.Of("Next", next, Emphasis.Accent));
            (view.Ready ? ready : needsSetup).Add(
                new PresentedCard(view.DisplayName, view.Image, facts));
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
            new LauncherGameList(views));
    }

    /// <summary>The next thing a person should run: the first undone step that names a command,
    /// otherwise the last step that names one, otherwise <c>ready</c>.</summary>
    internal static string Next(GameStatus status) => GameStatusProjection.Next(status);
}

/// <summary>Input for <see cref="PlatformStatusCommand"/>: it takes none.</summary>
public sealed record PlatformStatusInput();

/// <summary>The live game registry and play-time sources one platform status read aggregates.</summary>
public sealed record PlatformStatusSource(
    IGameStatusRegistry Games,
    IPlayStats? Stats = null);

/// <summary>The single inspection and wire projection shared by <c>rl status</c> and
/// <c>rl overview</c>, so one game is read once and both surfaces agree on the next command.</summary>
internal static class GameStatusProjection
{
    /// <summary>The word shown when nothing is left to do.</summary>
    internal const string Ready = "ready";

    /// <summary>Reads the registry's snapshot, then inspects every game exactly once. The registry
    /// re-queries its providers on this call, so a card that appeared or vanished in an external
    /// library is visible without rebuilding the plugin graph.</summary>
    internal static async Task<LauncherGameView[]> InspectAsync(
        IGameStatusRegistry registry,
        IPlayStats? stats,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var games = await registry.ListAsync(ct).ConfigureAwait(false);
        return await InspectAsync(games, stats, ct).ConfigureAwait(false);
    }

    /// <summary>Inspects every game once, isolates a failed inspection to its own row, and keeps
    /// one card when an external store and a dedicated module describe the same display name.</summary>
    internal static async Task<LauncherGameView[]> InspectAsync(
        IReadOnlyList<IGameStatus> games,
        IPlayStats? stats,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(games);
        var views = await Task.WhenAll(games.Select(game => InspectAsync(game, stats, ct)))
            .ConfigureAwait(false);
        return Deduplicate(views);
    }

    /// <summary>Reads one game and projects it, turning a failure into a typed unavailable row
    /// instead of a failed platform read.</summary>
    internal static async Task<LauncherGameView> InspectAsync(
        IGameStatus game,
        IPlayStats? stats,
        CancellationToken ct)
    {
        try
        {
            var view = Project(await game.InspectAsync(ct).ConfigureAwait(false));
            return view with { Stats = await StatsAsync(stats, view.Id, ct).ConfigureAwait(false) };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Failed(game.Id, game.DisplayName, exception.Message);
        }
    }

    /// <summary>The play-time block for one game, isolated from its own status read: a broken
    /// stats store must not turn a working game into an unavailable row.</summary>
    internal static async Task<LauncherPlayGameStatsView?> StatsAsync(
        IPlayStats? stats,
        string gameId,
        CancellationToken ct)
    {
        if (stats is null)
            return null;
        try
        {
            var game = await stats.GetGameAsync(gameId, ct).ConfigureAwait(false);
            if (game is null)
                return null;
            var currentSeconds = game.CurrentSession is { } current
                ? Math.Max(0, (long)(DateTimeOffset.UtcNow - current.StartedAt).TotalSeconds)
                : 0;
            return new LauncherPlayGameStatsView(
                game.GameId,
                game.TotalSeconds,
                game.SessionCount,
                game.FirstPlayedAt,
                game.LastPlayedAt,
                game.LastSessionSeconds,
                game.LongestSessionSeconds,
                game.Instances,
                game.CurrentSession is not null,
                currentSeconds);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A compact human duration. The typed payload keeps raw seconds.</summary>
    internal static string Playtime(long seconds)
    {
        if (seconds <= 0)
            return "never";
        var hours = seconds / 3600;
        var minutes = seconds % 3600 / 60;
        return hours > 0 ? $"{hours}h {minutes}m" : $"{minutes}m";
    }

    /// <summary>A stable local timestamp for cards and fields.</summary>
    internal static string When(DateTimeOffset value) =>
        value.ToLocalTime().ToString("u", CultureInfo.InvariantCulture);

    /// <summary>Projects the one status a game returns into the wire row a GUI reads.</summary>
    internal static LauncherGameView Project(GameStatus status) => new(
        status.Id,
        status.DisplayName,
        status.Ready,
        status.Summary,
        Next(status),
        status.Steps.Select(step => new LauncherStepView(step.Label, step.Done, step.Command))
            .ToArray(),
        status.Instances,
        status.SelectedInstanceId,
        status.SelectedAccountId)
    {
        Capabilities = status.Capabilities,
        InstallState = status.InstallState,
        InstallDetail = status.InstallDetail,
        InstallEvidence = status.InstallEvidence,
        Image = status.Image,
        SelectedSubject = status.SelectedSubject,
        Facts = status.Facts,
    };

    /// <summary>A failed inspection is a typed unavailable row, not a failed platform read.</summary>
    internal static LauncherGameView Failed(string id, string displayName, string error) =>
        new(id, displayName, Ready: false, Summary: $"inspection failed: {error}", Next: null,
            Steps: [], Instances: [], SelectedInstanceId: null, SelectedAccountId: null);

    /// <summary>The next thing a person should run: the first undone step that names a command,
    /// otherwise the last step that names one, otherwise <c>ready</c>.</summary>
    internal static string Next(GameStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!string.IsNullOrWhiteSpace(status.Next))
            return status.Next!;
        foreach (var step in status.Steps)
        {
            if (!step.Done && !string.IsNullOrWhiteSpace(step.Command))
                return step.Command!;
        }

        for (var index = status.Steps.Count - 1; index >= 0; index--)
        {
            if (!string.IsNullOrWhiteSpace(status.Steps[index].Command))
                return status.Steps[index].Command!;
        }

        return Ready;
    }

    /// <summary>A Steam card and a dedicated game module can describe the same installed game.
    /// Keep one card, preferring the game module; the external store surface remains reachable by
    /// its own command. The match is the display name, because the launcher has no cross-module
    /// app-id mapping and names are the user-visible identity here.</summary>
    private static LauncherGameView[] Deduplicate(LauncherGameView[] games)
    {
        var result = new List<LauncherGameView>(games.Length);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            if (!byName.TryGetValue(game.DisplayName, out var index))
            {
                byName[game.DisplayName] = result.Count;
                result.Add(game);
                continue;
            }

            if (IsExternal(result[index]) && !IsExternal(game))
                result[index] = game;
        }

        return result.ToArray();
    }

    private static bool IsExternal(LauncherGameView game) =>
        !string.IsNullOrWhiteSpace(game.Capabilities.ExternalStore);
}
