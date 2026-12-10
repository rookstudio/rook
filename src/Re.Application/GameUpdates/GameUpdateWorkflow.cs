using Re.Product;

namespace Re.Application.GameUpdates;

/// <summary>Discovers a game's optional install-update and install-integrity capabilities from the
/// same registration as its <see cref="IGameStatus"/>, resolves which game a request names, and runs
/// the mandatory-install gate a launch path asks for. The game owns the client mutation; the platform
/// owns discovery, consent and the stable refusals.</summary>
public sealed class GameUpdateWorkflow(
    IGameStatusRegistry games,
    IGameUpdatePolicySettings? settings = null) : IGameUpdateGate
{
    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));
    private readonly IGameUpdatePolicySettings? _settings = settings;

    /// <summary>Every game that exposes an install update, with its answer when
    /// <paramref name="check"/> is true and the durable answer is unknown otherwise.</summary>
    public async Task<IReadOnlyList<GameUpdateCheck>> ListAsync(
        bool check,
        string? gameId = null,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        var updates = await MatchesAsync(gameId, ct).ConfigureAwait(false);
        var results = new List<GameUpdateCheck>(updates.Count);
        foreach (var update in updates)
        {
            ct.ThrowIfCancellationRequested();
            results.Add(check
                ? await update.CheckAsync(instanceId, ct).ConfigureAwait(false)
                : new GameUpdateCheck(
                    update.GameId,
                    instanceId,
                    InstalledVersion: null,
                    AvailableVersion: null,
                    Available: false,
                    Mandatory: false,
                    "Not checked; pass --check to ask the game."));
        }

        return results;
    }

    /// <summary>One game's install answer from its own update source.</summary>
    public async Task<GameUpdateCheck> CheckAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        var update = await RequireAsync(gameId, ct).ConfigureAwait(false);
        return await update.CheckAsync(instanceId, ct).ConfigureAwait(false);
    }

    /// <summary>One consented install update through the game that owns it.</summary>
    /// <exception cref="GameUpdateException">The caller did not confirm the write.</exception>
    public async Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Updating the game install writes its files; re-run with confirmation.");
        }

        var update = await RequireAsync(request.GameId, ct).ConfigureAwait(false);
        return await update.ApplyAsync(
                request with { GameId = update.GameId }, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Read-only integrity check for one install.</summary>
    public async Task<GameVerifyResult> VerifyAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        var verify = await RequireVerifyAsync(gameId, ct).ConfigureAwait(false);
        return await verify.VerifyAsync(instanceId, ct).ConfigureAwait(false);
    }

    /// <summary>One consented repair of the damage verification found.</summary>
    /// <exception cref="GameUpdateException">The caller did not confirm the repair.</exception>
    public async Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Repairing a game install writes its files; re-run with confirmation.");
        }

        var verify = await RequireVerifyAsync(request.GameId, ct).ConfigureAwait(false);
        return await verify.RepairAsync(
                request with { GameId = verify.GameId }, progress, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        IGameUpdate? update;
        try
        {
            var matches = await MatchesAsync(gameId, ct).ConfigureAwait(false);
            update = matches.Count == 1 ? matches[0] : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return await FailedCheckGateAsync(update: null, exception, ct).ConfigureAwait(false);
        }

        if (update is null)
            return new GameUpdateGate(false, true);

        try
        {
            var check = await update.CheckAsync(instanceId, ct).ConfigureAwait(false);
            if (check.Mandatory && check.Available)
            {
                return new GameUpdateGate(true, false,
                    $"{update.GameId} runs only on {check.AvailableVersion ?? "its current version"}; "
                    + $"{check.InstalledVersion ?? "the installed client"} is not that version.",
                    check.InstalledVersion,
                    check.AvailableVersion)
                {
                    Next = check.ExternalCommand
                        ?? $"rl game update apply {update.GameId}"
                        + (instanceId is { Length: > 0 } ? $" --instance {instanceId}" : string.Empty)
                        + " --yes --allow-download",
                };
            }

            return new GameUpdateGate(true, true,
                InstalledVersion: check.InstalledVersion,
                RequiredVersion: check.AvailableVersion);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return await FailedCheckGateAsync(update, exception, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Lists the versions one game can install. A game that offers no choice refuses with
    /// <see cref="GameUpdateErrorCodes.VersionsUnavailable"/>.</summary>
    public async Task<IReadOnlyList<GameVersionInfo>> ListVersionsAsync(
        string? gameId,
        string? instanceId,
        CancellationToken ct = default)
    {
        var versions = await RequireVersionsAsync(gameId, ct).ConfigureAwait(false);
        return await versions.ListAsync(instanceId, ct).ConfigureAwait(false);
    }

    /// <summary>Reads the strict policy. False when no settings seam is wired, which keeps every
    /// host fail-open by default.</summary>
    public async Task<bool> StrictAsync(CancellationToken ct = default)
    {
        if (_settings is null)
            return false;
        var value = await _settings.ReadAsync(GameUpdateSettingKeys.Strict, ct).ConfigureAwait(false);
        return bool.TryParse(value, out var parsed) && parsed;
    }

    /// <summary>Writes the strict policy through the host's settings seam.</summary>
    /// <exception cref="GameUpdateException">The host exposes no settings seam.</exception>
    public async Task SetStrictAsync(bool strict, CancellationToken ct = default)
    {
        if (_settings is null)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                "This host does not expose durable game-update settings.");
        }

        await _settings.WriteAsync(
            GameUpdateSettingKeys.Strict,
            strict ? "true" : "false",
            ct).ConfigureAwait(false);
    }

    private async Task<GameUpdateGate> FailedCheckGateAsync(
        IGameUpdate? update,
        Exception exception,
        CancellationToken ct)
    {
        if (update is { RequiresCurrentVersion: true } && await StrictAsync(ct).ConfigureAwait(false))
        {
            return new GameUpdateGate(true, false,
                $"{update.GameId} requires its current client, the update source could not be "
                + $"checked ({exception.Message}), and the strict policy is on.")
            {
                Next = $"rl game update check {update.GameId}",
            };
        }

        return new GameUpdateGate(true, true, Warning: exception.Message);
    }

    private async Task<IGameVersions> RequireVersionsAsync(string? gameId, CancellationToken ct)
    {
        var matches = (await _games.ListAsync(ct).ConfigureAwait(false))
            .OfType<IGameVersions>()
            .Where(versions => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(versions.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(versions => versions.GameId, StringComparer.Ordinal)
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new GameUpdateException(
                GameUpdateErrorCodes.VersionsUnavailable,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes a selectable version list."
                    : $"No installed game exposes a selectable version list for '{gameId}'."),
            _ => throw new GameUpdateException(
                GameUpdateErrorCodes.AmbiguousGame,
                "Several games expose version lists; pass the game to choose one."),
        };
    }

    private async Task<IGameUpdate> RequireAsync(string? gameId, CancellationToken ct)
    {
        var matches = await MatchesAsync(gameId, ct).ConfigureAwait(false);
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes a game-install update."
                    : $"No installed game exposes a game-install update for '{gameId}'."),
            _ => throw new GameUpdateException(
                GameUpdateErrorCodes.AmbiguousGame,
                "Several games expose game-install updates; pass the game to choose one."),
        };
    }

    private async Task<IGameVerify> RequireVerifyAsync(string? gameId, CancellationToken ct)
    {
        var matches = await VerifyMatchesAsync(gameId, ct).ConfigureAwait(false);
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new GameUpdateException(
                GameUpdateErrorCodes.NoCapability,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game can verify its own install."
                    : $"No installed game can verify '{gameId}'; it does not declare its files."),
            _ => throw new GameUpdateException(
                GameUpdateErrorCodes.AmbiguousGame,
                "Several games can verify an install; pass the game to choose one."),
        };
    }

    private async Task<IReadOnlyList<IGameUpdate>> MatchesAsync(
        string? gameId,
        CancellationToken ct) =>
        (await _games.ListAsync(ct).ConfigureAwait(false))
        .OfType<IGameUpdate>()
        .Where(update => string.IsNullOrWhiteSpace(gameId)
            || string.Equals(update.GameId, gameId, StringComparison.OrdinalIgnoreCase))
        .OrderBy(update => update.GameId, StringComparer.Ordinal)
        .ToArray();

    private async Task<IReadOnlyList<IGameVerify>> VerifyMatchesAsync(
        string? gameId,
        CancellationToken ct) =>
        (await _games.ListAsync(ct).ConfigureAwait(false))
        .OfType<IGameVerify>()
        .Where(verify => string.IsNullOrWhiteSpace(gameId)
            || string.Equals(verify.GameId, gameId, StringComparison.OrdinalIgnoreCase))
        .OrderBy(verify => verify.GameId, StringComparer.Ordinal)
        .ToArray();
}

/// <summary>Adapts the host's content settings seam to the game-install keys. The host already
/// implements one durable key/value store; this keeps the game-install workflow from learning the
/// CLI's settings surface.</summary>
public sealed class GameUpdateSettings(IContentUpdatePolicySettings inner) : IGameUpdatePolicySettings
{
    private readonly IContentUpdatePolicySettings _inner =
        inner ?? throw new ArgumentNullException(nameof(inner));

    /// <inheritdoc />
    public Task<string> ReadAsync(string key, CancellationToken ct = default) =>
        _inner.ReadAsync(key, ct);

    /// <inheritdoc />
    public Task WriteAsync(string key, string value, CancellationToken ct = default) =>
        _inner.WriteAsync(key, value, ct);
}
