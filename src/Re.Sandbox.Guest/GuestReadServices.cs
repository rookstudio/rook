using Re.Product;

namespace Re.Sandbox.Guest;

/// <summary>Read-only host-proxied play statistics. Session mutation and deletion stay
/// host-owned and never cross the guest seam.</summary>
internal sealed class GuestPlayStats(GuestHostCaller caller) : IPlayStats
{
    public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default)
    {
        ValidateOptionalId(gameId, nameof(gameId));
        return caller.CallOptionalValueAsync<PlaySession>(
                "play-stats.current", null, new { gameId }, ct)
            .AsTask();
    }

    public async Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
        await caller.CallValueAsync<List<PlaySession>>(
                "play-stats.running", null, new { }, ct)
            .ConfigureAwait(false);

    public Task<PlaySession?> RunningForAsync(
        string gameId,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        ValidateId(gameId, nameof(gameId));
        ValidateOptionalId(instanceId, nameof(instanceId));
        return caller.CallOptionalValueAsync<PlaySession>(
                "play-stats.running-for", null, new { gameId, instanceId }, ct)
            .AsTask();
    }

    public Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default)
    {
        ValidateId(sessionId, nameof(sessionId));
        return caller.CallOptionalValueAsync<PlaySession>(
                "play-stats.session", null, new { sessionId }, ct)
            .AsTask();
    }

    public async Task<PlaySessionList> SessionsAsync(
        PlaySessionQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await caller.CallValueAsync<PlaySessionList>(
                "play-stats.sessions", null, query, ct)
            .ConfigureAwait(false);
    }

    public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default)
    {
        ValidateId(gameId, nameof(gameId));
        return caller.CallOptionalValueAsync<GameStats>(
                "play-stats.game", null, new { gameId }, ct)
            .AsTask();
    }

    public async Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
        await caller.CallValueAsync<List<GameStats>>(
                "play-stats.games", null, new { }, ct)
            .ConfigureAwait(false);

    public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
        caller.CallValueAsync<PlayStatsSummary>(
                "play-stats.summary", null, new { }, ct)
            .AsTask();

    public Task<int> ReconcileAsync(CancellationToken ct = default) =>
        Task.FromException<int>(HostOwned());

    public Task ClearAsync(CancellationToken ct = default) =>
        Task.FromException(HostOwned());

    private static NotSupportedException HostOwned() =>
        new("Play-session reconciliation and deletion are host-owned operations.");

    private static void ValidateId(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || GuestJson.HasControl(value))
            throw new ArgumentException($"The {label} is invalid.", label);
    }

    private static void ValidateOptionalId(string? value, string label)
    {
        if (value is not null)
            ValidateId(value, label);
    }
}

/// <summary>Read-only host-proxied launcher settings. Settings writes remain host-owned so a
/// guest cannot change trust or policy values outside a host-requested action.</summary>
internal sealed class GuestSettingsService(GuestHostCaller caller) : ISettingsService
{
    public Task<LauncherSettingsList> ListAsync(CancellationToken ct) =>
        caller.CallValueAsync<LauncherSettingsList>(
                "settings.list", null, new { }, ct)
            .AsTask();

    public Task<LauncherSettingView> GetAsync(string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || GuestJson.HasControl(key))
            throw new ArgumentException("The setting key is invalid.", nameof(key));
        return caller.CallValueAsync<LauncherSettingView>(
                "settings.get", null, new { key }, ct)
            .AsTask();
    }

    public Task<LauncherSettingView> SetAsync(
        string key,
        string value,
        CancellationToken ct) =>
        Task.FromException<LauncherSettingView>(
            new NotSupportedException(
                "Launcher settings are host-owned and cannot be changed from a guest module."));
}

/// <summary>Guest proxy for the host's bounded launch-session output index.</summary>
internal sealed class GuestLaunchSessionOutputs(GuestHostCaller caller) : ILaunchSessionOutputs
{
    public Task<LaunchSessionOutput?> LatestAsync(
        string gameId,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(gameId) || gameId.Length > 256 || GuestJson.HasControl(gameId))
            throw new ArgumentException("The game id is invalid.", nameof(gameId));
        if (instanceId is not null
            && (string.IsNullOrWhiteSpace(instanceId)
                || instanceId.Length > 256
                || GuestJson.HasControl(instanceId)))
        {
            throw new ArgumentException("The instance id is invalid.", nameof(instanceId));
        }

        return caller.CallOptionalValueAsync<LaunchSessionOutput>(
                "launch-output.latest", null, new { gameId, instanceId }, ct)
            .AsTask();
    }
}

/// <summary>Guest proxy for the host-owned content reference index.</summary>
internal sealed class GuestContentReferences(GuestHostCaller caller) : IContentReferences
{
    public async Task<IReadOnlyList<string>> ListReferencedAsync(CancellationToken ct = default) =>
        await caller.CallValueAsync<List<string>>(
                "content-references.list", null, new { }, ct)
            .ConfigureAwait(false);
}
