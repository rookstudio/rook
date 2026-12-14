namespace Re.Product;

/// <summary>The stable codes a capture failure carries. A surface branches on the token; the
/// message is for a person and may improve.</summary>
public static class CaptureErrorCodes
{
    /// <summary>No installed game exposes <see cref="ICaptureSource"/>.</summary>
    public const string NoCapability = "captures.unavailable";

    /// <summary>No capture source was declared for the requested game or instance.</summary>
    public const string NoSource = "captures.no-source";

    /// <summary>The game declared a root that is not an absolute path, has an empty id, or has no
    /// supported extension.</summary>
    public const string InvalidSource = "captures.invalid-source";

    /// <summary>The request is outside the bounded contract, such as a bad limit or missing destination.</summary>
    public const string InvalidRequest = "captures.invalid-request";

    /// <summary>The requested capture id is not in the index for the current roots.</summary>
    public const string NoCapture = "captures.no-capture";

    /// <summary>The capture could not be copied to the requested destination.</summary>
    public const string ShareFailed = "captures.share-failed";

    /// <summary>The platform could not hand the capture to the operating system.</summary>
    public const string OpenFailed = "captures.open-failed";
}

/// <summary>A typed capture refusal or failure.</summary>
public sealed class CaptureException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="CaptureErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>The stable media kinds a capture root may expose. The platform uses the kind for the
/// payload and the gallery; it never decodes image bytes.</summary>
public static class CaptureMediaKinds
{
    /// <summary>A still image, such as a screenshot.</summary>
    public const string Image = "image";

    /// <summary>A video clip.</summary>
    public const string Video = "video";
}

/// <summary>The stable instance ids a capture root may use instead of a real instance id.</summary>
public static class CaptureInstanceIds
{
    /// <summary>The user-wide or global root that does not belong to any instance.</summary>
    public const string Global = "global";
}

/// <summary>The request one capture scan makes. <see cref="InstanceId"/> narrows the scan; null
/// asks the game for every instance it can enumerate. The game resolves its own storage boundary;
/// the platform never guesses a path.</summary>
public sealed record CaptureSourceRequest(string? InstanceId = null);

/// <summary>One directory a game declares as a capture source. <see cref="InstanceId"/> binds the
/// directory to the instance whose captures it holds, so a multi-instance game can return several
/// roots in one scan; null declares a user-wide/global root that belongs to no instance.
/// <see cref="Extensions"/> are lowercase suffixes including the dot; a file is a capture only when
/// its suffix is declared. <see cref="Recursive"/> is false for the usual flat screenshot folder; a
/// game that stores nested clips may opt in.</summary>
public sealed record CaptureRoot(
    string Id,
    string? InstanceId,
    string Path,
    IReadOnlyList<string> Extensions,
    string? DisplayName = null,
    bool Recursive = false)
{
    /// <summary>The media kind for this root's declared extensions. A root carries one kind so a
    /// surface does not need to re-infer it from a filename.</summary>
    public string MediaKind { get; init; } = CaptureMediaKinds.Image;
}

/// <summary>A game's optional capture capability. It is implemented on the same contribution as
/// <see cref="IGameStatus"/>, so a game needs no second registration. The game declares roots and
/// extensions; the platform owns bounded scanning, the shared index and the CLI surface.</summary>
public interface ICaptureSource
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Lists the capture roots for one instance, or for every enumerable instance when the
    /// request carries no id. The game must return absolute paths and never reads capture bytes.</summary>
    Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default);
}

/// <summary>One indexed capture. <see cref="CaptureId"/> is a stable token derived from the game,
/// instance and absolute path; <see cref="Path"/> is the local file a person can open.
/// <see cref="InstanceId"/> is null when the capture came from a user-wide/global root. The platform
/// reads only file metadata, never image or video contents.</summary>
public sealed record CaptureEntry(
    string CaptureId,
    string GameId,
    string? InstanceId,
    string SourceId,
    string FileName,
    string Path,
    string MediaKind,
    long Size,
    string ModifiedUtc);

/// <summary>The bounded result of one capture scan. <see cref="Truncated"/> means the scan cap or
/// the requested limit omitted older files; the order is newest first. The scan may include
/// user-wide/global roots whose entries carry a null <see cref="CaptureEntry.InstanceId"/>.</summary>
public sealed record CaptureList(
    IReadOnlyList<CaptureEntry> Captures,
    bool Truncated,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The game filter the scan used, or null for all games.</summary>
    public string? GameId { get; init; }

    /// <summary>The instance filter the scan used, or null for the games' enumerable instances
    /// plus user-wide/global roots.</summary>
    public string? InstanceId { get; init; }

    /// <summary>True when the scan was limited to user-wide/global roots and excluded
    /// instance-bound roots.</summary>
    public bool GlobalOnly { get; init; }
}

/// <summary>A capture copied to a person-chosen directory. The copy is additive: the original is
/// never moved and an existing destination is never overwritten.</summary>
public sealed record CaptureShare(
    CaptureEntry Capture,
    string Destination,
    long Bytes);
