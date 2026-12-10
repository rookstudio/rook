namespace Re.Product;

/// <summary>The stable codes a game-install update or repair refusal carries. A surface renders the
/// code, not the prose.</summary>
public static class GameUpdateErrorCodes
{
    /// <summary>No installed game exposes a game-install update capability.</summary>
    public const string NoCapability = "game-update.unavailable";

    /// <summary>Several games expose updates and the caller named none.</summary>
    public const string AmbiguousGame = "game-update.ambiguous-game";

    /// <summary>The named game or instance does not exist.</summary>
    public const string NoInstance = "game-update.no-instance";

    /// <summary>The caller did not confirm the write.</summary>
    public const string ConfirmationRequired = "game-update.confirmation";

    /// <summary>The update needs network access and the caller did not grant it.</summary>
    public const string DownloadNotAllowed = "game-update.download-not-allowed";

    /// <summary>An external store owns the install, so the launcher never mutates it.</summary>
    public const string NotOwned = "game-update.not-owned";

    /// <summary>The game is running; its owner refuses to touch files it has open.</summary>
    public const string GameRunning = "game-update.game-running";

    /// <summary>The adapter failed or refused to check for an update.</summary>
    public const string CheckFailed = "game-update.check-failed";

    /// <summary>The adapter failed or refused to apply an update.</summary>
    public const string ApplyFailed = "game-update.apply-failed";

    /// <summary>The install is incomplete and the game refuses to run it until it is repaired.</summary>
    public const string RepairRequired = "game-update.repair-required";

    /// <summary>The game exposes no selectable version list.</summary>
    public const string VersionsUnavailable = "game-update.versions-unavailable";

    /// <summary>The game cannot install the requested version.</summary>
    public const string VersionUnsupported = "game-update.version-unsupported";

    /// <summary>The policy value is not a valid token.</summary>
    public const string InvalidPolicy = "game-update.invalid-policy";

    /// <summary>The adapter failed or refused to verify or repair the install.</summary>
    public const string VerifyFailed = "game-update.verify-failed";
}

/// <summary>A typed game-update refusal or failure.</summary>
public sealed class GameUpdateException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="GameUpdateErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>One game install's update answer. <see cref="Mandatory"/> is the game's own rule: it is
/// true when the ecosystem makes any other version unusable — the server refuses the client, or the
/// official launcher itself updates before it starts the game — which a launcher must surface as a
/// launch blocker rather than an optional hint. It is never inferred from a version string alone.
/// <see cref="Changes"/> is a bounded, display-safe list; the platform never adds update rules of its
/// own.</summary>
public sealed record GameUpdateCheck(
    string GameId,
    string? InstanceId,
    string? InstalledVersion,
    string? AvailableVersion,
    bool Available,
    bool Mandatory,
    string Summary)
{
    /// <summary>Where the update would come from, for example <c>official</c>, <c>steam</c> or a
    /// mirror token. The platform shows it and never infers a host from a version string.</summary>
    public string? Source { get; init; }

    /// <summary>One extra line a person needs, such as why the version cannot be compared.</summary>
    public string? Detail { get; init; }

    /// <summary>The download size the adapter can state, or null when it does not know.</summary>
    public long? DownloadBytes { get; init; }

    /// <summary>The exact command that performs the update outside Rook, set when the game's own
    /// launcher owns the patch transport. The platform never runs it: apply refuses with
    /// <see cref="GameUpdateErrorCodes.NotOwned"/> and the launch gate names this command as the fix.</summary>
    public string? ExternalCommand { get; init; }

    /// <summary>Bounded notes about what the update moves.</summary>
    public IReadOnlyList<string> Changes { get; init; } = [];
}

/// <summary>One explicit or policy-driven install update. The platform validates the capability,
/// consent and the network grant; the game owns the actual write and its own source rules.</summary>
public sealed record GameUpdateRequest(
    string? GameId = null,
    string? InstanceId = null,
    bool Confirmed = false,
    bool AllowDownload = false)
{
    /// <summary>The exact version to install, or null for the game's own current/default behaviour.
    /// A game that cannot provide it refuses with <see cref="GameUpdateErrorCodes.VersionUnsupported"/>.</summary>
    public string? Version { get; init; }
}

/// <summary>What one install update did. <see cref="Updated"/> is false when the adapter found
/// nothing to move, which is a successful no-op rather than an error.</summary>
public sealed record GameUpdateResult(
    string GameId,
    string? InstanceId,
    bool Updated,
    string? FromVersion,
    string? ToVersion,
    string Summary)
{
    /// <summary>The stages that ran, in order, using the adapter's own tokens.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>Non-blocking observations from the adapter.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>Coarse progress from a game-owned install update or repair. The platform does not invent
/// stages or fractions; an adapter reports only what it knows.</summary>
public sealed record GameUpdateProgress(
    string Stage,
    int Done = 0,
    int Total = 0,
    double? Fraction = null,
    long? Bytes = null);

/// <summary>One game's install-update capability. It mutates the game's own files, not its content:
/// a mods or packs update is <see cref="IContentUpdate"/>. A game whose server accepts exactly one
/// version returns <see cref="GameUpdateCheck.Mandatory"/> and may be blocked at launch by
/// <see cref="IGameUpdateGate"/>. Implementations are trusted startup code, exactly like every other
/// module extension.</summary>
public interface IGameUpdate
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>True when the ecosystem makes the current version non-negotiable, so a failed check
    /// is a launch risk rather than a hint. It only matters under the strict policy; the default
    /// stays fail-open.</summary>
    bool RequiresCurrentVersion => false;

    /// <summary>Compares the installed client with the game's update source. A null instance asks for
    /// the selected or default one. The check must not mutate durable state.</summary>
    Task<GameUpdateCheck> CheckAsync(string? instanceId, CancellationToken ct = default);

    /// <summary>Applies the update the check described. The caller has already verified consent and
    /// the network grant; the adapter still enforces its own source and write rules.</summary>
    Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>One broken or missing install file. <see cref="Kind"/> is a stable token such as
/// <c>missing</c>, <c>mismatch</c>, <c>unreadable</c> or <c>extra</c>; the message is for a person.</summary>
public sealed record GameVerifyFinding(string Kind, string Message, string? Path = null)
{
    /// <summary>Whether a repair recreated or fixed this item.</summary>
    public bool Repaired { get; init; }
}

/// <summary>One install's integrity answer. <see cref="Complete"/> is the adapter's verdict that
/// every file it knows about is present and correct; it is not a promise about files the game does
/// not declare. <see cref="Repaired"/> is non-zero only after a repair.</summary>
public sealed record GameVerifyResult(
    string GameId,
    string? InstanceId,
    bool Complete,
    int Checked,
    int Missing,
    int Repaired,
    string Summary)
{
    /// <summary>Every finding the adapter reported, bounded by the adapter.</summary>
    public IReadOnlyList<GameVerifyFinding> Findings { get; init; } = [];

    /// <summary>Non-blocking observations, such as a source that lists no hashes.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>What <see cref="Checked"/> counted: <c>files</c>, <c>presence</c> or
    /// <c>manifest</c>. Numbers from different kinds are not comparable, so a surface shows the
    /// token next to the count instead of summing them.</summary>
    public string ChecksKind { get; init; } = "files";
}

/// <summary>One repair request. Repair restores what verification found missing; it is not an update
/// and must not silently move the install to another version.</summary>
public sealed record GameRepairRequest(
    string? GameId = null,
    string? InstanceId = null,
    bool Confirmed = false,
    bool AllowDownload = false);

/// <summary>One game's install integrity capability. Verification is read-only and never reaches the
/// network; repair may fetch only when the caller granted <see cref="GameRepairRequest.AllowDownload"/>.
/// A game that cannot verify its own files simply does not implement it.</summary>
public interface IGameVerify
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Checks the install without writing. It never fetches bytes.</summary>
    Task<GameVerifyResult> VerifyAsync(string? instanceId, CancellationToken ct = default);

    /// <summary>Restores what verification found missing or corrupt, within the current version.</summary>
    Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>The verdict of the mandatory-install check a launch path takes before starting a game.
/// <see cref="Satisfied"/> is false only when the game declared a mandatory update and it is still
/// available; a failed check travels in <see cref="Warning"/> and never blocks a launch by itself.</summary>
public sealed record GameUpdateGate(
    bool Attempted,
    bool Satisfied,
    string? BlockingReason = null,
    string? InstalledVersion = null,
    string? RequiredVersion = null,
    string? Warning = null)
{
    /// <summary>The exact command that fixes the block, when the platform can name it.</summary>
    public string? Next { get; init; }
}

/// <summary>The platform seam a launch path calls for a game whose version must match its server. The
/// implementation asks the game's own <see cref="IGameUpdate"/>, blocks only on a mandatory update and
/// leaves the fix to the exact command it names.</summary>
public interface IGameUpdateGate
{
    /// <summary>Runs the mandatory-install gate for one game/instance. It never throws for an adapter
    /// failure; the failure travels in <see cref="GameUpdateGate.Warning"/>.</summary>
    Task<GameUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default);
}
