namespace Re.Product;

/// <summary>The Java runtime one Minecraft instance resolves to, as the Java list shows one row per
/// instance. A row whose inspection failed carries its error instead of a runtime.</summary>
public sealed record LauncherJavaRuntimeView(
    string InstanceId,
    string Mode,
    string? Executable,
    int? RequiredMajor,
    string? Error);

/// <summary>Every instance's resolved Java runtime, the Java list's typed read.</summary>
public sealed record LauncherJavaRuntimeList(IReadOnlyList<LauncherJavaRuntimeView> Runtimes);

/// <summary>The outcome of installing a managed Java runtime: the policy it selected, the runtime
/// it confirmed, and how many reconciliation steps applied.</summary>
public sealed record LauncherJavaInstallView(
    string InstanceId,
    string Mode,
    string? Executable,
    int? RequiredMajor,
    int Applied);

/// <summary>What a modpack archive declares, without any instance or effects.</summary>
public sealed record LauncherPackView(
    string Format,
    string Name,
    string Version,
    IReadOnlyList<string> Components,
    int Downloads,
    int Overrides,
    IReadOnlyList<string> Conflicts);

/// <summary>The outcome of importing a pack into one instance. <paramref name="OperationId"/> is
/// the reconciliation operation that applied the pack; an import performed without the operation
/// workflow has no hosted id, so it omits the payload rather than naming one nobody hosts.</summary>
public sealed record LauncherPackImportView(
    string InstanceId,
    string OperationId,
    string Status,
    string Outcome,
    int Applied,
    int Skipped,
    bool Succeeded,
    IReadOnlyList<LauncherFailureView> Failed);

/// <summary>The file one instance exported as a modpack, plus the generation it came from.</summary>
public sealed record LauncherPackExportView(
    string InstanceId,
    string File,
    string Format,
    string Generation,
    int Downloads,
    int Overrides);

/// <summary>One restore point: its capture instant, file count, bytes and whether the launcher
/// recorded it automatically before a restore.</summary>
public sealed record LauncherSnapshotView(
    string SnapshotId,
    string InstanceId,
    string CreatedUtc,
    int Files,
    long Bytes,
    string? Label,
    bool Automatic);

/// <summary>Every restore point of one instance, the snapshot list's typed read.</summary>
public sealed record LauncherSnapshotList(
    string InstanceId,
    IReadOnlyList<LauncherSnapshotView> Snapshots);

/// <summary>A completed restore, including the automatic snapshot taken before it overwrote
/// anything.</summary>
public sealed record LauncherSnapshotRestoreView(
    string InstanceId,
    string SnapshotId,
    int Files,
    string SafetySnapshot);

/// <summary>A deleted restore point. Its captured bytes stay in the store until a collection
/// reclaims them.</summary>
public sealed record LauncherSnapshotDeleteView(
    string InstanceId,
    string SnapshotId,
    bool Deleted);

/// <summary>One store collection result. It is the same shape for a dry run, a confirmed sweep and
/// a clean store, so a surface reads the numbers instead of the phrasing;
/// <paramref name="NothingToCollect"/> marks the no-op case and <paramref name="Confirmed"/>
/// distinguishes a plan from a deletion.</summary>
public sealed record LauncherStoreCollectionView(
    bool Confirmed,
    int Reachable,
    int Collectable,
    long ReclaimableBytes,
    int Collected,
    long ReclaimedBytes,
    bool NothingToCollect);

/// <summary>One Sunrise instance as its list, detail and status panels read it.</summary>
public sealed record LauncherSunriseInstanceView(
    string Id,
    string Name,
    string Kind,
    string Home,
    string? Icon,
    string? Group,
    bool Selected,
    string Version,
    string? VersionLabel,
    string? Minecraft,
    string? Loader,
    string? JavaHome,
    int? MemoryMiB,
    string? JvmArguments,
    string? Window,
    long PlayedSeconds,
    long? LastPlayedMilliseconds);

/// <summary>Every Sunrise instance, the instance list's typed read.</summary>
public sealed record LauncherSunriseInstanceList(
    IReadOnlyList<LauncherSunriseInstanceView> Instances);

/// <summary>The whole Sunrise readiness snapshot: installation, build, prepared state, selected
/// instance, Play session availability and the next command.</summary>
public sealed record LauncherSunriseStatusView(
    string Installation,
    string LauncherVersion,
    string? Build,
    bool Prepared,
    string? SelectedInstanceId,
    string PlaySession,
    string? Next,
    IReadOnlyList<LauncherSunriseInstanceView> Instances);

/// <summary>One Sunrise release and how it relates to this installation.</summary>
public sealed record LauncherSunriseVersionView(
    string Tag,
    string? Name,
    string? Date,
    bool Installed,
    bool AvailableHere,
    bool Prerelease,
    bool Selected);

/// <summary>The releases a Sunrise version picker offers, plus the selected one.</summary>
public sealed record LauncherSunriseVersionList(
    IReadOnlyList<LauncherSunriseVersionView> Versions,
    string? Selected);

/// <summary>Whether Sunrise Play can use an online session, and which account it would use. The
/// id is null when the adapter can prove session availability without resolving the account.</summary>
public sealed record LauncherSunriseAccountView(
    bool OnlineReady,
    string? AccountId,
    string Message);

/// <summary>One mod file installed in a Sunrise instance.</summary>
public sealed record LauncherSunriseModView(
    string Title,
    string Slug,
    string Version,
    string Source,
    string File);

/// <summary>The mod files of one Sunrise instance.</summary>
public sealed record LauncherSunriseModList(
    string InstanceId,
    IReadOnlyList<LauncherSunriseModView> Mods);

/// <summary>The outcome of a Sunrise install, prepare or setup, with whichever paths and follow-up
/// command that operation produced.</summary>
public sealed record LauncherSunriseResultView(
    string Operation,
    string Tag,
    string? Minecraft,
    string? Directory,
    string? Resources,
    string? Next);

/// <summary>One background operation the daemon hosts, as <c>rl ops list</c> reads it.</summary>
public sealed record LauncherOperationSummaryView(
    string OperationId,
    string Title,
    string Status,
    double Fraction,
    string? Stage,
    string StartedAt,
    string? CompletedAt);

/// <summary>Every operation the daemon hosts; an empty list is still a successful read.</summary>
public sealed record LauncherOperationListView(
    IReadOnlyList<LauncherOperationSummaryView> Operations);
