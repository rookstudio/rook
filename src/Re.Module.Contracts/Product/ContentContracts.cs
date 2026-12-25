namespace Re.Product;

/// <summary>The stable content kinds a profile or catalog result can carry. A game may add its own
/// token; a surface renders a known kind specially and falls back to the token for the rest.</summary>
public static class ContentKinds
{
    /// <summary>A game modification: a jar, pak, bepinex plugin or the game's equivalent.</summary>
    public const string Mod = "mod";

    /// <summary>A distributable pack that owns an instance's whole content set.</summary>
    public const string Modpack = "modpack";

    /// <summary>Client-side resource or texture content.</summary>
    public const string ResourcePack = "resourcepack";

    /// <summary>Client-side shader content.</summary>
    public const string ShaderPack = "shaderpack";

    /// <summary>Data-driven content layered on a world or a game.</summary>
    public const string DataPack = "datapack";

    /// <summary>A user-owned world or save, when the game exposes it as content.</summary>
    public const string World = "world";

    /// <summary>A kind the platform does not know; the game owns the meaning.</summary>
    public const string Other = "other";
}

/// <summary>The version policies a content profile can declare. They are stable strings because a
/// profile is persisted and read by a surface that never sees the game's own enum.</summary>
public static class ContentVersionPolicies
{
    /// <summary>Install the exact version the profile or request names.</summary>
    public const string Exact = "exact";

    /// <summary>Install the newest compatible version, ignoring any existing pin.</summary>
    public const string Latest = "latest";

    /// <summary>Install the newest version compatible with the instance's game version and loader.</summary>
    public const string LatestCompatible = "latest-compatible";
}

/// <summary>Stable profile ids for games that own one install instead of a platform instance list.
/// A game with one content profile returns this id and the platform command uses it unchanged.</summary>
public static class ContentInstanceIds
{
    /// <summary>The single install a game with no platform instance model exposes.</summary>
    public const string Single = "install";
}

/// <summary>The stage tokens a content apply reports through <see cref="ContentApplyProgress"/>.
/// A surface renders the stage without knowing the game; a game may add its own token, but these
/// are the ones every first-party apply shares.</summary>
public static class ContentApplyStages
{
    /// <summary>Resolving selectors and the dependency closure.</summary>
    public const string Resolve = "resolve";

    /// <summary>Fetching bytes from a catalog.</summary>
    public const string Download = "download";

    /// <summary>Writing the resolved content into the instance.</summary>
    public const string Write = "write";

    /// <summary>Re-reading local state to prove the write landed.</summary>
    public const string Verify = "verify";

    /// <summary>The apply finished; the result carries the exact closure it wrote.</summary>
    public const string Complete = "complete";
}

/// <summary>How a game resolves content. The policy is data, not a sequence of game-specific
/// branches in a surface: a pack pins exact versions, a loose mod resolves the newest compatible
/// dependency closure, and a game that cannot resolve dependencies says so.</summary>
public sealed record ContentPolicy(
    string Install = ContentVersionPolicies.LatestCompatible,
    string Pack = ContentVersionPolicies.Exact,
    bool ResolveDependencies = true,
    bool CheckUpdates = true);

/// <summary>One outside source a content profile may reach while resolving or applying content.
/// The platform shows these before consent; it never infers a host from a package id.</summary>
public sealed record ContentSource(string Kind, string Prefix, string Purpose);

/// <summary>The stable codes a content refusal carries. A surface renders the code, not the prose.</summary>
public static class ContentErrorCodes
{
    /// <summary>No installed game exposes a content capability.</summary>
    public const string NoGame = "content.no-game";

    /// <summary>The game has no instance with the requested id.</summary>
    public const string NoInstance = "content.no-instance";

    /// <summary>Several games expose the same instance id; the caller must name one.</summary>
    public const string Ambiguous = "content.ambiguous";

    /// <summary>A package selector is empty or lacks a provider prefix.</summary>
    public const string InvalidPackage = "content.invalid-package";

    /// <summary>The game cannot resolve content for this request.</summary>
    public const string Unresolvable = "content.unresolvable";

    /// <summary>The caller did not confirm the write; no content mutation was attempted.</summary>
    public const string ConsentRequired = "content.consent-required";

    /// <summary>The game needs network access but the caller did not grant it.</summary>
    public const string DownloadNotAllowed = "content.download-not-allowed";

    /// <summary>The selected game exposes listing and planning but not apply.</summary>
    public const string NoApply = "content.no-apply";

    /// <summary>The selected game exposes no edit capability at all.</summary>
    public const string NoEdit = "content.no-edit";

    /// <summary>The game cannot perform this particular edit; its profile says which ones it can.</summary>
    public const string EditUnsupported = "content.edit-unsupported";
}

/// <summary>A refusal or failure from a content capability. The code is stable and safe to branch
/// on; the message is for a person and may change.</summary>
public sealed class ContentCapabilityException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="ContentErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>Emphasis for a provider's classification. Never a grant or a trust decision.</summary>
public enum ContentBadgeTone
{
    /// <summary>Informational.</summary>
    Neutral,
    /// <summary>A favorable classification.</summary>
    Positive,
    /// <summary>Review the consequences before changing the profile.</summary>
    Caution,
}

/// <summary>Game-defined, filterable classification and its user-facing meaning.</summary>
public sealed record ContentBadge(
    string Label, string Description, ContentBadgeTone Tone = ContentBadgeTone.Neutral);

/// <summary>One installed content entry in a profile. The entry carries what a surface needs to
/// render and what a resolver needs to keep a pinned root; the game owns the file format and the
/// actual deployment.</summary>
public sealed record ContentEntry(
    string Id,
    string Name,
    string Kind,
    string? Version = null,
    string? Source = null,
    bool Enabled = true,
    bool Pinned = false)
{
    /// <summary>Classification of this installed entry, if known to the game.</summary>
    public ContentBadge? Badge { get; init; }

    /// <summary>Stable dependency ids this entry needs, empty when the game does not publish them.</summary>
    public IReadOnlyList<string> Dependencies { get; init; } = [];

    /// <summary>Game-owned display facts keyed by a stable token. A surface ignores unknown keys.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Zero-based position in the game's active content sequence, or null when the entry
    /// is inactive or the game has no ordered active set. A surface renders order only when the
    /// profile reports <see cref="ContentEditView.Order"/>.</summary>
    public int? Order { get; init; }
}

/// <summary>One instance's content in a game-neutral shape. A game that has no content model
/// simply does not implement <see cref="IContentGame"/>; a game with mods, resource packs or a
/// pack-owned profile returns them here without the platform learning the game's file format.</summary>
public sealed record ContentProfile(
    string GameId,
    string InstanceId,
    string DisplayName,
    string? GameVersion,
    IReadOnlyList<ContentEntry> Entries,
    ContentPolicy Policy)
{
    /// <summary>What changing the sequence affects, including limits imposed by the runtime.</summary>
    public string? OrderDescription { get; init; }

    /// <summary>The active profile differs from the game files. Offer a reviewed deployment
    /// through IContentDeployment before playing, never an implicit write on selection.</summary>
    public bool RequiresDeployment { get; init; }

    /// <summary>Every source the profile declares, empty when the game has none to report.</summary>
    public IReadOnlyList<ContentSource> Sources { get; init; } = [];

    /// <summary>True when the profile carries a pack that owns the content set.</summary>
    public bool HasPack => Entries.Any(entry =>
        string.Equals(entry.Kind, ContentKinds.Modpack, StringComparison.OrdinalIgnoreCase));

    /// <summary>Conflicts inside the installed set as it stands now, not in a preview plan. The
    /// kind is a stable token such as <c>missing</c>, <c>incompatible</c>, <c>cycle</c> or
    /// <c>duplicate</c>; the message is for a person.</summary>
    public IReadOnlyList<ContentConflict> Conflicts { get; init; } = [];

    /// <summary>Non-blocking observations about the installed set.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>What a surface may change. The platform stamps this from the discovered
    /// <see cref="IContentEdit"/>, so the profile is the only read a GUI needs.</summary>
    public ContentEditView Edit { get; init; } = new();

    /// <summary>Conflict rows grouped by entry id, for a surface that highlights rows.</summary>
    public IReadOnlyList<ContentConflict> ConflictsFor(string entryId) =>
        Conflicts.Where(conflict =>
                string.Equals(conflict.PackageId, entryId, StringComparison.Ordinal))
            .ToArray();

    /// <summary>Whether this is the active profile in a multi-profile game. A single-profile game
    /// leaves the default <c>true</c>.</summary>
    public bool IsActive { get; init; } = true;

    /// <summary>Content categories the game exposes for this profile, each with the catalogs it
    /// can browse. Empty when the game publishes no categories; a surface renders only what the
    /// profile lists.</summary>
    public IReadOnlyList<ContentCategory> Categories { get; init; } = [];
}

/// <summary>One content category a surface can show for a profile, such as mods, resource packs
/// or shader packs. <see cref="Kind"/> is a stable content kind token; <see cref="Catalogs"/>
/// names the outside catalogs the category can browse and why any is unavailable.</summary>
public sealed record ContentCategory(
    string Kind,
    string Title,
    IReadOnlyList<ContentCatalog> Catalogs);

/// <summary>One catalog a category can browse. <see cref="Id"/> is the stable source token, the
/// title is for display, and <see cref="UnavailableReason"/> is set when the catalog is listed
/// but cannot be searched right now.</summary>
public sealed record ContentCatalog(
    string Id,
    string Title,
    string? UnavailableReason = null);

/// <summary>What a game lets a surface change about its installed content. A game declares only
/// what it really supports: some expose no order, some expose an enabled list without an order,
/// and some expose all three.</summary>
public sealed record ContentEditView(bool Enabled = false, bool Order = false, bool Sort = false);

/// <summary>Enable or disable exact entries. Ids are the stable entry ids the profile lists.</summary>
public sealed record ContentToggleRequest(
    string InstanceId,
    IReadOnlyList<string> EntryIds,
    bool Enabled,
    bool Confirmed = false);

/// <summary>Replace the active order with exactly these entry ids, in this sequence. The game
/// refuses an id outside the active set and a list that drops an active entry.</summary>
public sealed record ContentOrderRequest(
    string InstanceId,
    IReadOnlyList<string> EntryIds,
    bool Confirmed = false);

/// <summary>Ask the game to compute its own order and write it.</summary>
public sealed record ContentSortRequest(
    string InstanceId,
    bool Confirmed = false,
    bool Force = false);

/// <summary>One game's edit surface over content it already lists through
/// <see cref="IContentGame"/>. It mutates the game's own enabled state and order and returns the
/// profile as it stands after the write, so a surface refreshes in one round trip. A game that
/// cannot mutate content simply does not implement it; the method for an edit the game does not
/// declare must refuse with <see cref="ContentErrorCodes.EditUnsupported"/> rather than pretend.
/// Implementations are trusted startup code, exactly like every other module extension.</summary>
public interface IContentEdit
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>The edits this game really performs.</summary>
    ContentEditView Edits { get; }

    /// <summary>Enables or disables the named entries and returns the profile after the write.</summary>
    Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request, CancellationToken ct = default);

    /// <summary>Writes a new active order and returns the profile after the write.</summary>
    Task<ContentProfile> ReorderAsync(ContentOrderRequest request, CancellationToken ct = default);

    /// <summary>Computes and writes the game's own order, returning the profile after the write.</summary>
    Task<ContentProfile> SortAsync(ContentSortRequest request, CancellationToken ct = default);
}

/// <summary>A bounded content search. An empty query matches everything the provider offers; a
/// null instance means the caller has no instance context, so a game that needs a game version or
/// loader returns no results rather than guessing one.</summary>
public sealed record ContentQuery(
    string? InstanceId = null,
    string Query = "",
    string? Kind = null,
    int Limit = 50)
{
    /// <summary>Optional catalog source token, for example <c>modifold</c> or <c>curseforge</c>.
    /// Null lets the game choose its default source.</summary>
    public string? Source { get; init; }

    /// <summary>One-based result page. Values below one are treated as the first page.</summary>
    public int Page { get; init; } = 1;

    /// <summary>The instance's game version, when the caller already resolved it.</summary>
    public string? GameVersion { get; init; }

    /// <summary>The instance's loader or mod loader family, when the game has one.</summary>
    public string? Loader { get; init; }
}

/// <summary>One catalog result. Search results may omit a version and exact download facts; a
/// resolution result carries the exact version and the immutable facts a plan can apply.</summary>
public sealed record ContentPackage(
    string Id,
    string Name,
    string Kind,
    string? Version = null,
    string? Source = null,
    string? Summary = null)
{
    /// <summary>Classification of this result before installation.</summary>
    public ContentBadge? Badge { get; init; }

    /// <summary>Dependencies this package publishes, empty when the provider exposes none.</summary>
    public IReadOnlyList<ContentPackageDependency> Dependencies { get; init; } = [];

    /// <summary>Immutable package facts such as a file id, digest or size. A surface displays
    /// known keys and never parses them to decide whether an install is safe.</summary>
    public IReadOnlyDictionary<string, string> Facts { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>One dependency edge a package publishes. A required edge is part of the closure; an
/// optional edge is a suggestion the game may resolve, and a conflicting edge is refused.</summary>
public sealed record ContentPackageDependency(
    string Id,
    string? Version = null,
    bool Required = true)
{
    /// <summary>Game-neutral dependency kind token such as <c>required</c>, <c>optional</c>,
    /// <c>incompatible</c> or <c>embedded</c>. Null when the provider does not publish one.</summary>
    public string? Kind { get; init; }

    /// <summary>The provider's version range or selector for this edge, when it publishes one.</summary>
    public string? VersionRange { get; init; }
}

/// <summary>One requested content change. The package id is the game's stable selector, for
/// example <c>modrinth:sodium</c>; the version is the exact pinned file or version when known.</summary>
public sealed record ContentSelection(
    string PackageId,
    string? Version = null,
    bool Enabled = true);

/// <summary>A content resolution request. It is deliberately read-only: it answers what the
/// game would install, not what it has already written. A game's existing install command remains
/// the only path that mutates an instance.</summary>
public sealed record ContentPlanRequest(
    string InstanceId,
    IReadOnlyList<ContentSelection> Selections,
    string Policy = ContentVersionPolicies.LatestCompatible);

/// <summary>One conflict or refusal found while resolving content. <see cref="Kind"/> is a stable
/// token such as <c>missing</c>, <c>incompatible</c> or <c>cycle</c>.</summary>
public sealed record ContentConflict(string PackageId, string Kind, string Message);

/// <summary>Maps a game's own conflict codes to the platform's stable
/// <see cref="ContentSortConflictKinds"/> tokens. Every target must be a known token and every game
/// code must be unique; an unknown code is refused rather than passed through.</summary>
public sealed class ContentConflictKindMap
{
    private readonly Dictionary<string, string> _aliases;

    /// <summary>Creates a validated map from game codes to known conflict kind tokens. Throws
    /// <see cref="ArgumentException"/> for a null aliases sequence, an empty game code, or a target
    /// that is not a <see cref="ContentSortConflictKinds.IsKnown"/> token, and for a duplicate game
    /// code.</summary>
    public ContentConflictKindMap(IEnumerable<KeyValuePair<string, string>> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        _aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in aliases)
        {
            if (string.IsNullOrWhiteSpace(pair.Key))
                throw new ArgumentException("A conflict kind game code must not be empty.", nameof(aliases));
            if (!ContentSortConflictKinds.IsKnown(pair.Value))
                throw new ArgumentException(
                    $"Conflict kind target '{pair.Value}' for code '{pair.Key}' is not a known kind.",
                    nameof(aliases));
            if (!_aliases.TryAdd(pair.Key, pair.Value))
                throw new ArgumentException(
                    $"Conflict kind game code '{pair.Key}' is mapped twice.",
                    nameof(aliases));
        }
    }

    /// <summary>The shared map for the first-party and common game codes. A game with its own codes
    /// builds an explicit map instead of relying on this one.</summary>
    public static ContentConflictKindMap Default { get; } = new(
        new KeyValuePair<string, string>[]
        {
            new("missing-dependency", ContentSortConflictKinds.MissingMaster),
            new("missing-active-mod", ContentSortConflictKinds.MissingMaster),
            new("missing-master", ContentSortConflictKinds.MissingMaster),
            new("missing", ContentSortConflictKinds.Missing),
            new("missing-reference", ContentSortConflictKinds.MissingReference),
            new("duplicate-package-id", ContentSortConflictKinds.Duplicate),
            new("duplicate", ContentSortConflictKinds.Duplicate),
            new("cycle", ContentSortConflictKinds.Cycle),
            new("incompatible", ContentSortConflictKinds.Incompatible),
        });

    /// <summary>The game-code to stable-kind aliases this map carries.</summary>
    public IReadOnlyDictionary<string, string> Aliases => _aliases;

    /// <summary>Maps one game code to its stable kind. Throws <see cref="ArgumentException"/> for an
    /// empty game code and <see cref="KeyNotFoundException"/> for an unknown code.</summary>
    public string Map(string gameCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameCode);
        if (!_aliases.TryGetValue(gameCode, out var kind))
            throw new KeyNotFoundException(
                $"Conflict kind code '{gameCode}' is not mapped for this game.");
        return kind;
    }

    /// <summary>Maps one game code when it is known, returning false for a null, empty or unknown
    /// code.</summary>
    public bool TryMap(string gameCode, out string kind)
    {
        if (string.IsNullOrWhiteSpace(gameCode))
        {
            kind = string.Empty;
            return false;
        }

        if (_aliases.TryGetValue(gameCode, out var mapped))
        {
            kind = mapped;
            return true;
        }

        kind = string.Empty;
        return false;
    }

    /// <summary>Creates a conflict with <paramref name="packageId"/> and the stable kind mapped
    /// from <paramref name="gameCode"/>. Throws as <see cref="Map"/> does for an unknown code.</summary>
    public ContentConflict Conflict(string packageId, string gameCode, string message) =>
        new(packageId, Map(gameCode), message);
}

/// <summary>A game contribution that supplies its conflict kind map, so a surface can show stable
/// conflict tokens without game-specific parsing.</summary>
public interface IContentConflictKindSource
{
    /// <summary>The validated mapping from this game's conflict codes to stable kinds.</summary>
    ContentConflictKindMap ConflictKindMap { get; }
}

/// <summary>What a game would install for one request. <see cref="CanApply"/> is false when a
/// conflict or a missing dependency makes the plan unsafe; the game's apply path may add stricter
/// checks, but it must not silently ignore this answer.</summary>
public sealed record ContentResolution(
    bool CanApply,
    IReadOnlyList<ContentPackage> Packages,
    string? Next = null)
{
    /// <summary>Conflicts that prevent an apply, empty when the plan is clean.</summary>
    public IReadOnlyList<ContentConflict> Conflicts { get; init; } = [];

    /// <summary>Non-blocking observations a surface should show next to the plan.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A consented content apply. <see cref="Confirmed"/> is the write confirmation and
/// <see cref="AllowDownload"/> is the network confirmation; a game must refuse before any effect
/// when either required grant is absent. The selection shape is the same one a plan uses, so a
/// plan and its apply resolve the same closure.</summary>
public sealed record ContentApplyRequest(
    string InstanceId,
    IReadOnlyList<ContentSelection> Selections,
    string Policy = ContentVersionPolicies.LatestCompatible,
    bool AllowDownload = false,
    bool Confirmed = false);

/// <summary>Neutral progress for a content apply. <see cref="Stage"/> is a stable token such as
/// <c>resolve</c>, <c>download</c> or <c>write</c>; a surface renders it without game knowledge.
/// <see cref="Done"/> and <see cref="Total"/> are item counts, and <see cref="Fraction"/> is an
/// optional byte or work fraction when the game can estimate one.</summary>
public sealed record ContentApplyProgress(
    string Stage,
    int Done = 0,
    int Total = 0,
    double? Fraction = null);

/// <summary>The outcome of one apply. <see cref="Packages"/> is the exact closure the game wrote,
/// not a replay of the requested selectors, and <see cref="Next"/> is the game's own continuation
/// command when it has one.</summary>
public sealed record ContentApplyResult(
    bool Applied,
    IReadOnlyList<ContentPackage> Packages,
    IReadOnlyList<string> Warnings,
    string? Next = null)
{
    /// <summary>The exact next command, when the game can name one. A surface can dispatch it
    /// without parsing <see cref="Next"/>; the text field remains for compatibility.</summary>
    public LauncherNextCommand? NextCommand { get; init; }
}

/// <summary>One game's consented content apply. A game publishes this on the same
/// <see cref="IGameStatus"/> object as <see cref="IContentGame"/>; a game that cannot mutate an
/// instance simply does not implement it. Implementations own consent and effect ordering; the
/// platform only carries the typed request and result.</summary>
public interface IContentApply
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Applies the resolved closure. The game must refuse without
    /// <see cref="ContentApplyRequest.Confirmed"/> or a required network grant, and must not leave
    /// a partial content write when the batch fails.</summary>
    Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default);
}

/// <summary>One game's content surface: list what an instance has, search a catalog, and resolve a
/// desired set into exact packages. A game's <see cref="IGameStatus"/> contribution may also
/// implement this interface and the optional <see cref="IContentApply"/>; the platform discovers
/// the capabilities from the same object, so a game has one identity and one registration.
/// Implementations are trusted startup code, exactly like every other module extension.</summary>
public interface IContentGame
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Reads every instance's local content. It never fetches metadata or bytes.</summary>
    Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(CancellationToken ct = default);

    /// <summary>Searches a catalog. A network-backed implementation returns an empty list rather
    /// than inventing a result; a provider failure is the game's to report through its own
    /// diagnostics.</summary>
    Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default);

    /// <summary>Resolves desired content into exact packages without writing an instance. A
    /// resolution is a preview: the game's existing install command remains the mutation path.</summary>
    Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default);
}
