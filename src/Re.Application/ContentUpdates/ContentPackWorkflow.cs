using Re.Product;

namespace Re.Application.ContentUpdates;

/// <summary>Discovers a game's optional <see cref="IContentPackLifecycle"/> capability from the
/// same <see cref="IGameStatus"/> registration the rest of the platform uses and dispatches pack
/// reads and mutations to it. The game owns its recorded generations, the pack format and the
/// actual content mutation; the platform owns game resolution, confirmation and the stable
/// <see cref="ContentPackErrorCodes"/> refusals. Confirmation is required before any mutation and
/// the network grant is passed through unchanged so the adapter's own pin and download rules still
/// decide whether a move is allowed.</summary>
public sealed class ContentPackWorkflow
{
    private readonly IGameStatusRegistry _games;

    /// <summary>Creates the workflow over the live game registry.</summary>
    public ContentPackWorkflow(IGameStatusRegistry games)
    {
        _games = games ?? throw new ArgumentNullException(nameof(games));
    }

    /// <summary>Lists recorded pack generations for one instance, or for every instance of the
    /// resolved game when <paramref name="instanceId"/> is null.</summary>
    public async Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? gameId = null,
        string? instanceId = null,
        CancellationToken ct = default)
    {
        var lifecycle = await ResolveAsync(gameId, ct).ConfigureAwait(false);
        try
        {
            var generations = await lifecycle.ListGenerationsAsync(instanceId, ct)
                .ConfigureAwait(false);
            return generations is null
                ? []
                : generations.Where(generation => generation is not null).ToArray();
        }
        catch (ContentPackException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.CheckFailed, exception.Message);
        }
    }

    /// <summary>Asks one game whether one pack could move to another available generation without
    /// writing anything.</summary>
    public async Task<ContentPackCheck> CheckAsync(
        string? gameId,
        string? instanceId,
        string packId,
        CancellationToken ct = default)
    {
        var lifecycle = await ResolveAsync(gameId, ct).ConfigureAwait(false);
        var requestedPack = RequirePackId(packId);
        try
        {
            var check = await lifecycle.CheckAsync(instanceId, requestedPack, ct)
                .ConfigureAwait(false);
            if (check is null
                || !string.Equals(check.GameId, lifecycle.GameId, StringComparison.Ordinal))
            {
                throw new ContentPackException(
                    ContentPackErrorCodes.CheckFailed,
                    $"Game '{lifecycle.GameId}' returned a check for a different game.");
            }

            return check;
        }
        catch (ContentPackException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.CheckFailed, exception.Message);
        }
    }

    /// <summary>Pins or unpins one pack. The caller must have confirmed the write.</summary>
    public async Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                "Changing a pack pin writes launcher state. Re-run with --confirm to confirm.");
        }

        var lifecycle = await ResolveAsync(request.GameId, ct).ConfigureAwait(false);
        var normalized = request with
        {
            GameId = lifecycle.GameId,
            PackId = RequirePackId(request.PackId),
        };
        try
        {
            var result = await lifecycle.PinAsync(normalized, ct).ConfigureAwait(false);
            return ValidateResult(result, lifecycle.GameId, normalized.PackId, ContentPackErrorCodes.ApplyFailed);
        }
        catch (ContentPackException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }
    }

    /// <summary>Applies a pack generation or the newest allowed one after confirmation. The
    /// network grant is passed through unchanged; the adapter refuses a needed download when it is
    /// false.</summary>
    public async Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                "Applying a pack writes files. Re-run with --confirm to confirm.");
        }

        var lifecycle = await ResolveAsync(request.GameId, ct).ConfigureAwait(false);
        var normalized = request with
        {
            GameId = lifecycle.GameId,
            PackId = RequirePackId(request.PackId),
        };
        try
        {
            var result = await lifecycle.ApplyAsync(normalized, progress, ct).ConfigureAwait(false);
            return ValidateResult(result, lifecycle.GameId, normalized.PackId, ContentPackErrorCodes.ApplyFailed);
        }
        catch (ContentPackException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }
    }

    /// <summary>Rolls a pack back to its previous or an explicit generation after confirmation.</summary>
    public async Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                "Rolling a pack back writes files. Re-run with --confirm to confirm.");
        }

        var lifecycle = await ResolveAsync(request.GameId, ct).ConfigureAwait(false);
        var normalized = request with
        {
            GameId = lifecycle.GameId,
            PackId = RequirePackId(request.PackId),
        };
        try
        {
            var result = await lifecycle.RollbackAsync(normalized, progress, ct)
                .ConfigureAwait(false);
            return ValidateResult(
                result, lifecycle.GameId, normalized.PackId, ContentPackErrorCodes.RollbackFailed);
        }
        catch (ContentPackException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.RollbackFailed, exception.Message);
        }
    }

    private async Task<IContentPackLifecycle> ResolveAsync(
        string? gameId,
        CancellationToken ct)
    {
        var statuses = await _games.ListAsync(ct).ConfigureAwait(false);
        var lifecycles = statuses
            .Where(status => status is not null)
            .OfType<IContentPackLifecycle>()
            .ToArray();
        if (string.IsNullOrWhiteSpace(gameId))
        {
            return lifecycles.Length switch
            {
                0 => throw new ContentPackException(
                    ContentPackErrorCodes.NoCapability,
                    "No installed game exposes a content pack lifecycle."),
                1 => lifecycles[0],
                _ => throw new ContentPackException(
                    ContentPackErrorCodes.AmbiguousGame,
                    "Several games expose a content pack lifecycle; pass --game to choose one."),
            };
        }

        var matches = lifecycles
            .Where(lifecycle => string.Equals(
                lifecycle.GameId, gameId.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new ContentPackException(
                ContentPackErrorCodes.NoCapability,
                $"No installed game exposes a content pack lifecycle for '{gameId}'."),
            _ => throw new ContentPackException(
                ContentPackErrorCodes.AmbiguousGame,
                $"Several games expose a content pack lifecycle for '{gameId}'."),
        };
    }

    private static string RequirePackId(string? packId)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                "A content pack id is required.");
        }

        return packId.Trim();
    }

    private static ContentPackResult ValidateResult(
        ContentPackResult? result,
        string gameId,
        string packId,
        string failureCode)
    {
        if (result is null)
        {
            throw new ContentPackException(
                failureCode,
                $"Game '{gameId}' returned no result for pack '{packId}'.");
        }
        if (!string.Equals(result.GameId, gameId, StringComparison.Ordinal))
        {
            throw new ContentPackException(
                failureCode,
                $"Game '{gameId}' returned a result for game '{result.GameId}'.");
        }

        return result;
    }
}
