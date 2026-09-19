namespace Re.Application.Metadata;

/// <summary>The outcome of one governed metadata request.</summary>
public enum MetadataAuditOutcome
{
    /// <summary>The bounded response completed successfully.</summary>
    Succeeded,
    /// <summary>The request was refused before network I/O.</summary>
    Refused,
    /// <summary>The remote response violated its declared byte bound.</summary>
    InvalidBody,
    /// <summary>The operation was canceled.</summary>
    Canceled,
    /// <summary>The transport failed.</summary>
    Failed,
}

/// <summary>A sanitized metadata transport audit entry.</summary>
public sealed record MetadataAuditEvent(
    string Owner,
    string OperationId,
    string SourceId,
    string Method,
    string Resource,
    MetadataAuditOutcome Outcome,
    long? Bytes = null,
    string? Code = null);

/// <summary>Receives bounded metadata transport audit events.</summary>
public interface IMetadataAuditSink
{
    /// <summary>Records one sanitized event.</summary>
    void Record(MetadataAuditEvent auditEvent);
}

/// <summary>An audit sink that intentionally discards all events.</summary>
public sealed class NullMetadataAuditSink : IMetadataAuditSink
{
    /// <summary>Shared stateless sink.</summary>
    public static NullMetadataAuditSink Instance { get; } = new();

    private NullMetadataAuditSink()
    {
    }

    /// <inheritdoc />
    public void Record(MetadataAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
    }
}

/// <summary>Cache key and verification information for one metadata representation.</summary>
public sealed record MetadataCacheEntry(
    string SourceId,
    string ResourceKey,
    int SchemaVersion,
    string DigestAlgorithm,
    string Digest,
    long ExactBytes,
    DateTimeOffset VerifiedAt,
    DateTimeOffset FreshUntil,
    ReadOnlyMemory<byte> Content);

/// <summary>Operation-neutral metadata cache abstraction.</summary>
public interface IMetadataCache
{
    /// <summary>Reads a verified cache entry or returns null.</summary>
    Task<MetadataCacheEntry?> GetAsync(
        string sourceId,
        string resourceKey,
        CancellationToken ct = default);

    /// <summary>Atomically stores a verified cache entry.</summary>
    Task SetAsync(MetadataCacheEntry entry, CancellationToken ct = default);
}
