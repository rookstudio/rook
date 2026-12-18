namespace Re.Product;

/// <summary>The Java runtime one game instance resolves to, as the Java list shows one row per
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

/// <summary>Every content profile the installed games expose.</summary>
public sealed record LauncherContentProfileList(IReadOnlyList<ContentProfile> Profiles);

/// <summary>One bounded content catalog result.</summary>
public sealed record LauncherContentPackageList(IReadOnlyList<ContentPackage> Packages);

/// <summary>The verdict of deep-verifying one content deployment. Counts cover the tracked files;
/// <see cref="Findings"/> carries only the rows that need attention, so a surface can render a
/// clean pass without filtering the whole state.</summary>
public sealed record LauncherContentDeploymentVerification(
    string InstanceId,
    bool Ok,
    string? Revision,
    int Tracked,
    int Deployed,
    int Modified,
    int Missing,
    int Unverified,
    IReadOnlyList<ContentFileState> Findings,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings);

/// <summary>One game instance's save surface as the platform save list reads it.</summary>
public sealed record LauncherSaveSetView(
    string GameId,
    string InstanceId,
    string DisplayName,
    string? GameVersion,
    int Roots,
    int Snapshots,
    string? LastSnapshotAt);

/// <summary>Every save set the installed games expose.</summary>
public sealed record LauncherSaveSetList(IReadOnlyList<LauncherSaveSetView> Sets);

/// <summary>One instance's snapshots with the game id the platform key uses.</summary>
public sealed record LauncherSaveSnapshotList(
    string GameId,
    string InstanceId,
    IReadOnlyList<SaveSnapshot> Snapshots);

/// <summary>One indexed capture, newest first. The path is local and never fetched.</summary>
public sealed record LauncherCaptureView(
    string CaptureId,
    string GameId,
    string InstanceId,
    string SourceId,
    string FileName,
    string Path,
    string MediaKind,
    long Size,
    string ModifiedUtc);

/// <summary>The bounded capture index for the current filters. An empty list is a result, not an
/// error; warnings explain skipped or unavailable roots.</summary>
public sealed record LauncherCaptureList(
    IReadOnlyList<LauncherCaptureView> Captures,
    bool Truncated,
    IReadOnlyList<string> Warnings);

/// <summary>A capture copied to a person-chosen directory.</summary>
public sealed record LauncherCaptureShareView(
    string CaptureId,
    string Source,
    string Destination,
    long Bytes);

/// <summary>One game's update policy and current answer.</summary>
public sealed record LauncherContentUpdateView(
    string GameId,
    string? InstanceId,
    string Mode,
    string? CurrentVersion,
    string? AvailableVersion,
    bool Available,
    bool Due,
    string Summary,
    string? Warning);

/// <summary>Every Rook-owned game that exposes updates.</summary>
public sealed record LauncherContentUpdateList(IReadOnlyList<LauncherContentUpdateView> Updates);

/// <summary>Every installed game that exposes a game-install update.</summary>
public sealed record LauncherGameUpdateList(IReadOnlyList<GameUpdateCheck> Updates);

/// <summary>Every version one game can install.</summary>
public sealed record LauncherGameVersionList(IReadOnlyList<GameVersionInfo> Versions);

/// <summary>The durable game-install update policy this host serves.</summary>
public sealed record LauncherGameUpdatePolicyView(bool Strict, string Summary);

/// <summary>One applied game update. <c>Updated=false</c> is a successful no-op.</summary>
public sealed record LauncherContentUpdateApplyView(
    string GameId,
    string? InstanceId,
    bool Updated,
    string? FromVersion,
    string? ToVersion,
    int Applied,
    string Summary);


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

/// <summary>One background operation the daemon hosts, as <c>rl ops list</c> reads it.</summary>
public sealed record LauncherOperationSummaryView(
    string OperationId,
    string Title,
    string Status,
    double Fraction,
    string? Stage,
    string StartedAt,
    string? CompletedAt);

/// <summary>One bounded page of operations the daemon hosts, newest first; an empty list is still
/// a successful read. The command marks a truncated view with the flat <c>Truncated</c> field.</summary>
public sealed record LauncherOperationListView(
    IReadOnlyList<LauncherOperationSummaryView> Operations,
    bool Truncated = false);
