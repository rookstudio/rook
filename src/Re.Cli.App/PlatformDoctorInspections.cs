using Re.Abi;
using Re.Application.Doctor;
using Re.Platform.Local;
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


/// <summary>Reports startup module load failures through the doctor, so a module that did not load
/// is visible in <c>rl doctor --json</c> instead of only on stderr. A clean load is informational.</summary>
internal sealed class ModuleLoadDoctorProbe(IReadOnlyList<string> errors, int moduleCount = 1)
    : IDoctorProbe
{
    /// <inheritdoc />
    public string Id => "module-load";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (errors.Count > 0)
        {
            return Task.FromResult<IReadOnlyList<DoctorFinding>>(
                errors.Select(error => new DoctorFinding(
                    DoctorCodes.ModuleLoadFailed,
                    DoctorSeverity.Warning,
                    error)).ToArray());
        }

        return Task.FromResult<IReadOnlyList<DoctorFinding>>(
        [
            moduleCount == 0
                ? new DoctorFinding(
                    DoctorCodes.ModuleLoadNone,
                    DoctorSeverity.Information,
                    "No startup modules are installed. Install a game package with "
                    + "`rl module install <package>`.")
                : new DoctorFinding(DoctorCodes.ModuleLoadOk, DoctorSeverity.Information),
        ]);
    }
}
