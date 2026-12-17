using Re.Product;
using Re.Product.Api;

namespace Re.Application.Product;

/// <summary>The typed, surface-neutral inspection result of one game: its status with play-time
/// activity overlaid, its play-time summary and the redacted inspection failure when reading it
/// failed. CLI rendering and argv formatting stay in <c>Re.Cli</c>.</summary>
public sealed record GameStatusProjectionResult(
    GameStatus Status,
    LauncherPlayGameStatsView? Stats)
{
    /// <summary>The redacted failure message when inspection failed; null for a normal read.</summary>
    public string? InspectionError { get; init; }
}

/// <summary>The single typed game-status inspection used by the API and the CLI adapters. It reads
/// each game once, isolates one failed probe into its own typed row and deduplicates cards that
/// describe the same game. It never formats argv or localizes display text.</summary>
public static class GameStatusProjection
{
    /// <summary>Reads the registry's snapshot, then inspects every game exactly once. The registry
    /// re-queries its providers on this call, so a card that appeared or vanished in an external
    /// library is visible without rebuilding the plugin graph.</summary>
    public static async Task<GameStatusProjectionResult[]> InspectAsync(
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
    public static async Task<GameStatusProjectionResult[]> InspectAsync(
        IReadOnlyList<IGameStatus> games,
        IPlayStats? stats,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(games);
        var statsById = await GameStatusPlayProjection.ReadAllAsync(stats, ct).ConfigureAwait(false);
        var results = await Task.WhenAll(games.Select(game => InspectAsync(game, statsById, ct)))
            .ConfigureAwait(false);
        return Deduplicate(results);
    }

    /// <summary>Reads one game and projects it, turning a failure into a typed unavailable row
    /// instead of a failed platform read.</summary>
    public static async Task<GameStatusProjectionResult> InspectAsync(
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

    private static async Task<GameStatusProjectionResult> InspectAsync(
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
            return new GameStatusProjectionResult(projected, StatsView(gameStats));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var error = ApiRedaction.RedactText(exception.Message);
            return new GameStatusProjectionResult(
                new GameStatus(
                    game.Id,
                    game.DisplayName,
                    Ready: false,
                    Summary: $"inspection failed: {error}",
                    Steps: []),
                Stats: null)
            {
                InspectionError = error,
            };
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

    /// <summary>Two cards that name the same external identity describe one game; keep the winner
    /// by source rank, then source token and game id ordinal. Other cards still collapse by the
    /// legacy display-name rule, preferring a dedicated module over an external storefront card.
    /// </summary>
    private static GameStatusProjectionResult[] Deduplicate(GameStatusProjectionResult[] games)
    {
        var ordered = new List<GameStatusProjectionResult>(games.Length);
        var byIdentity = new Dictionary<(string Kind, string Value), int>();
        foreach (var game in games)
        {
            if (game.Status.ExternalIdentity is not { } identity)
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

            if (Precedes(game.Status, ordered[index].Status))
                ordered[index] = game;
        }

        var result = new List<GameStatusProjectionResult>(ordered.Count);
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in ordered)
        {
            if (!byName.TryGetValue(game.Status.DisplayName, out var index))
            {
                byName[game.Status.DisplayName] = result.Count;
                result.Add(game);
                continue;
            }

            if (IsExternal(result[index].Status) && !IsExternal(game.Status))
                result[index] = game;
        }

        return result.ToArray();
    }

    private static bool Precedes(GameStatus candidate, GameStatus current)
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

    private static bool IsExternal(GameStatus game) =>
        !string.Equals(game.Source, GameCardSources.Module, StringComparison.OrdinalIgnoreCase)
        && (StoreOf(game) is not null
            || GameCardSources.Rank(game.Source) >= GameCardSources.Rank(GameCardSources.Store));

    private static string? StoreOf(GameStatus game)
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
}
