namespace Re.Application.Doctor;

using Re.Kernel;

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

/// <summary>Inspects unclosed kernel intents through a read-only query.</summary>
public sealed class EffectJournalDoctorProbe(IEffectJournalInspection inspection)
    : IEffectJournalDoctorProbe
{
    /// <summary>Adapts a caller-owned journal for tests and already-open application composition.</summary>
    public EffectJournalDoctorProbe(IJournal journal)
        : this(new JournalInspection(journal))
    {
    }

    /// <inheritdoc />
    public string Id => "effect-journal";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.EffectJournal;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var unclosed = await inspection.ReadUnclosedAsync(ct).ConfigureAwait(false);
        return unclosed.Count == 0
            ? [new DoctorFinding(DoctorCodes.EffectJournalOk, DoctorSeverity.Information)]
            :
            [
                new DoctorFinding(
                    DoctorCodes.EffectJournalUnclosedIntent,
                    DoctorSeverity.Error,
                    DoctorRemediations.ResolveUnclosedIntent,
                    DoctorRepairDisposition.ExplicitRecovery),
            ];
    }

    private sealed class JournalInspection(IJournal journal) : IEffectJournalInspection
    {
        public Task<IReadOnlyList<JournalEntry>> ReadUnclosedAsync(CancellationToken ct) =>
            journal.UnclosedAsync(ct);
    }
}

/// <summary>Inspects capacity without accessing product storage contents.</summary>
public sealed class StorageCapacityDoctorProbe(IStorageCapacityInspection inspection)
    : IStorageCapacityDoctorProbe
{
    /// <summary>Adapts a caller-owned realm for tests and already-open application composition.</summary>
    public StorageCapacityDoctorProbe(IRealm realm)
        : this(new RealmInspection(realm))
    {
    }

    /// <inheritdoc />
    public string Id => "storage-capacity";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.StorageCapacity;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var capacity = await inspection.ReadCapacityAsync(ct).ConfigureAwait(false);
        return capacity switch
        {
            null => [new DoctorFinding(DoctorCodes.StorageCapacityUnknown, DoctorSeverity.Warning)],
            <= 0 =>
            [
                new DoctorFinding(
                    DoctorCodes.StorageCapacityExhausted,
                    DoctorSeverity.Error,
                    DoctorRemediations.FreeOrRelocateStorage),
            ],
            _ => [new DoctorFinding(DoctorCodes.StorageCapacityOk, DoctorSeverity.Information)],
        };
    }

    private sealed class RealmInspection(IRealm realm) : IStorageCapacityInspection
    {
        public Task<long?> ReadCapacityAsync(CancellationToken ct) => realm.CapacityAsync(ct);
    }
}
