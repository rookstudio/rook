using Re.Abi;
using Re.Application.Doctor;
using Re.Eco.Minecraft.Instances;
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

/// <summary>Adapts the Minecraft ecosystem's read-only instance health projection to the application
/// doctor's neutral inventory port. Lives in the composition root because only it sees both the
/// application seam and the ecosystem's internal descriptor. The doctor stays ignorant of Minecraft's
/// component shape; it receives only derived, ecosystem-neutral health facts.</summary>
internal sealed class MinecraftInstanceInventoryInspection(IStore store)
    : IInstanceInventoryInspection
{
    private readonly MinecraftInstanceHealthInspector _inspector =
        new(store ?? throw new ArgumentNullException(nameof(store)));

    /// <inheritdoc />
    public async Task<IReadOnlyList<EcosystemInstanceHealth>> ReadAsync(CancellationToken ct)
    {
        var instances = await _inspector.ReadAsync(ct).ConfigureAwait(false);
        return instances.Select(instance => new EcosystemInstanceHealth(
            instance.InstanceId,
            instance.LayoutOutdated,
            instance.InstallIncomplete,
            instance.ContentPending,
            instance.ExplicitJavaTargetMissing,
            instance.ManagedJavaRuntimePending,
            instance.ManagedJavaRuntimeUnresolved)).ToArray();
    }
}
