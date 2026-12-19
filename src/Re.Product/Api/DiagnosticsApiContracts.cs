using System.Text.Json.Serialization;

namespace Re.Product.Api;

/// <summary>Bounded read-only request for one instance's current diagnostics. Game and instance
/// ids are required; <see cref="SourceId"/> restricts pack rule evaluation to one declared source;
/// <see cref="TailLines"/> must be between 1 and 5000 and is capped by the rule engine.</summary>
public sealed record InstanceDiagnosticsQuery(
    string GameId,
    string InstanceId,
    string? SourceId = null,
    int TailLines = 200);

/// <summary>Bounded read-only request for the tail of one declared instance log source. The
/// source id is optional (the first declared log source is used); <see cref="MinimumLevel"/> is a
/// closed level token and <see cref="Contains"/> is a literal substring, never a regular
/// expression.</summary>
public sealed record InstanceLogQuery(
    string GameId,
    string InstanceId,
    string? SourceId = null,
    int TailLines = 200,
    string? MinimumLevel = null,
    string? Contains = null);

/// <summary>One declared diagnostic source projected without its host path. <see cref="Kind"/> is
/// one of <see cref="DiagnosticSourceKinds"/>; <see cref="DisplayName"/> is safe display text.</summary>
public sealed record InstanceDiagnosticSource(
    string Id,
    string Kind,
    string DisplayName);

/// <summary>One bounded, redacted excerpt supporting a finding. <see cref="SourceId"/> refers to
/// an <see cref="InstanceDiagnosticSource"/> in the same report. Host paths never appear.</summary>
public sealed record InstanceDiagnosticEvidence(
    string SourceId,
    int? Line,
    string Excerpt);

/// <summary>One stable diagnostic cause with redacted display text, optional canonical
/// localization keys derived from the code for rule-pack findings, and host-built typed
/// continuation actions. Legacy compiled game findings carry null actions and keys.</summary>
public sealed record InstanceDiagnosticFinding(
    string Code,
    ApiSeverity Severity,
    string Title,
    string? TitleKey,
    string Detail,
    string? DetailKey,
    double Confidence,
    IReadOnlyList<InstanceDiagnosticEvidence> Evidence,
    IReadOnlyList<NextAction>? Actions,
    string? PackId);

/// <summary>One bounded, redacted read model of instance diagnostics. On-demand queries and
/// persisted last-run snapshots share this shape; <see cref="FromLastRun"/> and
/// <see cref="Stale"/> distinguish a persisted snapshot whose rule catalog digest no longer
/// matches the active pack catalog. The host stamps the current catalog generation, state
/// revision and daemon epoch at read time.</summary>
public sealed record InstanceDiagnosticsReport(
    string GameId,
    string InstanceId,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<InstanceDiagnosticSource> Sources,
    IReadOnlyList<InstanceDiagnosticFinding> Findings,
    IReadOnlyList<string> Warnings,
    bool Truncated,
    bool FromLastRun,
    bool Stale,
    string? StaleReason,
    string? RuleCatalogDigest,
    string? SessionId,
    int? ExitCode,
    string CatalogGeneration,
    long StateRevision,
    string DaemonEpoch);

/// <summary>One bounded, redacted log line. <see cref="Level"/> is a lowercase token such as
/// <c>trace</c>, <c>debug</c>, <c>info</c>, <c>warn</c>, <c>error</c>, <c>fatal</c> or
/// <c>unknown</c>.</summary>
public sealed record InstanceLogLine(
    int Line,
    string Text,
    string Level);

/// <summary>One bounded, redacted tail read from a declared diagnostic source. Counts and
/// <see cref="StartLine"/> refer to the bounded read window; no host path is exposed.</summary>
public sealed record InstanceLogTail(
    string GameId,
    string InstanceId,
    InstanceDiagnosticSource? Source,
    IReadOnlyList<InstanceLogLine> Lines,
    int TotalLines,
    int StartLine,
    bool Windowed,
    bool Truncated,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<string> Warnings);

/// <summary>Read-only typed diagnostics surface for one game instance. Queries never launch,
/// mutate, grant consent, persist a snapshot or reach the network; the host reads only declared
/// sources inside their containment root and persists nothing for an on-demand query.</summary>
public interface IDiagnosticsApi
{
    /// <summary>Runs one on-demand diagnostic read and returns the typed report. Never persists a
    /// snapshot.</summary>
    Task<InstanceDiagnosticsReport> QueryInstanceDiagnosticsAsync(
        InstanceDiagnosticsQuery query,
        CancellationToken ct = default);

    /// <summary>Reads the persisted last-session diagnostics snapshot for one instance, or null
    /// when none exists or it cannot be read. A snapshot whose rule catalog digest differs from
    /// the current pack catalog is returned marked stale.</summary>
    Task<InstanceDiagnosticsReport?> GetLastInstanceDiagnosticsAsync(
        string gameId,
        string instanceId,
        CancellationToken ct = default);

    /// <summary>Reads a bounded, redacted tail of one declared instance log source. The source
    /// must be declared by the game and contained under its declared root.</summary>
    Task<InstanceLogTail> ReadInstanceLogAsync(
        InstanceLogQuery query,
        CancellationToken ct = default);
}
