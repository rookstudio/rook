namespace Re.Application.Doctor;

/// <summary>One independently cancellable health probe.</summary>
public interface IDoctorProbe
{
    /// <summary>Stable probe identity used in diagnostics.</summary>
    string Id { get; }

    /// <summary>Product subsystem inspected by this probe.</summary>
    DoctorArea Area { get; }

    /// <summary>Inspects current state without changing it.</summary>
    Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default);
}

/// <summary>Typed probe seam for product DB schema and durable quarantine.</summary>
public interface IProductStateDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for open intents and recovery state.</summary>
public interface IEffectJournalDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for governed metadata cache state.</summary>
public interface IMetadataCacheDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for instance descriptors and storage boundaries.</summary>
public interface IInstanceStorageDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for Java major compatibility and executable mode.</summary>
public interface IJavaRuntimeDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for mod and pack active generations.</summary>
public interface IContentGenerationDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for operating-system vault availability.</summary>
public interface ISecretVaultDoctorProbe : IDoctorProbe;

/// <summary>Typed probe seam for capacity and same-volume assumptions.</summary>
public interface IStorageCapacityDoctorProbe : IDoctorProbe;
