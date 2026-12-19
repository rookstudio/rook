namespace Re.Product;

/// <summary>The stable codes a diagnostic failure carries. A surface branches on these tokens;
/// the message is for a person and may improve.</summary>
public static class DiagnosticErrorCodes
{
    /// <summary>No installed game exposes <see cref="IDiagnostics"/>.</summary>
    public const string NoCapability = "diagnostics.unavailable";

    /// <summary>No game was named and more than one exposes diagnostics.</summary>
    public const string AmbiguousGame = "diagnostics.ambiguous-game";

    /// <summary>The named instance is not known to the game.</summary>
    public const string NoInstance = "diagnostics.no-instance";

    /// <summary>The requested source id is not declared for that instance.</summary>
    public const string NoSource = "diagnostics.no-source";

    /// <summary>The request is outside the bounded contract, such as a bad tail length.</summary>
    public const string InvalidRequest = "diagnostics.invalid-request";

    /// <summary>The game returned a report that does not match the request.</summary>
    public const string InvalidReport = "diagnostics.invalid-report";

    /// <summary>A source could not be read; the report may still contain other findings.</summary>
    public const string SourceUnreadable = "diagnostics.source-unreadable";
}

/// <summary>A typed diagnostic refusal or failure.</summary>
public sealed class DiagnosticException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code, one of <see cref="DiagnosticErrorCodes"/>.</summary>
    public string Code { get; } = code;
}

/// <summary>The severities a finding may carry, from most to least urgent.</summary>
public static class DiagnosticSeverities
{
    /// <summary>A condition that prevents a successful launch or play session.</summary>
    public const string Error = "error";

    /// <summary>A condition that may degrade play or will fail under some conditions.</summary>
    public const string Warning = "warning";

    /// <summary>Informational evidence with no recommended action.</summary>
    public const string Info = "info";
}

/// <summary>The stable source kinds a game may declare. A surface renders known kinds and ignores
/// the rest; the platform never infers a kind from a file extension.</summary>
public static class DiagnosticSourceKinds
{
    /// <summary>The current or newest session log.</summary>
    public const string SessionLog = "session-log";

    /// <summary>A game-owned debug or auxiliary log.</summary>
    public const string GameLog = "game-log";

    /// <summary>A crash report the game wrote.</summary>
    public const string CrashReport = "crash-report";

    /// <summary>A JVM fatal-error log or another system-level report.</summary>
    public const string System = "system";

    /// <summary>A configuration or state file.</summary>
    public const string Config = "config";

    /// <summary>Captured output of one launch session, when the game exposes it.</summary>
    public const string SessionOutput = "session-output";
}

/// <summary>One captured launch session output file. <see cref="Path"/> is the local file a
/// surface can read or open; <see cref="ExitCode"/> and <see cref="Error"/> carry the recorded
/// outcome when the session ended. <see cref="InstanceId"/> is null for a game-wide session.</summary>
public sealed record LaunchSessionOutput(
    string GameId,
    string? InstanceId,
    string SessionId,
    string Path,
    int? ExitCode,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt = null,
    string? Error = null);

/// <summary>Reads the latest captured output of a game's launch sessions. The platform or a game
/// module may implement it; it returns null when no session output exists.</summary>
public interface ILaunchSessionOutputs
{
    /// <summary>Returns the newest captured output for <paramref name="gameId"/>, optionally
    /// filtered to one <paramref name="instanceId"/>, or null when none exists.</summary>
    Task<LaunchSessionOutput?> LatestAsync(
        string gameId,
        string? instanceId = null,
        CancellationToken ct = default);
}

/// <summary>One file a game declares for diagnosis. <see cref="Path"/> is absolute and resolved by
/// the game from its own storage boundary; the platform never guesses it. A rotating log family is
/// represented by the one file the game currently considers newest. <see cref="Root"/> is the
/// absolute directory the declared path must stay strictly inside when a host rule pack reads the
/// source; a source without a root keeps its compiled game diagnostics but is skipped by host rule
/// evaluation with a bounded warning. A <c>session-output</c> source without a root is accepted
/// only when it matches the latest verified launch output under the runtime output root.</summary>
public sealed record DiagnosticSource(
    string Id,
    string Kind,
    string Path,
    string? DisplayName = null)
{
    /// <summary>The absolute directory that contains <see cref="Path"/>, when the game can name one.
    /// The host refuses reads outside it and refuses links in the path.</summary>
    public string? Root { get; init; }
}

/// <summary>The request one diagnostic run makes. <see cref="TailLines"/> bounds how much of each
/// text source the game reads; the platform clamps it to the contract's range.</summary>
public sealed record DiagnosticRequest(
    string InstanceId,
    string? SourceId = null,
    int TailLines = 200);

/// <summary>A bounded excerpt that supports one finding. The source id is the declared source, the
/// optional line is relative to what the game read, and the excerpt contains no credentials.</summary>
public sealed record DiagnosticEvidence(
    string SourceId,
    int? Line,
    string Excerpt);

/// <summary>One stable cause. <see cref="Code"/> is the machine identity a surface groups and links;
/// <see cref="Next"/> is the exact command that continues the workflow, when one exists.</summary>
public sealed record DiagnosticFinding(
    string Code,
    string Severity,
    string Title,
    string Detail,
    string? Next = null,
    double Confidence = 1)
{
    /// <summary>Supporting excerpts, already bounded and redacted by the game.</summary>
    public IReadOnlyList<DiagnosticEvidence> Evidence { get; init; } = [];
}

/// <summary>The result of one diagnostic run. A game returns its findings; the platform normalizes,
/// deduplicates and caps them before a surface sees the report.</summary>
public sealed record DiagnosticReport(
    string GameId,
    string InstanceId,
    string GeneratedUtc,
    IReadOnlyList<DiagnosticFinding> Findings,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The sources the run considered, so a surface can explain what was read.</summary>
    public IReadOnlyList<DiagnosticSource> Sources { get; init; } = [];
}

/// <summary>One game's read-only diagnostic surface. Implemented on the same game contribution as
/// <see cref="IGameStatus"/>, exactly like <see cref="IContentGame"/> and <see cref="ISaveGame"/>;
/// no second registration exists. Implementations never write, launch or reach the network.</summary>
public interface IDiagnostics
{
    /// <summary>Stable ecosystem id, shared with <see cref="IGameStatus.Id"/>.</summary>
    string GameId { get; }

    /// <summary>Declares the files a diagnostic run may read for one instance. An unknown
    /// instance is reported with <see cref="DiagnosticErrorCodes.NoInstance"/>; a game with no
    /// sources returns an empty list.</summary>
    Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default);

    /// <summary>Reads the requested sources and returns stable findings. The game must bound every
    /// read and redact credentials; the platform validates and normalizes the result.</summary>
    Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default);
}
