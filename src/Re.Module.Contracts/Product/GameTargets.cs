namespace Re.Product;

/// <summary>The shape of a local game target. An instance is a separately materialized copy; a
/// profile is one named desired state inside one install; global is the one live state a game with
/// no profile model owns.</summary>
public enum GameTargetKind
{
    /// <summary>A separately materialized game copy, such as a game-owned instance.</summary>
    Instance,

    /// <summary>A named profile or load order inside one install.</summary>
    Profile,

    /// <summary>The single live state a game owns, such as tModLoader's enabled set.</summary>
    Global,
}

/// <summary>What a write to one target can affect. The platform uses this, not a game name, to
/// decide whether a background update is safe.</summary>
public enum GameTargetIsolation
{
    /// <summary>Targets do not share mutable game state; writing one leaves the others intact.</summary>
    Isolated,

    /// <summary>Profiles are stored separately, but only one is active at a time.</summary>
    Switched,

    /// <summary>The game reads one live file or directory; writing it changes the only state.</summary>
    GlobalMutation,
}

/// <summary>The stable capability tokens a game target declares. A surface renders only the
/// operations the target actually supports, instead of guessing from a game name.</summary>
public static class GameTargetCapabilities
{
    /// <summary>The target can be captured into a shared profile and materialized from one.</summary>
    public const string Share = "share";

    /// <summary>The target has a content profile for list/search/plan/apply.</summary>
    public const string Content = "content";

    /// <summary>The target can be launched through the platform launch workflow.</summary>
    public const string Launch = "launch";

    /// <summary>The target owns save sets for the save snapshot workflow.</summary>
    public const string Saves = "saves";

    /// <summary>The target exposes capture roots.</summary>
    public const string Capture = "capture";

    /// <summary>The target exposes diagnostic sources.</summary>
    public const string Diagnostics = "diagnostics";

    /// <summary>The target participates in the platform backup workflow.</summary>
    public const string Backup = "backup";

    /// <summary>Change the display name while preserving target identity.</summary>
    public const string Rename = "rename";

    /// <summary>Make an independent copy under a new identity.</summary>
    public const string Duplicate = "duplicate";
}

/// <summary>Exact source of a named lifecycle operation. Action is the advertised
/// <see cref="GameTargetCapabilities.Rename"/> or <see cref="GameTargetCapabilities.Duplicate"/>.</summary>
public sealed record GameTargetSource(string TargetId, string Action);

/// <summary>The mutation rules a compiled game module declares for one target. These are policy,
/// not prose: the platform can refuse an operation the target does not support.</summary>
public sealed record GameTargetRules(
    bool CanSelect = true,
    bool CanCreate = false,
    bool CanDelete = false,
    bool RequiresClosedGame = false,
    bool AllowsAutoApply = false);

/// <summary>One target creation request. The platform owns the name and confirmation rules; the
/// game owns what the options mean and refuses an option it cannot honor. For an archive import
/// the platform sets <see cref="ImportPath"/> to the exact validated local file and grants
/// <see cref="AllowDownload"/> only when the layout declared downloads and the caller consented
/// to the network effect; import requests carry no custom options.</summary>
public sealed record GameTargetCreateRequest(
    string Name,
    GameTargetKind Kind = GameTargetKind.Profile,
    IReadOnlyDictionary<string, string>? Options = null)
{
    /// <summary>Absolute local path of the user-selected archive when importing, or null.</summary>
    public string? ImportPath { get; init; }

    /// <summary>Whether the game may download missing files for this import. False unless the
    /// game declared downloads and the caller explicitly granted the network effect.</summary>
    public bool AllowDownload { get; init; }

    /// <summary>Rename or duplicate an existing target instead of creating an empty one.</summary>
    public GameTargetSource? Source { get; init; }
}

/// <summary>A game contribution that can create or delete its own targets. A game without this
/// interface publishes targets read-only; the platform never writes a game's state itself.</summary>
public interface IGameTargetLifecycle
{
    /// <summary>Creates one target and returns its refreshed descriptor.</summary>
    Task<GameTarget> CreateTargetAsync(
        GameTargetCreateRequest request,
        CancellationToken ct = default);

    /// <summary>Deletes one target after the platform has collected confirmation.</summary>
    Task DeleteTargetAsync(string targetId, CancellationToken ct = default);
}

/// <summary>One platform checkpoint of a target's game-owned bytes. The checkpoint is local and
/// opaque; a surface may display its metadata and ask the platform to restore it, but never edits
/// its files.</summary>
public sealed record GameTargetCheckpoint(
    string Id,
    string GameId,
    string GameName,
    string TargetId,
    string TargetName,
    DateTimeOffset CreatedAt,
    string Reason,
    int Files,
    long Bytes,
    IReadOnlyList<string> Warnings);

/// <summary>The outcome of restoring one checkpoint.</summary>
public sealed record GameTargetCheckpointRestore(
    string CheckpointId,
    int Files,
    long Bytes,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Failures);

/// <summary>The platform checkpoint service. It consumes the game's declared backup sets and owns
/// storage, integrity, confinement and restore order; the game never implements this seam.</summary>
public interface IGameTargetCheckpoints
{
    /// <summary>Lists checkpoints, optionally filtered by game and target.</summary>
    Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
        string? gameId = null,
        string? targetId = null,
        CancellationToken ct = default);

    /// <summary>Captures the target's declared bytes before a mutation.</summary>
    Task<GameTargetCheckpoint> CreateAsync(
        string gameId,
        string targetId,
        string reason,
        CancellationToken ct = default);

    /// <summary>Verifies and restores one checkpoint, then asks the game to repair its metadata.</summary>
    Task<GameTargetCheckpointRestore> RestoreAsync(
        string checkpointId,
        CancellationToken ct = default);

    /// <summary>Deletes one checkpoint directory; returns false when it did not exist.</summary>
    Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default);
}

/// <summary>One local target a game owns. The game supplies identity and rules; the platform owns
/// listing, selection, sharing and the neutral payload a surface renders.</summary>
public sealed record GameTarget(
    string GameId,
    string GameName,
    string Id,
    string Name,
    GameTargetKind Kind,
    GameTargetIsolation Isolation,
    string? Version,
    int ContentCount,
    bool Active,
    bool Installed = true)
{
    /// <summary>Short game-owned detail shown beside the target.</summary>
    public string? Detail { get; init; }

    /// <summary>Game-owned display facts keyed by a stable token.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The operations this target supports.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The live play state of the target, when the game publishes it. Null means unknown,
    /// not stopped.</summary>
    public LauncherInstanceActivity? Activity { get; init; }

    /// <summary>Mutation rules this target declares.</summary>
    public GameTargetRules Rules { get; init; } = new();

    /// <summary>Backup set ids that belong to this target. Empty means the platform uses the
    /// target's id for an instance and every declared set for a profile or global target.</summary>
    public IReadOnlyList<string> CheckpointSets { get; init; } = [];

    /// <summary>True when the target declares <paramref name="capability"/>.</summary>
    public bool HasCapability(string capability) =>
        Capabilities.Contains(capability, StringComparer.Ordinal);
}

/// <summary>Projects the legacy instance row into the platform target shape. A game that already
/// publishes <see cref="GameStatus.Instances"/> can migrate without duplicating its list.</summary>
public static class GameTargetProjection
{
    /// <summary>Creates an instance target from one launcher instance row.</summary>
    public static GameTarget FromInstance(
        LauncherInstanceView instance,
        string gameName,
        IReadOnlyList<string>? capabilities = null,
        GameTargetRules? rules = null,
        string? detail = null,
        int contentCount = 0)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return new GameTarget(
            instance.GameId,
            gameName,
            instance.Id,
            instance.Name,
            GameTargetKind.Instance,
            GameTargetIsolation.Isolated,
            instance.GameVersion,
            contentCount,
            instance.Selected,
            instance.Installed)
        {
            Detail = detail,
            Facts = instance.Facts,
            Capabilities = capabilities ?? [],
            Activity = instance.Activity,
            Rules = rules ?? new GameTargetRules(),
        };
    }
}

/// <summary>The stable target refusals a surface branches on.</summary>
public static class GameTargetErrorCodes
{
    /// <summary>No installed contribution owns the requested game.</summary>
    public const string NoGame = "target.no-game";

    /// <summary>The game is present but owns no target with that id.</summary>
    public const string NoTarget = "target.no-target";

    /// <summary>The target exists but the game does not expose a selection rule for it.</summary>
    public const string NoSwitch = "target.no-switch";

    /// <summary>Two games expose the same target id and the caller did not name a game.</summary>
    public const string Ambiguous = "target.ambiguous";

    /// <summary>The game's selection rule failed; its previous target may still be active.</summary>
    public const string SelectFailed = "target.select-failed";

    /// <summary>The caller did not confirm changing the active target.</summary>
    public const string Confirmation = "target.confirmation";

    /// <summary>The game has no lifecycle contribution for creating targets.</summary>
    public const string NoLifecycle = "target.no-lifecycle";

    /// <summary>The game declared the target cannot be created.</summary>
    public const string NoCreate = "target.no-create";

    /// <summary>The game declared the target cannot be deleted.</summary>
    public const string NoDelete = "target.no-delete";

    /// <summary>The game's creation rule failed.</summary>
    public const string CreateFailed = "target.create-failed";

    /// <summary>The game's deletion rule failed.</summary>
    public const string DeleteFailed = "target.delete-failed";

    /// <summary>The target has no game-declared checkpoint capability.</summary>
    public const string NoCheckpoint = "target.no-checkpoint";

    /// <summary>The checkpoint could not be written or verified.</summary>
    public const string CheckpointFailed = "target.checkpoint-failed";

    /// <summary>The named checkpoint does not exist.</summary>
    public const string CheckpointMissing = "target.checkpoint-missing";
}

/// <summary>A typed target refusal.</summary>
public sealed class GameTargetException(string code, string message) : Exception(message)
{
    /// <summary>The stable <see cref="GameTargetErrorCodes"/> token.</summary>
    public string Code { get; } = code;
}

/// <summary>The live platform catalog of targets. It derives missing targets from legacy status
/// rows, so an older module still appears while every new module publishes the canonical list.</summary>
public interface IGameTargetRegistry
{
    /// <summary>Every target, or only one game's targets when <paramref name="gameId"/> is set.</summary>
    Task<IReadOnlyList<GameTarget>> ListAsync(
        string? gameId = null,
        CancellationToken ct = default);

    /// <summary>Finds one target by game and id, or null.</summary>
    Task<GameTarget?> FindAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default);

    /// <summary>Asks the game to make one target active. The game owns the mutation; the platform
    /// only routes the explicit request.</summary>
    Task<GameTarget> SelectAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default);

    /// <summary>Creates one target through the game's lifecycle contribution.</summary>
    Task<GameTarget> CreateAsync(
        string gameId,
        GameTargetCreateRequest request,
        CancellationToken ct = default);

    /// <summary>Deletes one target through the game's lifecycle contribution.</summary>
    Task DeleteAsync(
        string gameId,
        string targetId,
        CancellationToken ct = default);
}

/// <summary>A game contribution that can activate one of its published targets. A game with one
/// global state does not implement this.</summary>
public interface IGameTargetSwitch
{
    /// <summary>Activates one target and returns the refreshed descriptor.</summary>
    Task<GameTarget> SelectTargetAsync(string targetId, CancellationToken ct = default);
}


/// <summary>Stable wire tokens and the payload projection for one target.</summary>
public static class GameTargetTokens
{
    /// <summary>The stable token for a target kind.</summary>
    public static string Kind(GameTargetKind kind) => kind switch
    {
        GameTargetKind.Instance => "instance",
        GameTargetKind.Profile => "profile",
        _ => "global",
    };

    /// <summary>The stable token for a target's isolation rule.</summary>
    public static string Isolation(GameTargetIsolation isolation) => isolation switch
    {
        GameTargetIsolation.Isolated => "isolated",
        GameTargetIsolation.Switched => "switched",
        _ => "global-mutation",
    };

    /// <summary>Projects one target into the wire row a surface reads.</summary>
    public static LauncherGameTargetView View(GameTarget target) =>
        new(
            target.GameId,
            target.GameName,
            target.Id,
            target.Name,
            Kind(target.Kind),
            Isolation(target.Isolation),
            target.Version,
            target.ContentCount,
            target.Active,
            target.Installed,
            target.Detail)
        {
            Capabilities = target.Capabilities,
            Facts = target.Facts,
            CanSelect = target.Rules.CanSelect,
            CanCreate = target.Rules.CanCreate,
            CanDelete = target.Rules.CanDelete,
            AllowsAutoApply = target.Rules.AllowsAutoApply,
            RequiresClosedGame = target.Rules.RequiresClosedGame,
            Activity = target.Activity,
        };

    /// <summary>Projects one checkpoint into the wire row a surface reads.</summary>
    public static LauncherGameTargetCheckpointView CheckpointView(GameTargetCheckpoint checkpoint) =>
        new(
            checkpoint.Id,
            checkpoint.GameId,
            checkpoint.GameName,
            checkpoint.TargetId,
            checkpoint.TargetName,
            checkpoint.CreatedAt,
            checkpoint.Reason,
            checkpoint.Files,
            checkpoint.Bytes,
            checkpoint.Warnings);
}
