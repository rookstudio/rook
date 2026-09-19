using Re.Application.Doctor;
using Re.Platform.Local;
using Re.Platform.Local.Metadata;
using Re.Platform.Local.Secrets;

namespace Re.Cli.App;

/// <summary>Adapts the platform product-state health read to the application doctor port. Lives in the
/// composition root because only it references both the application seam and the platform store.</summary>
internal sealed class ProductStateInspection(string storePath) : IProductStateInspection
{
    private readonly string _storePath =
        !string.IsNullOrWhiteSpace(storePath)
            ? storePath
            : throw new ArgumentException("A product store path is required.", nameof(storePath));

    /// <inheritdoc />
    public Task<ProductStateHealth> ReadHealthAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var health = SqliteAppStore.InspectHealth(_storePath) switch
        {
            ProductStoreHealth.Ok => ProductStateHealth.Ok,
            ProductStoreHealth.Absent => ProductStateHealth.Absent,
            ProductStoreHealth.SchemaUnsupported => ProductStateHealth.SchemaUnsupported,
            _ => ProductStateHealth.Unreadable,
        };
        return Task.FromResult(health);
    }
}

/// <summary>Adapts the platform metadata-cache root health read to the application doctor port.</summary>
internal sealed class MetadataCacheInspection(string cacheRoot) : IMetadataCacheInspection
{
    private readonly string _cacheRoot =
        !string.IsNullOrWhiteSpace(cacheRoot)
            ? cacheRoot
            : throw new ArgumentException("A metadata cache root is required.", nameof(cacheRoot));

    /// <inheritdoc />
    public Task<MetadataCacheHealth> ReadHealthAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var health = LocalMetadataCache.InspectHealth(_cacheRoot) switch
        {
            MetadataCacheRootHealth.Ok => MetadataCacheHealth.Ok,
            MetadataCacheRootHealth.Absent => MetadataCacheHealth.Absent,
            _ => MetadataCacheHealth.Unreadable,
        };
        return Task.FromResult(health);
    }
}

/// <summary>Adapts the platform vault-client availability read to the application doctor port. It
/// resolves the client on PATH and never performs a secret operation.</summary>
internal sealed class SecretVaultInspection : ISecretVaultInspection
{
    /// <inheritdoc />
    public Task<SecretVaultAvailability> ReadAvailabilityAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var availability = SecretServiceVault.InspectAvailability() switch
        {
            VaultClientAvailability.Available => SecretVaultAvailability.Available,
            VaultClientAvailability.Unavailable => SecretVaultAvailability.Unavailable,
            _ => SecretVaultAvailability.Unknown,
        };
        return Task.FromResult(availability);
    }
}
