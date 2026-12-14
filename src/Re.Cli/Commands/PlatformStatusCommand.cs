using System.Globalization;
using Re.Abi;
using Re.Application.Product;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.Commands;

/// <summary>Shows what to do next across every installed game. The core owns the aggregation and
/// the words; each game contributes one <see cref="IGameStatus"/> through its startup module, so
/// this command never names a game.</summary>
[Payload(typeof(LauncherGameList))]
[Command(
    "re.platform/status",
    Summary = "Show what to do next across installed games",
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

    internal const string BrowseGames = "rl module registry list";
    internal const string PackageAdvice = "Already have a package? Use rl module install <package>.";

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
                    new ResultField("Next", BrowseGames),
                    new ResultField(
                        "Advice",
                        PackageAdvice),
                ],
                PresentationView.Detail("Game library", [
                    PresentedField.Of("Games", "no game modules installed"),
                    PresentedField.Of("Next", BrowseGames, Emphasis.Accent),
                    PresentedField.Of("Advice", PackageAdvice,
                        Emphasis.Muted),
                ]),
                new LauncherGameList([]));
        }

        var fields = new List<ResultField>(views.Length * 4);
        var needsSetup = new List<LauncherGameView>();
        var ready = new List<LauncherGameView>();
        var passive = new List<LauncherGameView>();
        // A storefront can report every app it knows, so a single missing app is not enough
        // evidence that a card is catalogue filler. Collapse only a group large enough to be a
        // catalogue; a dedicated module's one "not installed" card stays actionable.
        var catalogIds = views
            .Where(IsStorefrontRow)
            .GroupBy(game => StoreOf(game)!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() >= CatalogGroupThreshold)
            .SelectMany(group => group.Select(game => game.Id))
            .ToHashSet(StringComparer.Ordinal);
        var catalog = new List<LauncherGameView>();
        foreach (var view in views)
        {
            var next = view.Next ?? GameStatusProjection.Ready;
            fields.Add(new ResultField("Ecosystem", view.DisplayName));
            fields.Add(new ResultField("Ready", view.Ready ? "ready" : "not ready"));
            fields.Add(new ResultField("Summary", view.Summary));
            fields.Add(new ResultField("Next", next));
            if (view.Stats is { } stats)
            {
                fields.Add(new ResultField("Playtime", GameStatusProjection.Playtime(stats.TotalSeconds)));
                if (stats.LastPlayedAt is { } last)
                    fields.Add(new ResultField("Last played", GameStatusProjection.When(last)));
            }

            // Status is an action list for this machine, not a catalogue: keep installed/local
            // cards and collapse the rest into one count.
            if (catalogIds.Contains(view.Id))
                catalog.Add(view);
            else if (IsPassiveStoreCard(view))
                passive.Add(view);
            else
                (view.Ready ? ready : needsSetup).Add(view);
        }

        var sections = new List<PresentationSection>();
        if (needsSetup.Count > 0)
            sections.Add(StatusList("Needs attention", needsSetup));
        if (ready.Count > 0)
            sections.Add(StatusList("Ready", ready));
        if (passive.Count > 0)
            sections.Add(PassiveStoreSection(passive));
        if (catalog.Count > 0)
        {
            var store = catalog
                .Select(StoreOf)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
            sections.Add(new FieldsSection([
                PresentedField.Of(
                    "Advice", $"Install one in {where} to add it here.", Emphasis.Muted),
            ]) { Title = $"Not installed ({catalog.Count})" });
        }
        return new RichProductResult(
            true,
            fields,
            new PresentationView(sections),
            new LauncherGameList(views));
    }

    /// <summary>One row a storefront adds for an app without local content. Rows like this are
    /// only collapsed when their store contributes several; a lone card remains actionable.</summary>
    private static bool IsStorefrontRow(LauncherGameView game) =>
        !game.Ready
        && game.InstallState == LauncherGameInstallState.NotInstalled
        && StoreOf(game) is not null
        && game.Stats is null
        && game.Instances.Count == 0
        && string.IsNullOrWhiteSpace(game.SelectedInstanceId);

    /// <summary>A ready storefront card with no launcher-owned setup is a library entry, not a
    /// play-next card. Collapse those into one count instead of repeating the store's build prose.
    /// </summary>
    private static bool IsPassiveStoreCard(LauncherGameView game) =>
        game.Ready
        && !game.Capabilities.HasMods
        && !game.Capabilities.ManagesInstall
        && !game.Capabilities.CanLaunch
        && StoreOf(game) is not null;

    private static FieldsSection PassiveStoreSection(IReadOnlyList<LauncherGameView> games)
    {
        var store = games
            .Select(StoreOf)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
        return new FieldsSection([
            PresentedField.Of(
                "Advice", $"Launch these from {where}; they have no launcher-managed setup.",
                Emphasis.Muted),
        ]) { Title = $"{where} library ({games.Count})" };
    }

    // Status is a reading order, not a comparison grid: the reason and the module's actual next
    // step each get a full line. Never infer a runnable command from a prose prerequisite.
    private static CardsSection StatusList(string title, IReadOnlyList<LauncherGameView> games)
    {
        var cards = games.Select(game =>
        {
            var playtime = game.Stats is { TotalSeconds: > 0 } stats
                ? $" ({GameStatusProjection.Playtime(stats.TotalSeconds)})" : string.Empty;
            var fields = new List<PresentedField>();
            var next = game.Next is GameStatusProjection.Ready ? null : game.Next;
            var summary = SummaryForTerminal(game);
            if (!string.IsNullOrWhiteSpace(summary) && summary != next)
                fields.Add(PresentedField.Of(string.Empty, summary));
            if (!string.IsNullOrWhiteSpace(next))
                fields.Add(PresentedField.Of("Next", next));
            var progress = !game.Ready && game.Steps.Count > 1
                ? $"  {game.Steps.Count(step => step.Done)}/{game.Steps.Count} steps complete" : "";
            return new PresentedCard(game.DisplayName + playtime + progress, null, fields)
            {
                TitleEmphasis = game.Ready ? Emphasis.Positive : Emphasis.Warning,
            };
        }).ToArray();
        return new CardsSection(cards) { Title = $"{title} ({cards.Length})" };
    }

    internal static string SummaryForTerminal(LauncherGameView game)
    {
        // Storefront probes can append a machine-local search trace after the actual failure.
        // Keep that evidence in the payload; on the overview use the provider's short reason.
        if (game.InstallState == LauncherGameInstallState.Unavailable
            && game.Next is { Length: > 0 } and not GameStatusProjection.Ready
            && game.Summary.Contains("; searched ", StringComparison.Ordinal)
            && game.Summary.IndexOf(". ", StringComparison.Ordinal) is var end && end >= 0)
            return game.Summary[..(end + 1)];
        return game.Summary;
    }

    /// <summary>A storefront group must be at least this large before its uninstalled rows are
    /// treated as catalogue noise rather than individual games worth naming.</summary>
    private const int CatalogGroupThreshold = 3;

    /// <summary>A capitalized store token for a plain sentence; no game or module name leaks into
    /// the core.</summary>
    private static string StoreName(string value) =>
        char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>The store label a card groups under: the store that owns the install when named,
    /// otherwise the first external store the game declares.</summary>
    internal static string? StoreOf(LauncherGameView game)
    {
        if (!string.IsNullOrWhiteSpace(game.OwningStore))
            return game.OwningStore.Trim();
        foreach (var store in game.Capabilities.ExternalStores ?? [])
        {
            if (!string.IsNullOrWhiteSpace(store))
                return store.Trim();
        }
        return null;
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
        var statsById = await GameStatusPlayProjection.ReadAllAsync(stats, ct).ConfigureAwait(false);
        var views = await Task.WhenAll(games.Select(game => InspectAsync(game, statsById, ct)))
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
        var gameStats = await GameStatusPlayProjection.ReadGameAsync(stats, game.Id, ct)
            .ConfigureAwait(false);
        var statsById = gameStats is null
            ? EmptyStats
            : new Dictionary<string, GameStats>(StringComparer.Ordinal)
            {
                [gameStats.GameId] = gameStats,
            };
        return await InspectAsync(game, statsById, ct).ConfigureAwait(false);
    }

    private static async Task<LauncherGameView> InspectAsync(
        IGameStatus game,
        IReadOnlyDictionary<string, GameStats> statsById,
        CancellationToken ct)
    {
        try
        {
            var status = await game.InspectAsync(ct).ConfigureAwait(false);
            var gameStats = statsById.GetValueOrDefault(status.Id)
                ?? statsById.GetValueOrDefault(game.Id);
            var projected = GameStatusPlayProjection.Apply(status, gameStats);
            return Project(projected) with
            {
                Stats = StatsView(gameStats),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Failed(game.Id, game.DisplayName, exception.Message);
        }
    }

    private static readonly IReadOnlyDictionary<string, GameStats> EmptyStats =
        new Dictionary<string, GameStats>(StringComparer.Ordinal);

    private static LauncherPlayGameStatsView? StatsView(GameStats? game)
    {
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

    /// <summary>The play-time block for one game, isolated from its own status read: a broken
    /// stats store must not turn a working game into an unavailable row.</summary>
    internal static async Task<LauncherPlayGameStatsView?> StatsAsync(
        IPlayStats? stats,
        string gameId,
        CancellationToken ct)
    {
        var game = await GameStatusPlayProjection.ReadGameAsync(stats, gameId, ct)
            .ConfigureAwait(false);
        return StatsView(game);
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
        Targets = status.Targets
            .Select(target => GameTargetTokens.View(target) with { Activity = target.Activity })
            .ToArray(),
        Capabilities = status.Capabilities,
        InstallState = status.InstallState,
        InstallDetail = status.InstallDetail,
        InstallEvidence = status.InstallEvidence,
        Image = status.Image,
        SelectedSubject = status.SelectedSubject,
        SelectedIdentity = status.SelectedIdentity,
        NextCommand = status.NextCommand,
        Facts = status.Facts,
        OwningStore = status.OwningStore,
        Source = status.Source,
        Kind = status.Kind,
        ExternalIdentity = status.ExternalIdentity,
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
        if (status.NextCommand is { } command)
            return CommandLine(command);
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

    /// <summary>Renders the typed next command as the same shell line text surfaces already show.
    /// The route is the command path without the <c>rl</c> prefix.</summary>
    internal static string CommandLine(LauncherNextCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return command.ToCommandLine();
    }

    /// <summary>Two cards that name the same external identity describe one game; keep the winner
    /// by source rank, then source token and game id ordinal. Other cards still collapse by the
    /// legacy display-name rule, preferring a dedicated module over an external storefront card.
    /// </summary>
    private static LauncherGameView[] Deduplicate(LauncherGameView[] games)
    {
        var ordered = new List<LauncherGameView>(games.Length);
        var byIdentity = new Dictionary<(string Kind, string Value), int>();
        foreach (var game in games)
        {
            if (game.ExternalIdentity is not { } identity)
            {
                ordered.Add(game);
                continue;
            }

            var key = (identity.Kind ?? string.Empty, identity.Value ?? string.Empty);
            if (!byIdentity.TryGetValue(key, out var index))
            {
                byIdentity[key] = ordered.Count;
                ordered.Add(game);
                continue;
            }

            if (Precedes(game, ordered[index]))
                ordered[index] = game;
        }

        var result = new List<LauncherGameView>(ordered.Count);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in ordered)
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

    private static bool Precedes(LauncherGameView candidate, LauncherGameView current)
    {
        var rank = GameCardSources.Rank(candidate.Source)
            .CompareTo(GameCardSources.Rank(current.Source));
        if (rank != 0)
            return rank < 0;
        var source = StringComparer.Ordinal.Compare(
            candidate.Source ?? string.Empty, current.Source ?? string.Empty);
        return source != 0
            ? source < 0
            : StringComparer.Ordinal.Compare(candidate.Id, current.Id) < 0;
    }

    private static bool IsExternal(LauncherGameView game) =>
        !string.Equals(game.Source, GameCardSources.Module, StringComparison.OrdinalIgnoreCase)
        && (PlatformStatusCommand.StoreOf(game) is not null
            || GameCardSources.Rank(game.Source) >= GameCardSources.Rank(GameCardSources.Store));
}
