using Re.Abi;

namespace Re.Host;

/// <summary>Host-side launch secret description kept out of plugin and SDK contracts.</summary>
public sealed record LaunchSecretMaterial(
    PluginId Provider,
    ISecretVault Source,
    SecretRef Reference,
    string Placeholder,
    DateTimeOffset? ExpiryUtc = null);

/// <summary>Mints operation-scoped launch aliases without exposing the security broker itself.</summary>
public sealed class LaunchSecretBroker
{
    private readonly SecretAliasBroker _aliases;

    /// <summary>Creates the host facade over a fresh alias broker.</summary>
    public LaunchSecretBroker(TimeProvider? clock = null) =>
        _aliases = new SecretAliasBroker(clock);

    /// <summary>Creates a single-use, consumer-bound alias for one launch operation.</summary>
    public LaunchSecretLease Mint(
        LaunchSecretMaterial material,
        PluginId consumer,
        string operationId,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(material);
        var lease = _aliases.Mint(
            material.Provider,
            consumer,
            operationId,
            material.Placeholder,
            material.Source,
            material.Reference,
            lifetime);
        return new LaunchSecretLease(
            lease,
            lease.Alias,
            lease.Placeholder,
            lease.ExpiresAt,
            lease.Vault);
    }
}

/// <summary>A revocable launch alias and its operation-bound consumer vault.</summary>
public sealed class LaunchSecretLease : IDisposable
{
    private readonly IDisposable _lease;

    internal LaunchSecretLease(
        IDisposable lease,
        SecretRef alias,
        string placeholder,
        DateTimeOffset expiresAt,
        ISecretVault vault)
    {
        _lease = lease;
        Alias = alias;
        Placeholder = placeholder;
        ExpiresAt = expiresAt;
        Vault = vault;
    }

    /// <summary>The opaque alias placed in the approved process description.</summary>
    public SecretRef Alias { get; }

    /// <summary>The argument placeholder replaced only at the process boundary.</summary>
    public string Placeholder { get; }

    /// <summary>The instant after which the alias is refused.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>The consumer- and operation-bound read-only vault.</summary>
    public ISecretVault Vault { get; }

    /// <inheritdoc />
    public void Dispose() => _lease.Dispose();
}
