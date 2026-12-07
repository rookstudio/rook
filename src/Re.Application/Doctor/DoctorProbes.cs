namespace Re.Application.Doctor;

using Re.Kernel;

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

/// <summary>Inspects capacity, per-root targets and the same-volume materialization assumption
/// without accessing product storage contents. The volume and target inspections are optional: a
/// source that cannot tell the store and world apart (a bare realm) supplies neither, and the probe
/// then reports capacity alone.</summary>
public sealed class StorageCapacityDoctorProbe : IStorageCapacityDoctorProbe
{
    private readonly IStorageCapacityInspection _inspection;
    private readonly IStorageVolumeInspection? _volume;
    private readonly IStorageTargetInspection? _targets;

    /// <summary>Creates a probe over capacity and, optionally, the same-volume answer.</summary>
    public StorageCapacityDoctorProbe(
        IStorageCapacityInspection inspection,
        IStorageVolumeInspection? volume = null)
        : this(inspection, volume, targets: null)
    {
    }

    /// <summary>Creates a probe that also reports roots above their soft capacity targets.</summary>
    public StorageCapacityDoctorProbe(
        IStorageCapacityInspection inspection,
        IStorageVolumeInspection? volume,
        IStorageTargetInspection? targets)
    {
        _inspection = inspection ?? throw new ArgumentNullException(nameof(inspection));
        _volume = volume;
        _targets = targets;
    }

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
        var capacity = await _inspection.ReadCapacityAsync(ct).ConfigureAwait(false);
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
        if (_volume is not null
            && await _volume.ReadStoreSharesWorldVolumeAsync(ct).ConfigureAwait(false) is false)
        {
            findings.Add(new DoctorFinding(
                DoctorCodes.StorageCapacityCrossVolume,
                DoctorSeverity.Warning,
                DoctorRemediations.RelocateStoreToWorldVolume)
            {
                Message = "The content store and world are on different volumes. Installs copy "
                    + "instead of sharing bytes, so they still succeed but cost more space; put "
                    + "both on one volume to deduplicate.",
            });
        }

        // A target is a placement preference, so exceeding one is a warning with an explicit
        // remediation rather than a failed doctor. The finding names the root and the numbers so
        // a surface can offer `rl storage rebalance` without parsing prose.
        if (_targets is not null)
        {
            var roots = await _targets.ReadRootUsageAsync(ct).ConfigureAwait(false);
            foreach (var root in roots)
            {
                if (root.CapacityBytes is not { } target || root.Bytes <= target)
                    continue;
                findings.Add(new DoctorFinding(
                    DoctorCodes.StorageTargetExceeded,
                    DoctorSeverity.Warning,
                    DoctorRemediations.RebalanceStorageTargets)
                {
                    Message = $"Content root '{root.Root}' holds {root.Bytes} bytes, above its "
                        + $"{target}-byte target; run 'rl storage rebalance' after reviewing the plan.",
                    Details = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["root"] = root.Root,
                        ["bytes"] = root.Bytes.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        ["targetBytes"] = target.ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                    },
                });
            }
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
