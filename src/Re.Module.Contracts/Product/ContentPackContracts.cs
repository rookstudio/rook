namespace Re.Product;

/// <summary>The stable codes a content pack lifecycle refusal carries. A surface branches on the
/// token; the message is for a person and may improve.</summary>
public static class ContentPackErrorCodes
{
    /// <summary>No installed game exposes <see cref="IContentPackLifecycle"/>.</summary>
    public const string NoCapability = "pack.no-capability";

    /// <summary>No game was named and more than one exposes the capability.</summary>
    public const string AmbiguousGame = "pack.ambiguous-game";

    /// <summary>The named instance is not known to the game.</summary>
    public const string NoInstance = "pack.no-instance";

    /// <summary>The named pack is not known to the instance.</summary>
    public const string NoPack = "pack.no-pack";

    /// <summary>The pack is pinned and the requested change would move it.</summary>
    public const string PackPinned = "pack.pinned";

    /// <summary>The caller did not confirm a destructive or moving action.</summary>
    public const string ConfirmationRequired = "pack.confirmation";

    /// <summary>The action needs network access but the request did not allow it.</summary>
    public const string NetworkNotAllowed = "pack.download-not-allowed";

    /// <summary>The requested generation does not exist or is no longer available.</summary>
    public const string GenerationMissing = "pack.generation-missing";

    /// <summary>The pre-apply check failed and no write was attempted.</summary>
    public const string CheckFailed = "pack.check-failed";

    /// <summary>The apply failed.</summary>
    public const string ApplyFailed = "pack.apply-failed";

    /// <summary>The apply failed and the rollback also failed.</summary>
    public const string RollbackFailed = "pack.rollback-failed";
}

/// <summary>A typed content pack lifecycle refusal or failure carrying a stable
/// <see cref="ContentPackErrorCodes"/> token.</summary>
public sealed class ContentPackException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="ContentPackErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>One recorded generation of a pack for an instance. <see cref="Generation"/> is the
/// stable generation id the lifecycle selects; <see cref="Active"/> marks the installed one and
/// <see cref="Previous"/> marks the fallback one.</summary>
public sealed record ContentPackGeneration(
    string PackId,
    string Generation,
    string Version,
    string? Digest = null,
    string? Source = null,
    bool Active = false,
    bool Previous = false,
    bool Pinned = false);

/// <summary>Read-only answer about whether a pack could move to another available version.</summary>
public sealed record ContentPackCheck(
    string GameId,
    string? InstanceId,
    string PackId,
    string? CurrentVersion,
    string? AvailableVersion,
    bool Available,
    bool Pinned,
    string Summary,
    IReadOnlyList<string> Changes);

/// <summary>Request to pin or unpin a pack so automatic moves leave it alone.</summary>
public sealed record ContentPackPinRequest(
    string GameId,
    string? InstanceId,
    string PackId,
    bool Pinned,
    bool Confirmed = false);

/// <summary>Request to apply a pack generation or the newest available one. <see cref="Generation"/>
/// selects an exact recorded generation; null selects the newest allowed generation.</summary>
public sealed record ContentPackApplyRequest(
    string GameId,
    string? InstanceId,
    string PackId,
    bool Confirmed = false,
    bool AllowNetwork = true,
    string? Generation = null);

/// <summary>Request to roll back a pack to its previous or an explicit generation.</summary>
public sealed record ContentPackRollbackRequest(
    string GameId,
    string? InstanceId,
    string PackId,
    bool Confirmed = false,
    string? Generation = null);

/// <summary>The outcome of one pack lifecycle mutation. <see cref="FromVersion"/> and
/// <see cref="ToVersion"/> name the move, and <see cref="Changes"/> is a bounded, display-safe
/// list of the items that changed.</summary>
public sealed record ContentPackResult(
    bool Succeeded,
    string GameId,
    string? InstanceId,
    string PackId,
    string? FromVersion,
    string? ToVersion,
    string Summary,
    IReadOnlyList<string> Changes);

/// <summary>One game's generation-aware content pack lifecycle. It is implemented on the same
/// contribution as <see cref="IGameStatus"/>, so a game keeps one identity and one registration.
/// The platform validates ownership, confirmation and network grants; the game owns the recorded
/// generations and the actual content mutation.</summary>
public interface IContentPackLifecycle
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Lists recorded pack generations for one instance, or for every instance when
    /// <c>instanceId</c> is null.</summary>
    Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct = default);

    /// <summary>Checks whether one pack can move to another generation without writing anything.</summary>
    Task<ContentPackCheck> CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct = default);

    /// <summary>Pins or unpins one pack and returns the lifecycle result.</summary>
    Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct = default);

    /// <summary>Applies one pack generation after confirmation and network checks, reporting
    /// coarse progress.</summary>
    Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Rolls one pack back to its previous or an explicit generation, reporting coarse
    /// progress.</summary>
    Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default);
}
