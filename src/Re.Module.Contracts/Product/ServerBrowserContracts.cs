namespace Re.Product;

/// <summary>One server a game's browser can show. The shape is deliberately game-neutral: a
/// surface renders the common fields and the game-owned facts without knowing the protocol that
/// produced them. It is distinct from <see cref="LauncherServerView"/>, which is an instance's
/// optional launch endpoint.</summary>
public sealed record LauncherServerBrowserView(
    string Id,
    string Name,
    string Address,
    string GameId,
    int? Players = null,
    int? MaxPlayers = null,
    int? PingMs = null,
    bool Favorite = false,
    bool PasswordProtected = false,
    string Status = "unknown",
    string? Region = null,
    string? Map = null)
{
    /// <summary>Game-owned display facts keyed by a stable token, such as <c>fork</c>,
    /// <c>engine</c> or <c>auth</c>. A surface renders known keys and ignores the rest.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Whether the game can resolve a join command for this server.</summary>
    public bool CanJoin { get; init; }
}

/// <summary>One browser's result, including a recovery command when it could not read a source.</summary>
public sealed record LauncherServerBrowserList(
    IReadOnlyList<LauncherServerBrowserView> Servers,
    string? Next = null)
{
    /// <summary>Non-fatal browser observations, such as a source that returned no result or a
    /// null server entry. Empty when every browser answered cleanly.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A bounded server-browser request. Empty filters match everything; a browser may
/// ignore a field its protocol cannot express.</summary>
public sealed record ServerBrowserQuery(
    string? Search = null,
    bool FavoritesOnly = false,
    int Limit = 100);

/// <summary>The stable codes a server join refusal carries. A surface branches on the token
/// without parsing prose.</summary>
public static class ServerBrowserErrorCodes
{
    /// <summary>The selected game cannot join servers, or exposes no join capability.</summary>
    public const string JoinUnavailable = "servers.join-unavailable";

    /// <summary>The requested server id is not known to the browser.</summary>
    public const string JoinUnknown = "servers.join-unknown";

    /// <summary>The game refused the join, for example because a policy or version check failed.</summary>
    public const string JoinRefused = "servers.join-refused";
}

/// <summary>The typed refusal a game's server-join resolver throws, carrying one of
/// <see cref="ServerBrowserErrorCodes"/>.</summary>
public sealed class ServerBrowserException(string code, string message) : Exception(message)
{
    /// <summary>The stable <see cref="ServerBrowserErrorCodes"/> token.</summary>
    public string Code { get; } = code;
}

/// <summary>One request to resolve how a surface would join a server. <see cref="Confirmed"/>
/// acknowledges a join policy; <see cref="AllowDownload"/> grants a content download the server
/// may require; <see cref="AcceptPolicy"/> accepts the server's published rules.</summary>
public sealed record ServerBrowserJoinRequest(
    string GameId,
    string ServerId,
    string? Address = null,
    bool Confirmed = false,
    bool AllowDownload = false,
    bool AcceptPolicy = false);

/// <summary>A resolved join plan: the exact command a surface dispatches and the subject it acts
/// on. The game owns what the command means; the surface never re-implements the join protocol.</summary>
public sealed record LauncherServerJoin(
    string GameId,
    string ServerId,
    string SubjectKind,
    string SubjectId,
    LauncherNextCommand Command,
    string? Summary = null);

/// <summary>A game's optional server-join resolver. It is implemented on the same contribution as
/// <see cref="IServerBrowser"/> and returns a typed next command without launching anything itself.</summary>
public interface IServerBrowserJoin
{
    /// <summary>Resolves a join request into an exact command. An unavailable, unknown or refused
    /// join throws <see cref="ServerBrowserException"/> carrying one of
    /// <see cref="ServerBrowserErrorCodes"/>.</summary>
    Task<LauncherServerJoin> ResolveJoinAsync(
        ServerBrowserJoinRequest request,
        CancellationToken ct = default);
}

/// <summary>A game-owned server source a platform surface can query without knowing the game.
/// Implementations are read-only and must not launch or install anything.</summary>
public interface IServerBrowser
{
    /// <summary>The same ecosystem id the game publishes through <c>IGameStatus.Id</c>.</summary>
    string GameId { get; }

    /// <summary>Returns a bounded, already sorted list. A source failure is either an exception
    /// the platform turns into a warning or an empty list; it never starts a process.</summary>
    Task<LauncherServerBrowserList> ListAsync(
        ServerBrowserQuery query,
        CancellationToken ct = default);
}

/// <summary>The installed server browsers, seeded by the composition root. Registration is
/// mutable during module loading and read-only once commands execute.</summary>
public sealed class ServerBrowserRegistry
{
    private readonly ProviderRegistry<string, IServerBrowser> _browsers =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Adds one browser; a duplicate game id is a module composition error.</summary>
    public void Add(IServerBrowser browser) => AddWithOwner(browser);

    /// <summary>Adds one browser and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, IServerBrowser> AddWithOwner(
        IServerBrowser browser,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentException.ThrowIfNullOrWhiteSpace(browser.GameId);
        return _browsers.Register(browser.GameId, browser, owner: owner);
    }

    /// <summary>Removes one browser by game id. Returns false when no browser owns it.</summary>
    public bool Remove(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        return _browsers.Remove(gameId);
    }

    /// <summary>Removes one browser only when the id still names <paramref name="browser"/>, so a
    /// stale generation cannot withdraw its replacement.</summary>
    public bool Remove(string? gameId, IServerBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        if (string.IsNullOrWhiteSpace(gameId)
            || !_browsers.TryGet(gameId, out var current)
            || !ReferenceEquals(current, browser))
        {
            return false;
        }

        return _browsers.Remove(gameId);
    }

    /// <summary>Removes every browser registered under one owner.</summary>
    public int RemoveOwner(string owner) => _browsers.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _browsers.Conflicts;

    /// <summary>Finds one browser by its stable game id, or null.</summary>
    public IServerBrowser? Find(string? gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return null;
        return _browsers.Find(gameId);
    }

    /// <summary>Lists browsers in stable game-id order.</summary>
    public IReadOnlyList<IServerBrowser> List() =>
        [.. _browsers.Entries()
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Provider)];
}
