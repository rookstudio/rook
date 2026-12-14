using Re.Product;

namespace Re.Application.Product;

/// <summary>Overlays the durable play-time ledger onto a game's status projection. The ledger is
/// the single source for played seconds, last-played time and the live running session, so a status
/// surface does not carry a second copy of those facts or read the ledger once per card.</summary>
public static class GameStatusPlayProjection
{
    private static readonly IReadOnlyDictionary<string, GameStats> Empty =
        new Dictionary<string, GameStats>(StringComparer.Ordinal);

    /// <summary>Reads every game aggregate with one <see cref="IPlayStats.ListGamesAsync"/> call.
    /// Null stats or a non-cancellation ledger failure returns an empty dictionary so a broken
    /// ledger never hides a working game.</summary>
    public static async Task<IReadOnlyDictionary<string, GameStats>> ReadAllAsync(
        IPlayStats? stats,
        CancellationToken ct = default)
    {
        if (stats is null)
            return Empty;
        try
        {
            var games = await stats.ListGamesAsync(ct).ConfigureAwait(false);
            if (games is null || games.Count == 0)
                return Empty;
            var result = new Dictionary<string, GameStats>(StringComparer.Ordinal);
            foreach (var game in games)
            {
                if (game is not null)
                    result[game.GameId] = game;
            }
            return result;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Empty;
        }
    }

    /// <summary>Reads one game aggregate with one <see cref="IPlayStats.GetGameAsync"/> call. Null
    /// stats or a ledger failure returns null.</summary>
    public static async Task<GameStats?> ReadGameAsync(
        IPlayStats? stats,
        string gameId,
        CancellationToken ct = default)
    {
        if (stats is null || string.IsNullOrWhiteSpace(gameId))
            return null;
        try
        {
            return await stats.GetGameAsync(gameId, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Applies the aggregate for <paramref name="status"/> when it is present in
    /// <paramref name="statsById"/>; otherwise returns the status unchanged.</summary>
    public static GameStatus Apply(
        GameStatus status,
        IReadOnlyDictionary<string, GameStats> statsById)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(statsById);
        return statsById.TryGetValue(status.Id, out var stats)
            ? Apply(status, stats)
            : status;
    }

    /// <summary>Projects <paramref name="stats"/> onto <paramref name="status"/>: each instance's
    /// activity gets its played seconds, last-played time and live running session when matched;
    /// each target's activity gets matching ledger data or copies the projected activity of the
    /// instance with the same id. Existing activity fields survive when there is no match, and
    /// every other status field is untouched. A null aggregate or one for another game is a
    /// no-op.</summary>
    public static GameStatus Apply(GameStatus status, GameStats? stats)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (stats is null || !string.Equals(stats.GameId, status.Id, StringComparison.Ordinal))
            return status;

        var current = stats.CurrentSession;
        var instanceStatsById = new Dictionary<string, PlayInstanceStats>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var item in stats.Instances ?? [])
        {
            if (item is not null)
                instanceStatsById[item.InstanceId] = item;
        }

        var instances = new List<LauncherInstanceView>(status.Instances.Count);
        var projectedById = new Dictionary<string, LauncherInstanceView>(
            StringComparer.OrdinalIgnoreCase);
        var matchedInstanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var instance in status.Instances)
        {
            if (instance is null)
            {
                instances.Add(instance!);
                continue;
            }

            var ledger = instanceStatsById.GetValueOrDefault(instance.Id);
            var sessionMatch = CurrentMatches(current, instance.Id);
            if (ledger is not null || sessionMatch)
                matchedInstanceIds.Add(instance.Id);
            var activity = ProjectActivity(instance.Activity, ledger, current, instance.Id);
            var projected = activity is null ? instance : instance with { Activity = activity };
            instances.Add(projected);
            projectedById[projected.Id] = projected;
        }

        var targets = new List<GameTarget>(status.Targets.Count);
        foreach (var target in status.Targets)
        {
            if (target is null)
            {
                targets.Add(target!);
                continue;
            }

            var match = instanceStatsById.GetValueOrDefault(target.Id);
            LauncherInstanceActivity? activity;
            if (match is not null || CurrentMatches(current, target.Id))
            {
                activity = ProjectActivity(target.Activity, match, current, target.Id);
            }
            else if (projectedById.TryGetValue(target.Id, out var instance)
                && instance.Activity is not null
                && (matchedInstanceIds.Contains(target.Id) || target.Activity is null))
            {
                activity = instance.Activity;
            }
            else
            {
                activity = target.Activity;
            }

            targets.Add(activity is null ? target : target with { Activity = activity });
        }

        return status with { Instances = instances.ToArray(), Targets = targets.ToArray() };
    }

    private static LauncherInstanceActivity? ProjectActivity(
        LauncherInstanceActivity? existing,
        PlayInstanceStats? ledger,
        PlaySession? currentSession,
        string id)
    {
        var session = CurrentMatches(currentSession, id) ? currentSession : null;
        if (ledger is null && session is null)
            return existing;

        var baseline = existing ?? new LauncherInstanceActivity(false, null, null, 0, null);
        return baseline with
        {
            PlayedSeconds = ledger is null ? baseline.PlayedSeconds : ledger.TotalSeconds,
            LastPlayedAt = ledger is null ? baseline.LastPlayedAt : ledger.LastPlayedAt,
            Running = session is null ? baseline.Running : true,
            SessionId = session is null ? baseline.SessionId : session!.SessionId,
            StartedAt = session is null ? baseline.StartedAt : session!.StartedAt,
        };
    }

    private static bool CurrentMatches(PlaySession? currentSession, string id) =>
        currentSession is not null
        && currentSession.InstanceId is not null
        && string.Equals(currentSession.InstanceId, id, StringComparison.OrdinalIgnoreCase);
}
