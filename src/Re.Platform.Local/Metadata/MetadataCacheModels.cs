namespace Re.Platform.Local.Metadata;

/// <summary>Presence and readability of the metadata cache root, read without touching any entry.</summary>
public enum MetadataCacheRootHealth
{
    /// <summary>The root exists and its listing is readable.</summary>
    Ok,
    /// <summary>No cache root exists yet and it is rebuilt on demand.</summary>
    Absent,
    /// <summary>The root exists but its listing could not be read.</summary>
    Unreadable,
}

/// <summary>Controls whether a cache read may use expired publisher-verified metadata.</summary>
public enum MetadataCacheReadPolicy
{
    /// <summary>Returns only entries whose freshness period has not elapsed.</summary>
    FreshOnly,

    /// <summary>Allows an expired entry only when it was marked publisher-verified.
    /// This is the explicit offline fallback policy.</summary>
    AllowVerifiedStale,
}

/// <summary>One integrity-checked metadata cache result.</summary>
public sealed record MetadataCacheEntry
{
    /// <summary>The exact cached response body.</summary>
    public required byte[] Body { get; init; }

    /// <summary>UTC instant at which the entry was committed.</summary>
    public required DateTimeOffset StoredAtUtc { get; init; }

    /// <summary>UTC instant after which the entry is stale.</summary>
    public required DateTimeOffset FreshUntilUtc { get; init; }

    /// <summary>Whether the publisher integrity promise was verified before storage.</summary>
    public required bool Verified { get; init; }

    /// <summary>Whether this read used an entry past its freshness period.</summary>
    public required bool IsStale { get; init; }

    /// <summary>Lowercase SHA-256 digest of <see cref="Body"/>.</summary>
    public required string BodySha256 { get; init; }
}
