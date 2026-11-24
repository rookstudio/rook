using System.Text.Json.Serialization;

namespace Re.Accounts;

/// <summary>Stable account provider identifiers.</summary>
public static class AccountProviders
{
    /// <summary>A local identity with no remote credential.</summary>
    public const string Offline = "offline";
    /// <summary>Microsoft/Xbox identity that can issue a Minecraft Java session.</summary>
    public const string Microsoft = "microsoft";
    /// <summary>Ely.by identity that can issue a Minecraft Java session.</summary>
    public const string ElyBy = "elyby";
}

/// <summary>Non-secret, provider-neutral account metadata. A provider-specific service profile
/// lives in <see cref="Profiles"/> or the primary <see cref="ProfileId"/>; it is never required by
/// the account contract itself.</summary>
public sealed record Account
{
    /// <summary>Current persisted representation.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Persisted representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    /// <summary>Launcher-stable account identifier.</summary>
    public required string Id { get; init; }
    /// <summary>Stable provider identifier.</summary>
    public required string Provider { get; init; }
    /// <summary>Provider-visible display name: nickname, gamertag, or offline name.</summary>
    public required string Username { get; init; }
    /// <summary>Primary service profile id, when the provider exposes one.</summary>
    public string? ProfileId { get; init; }
    /// <summary>Additional service profiles keyed by the service or capability that owns them.</summary>
    public IReadOnlyDictionary<string, string>? Profiles { get; init; }
    /// <summary>Access credential expiry, when known.</summary>
    public DateTimeOffset? ExpiryUtc { get; init; }
    /// <summary>Opaque vault reference; never a credential value.</summary>
    public string? CredentialHandle { get; init; }

    /// <summary>Whether this identity intentionally has no online credentials.</summary>
    [JsonIgnore]
    public bool IsOffline => string.Equals(Provider, AccountProviders.Offline, StringComparison.Ordinal);

    /// <summary>Provider-neutral display-name spelling for new code.</summary>
    [JsonIgnore]
    public string DisplayName => Username;
}

/// <summary>Persisted selector for one consumer. The default consumer is the launcher-wide
/// fallback; a game module asks for its own consumer id.</summary>
public sealed record AccountBinding(string ConsumerId, string? AccountId)
{
    /// <summary>Current persisted representation.</summary>
    public const int CurrentSchemaVersion = 1;
    /// <summary>Persisted representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
}

/// <summary>Legacy selector retained only for migration from the former Minecraft account surface.</summary>
internal sealed record LegacySelectedAccount(string? AccountId)
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
}

/// <summary>Metadata-only result returned after credential maintenance.</summary>
public sealed record AccountRefreshResult(
    Account Account,
    bool CredentialsRotated)
{
    /// <summary>Whether old credential deletion needs a later cleanup pass.</summary>
    public bool OldCredentialCleanupPending { get; init; }
}
