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

/// <summary>Inspects capacity and the same-volume materialization assumption without accessing
/// product storage contents. The volume inspection is optional: a source that cannot tell the store
/// and world apart (a bare realm) supplies none, and the probe then reports capacity alone.</summary>
public sealed class StorageCapacityDoctorProbe(
    IStorageCapacityInspection inspection,
    IStorageVolumeInspection? volume = null)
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
        var findings = new List<DoctorFinding>
        {
            capacity switch
            {
                null => new DoctorFinding(
                    DoctorCodes.StorageCapacityUnknown, DoctorSeverity.Warning),
                <= 0 => new DoctorFinding(
                    DoctorCodes.StorageCapacityExhausted,
                    DoctorSeverity.Error,
                    DoctorRemediations.FreeOrRelocateStorage),
                _ => new DoctorFinding(DoctorCodes.StorageCapacityOk, DoctorSeverity.Information),
            },
        };

        // A cross-volume store silently degrades every link to a copy; an undeterminable answer
        // (null) is left unreported rather than guessed at, so the finding only appears when a
        // volume boundary is actually observed.
        if (volume is not null
            && await volume.ReadStoreSharesWorldVolumeAsync(ct).ConfigureAwait(false) is false)
        {
            findings.Add(new DoctorFinding(
                DoctorCodes.StorageCapacityCrossVolume,
                DoctorSeverity.Warning,
                DoctorRemediations.RelocateStoreToWorldVolume));
        }

        return findings;
    }

    private sealed class RealmInspection(IRealm realm) : IStorageCapacityInspection
    {
        public Task<long?> ReadCapacityAsync(CancellationToken ct) => realm.CapacityAsync(ct);
    }
}

/// <summary>A neutral, read-only health projection of one ecosystem instance. It carries only derived
/// facts a product doctor interprets, so the application stays ignorant of any ecosystem's component
/// shape.</summary>
/// <param name="InstanceId">The instance's stable id within its ecosystem.</param>
/// <param name="LayoutOutdated">The stored layout is older than the ecosystem's current one.</param>
/// <param name="InstallIncomplete">A prior install was interrupted and left a pending seal.</param>
/// <param name="ContentPending">Desired content has not been applied to the instance yet.</param>
/// <param name="ExplicitJavaTargetMissing">A pinned explicit Java target is absent on disk.</param>
/// <param name="ManagedJavaRuntimePending">The instance selects managed Java and resolved a runtime
/// that no apply has installed yet.</param>
/// <param name="ManagedJavaRuntimeUnresolved">The instance selects managed Java but no runtime is
/// resolved, so a selection never ran.</param>
public sealed record EcosystemInstanceHealth(
    string InstanceId,
    bool LayoutOutdated,
    bool InstallIncomplete,
    bool ContentPending,
    bool ExplicitJavaTargetMissing,
    bool ManagedJavaRuntimePending = false,
    bool ManagedJavaRuntimeUnresolved = false);

/// <summary>Read-only inspection over an ecosystem's durable instance descriptors. It reads derived
/// health only and never plans, stages, opens the network, or writes durable state.</summary>
public interface IInstanceInventoryInspection
{
    /// <summary>Projects every durable instance to its neutral health snapshot.</summary>
    Task<IReadOnlyList<EcosystemInstanceHealth>> ReadAsync(CancellationToken ct);
}

/// <summary>Inspects instance descriptors and declared storage for outdated layouts and interrupted
/// installs, aggregating one finding per condition across all instances.</summary>
public sealed class InstanceStorageDoctorProbe(IInstanceInventoryInspection inspection)
    : IInstanceStorageDoctorProbe
{
    /// <inheritdoc />
    public string Id => "instance-storage";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.InstanceStorage;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var instances = await inspection.ReadAsync(ct).ConfigureAwait(false);
        var findings = new List<DoctorFinding>();
        if (instances.Any(instance => instance.LayoutOutdated))
            findings.Add(new DoctorFinding(
                DoctorCodes.InstanceStorageLayoutOutdated,
                DoctorSeverity.Warning,
                DoctorRemediations.MigrateInstanceLayout,
                DoctorRepairDisposition.UserOwnedData));
        if (instances.Any(instance => instance.InstallIncomplete))
            findings.Add(new DoctorFinding(
                DoctorCodes.InstanceStorageInstallIncomplete,
                DoctorSeverity.Warning,
                DoctorRemediations.RepairInstall,
                DoctorRepairDisposition.ExplicitRecovery));
        return findings.Count == 0
            ? [new DoctorFinding(DoctorCodes.InstanceStorageOk, DoctorSeverity.Information)]
            : findings;
    }
}

/// <summary>Inspects Java compatibility and executable mode without discovering or launching a
/// runtime: it reports a pinned explicit target that is absent on disk and the managed-runtime
/// install state, aggregating one finding per condition across all instances, and nothing that needs
/// the network.</summary>
public sealed class JavaRuntimeDoctorProbe(IInstanceInventoryInspection inspection)
    : IJavaRuntimeDoctorProbe
{
    /// <inheritdoc />
    public string Id => "java-runtime";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.JavaRuntime;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var instances = await inspection.ReadAsync(ct).ConfigureAwait(false);
        var findings = new List<DoctorFinding>();
        if (instances.Any(instance => instance.ExplicitJavaTargetMissing))
            findings.Add(new DoctorFinding(
                DoctorCodes.JavaRuntimeExplicitTargetMissing,
                DoctorSeverity.Warning,
                DoctorRemediations.ReselectJavaRuntime,
                DoctorRepairDisposition.None));
        // A resolved-but-unapplied managed runtime is reconstructible product-managed state an
        // install materializes; a managed selection that never resolved needs a network selection
        // first, so an install alone would refuse — its remediation must not point at install.
        if (instances.Any(instance => instance.ManagedJavaRuntimePending))
            findings.Add(new DoctorFinding(
                DoctorCodes.JavaRuntimeManagedRuntimePending,
                DoctorSeverity.Warning,
                DoctorRemediations.InstallManagedJavaRuntime,
                DoctorRepairDisposition.ManagedState));
        if (instances.Any(instance => instance.ManagedJavaRuntimeUnresolved))
            findings.Add(new DoctorFinding(
                DoctorCodes.JavaRuntimeManagedRuntimeUnresolved,
                DoctorSeverity.Warning,
                DoctorRemediations.ReselectJavaRuntime,
                DoctorRepairDisposition.None));
        return findings.Count == 0
            ? [new DoctorFinding(DoctorCodes.JavaRuntimeOk, DoctorSeverity.Information)]
            : findings;
    }
}

/// <summary>Inspects active mod and pack generations for desired content that has not been applied,
/// deciding it from durable revisions without planning or fetching.</summary>
public sealed class ContentGenerationDoctorProbe(IInstanceInventoryInspection inspection)
    : IContentGenerationDoctorProbe
{
    /// <inheritdoc />
    public string Id => "content-generation";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.ContentGeneration;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        var instances = await inspection.ReadAsync(ct).ConfigureAwait(false);
        return instances.Any(instance => instance.ContentPending)
            ?
            [
                new DoctorFinding(
                    DoctorCodes.ContentGenerationPending,
                    DoctorSeverity.Warning,
                    DoctorRemediations.ApplyDesiredContent,
                    DoctorRepairDisposition.ManagedState),
            ]
            : [new DoctorFinding(DoctorCodes.ContentGenerationOk, DoctorSeverity.Information)];
    }
}
