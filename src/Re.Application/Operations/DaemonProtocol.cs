using System.Text;
using System.Text.Json;

namespace Re.Application.Operations;

/// <summary>The wire contract between the CLI and a running daemon. One request per connection,
/// answered by a stream of newline-delimited JSON frames; the connection closes when the stream
/// ends. The transport is surface-neutral: a submit names a neutral kind and target, and the
/// composition root supplies the delegate that turns it into real work.</summary>
public static class DaemonProtocol
{
    /// <summary>List every operation the daemon has hosted.</summary>
    public const string List = "list";
    /// <summary>Replay one operation's history and tail its live remainder.</summary>
    public const string Attach = "attach";
    /// <summary>Start one operation and stream it from the first snapshot.</summary>
    public const string Submit = "submit";
    /// <summary>Request cancellation of one operation.</summary>
    public const string Cancel = "cancel";
    /// <summary>Confirm the daemon is answering.</summary>
    public const string Status = "status";
    /// <summary>Ask the daemon to shut down gracefully.</summary>
    public const string Stop = "stop";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Writes one JSON value as a single newline-terminated frame and flushes it.</summary>
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(value, Json) + "\n";
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one newline-delimited JSON value, or null at end of stream.</summary>
    public static async Task<T?> ReadAsync<T>(TextReader reader, CancellationToken ct)
    {
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        return line is null ? default : JsonSerializer.Deserialize<T>(line, Json);
    }
}

/// <summary>A request the CLI sends to the daemon. Fields beyond <see cref="Op"/> apply only to the
/// operations that use them, so one flat shape covers every verb. A mod, pack or Java submit carries
/// the pending revision and generation the CLI recorded during its local prepare phase: the daemon
/// reconciles the instance and, on a full success, promotes that exact pending revision to active —
/// the same confirm the foreground path issues in-process, moved across the socket unchanged.</summary>
public sealed record DaemonRequest(
    string Op,
    string? Id = null,
    string? Kind = null,
    string? Target = null,
    string? AllowSources = null,
    long? Revision = null,
    string? Generation = null);

/// <summary>A compact, hostable view of one operation for the <c>ops list</c> surface.</summary>
public sealed record DaemonOpSummary(
    string OperationId,
    string Title,
    string Status,
    double Fraction,
    string? Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt);

/// <summary>One frame in a daemon reply. Progress frames carry a live snapshot; an ack carries the
/// submitted operation id; an ops frame carries the list; an error carries a message.</summary>
public sealed record DaemonFrame(
    string Type,
    OperationProgress? Progress = null,
    IReadOnlyList<DaemonOpSummary>? Ops = null,
    string? OperationId = null,
    string? Message = null)
{
    /// <summary>Acknowledges a submit or a command, optionally naming the operation.</summary>
    public const string Ack = "ack";
    /// <summary>Carries one live progress snapshot.</summary>
    public const string ProgressKind = "progress";
    /// <summary>Carries the list of hosted operations.</summary>
    public const string OpsKind = "ops";
    /// <summary>Carries a human-readable failure.</summary>
    public const string Error = "error";
}
