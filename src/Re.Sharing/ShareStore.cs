using Re.Abi;
using Re.Product.Sharing;

namespace Re.Sharing;

/// <summary>Whether a durable share record is one this machine publishes or one it follows.</summary>
public enum ShareRole
{
    /// <summary>Captured from a local target and published by this launcher.</summary>
    Owned,

    /// <summary>Imported from a code or feed and materialized locally.</summary>
    Followed,
}

/// <summary>One applied generation, retained for an audit trail and a later rollback. The snapshot
/// is the canonical document with attachment data replaced by the blob digests; a row written by
/// an earlier build may not carry one, in which case that generation is not rollbackable.</summary>
public sealed record ShareAppliedRevision(
    int Revision,
    string RevisionId,
    string? LocalTarget,
    DateTimeOffset AppliedAt)
{
    /// <summary>The generation as it was applied. Null on a legacy row that only stored the
    /// revision number and id.</summary>
    public ShareProfileDocument? Document { get; init; }

    /// <summary>The platform checkpoint taken immediately before this generation was applied, or
    /// null when the target declared no checkpoint or the row predates checkpointing.</summary>
    public string? CheckpointId { get; init; }
}

/// <summary>The durable record behind one shared profile. It stores the canonical document with
/// attachment bytes stripped (the blob store owns those), plus the linkage to the local instance
/// and the consent a follow granted so an automatic update does not re-ask on every check.</summary>
[Component(ComponentId, SchemaVersion)]
public sealed record ShareRecord
{
    /// <summary>The component kind the host registers.</summary>
    public const string ComponentId = "re.sharing/profile";

    /// <summary>The schema this build writes. Optional properties may be added without a bump so
    /// existing rows keep loading; removing one needs a migration instead of a version bump that
    /// would quarantine the old record.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The profile id, also the store entity id.</summary>
    public required string Id { get; init; }

    /// <summary>The name this machine shows and resolves; an import may rename it without touching
    /// the published document's own name.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Owned or followed.</summary>
    public required ShareRole Role { get; init; }

    /// <summary>The canonical profile document with attachment data omitted.</summary>
    public required ShareProfileDocument Document { get; init; }

    /// <summary>The game-owned local target the profile is materialized into, or null for an
    /// owned record that was never applied (capture only reads the source target).</summary>
    public string? LocalTarget { get; init; }

    /// <summary>The local target's display name at the last apply.</summary>
    public string? LocalTargetName { get; init; }

    /// <summary>The platform target kind token (<c>instance</c>, <c>profile</c> or <c>global</c>)
    /// observed at the last apply. A feed that would move this record to another kind is refused
    /// instead of silently changing what the followed target means.</summary>
    public string? TargetKind { get; init; }

    /// <summary>A file path or http(s) URL that serves the newest code for this profile, or null
    /// when the profile is a one-shot snapshot.</summary>
    public string? Feed { get; init; }

    /// <summary><c>pinned</c> never auto-updates; <c>track</c> follows <see cref="Feed"/>.</summary>
    public string Policy { get; init; } = PolicyNames.Pinned;

    /// <summary>Whether the background timer may apply a newer revision without a person running
    /// an update. Off by default, so following a feed only checks until the user opts in.</summary>
    public bool AutoApply { get; init; }

    /// <summary>Whether updates preserve genuine local additions (extra packages) while keeping
    /// publisher-managed content exact. Explicit per-received-profile opt-in; off by default.
    /// Conflicts with managed edits, collisions or an unknown target stop and force never
    /// bypasses them.</summary>
    public bool PreserveLocalAdditions { get; init; }

    /// <summary>The adapter fingerprint of managed state at the last apply, used to detect local
    /// edits before an automatic update.</summary>
    public string? Fingerprint { get; init; }

    /// <summary><c>code</c>, <c>file</c> or <c>url</c>.</summary>
    public string SourceKind { get; init; } = "code";

    /// <summary>Legacy schema-1 flag. Older builds stored a single bit meaning "every source this
    /// document declared at import". New writes leave it false; <see cref="ConsentSourcePrefixes"/>
    /// is authoritative and a prefix added by a later revision is not covered by this bit.</summary>
    public bool ConsentSources { get; init; }

    /// <summary>The exact source prefixes this record may reach. A later revision that declares a
    /// new prefix is reported as consent-required until the caller grants it.</summary>
    public IReadOnlyList<string> ConsentSourcePrefixes { get; init; } = [];

    /// <summary>Whether the follow already consented to local writes.</summary>
    public bool ConsentWrite { get; init; }

    /// <summary>Whether the follow already consented to user-owned files.</summary>
    public bool ConsentUserData { get; init; }

    /// <summary>Whether the follow already consented to replacing existing files.</summary>
    public bool ConsentReplace { get; init; }

    /// <summary>Whether an owner capture included user-owned files; a refresh repeats the same
    /// choice rather than silently adding or dropping configs.</summary>
    public bool IncludeUserFiles { get; init; }

    /// <summary>Manifest entry ids a follow chose to include, or empty for every entry.</summary>
    public IReadOnlyList<string> Include { get; init; } = [];

    /// <summary>Manifest entry ids a follow chose to skip, or empty for none.</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];

    /// <summary>A non-fatal warning from the most recent capture, such as missing local mods or
    /// user files the adapter deliberately could not include.</summary>
    public string? CaptureWarning { get; init; }

    /// <summary>When this machine first recorded the profile.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the record last changed.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>The last time a feed check ran, or null when it never did.</summary>
    public DateTimeOffset? LastCheckedAt { get; init; }

    /// <summary>The last feed or apply failure, cleared by a successful apply.</summary>
    public string? LastError { get; init; }

    /// <summary>The revision id written to <see cref="PublishedPath"/> most recently.</summary>
    public string? PublishedRevisionId { get; init; }

    /// <summary>The file an owner last published to, or null.</summary>
    public string? PublishedPath { get; init; }

    /// <summary>The applied generations, newest last, bounded to the last twenty.</summary>
    public IReadOnlyList<ShareAppliedRevision> History { get; init; } = [];
}

/// <summary>The two update policies a record can carry.</summary>
public static class PolicyNames
{
    /// <summary>Reproduce the exact imported revision; never poll a feed.</summary>
    public const string Pinned = "pinned";

    /// <summary>Poll the feed and apply newer revisions under the consent recorded at follow time.</summary>
    public const string Track = "track";
}

/// <summary>The durable side of sharing. Reads are sorted by name so lists are deterministic; the
/// profile id is the entity id, so importing the same profile twice updates one record rather than
/// creating a second local twin.</summary>
public sealed class ShareStore(IStore store)
{
    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Reads one record by profile id.</summary>
    public Task<ShareRecord?> GetAsync(string profileId, CancellationToken ct = default) =>
        _store.GetAsync<ShareRecord>(Entity(profileId), ct);

    /// <summary>Reads every record, ordered by display name.</summary>
    public async Task<IReadOnlyList<ShareRecord>> ListAsync(CancellationToken ct = default)
    {
        var records = new List<ShareRecord>();
        await foreach (var (_, record) in _store.QueryAsync<ShareRecord>(ct).ConfigureAwait(false))
            records.Add(record);
        return records
            .OrderBy(record => string.IsNullOrEmpty(record.Name)
                ? record.Document.Name
                : record.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(record => record.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Writes one record atomically through the host's component store.</summary>
    public Task SaveAsync(ShareRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return _store.SetAsync(Entity(record.Id), record, ct);
    }

    /// <summary>Deletes one record; the local instance or profile is deliberately untouched.</summary>
    public Task<bool> DeleteAsync(string profileId, CancellationToken ct = default) =>
        _store.DeleteAsync<ShareRecord>(Entity(profileId), ct);

    private static EntityRef Entity(string profileId) =>
        new(ShareRecord.ComponentId, profileId);
}
