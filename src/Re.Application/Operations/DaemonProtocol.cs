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
    /// <summary>The wire contract this build speaks. A daemon reports it from
    /// <see cref="Status"/> so a CLI can detect a process left behind by an older launcher.</summary>
    public const int CurrentVersion = 1;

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
    /// <summary>Ask the daemon to hand over to a fresh generation: stop accepting, let hosted
    /// command and operation sessions finish, then return to the composition so it can swap and
    /// unload the module generation in the same process.</summary>
    public const string Reload = "reload";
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

    /// <summary>The largest frame a client accepts from a trusted core daemon. It mirrors the
    /// edge's result bound; the request reader uses a smaller limit.</summary>
    internal const int MaximumFrameChars = 64 * 1024 * 1024;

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

    /// <summary>A text reader that refuses a line before it grows past a byte-independent
    /// character bound, while preserving the bytes it read ahead past the newline for the next
    /// call. The daemon's handshake and request lines use it so a local peer cannot make the
    /// process allocate an unbounded string.</summary>
    internal sealed class BoundedLineReader(TextReader inner, int maximumLineChars) : TextReader
    {
        private readonly char[] _buffer = new char[8192];
        private int _offset;
        private int _count;

        public override async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_offset == _count)
                {
                    _count = await inner.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                    _offset = 0;
                    if (_count == 0)
                        return line.Length == 0 ? null : TrimReturn(line);
                }

                var newline = Array.IndexOf(_buffer, '\n', _offset, _count - _offset);
                if (newline >= 0)
                {
                    var take = newline - _offset;
                    if (line.Length + take > maximumLineChars)
                        throw TooLong();
                    line.Append(_buffer, _offset, take);
                    _offset = newline + 1;
                    return TrimReturn(line);
                }

                var available = _count - _offset;
                if (line.Length + available > maximumLineChars)
                    throw TooLong();
                line.Append(_buffer, _offset, available);
                _offset = _count;
            }
        }

        private InvalidDataException TooLong() =>
            new($"A daemon line exceeds {maximumLineChars} characters.");

        private static string TrimReturn(StringBuilder line) =>
            line.Length > 0 && line[^1] == '\r' ? line.ToString(0, line.Length - 1) : line.ToString();
    }
}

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

/// <summary>One machine-readable failure detail behind a command's human error text. The code is
/// stable enough for a surface to branch on; <paramref name="Next"/> is the recovery argv without
/// the executable.</summary>
public sealed record DaemonCommandDiagnostic(
    string Code,
    string Severity,
    string Message,
    string? Hint,
    IReadOnlyList<string> Next)
{
    /// <summary>Structured, non-secret evidence a detail pane may show.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }
}

/// <summary>The parsed terminal envelope of one <c>rl</c> invocation, shaped exactly like the gRPC
/// CommandResult so the edge only copies fields. Payload and data stay JSON strings: that is the
/// core's own contract, and adding a product payload must not change this protocol. PayloadType and
/// SchemaVersion name the payload contract; Diagnostics carries the machine-readable failure detail.
/// </summary>
public sealed record DaemonCommandResult(
    bool Succeeded,
    IReadOnlyList<DaemonCommandField> Fields,
    string PayloadJson,
    string DataJson,
    string Error,
    int ExitCode,
    string PayloadType = "",
    int SchemaVersion = 0,
    IReadOnlyList<DaemonCommandDiagnostic>? Diagnostics = null);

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
    /// <summary>The daemon process's launcher version, present on a status ack from a build that
    /// carries the identity handshake.</summary>
    public string? DaemonVersion { get; init; }

    /// <summary>The daemon's wire-contract version, present on a status ack from a build that
    /// carries the identity handshake.</summary>
    public int? DaemonProtocolVersion { get; init; }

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
    /// <summary>The sender speaks a different wire contract; restart the daemon.</summary>
    public const string ProtocolMismatch = "protocol-mismatch";
}
