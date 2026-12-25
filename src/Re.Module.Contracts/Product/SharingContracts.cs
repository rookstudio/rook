using System.Text.Json.Serialization;

namespace Re.Product.Sharing;

/// <summary>One file that travels inside a shared profile. <see cref="Data"/> is base64 when the
/// document is in transit; a persisted record keeps the bytes in the launcher's blob store and
/// leaves <see cref="Data"/> null. <see cref="Sha256"/> and <see cref="Size"/> are the promise the
/// importer verifies before the game adapter ever sees the file.</summary>
public sealed record ShareAttachment(
    string Path,
    string Sha256,
    long Size,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Data = null);

/// <summary>One outside source a shared profile may reach when its content is materialized. The
/// core shows these before consent; the game adapter performs the actual fetch through its own
/// existing, bounded paths.</summary>
public sealed record ShareSource(string Kind, string Prefix, string Purpose);

/// <summary>The source prefixes a caller explicitly granted for one import or update. The core
/// matches the exact prefixes a document declares, so a new host in a later revision needs a new
/// grant instead of inheriting the previous one. <see cref="AllDeclared"/> is the explicit
/// shortcut for every prefix the document declares at the moment of the grant.</summary>
public sealed record ShareSourceConsent(bool AllDeclared, IReadOnlyList<string> Prefixes)
{
    /// <summary>Grants no outside reach.</summary>
    public static ShareSourceConsent None { get; } = new(false, []);

    /// <summary>Grants every prefix the document declares.</summary>
    public static ShareSourceConsent All { get; } = new(true, []);

    /// <summary>True when this grant covers <paramref name="prefix"/> exactly.</summary>
    public bool Allows(string prefix) =>
        AllDeclared || Prefixes.Contains(prefix, StringComparer.Ordinal);

    /// <summary>True when at least one prefix was granted.</summary>
    public bool Any => AllDeclared || Prefixes.Count > 0;
}

/// <summary>The stable kinds a manifest entry may carry. A game may add its own kind; a surface
/// renders known kinds and ignores the rest.</summary>
public static class ShareContentKinds
{
    /// <summary>A mod file the receiving instance will install.</summary>
    public const string Mod = "mod";

    /// <summary>A pack or resource file embedded in the profile.</summary>
    public const string Override = "override";

    /// <summary>A modpack version pinned as a whole.</summary>
    public const string Pack = "pack";

    /// <summary>A plain file with no more specific kind.</summary>
    public const string File = "file";
}

/// <summary>One file or content entry a shared profile declares. The platform uses this list for
/// review and per-file selection; it does not fetch or install anything itself. <see cref="Id"/> is
/// stable within the manifest and is what <see cref="ShareApplyRequest.Include"/> names.</summary>
public sealed record ShareContentEntry(
    string Id,
    string Name,
    string Kind,
    string? Version = null,
    string? Provider = null,
    string? ProjectId = null,
    string? FileId = null,
    string? Sha256 = null,
    long Size = 0,
    string? Side = null,
    bool Required = false,
    string? Source = null)
{
    /// <summary>Game-owned install hint, such as a relative destination path, when the game needs
    /// one beyond the common identity fields.</summary>
    public string? InstallHint { get; init; }
}

/// <summary>The complete content view of one profile. An adapter that cannot describe its files
/// omits the manifest; an importer then has no per-file selection for that profile.</summary>
public sealed record ShareContentManifest(
    IReadOnlyList<ShareContentEntry> Entries,
    string Policy = "exact",
    string? GameVersion = null,
    string? Loader = null);

/// <summary>One stable per-file change kind in a preview.</summary>
public static class ShareFileChanges
{
    /// <summary>The receiving target does not have this entry yet.</summary>
    public const string Add = "add";

    /// <summary>The receiving target has the entry at a different version or digest.</summary>
    public const string Update = "update";

    /// <summary>The entry exists locally and the incoming profile does not include it.</summary>
    public const string Remove = "remove";

    /// <summary>The entry already matches.</summary>
    public const string Keep = "keep";

    /// <summary>A genuine local addition the adapter will keep untouched when the profile opts
    /// in to preserving local additions.</summary>
    public const string Preserve = "preserve";
}

/// <summary>One row of the per-file review. <see cref="Id"/> matches a manifest entry.</summary>
public sealed record ShareFileChange(
    string Id,
    string Change,
    string Name,
    string? Version,
    long Size,
    bool Required,
    bool Trusted,
    string? Reason = null);


/// <summary>Game-owned payload inside a shared profile. The core never interprets
/// <see cref="Json"/>; <see cref="Kind"/> is the adapter's schema name, so a future game format is
/// a new string rather than a core change.</summary>
public sealed record ShareGamePayload(string Kind, string Json)
{
    /// <summary>Normalized content references the payload carries, when the adapter exposes
    /// them separately from its opaque <see cref="Json"/>. Null when the payload has no reference
    /// list.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ShareContentEntry>? References { get; init; }
}

/// <summary>How a game's share payload represents content references. A normalized payload carries
/// references the core can compare and display; a game-owned payload keeps its own format and names
/// the accepted gap.</summary>
public sealed record SharePayloadContract(bool NormalizedReferences, string? AcceptedGap = null)
{
    /// <summary>The adapter publishes normalized references the core can rely on.</summary>
    public static SharePayloadContract Normalized { get; } = new(true);

    /// <summary>The adapter keeps references game-owned and documents the gap callers accept.</summary>
    public static SharePayloadContract GameOwned(string gap) => new(false, gap);
}

/// <summary>A share adapter's payload contract. It is separate from <see cref="IShareGame"/> so a
/// module must declare its payload shape explicitly and conformance can require it.</summary>
public interface IShareGamePayloadContract
{
    /// <summary>Whether the adapter's payload carries normalized references and, when it does not,
    /// the accepted gap.</summary>
    SharePayloadContract PayloadContract { get; }
}

/// <summary>The portable profile document every surface and transport carries. It contains no
/// credentials, no machine paths and no provider tokens: game adapters strip those at capture
/// time. <see cref="RevisionId"/> is a SHA-256 over the canonical content and is re-derived on
/// every decode, so a truncated or edited code is refused rather than half-applied.</summary>
public sealed record ShareProfileDocument(
    int SchemaVersion,
    string ProfileId,
    string Name,
    string? Description,
    string? Author,
    string GameId,
    string GameName,
    int Revision,
    string RevisionId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    ShareGamePayload Payload,
    IReadOnlyList<ShareAttachment> Attachments,
    IReadOnlyList<ShareSource> Sources,
    long ApproximateBytes)
{
    /// <summary>The per-file content view, or null when the adapter cannot describe its files.</summary>
    public ShareContentManifest? Manifest { get; init; }
}

/// <summary>One local instance, profile or load order a game module can export.</summary>
public sealed record ShareLocalTarget(
    string GameId,
    string GameName,
    string Id,
    string Name,
    string? Version,
    string Detail,
    int ContentCount);

/// <summary>What to capture from one local target. <see cref="IncludeUserFiles"/> is explicit:
/// configs and other user-owned files are never exported silently.</summary>
public sealed record ShareCaptureRequest(
    ShareLocalTarget Target,
    string Name,
    string? Description,
    string? Author,
    bool IncludeUserFiles);

/// <summary>A game module's capture result. The core supplies identity, revision and durable
/// state; the adapter supplies only what belongs to the game.</summary>
public sealed record ShareCapture(
    ShareGamePayload Payload,
    IReadOnlyList<ShareAttachment> Attachments,
    IReadOnlyList<ShareSource> Sources,
    long ApproximateBytes,
    string? Warning = null)
{
    /// <summary>The adapter's content view for review and per-file selection, when it has one.</summary>
    public ShareContentManifest? Manifest { get; init; }
}

/// <summary>Read-only preview of importing one profile onto this machine. The selection is part
/// of preview so the adapter can explain exactly what it would write and the plan identity binds
/// the same choice an import will use.</summary>
public sealed record SharePreviewRequest(
    ShareProfileDocument Profile,
    string? LocalTargetId,
    bool Replace)
{
    /// <summary>Manifest entry ids the caller would include, or null for every entry.</summary>
    public IReadOnlyList<string>? Include { get; init; }

    /// <summary>Manifest entry ids the caller would skip, or null for none. The adapter's
    /// <see cref="SharePreview.Files"/> remains the full manifest so a surface can re-enable a
    /// skipped row; the selection only changes the plan and the eventual write.</summary>
    public IReadOnlyList<string>? Exclude { get; init; }

    /// <summary>Whether the caller explicitly opted this received profile in to preserving
    /// genuine local additions (extra packages) across updates. When true the adapter must keep
    /// only additions it can prove are not managed by the previous generation, refuse changed or
    /// deleted managed content, path collisions and an unknown target, and report every kept
    /// addition in <see cref="SharePreview.Files"/>.</summary>
    public bool PreserveLocalAdditions { get; init; }

    /// <summary>The publisher generation currently applied locally, or null on a first import.
    /// The adapter uses it to tell a genuine local addition from a publisher-managed item that a
    /// newer revision removes or changes.</summary>
    public ShareProfileDocument? Previous { get; init; }
}

/// <summary>What an import would do, before any byte or durable record is written. An adapter must
/// make this deterministic for the same document and local target: the core hashes it into the
/// plan identity an import can require, so an unstable step, byte count or warning invalidates a
/// preview that should still be valid.</summary>
public sealed record SharePreview(
    bool CanApply,
    string Summary,
    IReadOnlyList<string> Steps,
    IReadOnlyList<ShareSource> Sources,
    long DownloadBytes,
    IReadOnlyList<string> Conflicts,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The per-file review rows, empty when the profile has no manifest.</summary>
    public IReadOnlyList<ShareFileChange> Files { get; init; } = [];

    /// <summary>How a first import can be materialized as a new target, or null when the
    /// adapter has no staging recipe. The platform creates and cleans up that target; the
    /// adapter remains the owner of the target format.</summary>
    public ShareStagePlan? Stage { get; init; }

    /// <summary>Whether applying this plan writes user-owned files and therefore needs explicit
    /// user-data consent. The core does not infer this from prose warnings.</summary>
    public bool RequiresUserData { get; init; }

    /// <summary>Whether the installed adapter can safely preserve genuine local additions for
    /// this profile. The core fills this from the adapter's declared capability; a surface must
    /// not offer the opt-in when it is false.</summary>
    public bool PreserveLocalAdditionsSupported { get; init; }

    /// <summary>The stable refusal code when <see cref="CanApply"/> is false, or null for the
    /// adapter's generic refusal. The core carries it into the thrown exception.</summary>
    public string? RefusalCode { get; init; }
}

/// <summary>A game adapter's recipe for a fresh target that can hold one imported generation.
/// The platform creates it through <see cref="IGameTargetLifecycle"/>, passes its id to
/// <see cref="IShareGame.ApplyAsync"/>, and deletes it when the apply fails.</summary>
public sealed record ShareStagePlan(
    GameTargetKind Kind,
    string Name,
    IReadOnlyDictionary<string, string>? Options = null);

/// <summary>The consent a caller grants to one import or update. A game adapter must not fetch
/// or write outside what these capabilities permit. <see cref="Sources"/> carries the exact
/// prefixes the core accepted; <see cref="AllowNetwork"/> remains the pre-prefix positional
/// argument so modules compiled against an earlier contract still construct the record. A new
/// adapter must prefer <see cref="Sources"/> and fall back to the bit only for a legacy caller.</summary>
public sealed record ShareApplyRequest(
    ShareProfileDocument Profile,
    string? LocalTargetId,
    bool AllowNetwork,
    bool AllowWrite,
    bool AllowUserData,
    bool Replace,
    bool Force,
    string? LocalTargetName,
    IReadOnlyList<string>? Include = null,
    IReadOnlyList<string>? Exclude = null)
{
    /// <summary>The exact prefixes the core granted. A legacy caller that only set
    /// <see cref="AllowNetwork"/> leaves this empty; the adapter then treats the bit as the old
    /// broad grant. New callers set both.</summary>
    public ShareSourceConsent Sources { get; init; } = ShareSourceConsent.None;

    /// <summary>Whether this received profile explicitly preserves genuine local additions across
    /// this apply. Unlike <see cref="Force"/>, this is a durable per-profile policy and never
    /// permits overwriting changed or deleted managed content or a path collision.</summary>
    public bool PreserveLocalAdditions { get; init; }

    /// <summary>The publisher generation currently applied locally, or null on a first import.
    /// It is the same generation the preview evaluated.</summary>
    public ShareProfileDocument? Previous { get; init; }
}

/// <summary>Optional adapter declaration for preserving genuine local additions across received
/// profile updates. An adapter that does not implement this is treated as unable to preserve them:
/// the core refuses the opt-in instead of writing a profile that ignores it.</summary>
public interface IShareGameLocalAdditions
{
    /// <summary>Whether this adapter can identify genuine local additions, distinguish them from
    /// changed or deleted managed content, detect collisions and stop on an unknown target.</summary>
    bool SupportsLocalAdditions { get; }
}

/// <summary>One materialized profile generation. <see cref="LocalTargetId"/> is the game-owned id
/// (instance id, profile name) the next play command uses.</summary>
public sealed record ShareApplyResult(
    bool Succeeded,
    string? LocalTargetId,
    string Detail,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Warnings);

/// <summary>A game's contribution to shared profiles. A module implements this over its existing
/// instance/profile machinery; the core owns transport, revisions, subscriptions and the durable
/// record. Implementations are trusted startup code, exactly like every other module extension.</summary>
public interface IShareGame
{
    /// <summary>Stable ecosystem id, shared with the overview's game id.</summary>
    string GameId { get; }

    /// <summary>Human name shown in target and profile lists.</summary>
    string DisplayName { get; }

    /// <summary>Reads local, exportable targets without mutating anything.</summary>
    Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(CancellationToken ct = default);

    /// <summary>Captures one target into a portable payload. No network and no durable write.</summary>
    Task<ShareCapture> CaptureAsync(ShareCaptureRequest request, CancellationToken ct = default);

    /// <summary>Inspects an import without downloading or writing anything.</summary>
    Task<SharePreview> PreviewAsync(SharePreviewRequest request, CancellationToken ct = default);

    /// <summary>Materializes and activates one profile generation. Called only after the core has
    /// checked the declared consent; the adapter must still honour each flag.</summary>
    Task<ShareApplyResult> ApplyAsync(ShareApplyRequest request, CancellationToken ct = default);

    /// <summary>Hashes the adapter's managed desired state for one local target, or null when the
    /// target no longer exists. The core uses it to detect local edits before an automatic update.</summary>
    Task<string?> FingerprintAsync(string localTargetId, CancellationToken ct = default);
}

/// <summary>The per-composition registry game modules add their <see cref="IShareGame"/> to. The
/// sharing module resolves it after every module has registered, so registration order does not
/// matter. A game id may have exactly one adapter.</summary>
public sealed class ShareGameRegistry
{
    private readonly ProviderRegistry<string, IShareGame> _games =
        new(StringComparer.Ordinal, ProviderConflictPolicy.Reject);

    /// <summary>Registers one adapter; a duplicate game id is a composition error. The handle
    /// removes exactly this registration and an owner lets a module generation withdraw its set.</summary>
    public void Add(IShareGame game) => AddWithOwner(game);

    /// <summary>Registers one adapter and returns its lifecycle handle.</summary>
    public ProviderRegistration<string, IShareGame> AddWithOwner(
        IShareGame game, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(game.GameId);
        return _games.Register(game.GameId, game, owner: owner);
    }

    /// <summary>Removes one adapter by game id. Returns false when no adapter owns it.</summary>
    public bool Remove(string gameId) => _games.Remove(gameId);

    /// <summary>Removes every adapter registered under one owner.</summary>
    public int RemoveOwner(string owner) => _games.RemoveOwner(owner);

    /// <summary>Duplicate decisions recorded by the underlying registry.</summary>
    public IReadOnlyList<ProviderConflict<string>> Conflicts => _games.Conflicts;

    /// <summary>Every registered adapter, in load order.</summary>
    public IReadOnlyList<IShareGame> Games =>
        [.. _games.Entries().Select(entry => entry.Provider)];

    /// <summary>Finds one adapter by its stable game id.</summary>
    public IShareGame? Find(string gameId) => _games.Find(gameId);

    /// <summary>Finds the adapter that owns a local target id, or null when none or several do.</summary>
    public async Task<IShareGame?> FindByTargetAsync(
        string targetId, CancellationToken ct = default)
    {
        var matches = new List<IShareGame>();
        foreach (var game in Games)
        {
            IReadOnlyList<ShareLocalTarget> targets;
            try
            {
                targets = await game.ListTargetsAsync(ct).ConfigureAwait(false) ?? [];
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // One broken adapter must not hide the healthy adapters' targets.
                continue;
            }
            if (targets.Any(target => target is not null && string.Equals(
                    target.Id, targetId, StringComparison.OrdinalIgnoreCase)))
            {
                matches.Add(game);
            }
        }
        return matches.Count == 1 ? matches[0] : null;
    }
}

/// <summary>Stable codes for the sharing surface. A refusal names one of these so a GUI or script
/// can branch without parsing prose.</summary>
public static class ShareCodes
{
    /// <summary>The reference named no known profile.</summary>
    public const string ProfileNotFound = "share.profile-not-found";

    /// <summary>The profile's game has no installed adapter.</summary>
    public const string GameUnsupported = "share.game-unsupported";

    /// <summary>A code, file or feed is malformed, truncated or tampered with.</summary>
    public const string InvalidProfile = "share.invalid-profile";

    /// <summary>The caller did not grant the declared network reach.</summary>
    public const string SourcesNotAllowed = "share.sources-not-allowed";

    /// <summary>The caller did not grant local writes.</summary>
    public const string WriteNotAllowed = "share.write-not-allowed";

    /// <summary>The import would overwrite local edits and was not forced.</summary>
    public const string LocalChanges = "share.local-changes";

    /// <summary>The feed is older than the applied revision.</summary>
    public const string FeedOlder = "share.feed-older";

    /// <summary>The feed reused an applied revision number with different content.</summary>
    public const string RevisionConflict = "share.revision-conflict";

    /// <summary>The feed could not be read.</summary>
    public const string FeedUnreachable = "share.feed-unreachable";

    /// <summary>The profile has no feed to poll.</summary>
    public const string NoFeed = "share.no-feed";

    /// <summary>The game adapter refused or failed to materialize the profile.</summary>
    public const string ApplyFailed = "share.apply-failed";

    /// <summary>The source changed between preview and import, or the caller named a different
    /// expected plan/revision than the one it reviewed.</summary>
    public const string PlanChanged = "share.plan-changed";

    /// <summary>No stored generation can satisfy the rollback, or the named one is current.</summary>
    public const string RollbackUnavailable = "share.rollback-unavailable";

    /// <summary>The target's game-declared rules do not allow a background apply.</summary>
    public const string AutoApplyUnsupported = "share.auto-apply-unsupported";

    /// <summary>The target did not declare a checkpoint before a mutation.</summary>
    public const string CheckpointRequired = "share.checkpoint-required";

    /// <summary>The platform checkpoint failed before or during apply.</summary>
    public const string CheckpointFailed = "share.checkpoint-failed";

    /// <summary>The feed now serves a different game or target identity. A new record is needed
    /// instead of mutating the followed one.</summary>
    public const string FeedIdentityChanged = "share.feed-identity-changed";

    /// <summary>The installed adapter cannot safely preserve local additions.</summary>
    public const string PreserveUnsupported = "share.preserve-unsupported";

    /// <summary>Preserving local additions stopped on changed or deleted managed content, a path
    /// collision or an unknown target. Force does not bypass this refusal.</summary>
    public const string PreserveConflict = "share.preserve-conflict";
}

/// <summary>The exception every sharing refusal uses so a command can return a stable code and an
/// actionable sentence without inventing text at each call site.</summary>
public sealed class ShareException(string code, string message) : Exception(message)
{
    /// <summary>The stable <see cref="ShareCodes"/> token.</summary>
    public string Code { get; } = code;
}

/// <summary>Progress reported by an adapter while it materializes a profile. Fraction is null when
/// the work cannot be measured; the core never invents one.</summary>
public sealed record ShareProgress(string Stage, string Detail, double? Fraction = null);

/// <summary>The state tokens a share read returns; stable so a GUI branches without prose.</summary>
public static class ShareStatuses
{
    /// <summary>The applied revision is the feed's revision.</summary>
    public const string Current = "current";

    /// <summary>The feed has a newer revision.</summary>
    public const string UpdateAvailable = "update-available";

    /// <summary>A newer revision was applied.</summary>
    public const string Updated = "updated";

    /// <summary>The record is pinned and never polls.</summary>
    public const string Pinned = "pinned";

    /// <summary>A check-only run found nothing to write.</summary>
    public const string CheckOnly = "check-only";

    /// <summary>The local target was edited since the last apply.</summary>
    public const string LocalChanges = "local-changes";

    /// <summary>The feed declares an older revision than the one applied.</summary>
    public const string FeedOlder = "feed-older";

    /// <summary>The feed reused a revision number with different content.</summary>
    public const string RevisionConflict = "revision-conflict";

    /// <summary>A rollback restored an earlier stored generation.</summary>
    public const string RolledBack = "rolled-back";

    /// <summary>A newer revision declares a source prefix this record was never granted.</summary>
    public const string ConsentRequired = "consent-required";

    /// <summary>The update failed; the previous generation remains active.</summary>
    public const string Failed = "failed";

    /// <summary>A newer revision cannot be applied safely while preserving local additions:
    /// managed content changed or was deleted, a local addition collides, or the target is
    /// unknown. The previous generation remains active and force does not bypass it.</summary>
    public const string PreserveConflict = "preserve-conflict";
}
