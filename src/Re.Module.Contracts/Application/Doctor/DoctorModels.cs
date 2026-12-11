namespace Re.Application.Doctor;

/// <summary>Stable machine-readable codes emitted by built-in doctor probes.</summary>
public static class DoctorCodes
{
    /// <summary>A probe could not inspect its subsystem.</summary>
    public const string ProbeFailed = "probe-failed";
    /// <summary>The effect journal contains no unclosed intent.</summary>
    public const string EffectJournalOk = "effect-journal-ok";
    /// <summary>The effect journal contains at least one unclosed intent.</summary>
    public const string EffectJournalUnclosedIntent = "effect-journal-unclosed-intent";
    /// <summary>The realm reported usable capacity.</summary>
    public const string StorageCapacityOk = "storage-capacity-ok";
    /// <summary>The realm cannot report available capacity.</summary>
    public const string StorageCapacityUnknown = "storage-capacity-unknown";
    /// <summary>The realm reported no available capacity.</summary>
    public const string StorageCapacityExhausted = "storage-capacity-exhausted";
    /// <summary>The content store and the world it serves are on different volumes, so every
    /// materialization degrades from a link to a whole-file copy.</summary>
    public const string StorageCapacityCrossVolume = "storage-capacity-cross-volume";
    /// <summary>A content-store root holds more addressed bytes than its configured soft target.</summary>
    public const string StorageTargetExceeded = "storage-target-exceeded";
    /// <summary>The product database is present with a supported, readable schema.</summary>
    public const string ProductStateOk = "product-state-ok";
    /// <summary>The product database does not exist yet, as before first use.</summary>
    public const string ProductStateAbsent = "product-state-absent";
    /// <summary>The product database schema is newer than this build supports.</summary>
    public const string ProductStateSchemaUnsupported = "product-state-schema-unsupported";
    /// <summary>The product database exists but could not be opened or read.</summary>
    public const string ProductStateUnreadable = "product-state-unreadable";
    /// <summary>The metadata cache is present and its root is readable.</summary>
    public const string MetadataCacheOk = "metadata-cache-ok";
    /// <summary>The metadata cache does not exist yet and is rebuilt on demand.</summary>
    public const string MetadataCacheAbsent = "metadata-cache-absent";
    /// <summary>The metadata cache root exists but could not be read.</summary>
    public const string MetadataCacheUnreadable = "metadata-cache-unreadable";
    /// <summary>The operating-system credential vault is reachable.</summary>
    public const string SecretVaultAvailable = "secret-vault-available";
    /// <summary>The operating-system credential vault client is not installed.</summary>
    public const string SecretVaultUnavailable = "secret-vault-unavailable";
    /// <summary>Vault availability could not be determined without touching secrets.</summary>
    public const string SecretVaultAvailabilityUnknown = "secret-vault-availability-unknown";
    /// <summary>Every instance descriptor is on the current layout with a complete install.</summary>
    public const string InstanceStorageOk = "instance-storage-ok";
    /// <summary>At least one instance descriptor is on an older storage layout.</summary>
    public const string InstanceStorageLayoutOutdated = "instance-storage-layout-outdated";
    /// <summary>At least one instance has a pending install seal from an interrupted install.</summary>
    public const string InstanceStorageInstallIncomplete = "instance-storage-install-incomplete";
    /// <summary>Every instance resolves a Java runtime with no missing explicit target.</summary>
    public const string JavaRuntimeOk = "java-runtime-ok";
    /// <summary>An instance pins an explicit Java target whose executable is absent.</summary>
    public const string JavaRuntimeExplicitTargetMissing = "java-runtime-explicit-target-missing";
    /// <summary>An instance selects managed Java and resolved a runtime, but no apply has installed
    /// it, so its desired managed runtime is pending.</summary>
    public const string JavaRuntimeManagedRuntimePending = "java-runtime-managed-runtime-pending";
    /// <summary>An instance selects managed Java but no runtime is resolved, so a selection never
    /// ran and an install would refuse.</summary>
    public const string JavaRuntimeManagedRuntimeUnresolved =
        "java-runtime-managed-runtime-unresolved";
    /// <summary>Every instance's applied content matches its desired content generation.</summary>
    public const string ContentGenerationOk = "content-generation-ok";
    /// <summary>An instance's desired content generation has not been applied yet.</summary>
    public const string ContentGenerationPending = "content-generation-pending";
    /// <summary>Every installed ecosystem module loaded cleanly.</summary>
    public const string ModuleLoadOk = "platform.module-load-ok";
    /// <summary>No startup module is installed; the base launcher is healthy but game-less.</summary>
    public const string ModuleLoadNone = "platform.module-load-none";
    /// <summary>At least one ecosystem module failed to load or was refused.</summary>
    public const string ModuleLoadFailed = "platform.module-load-failed";
    /// <summary>Every game contribution claimed a distinct ecosystem id.</summary>
    public const string GameCompositionOk = "platform.game-composition-ok";
    /// <summary>Two game sources claimed one ecosystem id; the first won and the other is hidden.</summary>
    public const string GameCompositionConflict = "platform.game-composition-conflict";
    /// <summary>Every inspected deployment matches its ownership record.</summary>
    public const string ContentDeploymentOk = "content.deploy.ok";
    /// <summary>The ownership record names a target that is absent.</summary>
    public const string ContentDeploymentMissing = "content.deploy.missing-target";
    /// <summary>A recorded target's bytes differ from the ownership record.</summary>
    public const string ContentDeploymentModified = "content.deploy.modified";
    /// <summary>Files under a deployment root are not named by the ownership record.</summary>
    public const string ContentDeploymentUntracked = "content.deploy.untracked";
    /// <summary>A recorded target could not be hashed within the inspection budget.</summary>
    public const string ContentDeploymentUnverified = "content.deploy.unverified";
    /// <summary>The deployment plan or ownership record reports a file-level conflict.</summary>
    public const string ContentDeploymentConflict = "content.conflict.file";
    /// <summary>The game's deployment could not be inspected; launch may still proceed.</summary>
    public const string ContentDeploymentInspectFailed = "content.deploy.inspect-failed";
    /// <summary>No game on this host exposes a file deployment to inspect.</summary>
    public const string ContentDeploymentNone = "content.deploy.none";
}

/// <summary>Stable machine-readable remediation codes emitted by built-in doctor probes.</summary>
public static class DoctorRemediations
{
    /// <summary>Retry the probe or inspect its owning subsystem.</summary>
    public const string RetryOrInspectSubsystem = "retry-or-inspect-subsystem";
    /// <summary>Resolve an unclosed durable intent through explicit recovery.</summary>
    public const string ResolveUnclosedIntent = "resolve-unclosed-intent";
    /// <summary>Free storage capacity or choose another supported location.</summary>
    public const string FreeOrRelocateStorage = "free-or-relocate-storage";
    /// <summary>Place the content store on the same volume as the world it serves.</summary>
    public const string RelocateStoreToWorldVolume = "relocate-store-to-world-volume";
    /// <summary>Run <c>rl storage rebalance</c> or raise the affected root's target.</summary>
    public const string RebalanceStorageTargets = "rebalance-storage-targets";
    /// <summary>Install a build that supports the newer product schema.</summary>
    public const string UpgradeToSupportedSchema = "upgrade-to-supported-schema";
    /// <summary>Rebuild the reconstructible metadata cache on next use.</summary>
    public const string RebuildMetadataCache = "rebuild-metadata-cache";
    /// <summary>Install or unlock the operating-system credential vault.</summary>
    public const string InstallOrUnlockVault = "install-or-unlock-vault";
    /// <summary>Migrate the instance to the current storage layout.</summary>
    public const string MigrateInstanceLayout = "migrate-instance-layout";
    /// <summary>Repair the instance to close an interrupted install.</summary>
    public const string RepairInstall = "repair-install";
    /// <summary>Reselect or reinstall the instance's Java runtime.</summary>
    public const string ReselectJavaRuntime = "reselect-java-runtime";
    /// <summary>Install the instance to materialize its resolved managed Java runtime.</summary>
    public const string InstallManagedJavaRuntime = "install-managed-java-runtime";
    /// <summary>Install the instance to apply its desired content generation.</summary>
    public const string ApplyDesiredContent = "apply-desired-content";
    /// <summary>Review the deployment plan and its file-level conflicts.</summary>
    public const string ReviewContentDeployment = "review-content-deployment";
    /// <summary>Run the deployment recovery/verify path before launching the game.</summary>
    public const string RecoverContentDeployment = "recover-content-deployment";
}

/// <summary>Product subsystem inspected by a doctor probe.</summary>
public enum DoctorArea
{
    /// <summary>Product database schema and component quarantine.</summary>
    ProductState,
    /// <summary>Kernel intents, outcomes, and recovery state.</summary>
    EffectJournal,
    /// <summary>Governed metadata cache integrity and freshness.</summary>
    MetadataCache,
    /// <summary>Instance descriptors and declared storage boundaries.</summary>
    InstanceStorage,
    /// <summary>Managed or discovered Java compatibility and executable mode.</summary>
    JavaRuntime,
    /// <summary>Active mod and pack generations.</summary>
    ContentGeneration,
    /// <summary>Operating-system credential vault availability.</summary>
    SecretVault,
    /// <summary>Capacity and same-volume materialization assumptions.</summary>
    StorageCapacity,
    /// <summary>Installed ecosystem modules: load failures and composition diagnostics.</summary>
    Ecosystem,
    /// <summary>Per-instance file deployment ownership, drift and conflicts.</summary>
    ContentDeployment,
}

/// <summary>Severity of a typed doctor finding.</summary>
public enum DoctorSeverity
{
    /// <summary>No action is required.</summary>
    Information,
    /// <summary>The product is degraded or may require action.</summary>
    Warning,
    /// <summary>The condition blocks a supported operation.</summary>
    Error,
}

/// <summary>Policy governing whether a finding may become an automatic repair action.</summary>
public enum DoctorRepairDisposition
{
    /// <summary>The finding is informational or has no product-managed repair.</summary>
    None,
    /// <summary>The repair changes only reconstructible product-managed state.</summary>
    ManagedState,
    /// <summary>A person must decide how to close or recover durable intent.</summary>
    ExplicitRecovery,
    /// <summary>The affected content belongs to the user and must not be overwritten.</summary>
    UserOwnedData,
    /// <summary>An indeterminate process effect must never be replayed.</summary>
    IndeterminateProcess,
}

/// <summary>A bounded probe result expressed only through stable machine codes.</summary>
/// <param name="Code">Stable finding code.</param>
/// <param name="Severity">Finding severity.</param>
/// <param name="Remediation">Stable remediation code, or null when no action exists.</param>
/// <param name="RepairDisposition">Repair safety classification.</param>
public sealed record DoctorFinding(
    string Code,
    DoctorSeverity Severity,
    string? Remediation = null,
    DoctorRepairDisposition RepairDisposition = DoctorRepairDisposition.None)
{
    /// <summary>Human-readable evidence for this finding, or null when the code speaks for itself.
    /// The value is safe to display: no credentials and no secret-bearing paths.</summary>
    public string? Message { get; init; }

    /// <summary>Structured, non-secret evidence such as a path, version or incident count. Keys
    /// are stable tokens so a surface can render them without parsing the message.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}

/// <summary>A safe diagnostic exposed to CLI and future GUI surfaces.</summary>
public sealed record DoctorDiagnostic(
    DoctorArea Area,
    string Probe,
    string Code,
    DoctorSeverity Severity,
    string? Remediation,
    DoctorRepairDisposition RepairDisposition)
{
    /// <summary>Human-readable evidence copied from the probe finding.</summary>
    public string? Message { get; init; }

    /// <summary>Structured, non-secret evidence copied from the probe finding.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}

/// <summary>Immutable result of a complete product health inspection.</summary>
public sealed record DoctorReport(
    IReadOnlyList<DoctorDiagnostic> Diagnostics,
    bool Truncated)
{
    /// <summary>Whether no error-severity findings were reported.</summary>
    public bool IsHealthy => Diagnostics.All(item => item.Severity != DoctorSeverity.Error);
}
