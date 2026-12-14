using Re.Platform;

namespace Re.Product;

/// <summary>The lifecycle states a play session can carry. They are stable strings because the
/// store, the CLI, the desktop and an external module all read the same persisted record.</summary>
public static class PlaySessionStates
{
    /// <summary>The session was created but the game process has not started yet.</summary>
    public const string Starting = "starting";

    /// <summary>The game process is running.</summary>
    public const string Running = "running";

    /// <summary>The process exited normally.</summary>
    public const string Exited = "exited";

    /// <summary>The process failed or exited non-zero.</summary>
    public const string Failed = "failed";

    /// <summary>The person or the daemon stopped the process.</summary>
    public const string Stopped = "stopped";

    /// <summary>No terminal event arrived and the process or its owner is gone.</summary>
    public const string Abandoned = "abandoned";
}

/// <summary>Who started the session, so the same game can be attributed to a launcher launch, a
/// local library launch, or an external store import.</summary>
public static class PlaySessionSources
{
    /// <summary>A supervised kernel launch through <c>LaunchWorkflow</c>.</summary>
    public const string Kernel = "kernel";

    /// <summary>A supervised local-library launch.</summary>
    public const string Library = "library";

    /// <summary>An external store or hand-off that Rook does not supervise.</summary>
    public const string External = "external";

    /// <summary>A one-time import of a legacy playtime counter.</summary>
    public const string Imported = "imported";
}

/// <summary>How a game process can be observed. The tracking mode decides whether the launch
/// boundary may write a duration at all.</summary>
public static class PlayTrackingModes
{
    /// <summary>The platform waits for the process and knows its exact duration.</summary>
    public const string Supervised = "supervised";

    /// <summary>The platform starts the process but does not wait; a pid watcher finalizes it.</summary>
    public const string Detached = "detached";

    /// <summary>The store owns the process; Rook only imports or receives playtime.</summary>
    public const string External = "external";
}

/// <summary>One begin request from a launch boundary. A caller supplies a stable session id when
/// it already has an operation id; otherwise the tracker creates one and returns it.</summary>
public sealed record PlaySessionStart(
    string GameId,
    string GameName,
    string? SessionId = null,
    string? InstanceId = null,
    string? InstanceName = null,
    string? AccountId = null,
    string? Version = null,
    string? Loader = null,
    string Source = PlaySessionSources.Kernel,
    string Tracking = PlayTrackingModes.Supervised,
    int? ProcessId = null,
    DateTimeOffset? ProcessStartedAt = null,
    DateTimeOffset? StartedAt = null,
    bool NativeRichPresence = false);

/// <summary>One terminal update. <see cref="Duration"/> is authoritative when a supervisor
/// measured the process; otherwise the tracker derives it from the timestamps.</summary>
public sealed record PlaySessionFinish(
    string State,
    DateTimeOffset? EndedAt = null,
    TimeSpan? Duration = null,
    int? ExitCode = null,
    string? Error = null,
    bool Started = true,
    bool Successful = false);

/// <summary>A persisted play session. It is both the activity record and the source row from
/// which game and instance totals are maintained.</summary>
public sealed record PlaySession(
    string SessionId,
    string GameId,
    string GameName,
    string? InstanceId,
    string? InstanceName,
    string? AccountId,
    string? Version,
    string? Loader,
    string Source,
    string Tracking,
    string State,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    long DurationSeconds,
    int? ProcessId,
    DateTimeOffset? ProcessStartedAt,
    DateTimeOffset? LastHeartbeatAt,
    int? ExitCode,
    string? Error,
    bool NativeRichPresence = false)
{
    /// <summary>True while the session is starting or running.</summary>
    public bool Running => State is PlaySessionStates.Starting or PlaySessionStates.Running;
}

/// <summary>Aggregated play time for one instance or profile.</summary>
public sealed record PlayInstanceStats(
    string InstanceId,
    string InstanceName,
    long TotalSeconds,
    int SessionCount,
    DateTimeOffset? LastPlayedAt);

/// <summary>Aggregated play time for one game. Totals are durable and do not require replaying
/// every session row.</summary>
public sealed record GameStats(
    string GameId,
    string GameName,
    long TotalSeconds,
    int SessionCount,
    DateTimeOffset? FirstPlayedAt,
    DateTimeOffset? LastPlayedAt,
    long LastSessionSeconds,
    long LongestSessionSeconds,
    IReadOnlyList<PlayInstanceStats> Instances)
{
    /// <summary>The newest live session for this game, when one is running.</summary>
    public PlaySession? CurrentSession { get; init; }
}

/// <summary>A bounded session query. An empty game id means every game; a null since means the
/// retained history.</summary>
public sealed record PlaySessionQuery(
    string? GameId = null,
    DateTimeOffset? Since = null,
    int Limit = 100,
    bool IncludeRunning = true);

/// <summary>The sessions matching one query, newest first.</summary>
public sealed record PlaySessionList(IReadOnlyList<PlaySession> Sessions);

/// <summary>The compact play-time block a game row carries into the overview and a GUI card.</summary>
public sealed record LauncherPlayGameStatsView(
    string GameId,
    long TotalSeconds,
    int SessionCount,
    DateTimeOffset? FirstPlayedAt,
    DateTimeOffset? LastPlayedAt,
    long LastSessionSeconds,
    long LongestSessionSeconds,
    IReadOnlyList<PlayInstanceStats> Instances,
    bool Running,
    long CurrentSeconds);

/// <summary>The result of exporting the local ledger.</summary>
public sealed record PlayStatsExportView(string Path, int Sessions, int Games);

/// <summary>The result of clearing the local ledger.</summary>
public sealed record PlayStatsClearView(int Sessions, int Games);

/// <summary>The whole local play-time surface: totals, today/week/month, top games and live
/// sessions. It is read-only and never touches the network.</summary>
public sealed record PlayStatsSummary(
    long TotalSeconds,
    long TodaySeconds,
    long WeekSeconds,
    long MonthSeconds,
    int GameCount,
    int SessionCount,
    IReadOnlyList<GameStats> Games,
    IReadOnlyList<PlaySession> Running);

/// <summary>Reads the durable play-time surface. The tracker is the writer; a game module or a
/// surface that only displays statistics depends on this smaller interface.</summary>
public interface IPlayStats
{
    /// <summary>The newest live session, optionally limited to one game.</summary>
    Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default);

    /// <summary>Every live session, newest first.</summary>
    Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default);

    /// <summary>The newest session that reached <see cref="PlaySessionStates.Running"/> for one
    /// game and optional instance. A session still in <see cref="PlaySessionStates.Starting"/> is
    /// the launch boundary's own in-flight operation and must not be reported as another client;
    /// a launch guard uses this method, not <see cref="RunningAsync"/>.</summary>
    Task<PlaySession?> RunningForAsync(
        string gameId, string? instanceId = null, CancellationToken ct = default);

    /// <summary>One session by id, running or retained.</summary>
    Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Sessions matching a bounded query, newest first.</summary>
    Task<PlaySessionList> SessionsAsync(
        PlaySessionQuery query, CancellationToken ct = default);

    /// <summary>Aggregated statistics for one game, or null when it has never been played.</summary>
    Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default);

    /// <summary>Every game with any play time, most recently played first.</summary>
    Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default);

    /// <summary>The summary a Home or Stats surface reads in one call.</summary>
    Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default);

    /// <summary>Finalizes live sessions whose process or owner disappeared.</summary>
    Task<int> ReconcileAsync(CancellationToken ct = default);

    /// <summary>Deletes every play-time record, including the current activity.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

/// <summary>Writes the play-time surface. A launch boundary normally calls this; a module that
/// owns an external hand-off may report a session explicitly.</summary>
public interface IPlayTracker
{
    /// <summary>Creates or returns the session for a stable id, so a retried launch does not
    /// duplicate a record.</summary>
    Task<PlaySession> BeginAsync(
        PlaySessionStart start, CancellationToken ct = default);

    /// <summary>Attaches the actual process to a detached session once the OS assigned a pid.</summary>
    Task<PlaySession?> AttachProcessAsync(
        string sessionId,
        int processId,
        DateTimeOffset? processStartedAt,
        CancellationToken ct = default);

    /// <summary>Refreshes the crash-recovery heartbeat of a live session.</summary>
    Task HeartbeatAsync(string sessionId, CancellationToken ct = default);

    /// <summary>Finalizes a session once; a second call returns the existing terminal record.</summary>
    Task<PlaySession?> FinishAsync(
        string sessionId,
        PlaySessionFinish finish,
        CancellationToken ct = default);
}

/// <summary>One watch of a game process the launcher does not supervise. <see cref="Evidence"/>
/// names the process identity to observe and <see cref="GracePeriod"/> is an optional delay after
/// the process disappears before the session is finalized.</summary>
public sealed record ExternalPlayWatch(
    PlaySessionStart Start,
    ProcessQuerySpec Evidence,
    TimeSpan? GracePeriod = null);

/// <summary>Observes and records play sessions started outside a supervised launch. The platform
/// begins a watch and stops it when the process disappears; a game module or watcher implements
/// this seam.</summary>
public interface IExternalPlaySessions
{
    /// <summary>Starts watching for one external game session and returns its session record.</summary>
    Task<PlaySession> BeginAsync(ExternalPlayWatch watch, CancellationToken ct = default);

    /// <summary>Stops one watch and finalizes its session. Returns false when the session was
    /// already stopped or unknown.</summary>
    Task<bool> StopAsync(string sessionId, CancellationToken ct = default);
}

