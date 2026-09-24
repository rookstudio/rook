namespace Re.Accounts.Minecraft;

/// <summary>Stable account provider identifiers persisted in account records.</summary>
public static class MinecraftAccountProviders
{
    /// <summary>Microsoft OAuth and Minecraft Services account.</summary>
    public const string Microsoft = "microsoft";
    /// <summary>Ely.by OAuth device-code account.</summary>
    public const string ElyBy = "elyby";
    /// <summary>Local identity with no online credentials.</summary>
    public const string Offline = "offline";
}

/// <summary>Non-secret, versioned Minecraft account metadata.</summary>
public sealed record MinecraftAccount
{
    /// <summary>Current persisted representation.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Persisted representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    /// <summary>Launcher-stable account identifier.</summary>
    public required string Id { get; init; }
    /// <summary>Stable provider identifier.</summary>
    public required string Provider { get; init; }
    /// <summary>Minecraft profile UUID.</summary>
    public required string ProfileId { get; init; }
    /// <summary>Last known Minecraft profile name.</summary>
    public required string Username { get; init; }
    /// <summary>Access credential expiry, when known.</summary>
    public DateTimeOffset? ExpiryUtc { get; init; }
    /// <summary>Opaque vault reference; never a credential value.</summary>
    public string? CredentialHandle { get; init; }

    /// <summary>Whether this identity intentionally has no online credentials.</summary>
    public bool IsOffline => string.Equals(
        Provider, MinecraftAccountProviders.Offline, StringComparison.Ordinal);
}

/// <summary>Persisted pointer to the account used by default.</summary>
public sealed record SelectedMinecraftAccount(string? AccountId)
{
    /// <summary>Current persisted representation.</summary>
    public const int CurrentSchemaVersion = 1;
    /// <summary>Persisted representation version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
}

/// <summary>Metadata-only result returned after credential maintenance.</summary>
public sealed record AccountRefreshResult(
    MinecraftAccount Account,
    bool CredentialsRotated)
{
    /// <summary>Whether old credential deletion needs a later cleanup pass.</summary>
    public bool OldCredentialCleanupPending { get; init; }
}
