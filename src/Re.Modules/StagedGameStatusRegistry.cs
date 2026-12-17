using Re.Product;

namespace Re.Modules;

/// <summary>A registration-time view of <see cref="IGameStatusRegistry"/>. Reads see the live
/// registry plus this module's pending additions and providers; writes stay pending until the
/// loader commits them after every admission check passes. A module that retains this view keeps
/// reading the live registry after commit.</summary>
internal sealed class StagedGameStatusRegistry : IGameStatusRegistry
{
    private readonly IGameStatusRegistry _live;
    private readonly string? _ownerModuleId;
    private readonly bool _ownerIsolated;
    private readonly List<IGameStatus> _added = [];
    private readonly List<IGameStatusProvider> _providers = [];
    private readonly List<IGameStatusProvider> _removedProviders = [];
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);
    private EventHandler? _pendingChanged;
    private bool _committed;

    public StagedGameStatusRegistry(IGameStatusRegistry live)
        : this(live, ownerModuleId: null, ownerIsolated: false)
    {
    }

    /// <summary>Creates a staged view that carries the registering module's ownership and
    /// execution mode into the live registry so isolated providers can never execute
    /// in-process once committed.</summary>
    internal StagedGameStatusRegistry(
        IGameStatusRegistry live,
        string? ownerModuleId,
        bool ownerIsolated)
    {
        _live = live ?? throw new ArgumentNullException(nameof(live));
        _ownerModuleId = ownerModuleId;
        _ownerIsolated = ownerIsolated;
    }

    internal StagedGameStatusRegistry(
        IGameStatusRegistry live,
        string? ownerModuleId,
        string execution)
        : this(
            live,
            ownerModuleId,
            string.Equals(execution, ModuleExecution.Isolated, StringComparison.Ordinal))
    {
    }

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
            AddProviderToLive(provider);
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

    private void AddProviderToLive(IGameStatusProvider provider)
    {
        if (_live is GameStatusRegistry concrete && !string.IsNullOrWhiteSpace(_ownerModuleId))
            concrete.AddProviderWithOwner(provider, _ownerModuleId, _ownerIsolated);
        else
            _live.AddProvider(provider);
    }

    private static IReadOnlyList<IGameStatus> StaticGamesSnapshot(IGameStatusRegistry registry) =>
        registry is GameStatusRegistry concrete
            ? concrete.StaticGamesSnapshot()
            : registry.ListAsync().GetAwaiter().GetResult();

    /// <summary>Applies the pending mutations to the live registry and switches every later read
    /// and write to it. Called only after the loader has admitted the module.</summary>
    public void Commit()
    {
        if (_committed)
            return;

        // A removal is not reversible through the public registry (there is no provider
        // enumeration), so snapshot the game cards and the provider references this commit will
        // remove and restore them if a later mutation throws.
        var liveBefore = _removed.Count > 0
            ? StaticGamesSnapshot(_live)
            : [];
        var removedBefore = liveBefore
            .Where(game => _removed.Contains(game.Id))
            .ToArray();

        // Read every module-supplied id before touching the live registry. A throwing getter on
        // the second game must not leave the first one committed.
        var pendingIds = new string[_added.Count];
        for (var index = 0; index < _added.Count; index++)
        {
            pendingIds[index] = _added[index].Id;
            if (string.IsNullOrWhiteSpace(pendingIds[index]))
                throw new InvalidOperationException("A staged game has an empty id.");
        }

        var liveIds = _live.StaticIds.ToHashSet(StringComparer.Ordinal);
        var addedIds = new List<string>();
        var addedProviders = new List<IGameStatusProvider>();
        var removedIds = new List<string>();
        var removedProviders = new List<IGameStatusProvider>();
        try
        {
            for (var index = 0; index < _added.Count; index++)
            {
                if (!liveIds.Add(pendingIds[index]))
                    continue;
                addedIds.Add(pendingIds[index]);
                _live.Add(_added[index]);
            }
            foreach (var provider in _providers)
            {
                addedProviders.Add(provider);
                AddProviderToLive(provider);
            }
            foreach (var provider in _removedProviders)
            {
                if (_live.RemoveProvider(provider))
                    removedProviders.Add(provider);
            }
            foreach (var gameId in _removed)
            {
                if (_live.Remove(gameId))
                    removedIds.Add(gameId);
            }
            if (_pendingChanged is not null)
                _live.Changed += _pendingChanged;
        }
        catch
        {
            foreach (var provider in addedProviders)
            {
                try { _live.RemoveProvider(provider); }
                catch (Exception) { /* preserve the original failure */ }
            }
            foreach (var gameId in addedIds)
            {
                try { _live.Remove(gameId); }
                catch (Exception) { /* preserve the original failure */ }
            }
            foreach (var provider in removedProviders)
            {
                try { _live.AddProvider(provider); }
                catch (Exception) { /* preserve the original failure */ }
            }
            foreach (var game in removedBefore)
            {
                try { _live.Add(game); }
                catch (Exception) { /* preserve the original failure */ }
            }
            throw;
        }

        _added.Clear();
        _providers.Clear();
        _removedProviders.Clear();
        _removed.Clear();
        _pendingChanged = null;
        _committed = true;
    }
}
