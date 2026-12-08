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
}

/// <summary>One browser's result, including a recovery command when it could not read a source.</summary>
public sealed record LauncherServerBrowserList(
    IReadOnlyList<LauncherServerBrowserView> Servers,
    string? Next = null);

/// <summary>A bounded server-browser request. Empty filters match everything; a browser may
/// ignore a field its protocol cannot express.</summary>
public sealed record ServerBrowserQuery(
    string? Search = null,
    bool FavoritesOnly = false,
    int Limit = 100);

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
    private readonly Lock _gate = new();
    private readonly Dictionary<string, IServerBrowser> _browsers = new(StringComparer.Ordinal);

    /// <summary>Adds one browser; a duplicate game id is a module composition error.</summary>
    public void Add(IServerBrowser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentException.ThrowIfNullOrWhiteSpace(browser.GameId);
        lock (_gate)
        {
            if (!_browsers.TryAdd(browser.GameId, browser))
                throw new InvalidOperationException(
                    $"Server browser for game '{browser.GameId}' is registered twice.");
        }
    }

    /// <summary>Removes one browser by game id. Returns false when no browser owns it.</summary>
    public bool Remove(string gameId)
    {
        if (string.IsNullOrWhiteSpace(gameId))
            return false;
        lock (_gate)
            return _browsers.Remove(gameId);
    }

    /// <summary>Lists browsers in stable game-id order.</summary>
    public IReadOnlyList<IServerBrowser> List()
    {
        lock (_gate)
            return [.. _browsers.Values.OrderBy(browser => browser.GameId, StringComparer.Ordinal)];
    }
}
