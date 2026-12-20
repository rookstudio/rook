using Re.Abi;
using Re.Product;

namespace Re.Sandbox.Guest;

/// <summary>Minimal guest-side <see cref="IGameStatusRegistry"/> seeded into module services and
/// updated from <c>IModuleConfiguration.AddGame</c>. Dynamic providers are supported; lifecycle
/// hiding by plugin activation is not.</summary>
internal sealed class GuestGameStatusRegistry : IGameStatusRegistry
{
    private readonly object _gate = new();
    private readonly List<IGameStatus> _games = [];
    private readonly List<IGameStatusProvider> _providers = [];
    private readonly List<GameStatusConflict> _conflicts = [];
    private long _revision;

    public long Revision
    {
        get
        {
            lock (_gate)
                return _revision;
        }
    }

    /// <summary>Providers in registration order.</summary>
    public IReadOnlyList<IGameStatusProvider> Providers
    {
        get
        {
            lock (_gate)
                return [.. _providers];
        }
    }

    public event EventHandler? Changed;

    public void Add(IGameStatus game)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.Id);
        var changed = false;
        lock (_gate)
        {
            if (_games.Any(existing => string.Equals(existing.Id, game.Id, StringComparison.Ordinal)))
            {
                _conflicts.Add(new GameStatusConflict(game.Id, "existing", "duplicate"));
            }
            else
            {
                _games.Add(game);
                _revision++;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public void AddProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var changed = false;
        lock (_gate)
        {
            if (!_providers.Any(existing => ReferenceEquals(existing, provider)))
            {
                _providers.Add(provider);
                _revision++;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        var changed = false;
        lock (_gate)
        {
            var removed = _games.RemoveAll(game => string.Equals(game.Id, gameId, StringComparison.Ordinal)) > 0;
            if (removed)
            {
                _revision++;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public bool RemoveProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var changed = false;
        lock (_gate)
        {
            var removed = _providers.RemoveAll(existing => ReferenceEquals(existing, provider)) > 0;
            if (removed)
            {
                _revision++;
                changed = true;
            }
        }

        if (changed)
            Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        IGameStatus[] staticGames;
        IGameStatusProvider[] providers;
        lock (_gate)
        {
            staticGames = [.. _games];
            providers = [.. _providers];
        }

        var result = new List<IGameStatus>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var conflicts = new List<GameStatusConflict>();
        foreach (var game in staticGames)
            AddUnique(game, "module", result, seen, conflicts);
        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<IGameStatus> games;
            try
            {
                games = await provider.ListAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                continue;
            }

            foreach (var game in games)
                AddUnique(game, provider.GetType().Name, result, seen, conflicts);
        }

        if (conflicts.Count > 0)
        {
            lock (_gate)
                _conflicts.AddRange(conflicts);
        }

        return result;
    }

    public IReadOnlyList<GameStatusConflict> ListConflicts()
    {
        lock (_gate)
            return [.. _conflicts];
    }

    public IReadOnlyCollection<string> StaticIds
    {
        get
        {
            lock (_gate)
                return _games.Select(game => game.Id).ToArray();
        }
    }

    private static void AddUnique(
        IGameStatus game,
        string source,
        List<IGameStatus> result,
        HashSet<string> seen,
        List<GameStatusConflict> conflicts)
    {
        if (seen.Add(game.Id))
            result.Add(game);
        else
            conflicts.Add(new GameStatusConflict(game.Id, "existing", source));
    }
}
