namespace Re.Application.Doctor;

/// <summary>Health of the durable product-state database, expressed without reading its contents.</summary>
public enum ProductStateHealth
{
    /// <summary>Present with a supported, readable schema.</summary>
    Ok,
    /// <summary>Not created yet, as before first use.</summary>
    Absent,
    /// <summary>Present but its schema is newer than this build supports.</summary>
    SchemaUnsupported,
    /// <summary>Present but could not be opened or read.</summary>
    Unreadable,
}

/// <summary>Read-only availability of the governed metadata cache root.</summary>
public enum MetadataCacheHealth
{
    /// <summary>Present and its root is readable.</summary>
    Ok,
    /// <summary>Not created yet and rebuilt on demand.</summary>
    Absent,
    /// <summary>Present but its root could not be read.</summary>
    Unreadable,
}

/// <summary>Availability of the operating-system credential vault, decided without a secret operation.</summary>
public enum SecretVaultAvailability
{
    /// <summary>The vault client is reachable.</summary>
    Available,
    /// <summary>The vault client is not installed.</summary>
    Unavailable,
    /// <summary>Availability could not be determined without touching secrets.</summary>
    Unknown,
}

/// <summary>Read-only inspection of the product-state database that never reads a component.</summary>
public interface IProductStateInspection
{
    /// <summary>Reads database presence and schema support without reading stored components.</summary>
    Task<ProductStateHealth> ReadHealthAsync(CancellationToken ct);
}

/// <summary>Read-only inspection of the metadata cache root that never reads a cache body.</summary>
public interface IMetadataCacheInspection
{
    /// <summary>Reads cache-root presence and readability without reading any entry.</summary>
    Task<MetadataCacheHealth> ReadHealthAsync(CancellationToken ct);
}

/// <summary>Read-only inspection of vault availability that never stores, uses, or deletes a secret.</summary>
public interface ISecretVaultInspection
{
    /// <summary>Reads vault-client availability without performing a secret operation.</summary>
    Task<SecretVaultAvailability> ReadAvailabilityAsync(CancellationToken ct);
}

/// <summary>Inspects the product-state database without reading any component it holds.</summary>
public sealed class ProductStateDoctorProbe(IProductStateInspection inspection)
    : IProductStateDoctorProbe
{
    /// <inheritdoc />
    public string Id => "product-state";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.ProductState;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var health = await inspection.ReadHealthAsync(ct).ConfigureAwait(false);
        return health switch
        {
            ProductStateHealth.Ok =>
                [new DoctorFinding(DoctorCodes.ProductStateOk, DoctorSeverity.Information)],
            ProductStateHealth.Absent =>
                [new DoctorFinding(DoctorCodes.ProductStateAbsent, DoctorSeverity.Information)],
            ProductStateHealth.SchemaUnsupported =>
            [
                new DoctorFinding(
                    DoctorCodes.ProductStateSchemaUnsupported,
                    DoctorSeverity.Error,
                    DoctorRemediations.UpgradeToSupportedSchema,
                    DoctorRepairDisposition.None),
            ],
            _ =>
            [
                new DoctorFinding(
                    DoctorCodes.ProductStateUnreadable,
                    DoctorSeverity.Error,
                    DoctorRemediations.RetryOrInspectSubsystem,
                    DoctorRepairDisposition.None),
            ],
        };
    }
}

/// <summary>Inspects the metadata cache root without reading any entry it holds.</summary>
public sealed class MetadataCacheDoctorProbe(IMetadataCacheInspection inspection)
    : IMetadataCacheDoctorProbe
{
    /// <inheritdoc />
    public string Id => "metadata-cache";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.MetadataCache;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var health = await inspection.ReadHealthAsync(ct).ConfigureAwait(false);
        return health switch
        {
            MetadataCacheHealth.Ok =>
                [new DoctorFinding(DoctorCodes.MetadataCacheOk, DoctorSeverity.Information)],
            MetadataCacheHealth.Absent =>
                [new DoctorFinding(DoctorCodes.MetadataCacheAbsent, DoctorSeverity.Information)],
            _ =>
            [
                new DoctorFinding(
                    DoctorCodes.MetadataCacheUnreadable,
                    DoctorSeverity.Warning,
                    DoctorRemediations.RebuildMetadataCache,
                    DoctorRepairDisposition.ManagedState),
            ],
        };
    }
}

/// <summary>Inspects operating-system vault availability without ever touching a stored secret.</summary>
public sealed class SecretVaultDoctorProbe(ISecretVaultInspection inspection)
    : ISecretVaultDoctorProbe
{
    /// <inheritdoc />
    public string Id => "secret-vault";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.SecretVault;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var availability = await inspection.ReadAvailabilityAsync(ct).ConfigureAwait(false);
        return availability switch
        {
            SecretVaultAvailability.Available =>
                [new DoctorFinding(DoctorCodes.SecretVaultAvailable, DoctorSeverity.Information)],
            SecretVaultAvailability.Unavailable =>
            [
                new DoctorFinding(
                    DoctorCodes.SecretVaultUnavailable,
                    DoctorSeverity.Warning,
                    DoctorRemediations.InstallOrUnlockVault,
                    DoctorRepairDisposition.None),
            ],
            _ =>
                [new DoctorFinding(
                    DoctorCodes.SecretVaultAvailabilityUnknown, DoctorSeverity.Information)],
        };
    }
}

/// <summary>Inspects the live game-status composition for ids claimed by two sources. A duplicate
/// is a composition fault: the registry keeps the first card and a surface would otherwise hide the
/// second without a diagnostic.</summary>
public sealed class GameCompositionDoctorProbe(Re.Product.IGameStatusRegistry games)
    : IDoctorProbe
{
    /// <inheritdoc />
    public string Id => "game-composition";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(games);
        _ = await games.ListAsync(ct).ConfigureAwait(false);
        var conflicts = games.ListConflicts();
        if (conflicts.Count == 0)
            return [new DoctorFinding(DoctorCodes.GameCompositionOk, DoctorSeverity.Information)];
        return
        [
            .. conflicts.Select(conflict => new DoctorFinding(
                DoctorCodes.GameCompositionConflict,
                DoctorSeverity.Error,
                DoctorRemediations.RetryOrInspectSubsystem,
                DoctorRepairDisposition.None)
            {
                Message = $"Game id '{conflict.Id}' is claimed by {conflict.Winner} and "
                    + $"{conflict.Loser}; the first registration is shown.",
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["game"] = conflict.Id,
                    ["winner"] = conflict.Winner,
                    ["loser"] = conflict.Loser,
                },
            }),
        ];
    }
}
