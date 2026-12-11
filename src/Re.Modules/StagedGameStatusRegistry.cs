using Re.Product;

namespace Re.Modules;

/// <summary>A registration-time view of <see cref="IGameStatusRegistry"/>. Reads see the live
/// registry plus this module's pending additions and providers; writes stay pending until the
/// loader commits them after every admission check passes. A module that retains this view keeps
/// reading the live registry after commit.</summary>
internal sealed class StagedGameStatusRegistry : IGameStatusRegistry
{
    private readonly IGameStatusRegistry _live;
    private readonly List<IGameStatus> _added = [];
    private readonly List<IGameStatusProvider> _providers = [];
    private readonly List<IGameStatusProvider> _removedProviders = [];
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);
    private EventHandler? _pendingChanged;
    private bool _committed;

    public StagedGameStatusRegistry(IGameStatusRegistry live) =>
        _live = live ?? throw new ArgumentNullException(nameof(live));

    /// <inheritdoc />
    public long Revision => _live.Revision;

    /// <inheritdoc />
    public event EventHandler? Changed
    {
        add
        {
            if (_committed)
                _live.Changed += value;
            else
                _pendingChanged += value;
        }
        remove
        {
            if (_committed)
                _live.Changed -= value;
            else
                _pendingChanged -= value;
        }
    }

    /// <summary>Static games added during registration and not yet committed.</summary>
    public IReadOnlyList<IGameStatus> PendingGames => _added;

    /// <summary>Dynamic providers added during registration and not yet committed.</summary>
    public IReadOnlyList<IGameStatusProvider> PendingProviders => _providers;

    /// <summary>Ids removed during registration and not yet committed.</summary>
    public IReadOnlyCollection<string> PendingRemovals => _removed;

    /// <summary>Providers removed during registration and not yet committed.</summary>
    public IReadOnlyList<IGameStatusProvider> PendingProviderRemovals => _removedProviders;

    /// <inheritdoc />
    public void Add(IGameStatus game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (_committed)
        {
            _live.Add(game);
            return;
        }

        _added.Add(game);
    }

    /// <inheritdoc />
    public void AddProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (_committed)
        {
            _live.AddProvider(provider);
            return;
        }

        if (!_providers.Contains(provider))
            _providers.Add(provider);
    }

    /// <inheritdoc />
    public bool RemoveProvider(IGameStatusProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (_committed)
            return _live.RemoveProvider(provider);

        if (_providers.Remove(provider))
            return true;
        if (!_removedProviders.Contains(provider))
            _removedProviders.Add(provider);
        return true;
    }

    /// <inheritdoc />
    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        if (_committed)
            return _live.Remove(gameId);

        _added.RemoveAll(game => string.Equals(game.Id, gameId, StringComparison.Ordinal));
        return _removed.Add(gameId);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        if (_committed)
            return await _live.ListAsync(ct);

        var games = new List<IGameStatus>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in await _live.ListAsync(ct))
        {
            if (!_removed.Contains(game.Id) && ids.Add(game.Id))
                games.Add(game);
        }

        foreach (var game in _added)
        {
            if (!_removed.Contains(game.Id) && ids.Add(game.Id))
                games.Add(game);
        }

        foreach (var provider in _providers)
        {
            if (_removedProviders.Contains(provider))
                continue;
            try
            {
                foreach (var game in await provider.ListAsync(ct))
                {
                    if (game is null || string.IsNullOrWhiteSpace(game.Id))
                        continue;
                    if (!_removed.Contains(game.Id) && ids.Add(game.Id))
                        games.Add(game);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The live registry isolates a failing provider the same way; one broken source
                // must not hide every other card during registration.
            }
        }

        return games;
    }

    /// <summary>Applies the pending mutations to the live registry and switches every later read
    /// and write to it. Called only after the loader has admitted the module.</summary>
    public void Commit()
    {
        if (_committed)
            return;

        foreach (var game in _added)
            _live.Add(game);
        foreach (var provider in _providers)
            _live.AddProvider(provider);
        foreach (var provider in _removedProviders)
            _live.RemoveProvider(provider);
        foreach (var gameId in _removed)
            _live.Remove(gameId);

        if (_pendingChanged is not null)
            _live.Changed += _pendingChanged;
        _added.Clear();
        _providers.Clear();
        _removedProviders.Clear();
        _removed.Clear();
        _pendingChanged = null;
        _committed = true;
    }
}
