namespace Re.Eco.Horizon;

/// <summary>One Microsoft session for the game's read-once session file. The access token is a
/// Minecraft Services token; it exists only until the file is written.</summary>
public sealed record HorizonSession(
    string Name,
    string Uuid,
    string AccessToken,
    string? Xuid = null);

/// <summary>A platform-owned Microsoft session source. When it can provide a session, direct Play
/// does not need Horizon's launcher for authentication; when it cannot, the adapter falls back to
/// Horizon's own account store.</summary>
public interface IHorizonSessionSource
{
    /// <summary>Whether the selected platform account can produce a Microsoft session.</summary>
    Task<bool> CanProvideAsync(CancellationToken ct);

    /// <summary>Reads the selected account's current session, or null when it does not apply.</summary>
    Task<HorizonSession?> GetAsync(CancellationToken ct);
}
