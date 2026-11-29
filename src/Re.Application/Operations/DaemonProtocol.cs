using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Application.Operations;

/// <summary>The wire contract between the CLI and a running daemon. One request per connection,
/// answered by a stream of newline-delimited JSON frames; the connection closes when the stream
/// ends. The transport is surface-neutral: a submit names a neutral kind and target, and the
/// composition root supplies the delegate that turns it into real work. Command requests name an
/// argv and are executed here, so the ledger of long-running work lives in this process alone.</summary>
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
    /// <summary>Run one product command, either as a bounded session or as a one-shot.</summary>
    public const string Command = "command";
    /// <summary>Subscribe to one operation's events from <c>afterSequence</c>, or to every live
    /// operation's events when no id is given.</summary>
    public const string Watch = "watch";
    /// <summary>Deliver one answer to a prompt a command session is waiting on.</summary>
    public const string Answer = "answer";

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
/// the same confirm the foreground path issues in-process, moved across the socket unchanged.
/// A <see cref="DaemonProtocol.Command"/> request carries the argv and, for a session, the operation
/// id the caller wants it to appear under.</summary>
public sealed record DaemonRequest(
    string Op,
    string? Id = null,
    string? Kind = null,
    string? Target = null,
    string? AllowSources = null,
    long? Revision = null,
    string? Generation = null,
    string? OperationId = null,
    IReadOnlyList<string>? Argv = null,
    bool? MachineReadable = null,
    bool? PromptStream = null,
    bool? Wait = null,
    int? TimeoutSeconds = null,
    long? AfterSequence = null,
    string? PromptId = null,
    bool? Confirmed = null,
    string? Text = null,
    bool? HasSelection = null,
    int? SelectedIndex = null);

/// <summary>A compact, hostable view of one operation for the <c>ops list</c> surface. Command
/// sessions and kernel operations share the shape so one list can carry both; <see cref="Title"/>
/// is the label the desktop shows, and <see cref="LastSequence"/> is the newest event a watcher may
/// resume after.</summary>
public sealed record DaemonOpSummary(
    string OperationId,
    string Title,
    string Status,
    double Fraction,
    string? Stage,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    long LastSequence = 0,
    long StartedAtUnixMs = 0,
    long CompletedAtUnixMs = 0);

/// <summary>One JSON progress frame a command printed on standard error. Mirrors the proto Progress
/// message so the gRPC edge only copies fields.</summary>
public sealed record DaemonCommandProgress(
    string StageKey,
    string Stage,
    double Fraction,
    long CompletedFiles,
    long TotalFiles,
    long CompletedBytes,
    long TotalBytes,
    string CurrentItem);

/// <summary>One parsed prompt a command printed on standard error. Mirrors the proto PromptRequest
/// message so the gRPC edge only copies fields.</summary>
public sealed record DaemonPrompt(
    string PromptId,
    string Kind,
    string Label,
    string DefaultText,
    bool DefaultConfirmed,
    IReadOnlyList<string> Options,
    int DefaultIndex,
    IReadOnlyList<string> Lines,
    bool RequiresAnswer);

/// <summary>One label/value row a command result carries.</summary>
public sealed record DaemonCommandField(string Label, string Value);

/// <summary>The parsed terminal envelope of one <c>rl</c> invocation, shaped exactly like the gRPC
/// CommandResult so the edge only copies fields. Payload and data stay JSON strings: that is the
/// core's own contract, and adding a product payload must not change this protocol.</summary>
public sealed record DaemonCommandResult(
    bool Succeeded,
    IReadOnlyList<DaemonCommandField> Fields,
    string PayloadJson,
    string DataJson,
    string Error,
    int ExitCode);

/// <summary>One frame in a daemon reply. Progress frames carry a live snapshot; an ack carries the
/// submitted operation id; an ops frame carries the list; an error carries a message and a
/// machine-readable code. Command sessions add sequence-numbered log, progress, prompt, result and
/// finished frames: the sequence is per operation and strictly increasing, which is what makes
/// replay-after-sequence exact.</summary>
public sealed record DaemonFrame(
    string Type,
    OperationProgress? Progress = null,
    IReadOnlyList<DaemonOpSummary>? Ops = null,
    string? OperationId = null,
    string? Message = null,
    long Sequence = 0,
    string? Level = null,
    DaemonCommandProgress? CommandProgress = null,
    DaemonPrompt? Prompt = null,
    DaemonCommandResult? Command = null,
    int? ExitCode = null,
    string? Status = null,
    [property: JsonPropertyName("error")] string? ErrorText = null,
    string? Code = null,
    bool? Accepted = null)
{
    /// <summary>Acknowledges a submit or a command, optionally naming the operation.</summary>
    public const string Ack = "ack";
    /// <summary>Carries one live progress snapshot.</summary>
    public const string ProgressKind = "progress";
    /// <summary>Carries the list of hosted operations.</summary>
    public const string OpsKind = "ops";
    /// <summary>Carries a human-readable failure.</summary>
    public const string Error = "error";
    /// <summary>Carries one line a command printed on standard error.</summary>
    public const string LogKind = "log";
    /// <summary>Carries one parsed prompt a command is waiting on.</summary>
    public const string PromptKind = "prompt";
    /// <summary>Carries a command's captured standard output, standard error and exit code.</summary>
    public const string ResultKind = "result";
    /// <summary>Carries a command's terminal status, error and exit code.</summary>
    public const string FinishedKind = "finished";
}

/// <summary>Machine-readable reasons an error frame carries, so an edge can return the matching
/// transport status without parsing prose.</summary>
public static class DaemonErrorCode
{
    /// <summary>The named operation does not exist.</summary>
    public const string NotFound = "not-found";
    /// <summary>A malformed or missing request field.</summary>
    public const string InvalidArgument = "invalid-argument";
    /// <summary>A bounded resource (live command slots) is exhausted.</summary>
    public const string ResourceExhausted = "resource-exhausted";
    /// <summary>The command could not be started or its process could not be observed.</summary>
    public const string Unavailable = "unavailable";
    /// <summary>The command did not finish before its own wall clock expired.</summary>
    public const string DeadlineExceeded = "deadline-exceeded";
    /// <summary>This daemon build does not host command sessions.</summary>
    public const string Unsupported = "unsupported";
}
