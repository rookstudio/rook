using Re.Abi;

namespace Re.Product;

/// <summary>The stable codes a save failure carries. A surface renders the code, not the prose, and
/// a game adapter returns the same code the platform engine raised.</summary>
public static class SaveErrorCodes
{
    /// <summary>The game has no save set for the named instance.</summary>
    public const string NoSaveSet = "save.no-set";

    /// <summary>The named snapshot does not exist for that game and instance.</summary>
    public const string NoSnapshot = "save.no-snapshot";

    /// <summary>A snapshot manifest names blobs the content store no longer holds.</summary>
    public const string IncompleteSnapshot = "save.incomplete";

    /// <summary>The operation would overwrite user data and needs explicit confirmation.</summary>
    public const string ConfirmationRequired = "save.confirmation";

    /// <summary>A manifest target would resolve outside the current save roots.</summary>
    public const string TargetOutsideRoots = "save.target-outside";

    /// <summary>The game declared an invalid save set, such as duplicate or empty root ids.</summary>
    public const string InvalidSaveSet = "save.invalid-set";
}

/// <summary>A refusal or failure from the save snapshot engine. The code is stable and safe to
/// branch on; the message is for a person and may change.</summary>
public sealed class SaveException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="SaveErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>One directory tree that holds user-owned save data. <see cref="Id"/> is a stable token
/// the game owns, such as <c>saves</c> or <c>config</c>; <see cref="Path"/> is an absolute host
/// path the game resolved from its own storage boundary. The platform never infers either.</summary>
public sealed record SaveRoot(string Id, string Path, string? DisplayName = null);

/// <summary>A path deliberately left out of a save snapshot, relative to one root. The reason is
/// shown to a person before they trust a restore point.</summary>
public sealed record SaveExclusion(string RootId, string RelativePath, string Reason);

/// <summary>One instance's user-owned save data in a game-neutral shape. The game declares the
/// roots and the retention; the platform owns capture, manifest storage, restore and the safety
/// snapshot. A game with no save model simply does not implement <see cref="ISaveGame"/>.</summary>
public sealed record SaveSet(
    string GameId,
    string InstanceId,
    string DisplayName,
    string? GameVersion,
    IReadOnlyList<SaveRoot> Roots,
    int Retention = 10)
{
    /// <summary>Paths deliberately excluded from capture, empty when the roots are already exact.</summary>
    public IReadOnlyList<SaveExclusion> Excluded { get; init; } = [];

    /// <summary>Game-owned display facts keyed by a stable token. A surface ignores unknown keys.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>One captured file. <see cref="Target"/> is <c>{rootId}/{relativePath}</c> with forward
/// slashes, so a manifest is portable across hosts and a restore matches the current roots rather
/// than trusting a stored absolute path. <see cref="Blob"/> is the content-store address.</summary>
public sealed record SaveSnapshotEntry(string Target, string Blob, long Size);

/// <summary>A durable manifest of one save snapshot. The bytes live in the content store addressed
/// by each entry; this record holds only the mapping, so a restore is a pure function of durable
/// state. The component id is platform-wide: every game's snapshots share one store section and
/// are distinguished by <see cref="GameId"/> and <see cref="InstanceId"/>.</summary>
[Component(ComponentId, SchemaVersion)]
public sealed record SaveSnapshot
{
    /// <summary>The platform-wide component id. It is not a game name and does not change per game.</summary>
    public const string ComponentId = "platform/save-snapshot";

    /// <summary>The manifest schema version understood by this build.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The durable key, <c>{gameId}:{instanceId}:{snapshotId}</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    public required string GameId { get; init; }

    /// <summary>The game-owned instance id.</summary>
    public required string InstanceId { get; init; }

    /// <summary>The short, human-facing id, unique within the instance.</summary>
    public required string SnapshotId { get; init; }

    /// <summary>An optional label a person gave the snapshot.</summary>
    public string? Label { get; init; }

    /// <summary>When the capture completed, ISO-8601 UTC, so listings sort without a machine clock.</summary>
    public required string CreatedUtc { get; init; }

    /// <summary>The instance's game version at capture time, shown in a listing.</summary>
    public string? GameVersion { get; init; }

    /// <summary>Every captured file, sorted by target so the manifest is deterministic.</summary>
    public required IReadOnlyList<SaveSnapshotEntry> Entries { get; init; }

    /// <summary>True when the platform took this snapshot itself before a restore, so a restore is
    /// reversible. Distinguished from a person's own snapshot in a listing.</summary>
    public bool Automatic { get; init; }
}

/// <summary>The outcome of a capture, including how many older manifests retention pruned. The
/// captured bytes stay in the store after a manifest is pruned until a collection reclaims them.</summary>
public sealed record SaveCapture(SaveSnapshot Snapshot, int Pruned);

/// <summary>The outcome of a restore: the manifest restored, how many files were written, and the
/// automatic snapshot taken before any overwrite.</summary>
public sealed record SaveRestore(
    string GameId,
    string InstanceId,
    string SnapshotId,
    int Files,
    string SafetySnapshot);

/// <summary>One game's save surface. A game's <see cref="IGameStatus"/> contribution may also
/// implement this interface; the platform discovers the capability from the same object, so a game
/// has one identity and one registration. Implementations are trusted startup code, exactly like
/// every other module extension. Paths are resolved by the game from its own storage boundary; the
/// platform confines every restore to the roots this interface returns.</summary>
public interface ISaveGame
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Reads every instance's local save set. It never captures or writes anything.</summary>
    Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default);

    /// <summary>Reads one instance's save set, or null when the instance does not exist.</summary>
    Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default);
}
