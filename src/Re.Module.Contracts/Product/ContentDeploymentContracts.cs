namespace Re.Product;

/// <summary>The stable methods a deployment may use for the files it owns. The method is a hint,
/// not a promise: the engine may fall back to a copy when a link is refused, and a caller that
/// demands one method refuses with an unsupported-method code instead of silently copying.</summary>
public static class ContentDeploymentMethods
{
    /// <summary>Link when possible, copy otherwise. This is the default because it keeps a
    /// content cache and an instance from holding two copies of the same bytes.</summary>
    public const string Auto = "auto";

    /// <summary>A hard link: the target and the source share bytes and inode. Editing either
    /// changes both, so the engine never writes through a link it created.</summary>
    public const string Hardlink = "hardlink";

    /// <summary>A symbolic link to the source. The target is a link, not a copy; the engine
    /// refuses rather than copy when an explicit symbolic link cannot be created.</summary>
    public const string Symlink = "symlink";

    /// <summary>A full copy. The target owns its bytes, so editing it never touches the source.</summary>
    public const string Copy = "copy";
}

/// <summary>The stable origins a desired file may declare.</summary>
public static class ContentDeploymentOrigins
{
    /// <summary>Bytes owned by a content entry and never edited in place.</summary>
    public const string Content = "content";

    /// <summary>Bytes the game generated for this instance; always written as an owning copy.</summary>
    public const string Generated = "generated";

    /// <summary>A baseline game file the deployment must never mutate.</summary>
    public const string Game = "game";

    /// <summary>Bytes a person adopted into the ownership record. They are not part of the
    /// game's desired set, so a later plan leaves them in place instead of treating the absence
    /// from that set as a removal.</summary>
    public const string External = "external";
}

/// <summary>The stable per-target states an inspection reports. A state is evidence about one
/// path, not a promise that the file's bytes are what a game wants.</summary>
public static class ContentDeploymentStates
{
    /// <summary>The file exists and matches the recorded digest.</summary>
    public const string Deployed = "deployed";

    /// <summary>The file the record names is absent.</summary>
    public const string Missing = "missing";

    /// <summary>The file exists but its bytes differ from the record, usually a user edit.</summary>
    public const string Modified = "modified";

    /// <summary>A file under a root that no deployment record names.</summary>
    public const string Untracked = "untracked";

    /// <summary>A file exists but its bytes could not be read, or the hash budget skipped it and
    /// its metadata does not prove what it is.</summary>
    public const string Unhashed = "unhashed";

    /// <summary>Two records or two files claim the same path, or a path resolves outside its root.</summary>
    public const string Conflict = "conflict";

    /// <summary>The path is covered by an ignored prefix and is not deployment-managed.</summary>
    public const string Ignored = "ignored";

    /// <summary>A baseline game file; the engine never mutates it.</summary>
    public const string GameFile = "game-file";

    /// <summary>Bytes adopted from the instance into the ownership record. They are reported
    /// separately because they are not drift from a desired set.</summary>
    public const string External = "external";
}

/// <summary>The stable operation kinds a plan contains. <see cref="Backup"/> and
/// <see cref="Unlink"/> run before <see cref="Link"/>/<see cref="Write"/>, and
/// <see cref="Delete"/> runs last, so a target is empty before anything is created.</summary>
public static class ContentDeploymentOperationKinds
{
    /// <summary>Move a foreign or edited target into the backup area before replacing it.</summary>
    public const string Backup = "backup";

    /// <summary>Remove a target the deployment proves it owns.</summary>
    public const string Unlink = "unlink";

    /// <summary>Create the target from a source by hard link, symbolic link or copy.</summary>
    public const string Link = "link";

    /// <summary>Write the target from a source without a link; the target owns its bytes.</summary>
    public const string Write = "write";

    /// <summary>Delete a target that the deployment owns and no longer wants.</summary>
    public const string Delete = "delete";

    /// <summary>Put a recorded backup back at its target when the target is absent.</summary>
    public const string Restore = "restore";
}

/// <summary>The stable machine codes a deployment refusal carries. A surface branches on the code
/// and renders its own text; the message is advisory.</summary>
public static class ContentDeploymentErrorCodes
{
    /// <summary>The game does not implement <see cref="IContentDeployment"/>.</summary>
    public const string NoCapability = "content.deployment.no-capability";

    /// <summary>The caller did not confirm the write; nothing was touched.</summary>
    public const string ConsentRequired = "content.deployment.consent-required";

    /// <summary>The plan the caller approved is not the plan the engine would execute.</summary>
    public const string PlanMismatch = "content.deployment.plan-mismatch";

    /// <summary>A target does not resolve below its declared root.</summary>
    public const string PathEscape = "content.deployment.path-escape";

    /// <summary>Two targets are equal under the layout's case rules.</summary>
    public const string CaseCollision = "content.deployment.case-collision";

    /// <summary>A path is both a file and a parent folder of another path.</summary>
    public const string FileVsFolder = "content.deployment.file-vs-folder";

    /// <summary>Two desired entries claim the same target.</summary>
    public const string DuplicateTarget = "content.deployment.duplicate-target";

    /// <summary>The backup slot a plan needs already exists.</summary>
    public const string BackupExists = "content.deployment.backup-exists";

    /// <summary>An explicitly requested method cannot be used on this volume or platform.</summary>
    public const string UnsupportedMethod = "content.deployment.unsupported-method";

    /// <summary>Another process holds the instance's deployment lock.</summary>
    public const string Busy = "content.deployment.busy";

    /// <summary>A journal or lockfile is malformed; the engine fails closed instead of guessing.</summary>
    public const string JournalInvalid = "content.deployment.journal-invalid";

    /// <summary>The durable lockfile is malformed; nothing is overwritten.</summary>
    public const string LockfileInvalid = "content.deployment.lockfile-invalid";

    /// <summary>A desired source file is absent.</summary>
    public const string SourceMissing = "content.deployment.source-missing";

    /// <summary>Bytes read back after a write do not match the declared digest.</summary>
    public const string HashMismatch = "content.deployment.hash-mismatch";

    /// <summary>A target changed between planning and execution.</summary>
    public const string ModifiedTarget = "content.deployment.modified-target";

    /// <summary>A recorded file exists but no digest proves it is still the deployment's.</summary>
    public const string Unverified = "content.deployment.unverified";

    /// <summary>A desired file declares an origin outside <see cref="ContentDeploymentOrigins"/>.</summary>
    public const string OriginInvalid = "content.deployment.origin-invalid";
}

/// <summary>How a deployment treats several desired entries that claim the same target.
/// <see cref="Strict"/> refuses the plan, which is the default. <see cref="HighestPriorityWins"/>
/// keeps exactly one entry deterministically and reports the rest as a non-blocking conflict.</summary>
public static class ContentDeploymentConflictPolicies
{
    /// <summary>Any duplicate target is a blocking conflict; nothing is applied.</summary>
    public const string Strict = "strict";

    /// <summary>Keep one entry by priority, then owner, entry id and source path, highest or
    /// earliest first respectively; the other candidates are reported but do not block. Two
    /// candidates that agree on all four keys are still a blocking, ambiguous conflict.</summary>
    public const string HighestPriorityWins = "highest-priority-wins";
}

/// <summary>A declared root a deployment may write below. <see cref="Path"/> is absolute; the
/// engine normalizes it and never accepts a target that resolves outside it.</summary>
public sealed record ContentRoot(string Id, string Path);

/// <summary>A path below a declared root. <see cref="RelativePath"/> uses forward slashes, never
/// starts with a separator and never contains <c>.</c> or <c>..</c> components.</summary>
public sealed record ContentFileTarget(string RootId, string RelativePath);

/// <summary>One file a game wants on disk. <see cref="SourcePath"/> is an absolute, durable regular
/// file the engine may link or copy; <see cref="Sha256"/> is lowercase hex; <see cref="Origin"/> is
/// a <see cref="ContentDeploymentOrigins"/> value.</summary>
public sealed record ContentDeploymentFile(
    string EntryId,
    ContentFileTarget Target,
    string SourcePath,
    string Sha256,
    long Size,
    string Origin = "content")
{
    /// <summary>Ordering hint for <see cref="ContentDeploymentConflictPolicies.HighestPriorityWins"/>:
    /// a higher value wins a duplicate target. Defaults to zero, which is the lowest priority.</summary>
    public int Priority { get; init; }

    /// <summary>Optional owner label, compared as an ordinal string after priority. A null owner
    /// sorts before any non-empty owner, so an unnamed entry never outranks a named one.</summary>
    public string? Owner { get; init; }
}

/// <summary>A target claimed more than once, or a path the engine refuses to plan. <see
/// cref="Kind"/> is a <see cref="ContentDeploymentErrorCodes"/> value; <see cref="WinnerEntryId"/>
/// names the entry the engine would keep when it has an opinion. <see cref="Blocking"/> is true
/// unless the layout opted into a policy that resolves the conflict deterministically; a
/// non-blocking conflict is reported but does not prevent an apply.</summary>
public sealed record ContentFileConflict(
    ContentFileTarget Target,
    IReadOnlyList<string> EntryIds,
    string Kind,
    string Message,
    string? WinnerEntryId = null)
{
    /// <summary>True when the conflict prevents an apply. Defaults to true so a conflict a caller
    /// cannot interpret still fails closed.</summary>
    public bool Blocking { get; init; } = true;
}

/// <summary>Evidence about one target. <see cref="Sha256"/> is the bytes found on disk and
/// <see cref="PreviousSha256"/> the deployed digest; either is null when the budget skipped it or
/// the file could not be read.</summary>
public sealed record ContentFileState(
    ContentFileTarget Target,
    string? EntryId,
    string State,
    string? Sha256,
    string? PreviousSha256,
    string? Detail = null);

/// <summary>One ordered step a plan would take. <see cref="Reason"/> is the stable state token that
/// produced the step; <see cref="ExpectedSha256"/> is the digest the executor must verify before
/// removing or replacing a target.</summary>
public sealed record ContentOperation(
    string Kind,
    ContentFileTarget Target,
    string? EntryId,
    string Reason,
    string? ExpectedSha256 = null);

/// <summary>A preview of one apply. <see cref="PlanHash"/> identifies the exact operations, so an
/// apply can refuse a plan the caller did not see. <see cref="CanApply"/> is false when any
/// blocking conflict exists; a non-blocking conflict is reported and does not prevent an effect.</summary>
public sealed record ContentDeploymentPlan(
    string InstanceId,
    string OperationId,
    string PlanHash,
    string Method,
    bool CanApply,
    IReadOnlyList<ContentOperation> Operations,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings);

/// <summary>What an instance holds. <see cref="Revision"/> identifies the recorded file set;
/// <see cref="Method"/> is the method the last apply recorded.</summary>
public sealed record ContentDeploymentState(
    string InstanceId,
    string? Revision,
    string? Method,
    IReadOnlyList<ContentFileState> Files,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings);

/// <summary>A consented apply. <see cref="Confirmed"/> is the write confirmation.
/// <see cref="ExpectedPlanHash"/> optionally pins the exact plan the caller saw; when it is null
/// the engine replans under its lock and applies the current decision, and when it is supplied a
/// mismatch refuses before any effect. <see cref="InstanceId"/> must name the same instance as the
/// call.</summary>
public sealed record ContentDeploymentRequest(
    string InstanceId,
    bool Confirmed = false,
    string Method = ContentDeploymentMethods.Auto,
    string? ExpectedPlanHash = null);

/// <summary>A consented purge. <see cref="Force"/> also backs up files the normal purge would leave
/// alone; an edited file is still preserved in the backup area, never deleted in place.</summary>
public sealed record ContentDeploymentPurgeRequest(
    string InstanceId,
    bool Confirmed = false,
    bool Force = false);

/// <summary>The stable outcomes a recovery pass reports.</summary>
public static class ContentDeploymentRecoveryOutcomes
{
    /// <summary>There was no interrupted run.</summary>
    public const string None = "none";

    /// <summary>The interrupted effects were rolled back; the old record remains authoritative.</summary>
    public const string RolledBack = "rolled-back";

    /// <summary>The run had already written its ownership record; its effects stay committed.</summary>
    public const string Committed = "committed";
}

/// <summary>What a recovery pass found and did. Recovery is the only deployment call a host may
/// make before launch without applying a desired set; it never reads content or plan input.</summary>
public sealed record ContentDeploymentRecovery(
    string InstanceId,
    bool Recovered,
    string? OperationId,
    string Outcome,
    IReadOnlyList<string> Warnings);

/// <summary>The outcome of an apply or purge. Counts are effects that actually ran; a plan that
/// needed no step returns zero without being called unsuccessful.</summary>
public sealed record ContentDeploymentResult(
    bool Applied,
    string OperationId,
    string? Revision,
    int Linked,
    int BackedUp,
    int Removed,
    IReadOnlyList<string> Warnings);

/// <summary>One existing path to adopt as external bytes. <see cref="EntryId"/> is optional; a
/// generated stable id is used when omitted, so a caller can adopt a user edit without inventing
/// a catalog identity.</summary>
public sealed record ContentDeploymentIngestTarget(
    ContentFileTarget Target,
    string? EntryId = null);

/// <summary>A consented adoption of existing files into the ownership record. Adoption never
/// writes file bytes; it records the digest, size and timestamp it found so a later plan preserves
/// the file instead of treating it as an unowned edit.</summary>
public sealed record ContentDeploymentIngestRequest(
    string InstanceId,
    bool Confirmed = false,
    IReadOnlyList<ContentDeploymentIngestTarget>? Targets = null);

/// <summary>What an adoption recorded. <see cref="Adopted"/> counts new and refreshed records;
/// <see cref="Missing"/> names targets that were absent or unreadable and therefore not adopted.</summary>
public sealed record ContentDeploymentIngestResult(
    bool Applied,
    string OperationId,
    string? Revision,
    int Adopted,
    int Missing,
    IReadOnlyList<string> Warnings);

/// <summary>Optional adoption capability. A game exposes it on the same contribution as
/// <see cref="IContentDeployment"/> when it wants users to keep externally changed or untracked
/// files without the game's desired set deleting them on the next apply.</summary>
public interface IContentDeploymentIngest
{
    /// <summary>Stable ecosystem id, shared with <see cref="IContentDeployment.GameId"/>.</summary>
    string GameId { get; }

    /// <summary>Records existing targets as external bytes under the instance lock. It refuses
    /// without consent and never modifies a target's bytes.</summary>
    Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default);
}

/// <summary>Optional capability on a game contribution. The game supplies the desired files, roots
/// and source paths; the engine supplies ownership, planning, applying, verification, purge and
/// crash recovery. A game with instances normally also exposes <see cref="IContentGame"/> so the
/// deployment can be resolved by instance, but a single-install game may expose this alone.
/// Implementations are trusted code: the engine confines paths and never follows a link out of a
/// root, but it is not a sandbox.</summary>
public interface IContentDeployment
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Reads the instance without writing. A shallow inspection respects the hash budget;
    /// <paramref name="deep"/> re-hashes every recorded target regardless of the budget so a verify
    /// command can prove the bytes, still bounded by a file-count cap and cancellation.</summary>
    Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default);

    /// <summary>Previews the operations an apply would perform. It never writes.</summary>
    Task<ContentDeploymentPlan> PlanAsync(
        string instanceId, string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default);

    /// <summary>Applies the current plan. The engine refuses before any effect when consent is
    /// absent or a supplied plan hash does not match, and rolls back on failure or cancellation.</summary>
    Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Recovers one interrupted run under the engine lock, without applying or purging.
    /// A host calls this before launch so a half-applied instance never reaches the game.</summary>
    Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default);

    /// <summary>Removes the deployment's files, preserving edited files in the backup area and
    /// restoring recorded backups where the target is absent.</summary>
    Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default);
}
