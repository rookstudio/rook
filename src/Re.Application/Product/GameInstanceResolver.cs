using Re.Product;

namespace Re.Application.Product;

/// <summary>Resolves the one instance a platform operation acts on when the caller did not name
/// one. An explicit request always wins; otherwise the game's selected instance, its single
/// instance, or the shared single-install id for a game with no instance model is used. A game with
/// several instances and no selection is ambiguous, and the caller owns the typed refusal it
/// returns for that case.</summary>
public static class GameInstanceResolver
{
    /// <summary>Resolves the default instance for <paramref name="status"/>, or null when the game
    /// has several instances and did not select one. A game with no instances resolves to
    /// <see cref="ContentInstanceIds.Single"/>.</summary>
    public static string? ResolveDefault(GameStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!string.IsNullOrWhiteSpace(status.SelectedInstanceId))
            return status.SelectedInstanceId;
        if (status.Instances.Count == 1 && !string.IsNullOrWhiteSpace(status.Instances[0]?.Id))
            return status.Instances[0].Id;
        return status.Instances.Count == 0 ? ContentInstanceIds.Single : null;
    }

    /// <summary>Resolves an explicit non-blank request, or the game's default instance. Throws
    /// <see cref="InvalidOperationException"/> when the game has several instances and neither the
    /// request nor the game selected one; surfaces that map ambiguity to their own typed error use
    /// <see cref="ResolveDefault"/> instead.</summary>
    public static string Resolve(GameStatus status, string? requested)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!string.IsNullOrWhiteSpace(requested))
            return requested;
        return ResolveDefault(status)
            ?? throw new InvalidOperationException(
                $"Game '{status.Id}' has {status.Instances.Count} instances and none is selected; "
                + "pass an instance id explicitly.");
    }
}
