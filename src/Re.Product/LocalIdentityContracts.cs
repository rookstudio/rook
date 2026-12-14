namespace Re.Product;

/// <summary>One launcher-local person identity. It is product data owned by this installation,
/// never a Rook Account, a Rook ID or a game account. It carries no credentials, tokens or
/// network state, and its stable <see cref="Id"/> survives a display-name change.</summary>
/// <param name="Id">Opaque, stable identifier generated once by the implementing service. Never
/// derive it from <see cref="DisplayName"/>, a game account or a device name.</param>
/// <param name="DisplayName">Human-readable name shown by surfaces. An implementation refuses an
/// empty or whitespace-only name, control characters, or a name longer than 64 characters.</param>
/// <param name="CreatedAt">When the local identity was first created.</param>
/// <param name="UpdatedAt">When the local identity was last changed.</param>
public sealed record LocalIdentity(
    string Id,
    string DisplayName,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Reads and maintains the installation's single local identity. Implementations are
/// local-only: they never require or contact a server, and the local identity is not a game
/// account or a future Rook Account.</summary>
public interface ILocalIdentities
{
    /// <summary>The current local identity, or null before the first one has been ensured. Reads
    /// local state only and never creates or modifies it.</summary>
    Task<LocalIdentity?> CurrentAsync(CancellationToken ct = default);

    /// <summary>Returns the current local identity, creating the initial one when none exists.
    /// The operation is idempotent: an existing identity is returned unchanged and
    /// <paramref name="displayName"/> is ignored then. A supplied name must satisfy the display
    /// name rules; null asks the implementation for a local default.</summary>
    Task<LocalIdentity> EnsureAsync(string? displayName = null, CancellationToken ct = default);

    /// <summary>Changes only the display name of the current local identity, creating no
    /// replacement identity and preserving its <see cref="LocalIdentity.Id"/> and
    /// <see cref="LocalIdentity.CreatedAt"/>. A name is required and must satisfy the display
    /// name rules.</summary>
    Task<LocalIdentity> RenameAsync(string displayName, CancellationToken ct = default);
}
