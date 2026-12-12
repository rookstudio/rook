namespace Re.Product;

/// <summary>The stable policy modes a managed content update may use. A game that does not
/// implement <see cref="IContentUpdate"/> has its content left untouched by the platform.</summary>
public static class ContentUpdateModes
{
    /// <summary>Only an explicit <c>rl updates apply</c> or <c>rl updates run</c> updates.</summary>
    public const string Manual = "manual";

    /// <summary>Check and apply before this game is launched.</summary>
    public const string OnLaunch = "on-launch";

    /// <summary>Check before launch and let the daemon/background runner pick it up; still obeys the
    /// window unless the game is high-priority.</summary>
    public const string Always = "always";

    /// <summary>Check before launch and bypass the window. Reserved for a person who wants the
    /// update before anything else.</summary>
    public const string HighPriority = "high-priority";
}

/// <summary>The durable setting keys the update workflow reads. They live in the contract so the
/// application layer never links the CLI's product-settings assembly.</summary>
public static class ContentUpdateSettingKeys
{
    /// <summary>Per-game policies as a JSON object keyed by game id.</summary>
    public const string Policies = "updates.policies";

    /// <summary>Maximum games one run may update at once, 1–4.</summary>
    public const string MaxConcurrency = "updates.max-concurrency";

    /// <summary>Durable per-game/instance check results, bounded by the workflow's short lifetime.
    /// A cached check is evidence from the last adapter call, not a fresh provider answer.</summary>
    public const string CheckCache = "updates.check-cache";
}

/// <summary>The stable codes an update policy or adapter failure carries.</summary>
public static class ContentUpdateErrorCodes
{
    /// <summary>No installed game exposes <see cref="IContentUpdate"/>.</summary>
    public const string NoCapability = "updates.unavailable";

    /// <summary>No game was named and several expose updates.</summary>
    public const string AmbiguousGame = "updates.ambiguous-game";

    /// <summary>The game is owned by an external store, so Rook never mutates it.</summary>
    public const string NotOwned = "updates.not-owned";

    /// <summary>The named instance does not exist or no instance is selected.</summary>
    public const string NoInstance = "updates.no-instance";

    /// <summary>The policy mode, window or cap is invalid.</summary>
    public const string InvalidPolicy = "updates.invalid-policy";

    /// <summary>An automatic update was due outside its allowed window.</summary>
    public const string WindowClosed = "updates.window-closed";

    /// <summary>The caller did not explicitly confirm an apply.</summary>
    public const string ConfirmationRequired = "updates.confirmation";

    /// <summary>The update check failed in the game adapter.</summary>
    public const string CheckFailed = "updates.check-failed";

    /// <summary>The adapter refused or failed to apply the update.</summary>
    public const string ApplyFailed = "updates.apply-failed";

    /// <summary>The policy does not make this operation automatic.</summary>
    public const string NotDue = "updates.not-due";
}

/// <summary>A typed update refusal or failure.</summary>
public sealed class ContentUpdateException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="ContentUpdateErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>One game's durable update policy. A null window means any time; both endpoints use
/// <c>HH:mm</c> in local time and a window may wrap midnight. The mode and window are stored per
/// game; the concurrency cap is global because it bounds one launcher's fetches.</summary>
public sealed record ContentUpdatePolicy(
    string Mode = ContentUpdateModes.Manual,
    string? WindowStart = null,
    string? WindowEnd = null)
{
    /// <summary>The policy a game gets before anyone changes it.</summary>
    public static ContentUpdatePolicy Default { get; } = new();
}

/// <summary>One game's current update answer. <see cref="Changes"/> is a bounded, display-safe list
/// of the items that would move; the platform never adds update rules of its own.</summary>
public sealed record ContentUpdateCheck(
    string GameId,
    string? InstanceId,
    string? CurrentVersion,
    string? AvailableVersion,
    bool Available,
    string Summary,
    IReadOnlyList<string> Changes);

/// <summary>One explicit or policy-driven apply. The platform validates ownership, policy and
/// confirmation; the game owns the actual content mutation and consent model.</summary>
public sealed record ContentUpdateApplyRequest(
    string GameId,
    string? InstanceId = null,
    bool Confirmed = false);

/// <summary>What one apply changed. <see cref="Updated"/> is false when the adapter found nothing
/// to move, which is a successful no-op rather than an error.</summary>
public sealed record ContentUpdateResult(
    string GameId,
    string? InstanceId,
    bool Updated,
    string? FromVersion,
    string? ToVersion,
    int Applied,
    string Summary,
    IReadOnlyList<string> Changes);

/// <summary>Coarse progress from a game-owned update. The platform does not invent stages or
/// fractions; an adapter reports only what it knows.</summary>
public sealed record ContentUpdateProgress(
    string Stage,
    double? Fraction = null,
    long? Done = null,
    long? Total = null);

/// <summary>A game's optional managed-content-update capability. It is implemented on the same
/// <see cref="IGameStatus"/> contribution as content, saves, diagnostics and captures, so a game
/// keeps one registration and one identity. The platform enforces ownership and policy; the game
/// owns the mutation.</summary>
public interface IContentUpdate
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Checks local desired state against the game's update source. A null instance asks
    /// the adapter to use its selected/default instance. The check must not mutate durable state.</summary>
    Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default);

    /// <summary>Applies the update the check described. The caller has already verified ownership,
    /// policy and consent; the adapter still enforces its own source and write rules.</summary>
    Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>The result of a launch-time policy gate. <see cref="Attempted"/> distinguishes "no policy"
/// from "checked and nothing to do"; a warning never blocks the launch by itself.</summary>
public sealed record ContentUpdateGate(
    bool Attempted,
    bool Updated,
    string? Warning = null,
    string? FromVersion = null,
    string? ToVersion = null);

/// <summary>The narrow settings seam the update workflow needs. It keeps the application layer free
/// of the CLI's full product-settings surface; the host adapter reads and writes the durable keys.</summary>
public interface IContentUpdatePolicySettings
{
    /// <summary>Reads one effective setting value.</summary>
    Task<string> ReadAsync(string key, CancellationToken ct = default);

    /// <summary>Writes one setting value after the host's normal validation.</summary>
    Task WriteAsync(string key, string value, CancellationToken ct = default);
}

/// <summary>The platform seam a game's launch path calls before starting a Rook-owned game. The
/// implementation reads the durable policy, checks the window, asks the game to update when due and
/// returns a warning rather than turning an unavailable update into a failed launch.</summary>
public interface IContentUpdateGate
{
    /// <summary>Runs the policy gate for one game/instance. It never throws for an adapter failure;
    /// the failure travels in <see cref="ContentUpdateGate.Warning"/> so the launch can continue.</summary>
    Task<ContentUpdateGate> PrepareLaunchAsync(
        string gameId,
        string? instanceId,
        CancellationToken ct = default);
}

/// <summary>One row of the update surface: the policy, the last check (when requested), and whether
/// the policy currently makes the game due.</summary>
public sealed record ContentUpdateStatus(
    string GameId,
    string? InstanceId,
    string Mode,
    string? CurrentVersion,
    string? AvailableVersion,
    bool Available,
    bool Due,
    string Summary,
    string? Warning = null);
