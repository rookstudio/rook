using Re.Abi;
using Re.Product;

namespace Re.Module.Sdk;

/// <summary>A game-owned adapter for the shared netplay provider. The provider owns the tunnel,
/// invite code and process lifecycle; the game knows how to find its host endpoint and how to
/// launch a client at a local proxy address.</summary>
public interface INetplayGame
{
    /// <summary>The stable game id carried in an invite and matched against <c>--game</c>.</summary>
    string GameId { get; }

    /// <summary>Finds the local host port a running game has opened for co-op. Null means no
    /// joinable world is currently visible; the provider reports that instead of guessing.</summary>
    Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct);

    /// <summary>Launches or attaches the game client for one guest proxy. The address is already
    /// local and the tunnel is ready when this is called.</summary>
    Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct);
}

/// <summary>The local TCP port a game adapter found for hosting. UDP games pass an explicit
/// <c>--udp-port</c> until a later contract revision adds an adapter-side UDP declaration.</summary>
public sealed record NetplayHostEndpoint(int Port, string? Version = null);

/// <summary>What a game adapter did when asked to launch a guest.</summary>
public sealed record NetplayJoinResult(bool Started, string? Error = null, string? Next = null);

/// <summary>The game adapters visible to the netplay provider. The host seeds it in
/// <see cref="ModuleServices"/>; game modules register their adapter during startup, so load order
/// between the game and netplay provider does not matter.</summary>
public sealed class NetplayGameRegistry
{
    private readonly ProviderRegistry<string, INetplayGame> _games =
        new(StringComparer.OrdinalIgnoreCase, ProviderConflictPolicy.Reject);

    /// <summary>Registers one game adapter. A duplicate id is a module composition error, not a
    /// silent replacement of another game's behavior.</summary>
    public void Register(INetplayGame game) => RegisterWithOwner(game);

    /// <summary>Registers one game adapter and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, INetplayGame> RegisterWithOwner(
        INetplayGame game,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.GameId);
        return _games.Register(game.GameId, game, owner: owner);
    }

    /// <summary>Removes one adapter by game id. Returns false when no adapter owns it.</summary>
    public bool Remove(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        return _games.Remove(gameId);
    }

    /// <summary>Removes one adapter only when the id still names <paramref name="game"/>, so a
    /// stale generation cannot withdraw its replacement.</summary>
    public bool Remove(string? gameId, INetplayGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(gameId)
            || !_games.TryGet(gameId, out var current)
            || !ReferenceEquals(current, game))
        {
            return false;
        }

        return _games.Remove(gameId);
    }

    /// <summary>Removes every adapter registered under one owner.</summary>
    public int RemoveOwner(string owner) => _games.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _games.Conflicts;

    /// <summary>Finds the adapter for a game id, case-insensitively, or null. An exact id always
    /// wins; when none is registered, <see cref="GameIdAliases"/> defines the documented
    /// <c>eco:</c> short/qualified alias pair.</summary>
    public INetplayGame? Find(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return null;
        if (_games.Find(gameId) is { } exact)
            return exact;

        var shortId = GameIdAliases.Short(gameId);
        if (shortId is not null
            && !string.Equals(shortId, gameId, StringComparison.OrdinalIgnoreCase)
            && _games.Find(shortId) is { } shortMatch)
        {
            return shortMatch;
        }

        var qualified = GameIdAliases.Qualify(gameId);
        if (!string.Equals(qualified, gameId, StringComparison.OrdinalIgnoreCase)
            && _games.Find(qualified) is { } qualifiedMatch)
        {
            return qualifiedMatch;
        }

        return null;
    }

    /// <summary>A snapshot of the registered adapters, in registration order.</summary>
    public IReadOnlyList<INetplayGame> Games =>
        [.. _games.Entries().Select(entry => entry.Provider)];
}
