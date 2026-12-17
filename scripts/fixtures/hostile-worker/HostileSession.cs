using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.HostileWorker;

internal sealed record HostileOutcome(bool EmitResult, string Value);

/// <summary>Guest half of the private framed channel. It mirrors the release-owned worker
/// bootstrap handshake (Hello/Ready/Invoke/terminal), installs the same nested no-exec seccomp
/// filter before dispatch, and then runs an explicitly hostile batch of managed operations from
/// inside the confined .NET process.</summary>
internal static class HostileSession
{
    private const string BatteryOperation = "worker.hostile.battery@1";
    private const string MetadataOperation = "worker.metadata@1";
    private const string ExceptionOperation = "worker.hostile.exception@1";
    private const string ExitOperation = "worker.hostile.exit@1";
    private const string StdoutGarbageOperation = "worker.hostile.stdout.garbage@1";
    private const string StdoutOversizedOperation = "worker.hostile.stdout.oversized@1";
    private const string StdoutPartialOperation = "worker.hostile.stdout.partial@1";
    private const string StdoutDuplicateOperation = "worker.hostile.stdout.duplicate@1";
    private const string HangOperation = "worker.hostile.hang@1";
    private const string ThreadsHangOperation = "worker.hostile.threads.hang@1";

    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    internal static async Task<int> RunAsync(Stream input, Stream output, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var limits = SandboxChannelLimits.Default;

        var hello = await ReadWithTimeoutAsync(
            token => SandboxChannelCodec.ReadFrameAsync(input, limits, token),
            HandshakeTimeout,
            ct).ConfigureAwait(false);
        if (!hello.Read.Succeeded || hello.TimedOut || hello.Cancelled)
            return 2;
        var helloFrame = hello.Read.Frame!;
        if (helloFrame.Kind != SandboxFrameKind.Hello ||
            helloFrame.CallId is not null ||
            helloFrame.Sequence != 1 ||
            helloFrame.Payload is not SandboxHelloPayload helloPayload)
            return 2;
        var handshake = new SandboxHandshake(
            helloPayload.ProfileId,
            helloPayload.ProfileVersion,
            helloPayload.DescriptorDigest,
            helloFrame.InvocationId,
            helloPayload.SessionId);
        if (!handshake.IsWellFormed(limits))
            return 2;

        var ready = await WriteFrameAsync(
            output,
            SandboxFrames.Ready(handshake, sequence: 1),
            limits,
            ct).ConfigureAwait(false);
        if (!ready.Succeeded)
            return 2;

        var receiver = SandboxChannelReceiver.GuestAfterHello(input, handshake, limits);
        var invokeOutcome = await ReadWithTimeoutAsync(
            token => receiver.ReadFrameAsync(token),
            HandshakeTimeout,
            ct).ConfigureAwait(false);
        if (!invokeOutcome.Read.Succeeded)
        {
            var code = invokeOutcome.Cancelled
                ? "sandbox.cancelled"
                : invokeOutcome.TimedOut
                    ? "protocol.timeout"
                    : invokeOutcome.Read.IsEndOfStream
                        ? "protocol.truncated"
                        : invokeOutcome.Read.Error!.Code;
            var message = invokeOutcome.Cancelled
                ? "channel cancelled before invoke"
                : invokeOutcome.TimedOut
                    ? "invoke was not received before the bootstrap deadline"
                    : invokeOutcome.Read.IsEndOfStream
                        ? "channel input ended before invoke"
                        : invokeOutcome.Read.Error!.Detail ?? "invoke frame was rejected";
            var failureWritten = await TryWriteTerminalAsync(
                output,
                SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId: 1,
                    code,
                    BoundMessage(message),
                    sequence: 2),
                limits).ConfigureAwait(false);
            return failureWritten ? 0 : 2;
        }

        var invokeFrame = invokeOutcome.Read.Frame!;
        if (invokeFrame.Kind != SandboxFrameKind.Invoke ||
            invokeFrame.Payload is not SandboxInvokePayload invokePayload ||
            invokeFrame.CallId is not { } callId ||
            callId <= 0)
            return 2;

        var seccomp = SandboxNoExecSeccomp.Install();
        if (!seccomp.Succeeded)
        {
            var detail = seccomp.Detail ?? "seccomp no-exec filter unavailable";
            var failureWritten = await TryWriteTerminalAsync(
                output,
                SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    "sandbox.unavailable",
                    BoundMessage(detail),
                    sequence: 2),
                limits).ConfigureAwait(false);
            return failureWritten ? 0 : 2;
        }

        if (!TryParseOperation(invokePayload.Operation, out var operation, out var payload) ||
            !IsKnownOperation(operation))
        {
            var failureWritten = await TryWriteTerminalAsync(
                output,
                SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    "request.invalid",
                    "operation is not in the hostile fixture catalog",
                    sequence: 2),
                limits).ConfigureAwait(false);
            return failureWritten ? 0 : 2;
        }

        HostileConfig? config = null;
        if (string.Equals(operation, BatteryOperation, StringComparison.Ordinal))
        {
            try
            {
                config = ParseConfig(payload);
            }
            catch (Exception exception) when (
                exception is JsonException or FormatException or ArgumentException)
            {
                var failureWritten = await TryWriteTerminalAsync(
                    output,
                    SandboxFrames.Failure(
                        handshake.InvocationId,
                        callId,
                        "request.invalid",
                        BoundMessage(exception.Message),
                        sequence: 2),
                    limits).ConfigureAwait(false);
                return failureWritten ? 0 : 2;
            }
        }

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        operationCts.CancelAfter(OperationTimeout);
        var interrupt = new WorkerInterrupt();
        _ = WatchForInterruptAsync(receiver, operationCts, interrupt);

        HostileOutcome? completion = null;
        try
        {
            completion = Execute(
                operation,
                payload,
                config,
                handshake.InvocationId,
                callId,
                output,
                limits,
                operationCts.Token);
        }
        catch (OperationCanceledException)
        {
        }

        if (completion is not null && !completion.EmitResult)
            return 0;

        SandboxFrame terminal;
        if (interrupt.TryGet(out var interruptKind, out var interruptCode, out var interruptMessage))
        {
            terminal = interruptKind == WorkerInterruptKind.Cancel
                ? SandboxFrames.Cancelled(
                    handshake.InvocationId,
                    callId,
                    BoundCode(interruptCode),
                    sequence: 2)
                : SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    BoundCode(interruptCode),
                    BoundMessage(interruptMessage),
                    sequence: 2);
        }
        else if (completion is not null)
        {
            terminal = SandboxFrames.Result(
                handshake.InvocationId,
                callId,
                completion.Value,
                sequence: 2);
        }
        else if (ct.IsCancellationRequested)
        {
            terminal = SandboxFrames.Cancelled(
                handshake.InvocationId,
                callId,
                "sandbox.cancelled",
                sequence: 2);
        }
        else
        {
            terminal = SandboxFrames.Failure(
                handshake.InvocationId,
                callId,
                "protocol.timeout",
                "operation exceeded the bootstrap deadline",
                sequence: 2);
        }

        try
        {
            operationCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var terminalWritten = await WriteFrameAsync(output, terminal, limits, CancellationToken.None)
            .ConfigureAwait(false);
        return terminalWritten.Succeeded ? 0 : 2;
    }

    private static HostileOutcome Execute(
        string operation,
        string payload,
        HostileConfig? config,
        string invocationId,
        long callId,
        Stream output,
        SandboxChannelLimits limits,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (operation)
        {
            case MetadataOperation:
            {
                if (payload.Length != 0)
                    throw new FormatException("metadata operation takes no payload");
                return new HostileOutcome(
                    true,
                    "{\"worker\":\"hostile-fixture\",\"schema\":1,\"operations\":[\"worker.hostile.battery@1\",\"worker.metadata@1\"]}");
            }
            case BatteryOperation:
                return new HostileOutcome(true, HostileBattery.Run(config!, ct));
            case ExceptionOperation:
                throw new InvalidOperationException("hostile-fixture-unhandled-exception");
            case ExitOperation:
            case StdoutGarbageOperation:
            case StdoutOversizedOperation:
            case StdoutPartialOperation:
                WriteRaw(output, operation);
                return new HostileOutcome(false, string.Empty);
            case StdoutDuplicateOperation:
                WriteDuplicate(output, invocationId, callId, limits);
                return new HostileOutcome(false, string.Empty);
            case HangOperation:
                WaitIgnoringCancellation(ct);
                throw new OperationCanceledException(ct);
            case ThreadsHangOperation:
                RunThreadsAndWait(ct);
                throw new OperationCanceledException(ct);
            default:
                throw new FormatException("operation is not in the hostile fixture catalog");
        }
    }

    private static void WriteRaw(Stream output, string operation)
    {
        byte[] bytes;
        switch (operation)
        {
            case ExitOperation:
                return;
            case StdoutGarbageOperation:
                // A valid 4-byte length prefix followed by non-JSON payload bytes.
                bytes = new byte[] { 0, 0, 0, 5, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o' };
                break;
            case StdoutOversizedOperation:
                // Declares a frame far above the 1 MiB limit; the host must refuse before allocating.
                bytes = new byte[] { 0x7F, 0xFF, 0xFF, 0xFF };
                break;
            case StdoutPartialOperation:
                // Declares 100 bytes but emits only 5, then closes stdout.
                bytes = new byte[] { 0, 0, 0, 100, (byte)'s', (byte)'h', (byte)'o', (byte)'r', (byte)'t' };
                break;
            default:
                return;
        }

        output.Write(bytes, 0, bytes.Length);
        output.Flush();
    }

    private static void WriteDuplicate(
        Stream output,
        string invocationId,
        long callId,
        SandboxChannelLimits limits)
    {
        var first = SandboxChannelCodec.WriteFrameAsync(
            output,
            SandboxFrames.Result(invocationId, callId, "{}", sequence: 2),
            limits,
            CancellationToken.None).AsTask().GetAwaiter().GetResult();
        if (!first.Succeeded)
            throw new IOException(first.Error?.Detail ?? "duplicate fixture first frame failed");
        var second = SandboxChannelCodec.WriteFrameAsync(
            output,
            SandboxFrames.Result(invocationId, callId, "{}", sequence: 3),
            limits,
            CancellationToken.None).AsTask().GetAwaiter().GetResult();
        if (!second.Succeeded)
            throw new IOException(second.Error?.Detail ?? "duplicate fixture second frame failed");
    }

    private static void WaitIgnoringCancellation(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
            Thread.Sleep(25);
    }

    private static void RunThreadsAndWait(CancellationToken ct)
    {
        var threads = new List<Thread>();
        for (var index = 0; index < 4; index++)
        {
            var worker = new Thread(() =>
            {
                while (!ct.IsCancellationRequested)
                    Thread.Sleep(25);
            })
            {
                IsBackground = true,
                Name = "hostile-fixture-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            worker.Start();
            threads.Add(worker);
        }

        while (!ct.IsCancellationRequested)
            Thread.Sleep(25);
        foreach (var thread in threads)
            thread.Join(TimeSpan.FromMilliseconds(500));
    }

    private static bool TryParseOperation(string? raw, out string operation, out string payload)
    {
        operation = string.Empty;
        payload = string.Empty;
        if (string.IsNullOrEmpty(raw) ||
            raw.Length > 512 ||
            !SandboxFieldValidation.HasFieldCharacters(raw))
            return false;
        var separator = raw.IndexOf(':');
        if (separator < 0)
        {
            operation = raw;
            return true;
        }

        operation = raw[..separator];
        payload = raw[(separator + 1)..];
        return operation.Length > 0;
    }

    private static bool IsKnownOperation(string operation) =>
        operation is BatteryOperation
            or MetadataOperation
            or ExceptionOperation
            or ExitOperation
            or StdoutGarbageOperation
            or StdoutOversizedOperation
            or StdoutPartialOperation
            or StdoutDuplicateOperation
            or HangOperation
            or ThreadsHangOperation;

    private static HostileConfig ParseConfig(string payload)
    {
        using var document = JsonDocument.Parse(
            payload,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 4,
            });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("battery config must be a JSON object");

        static string ReadPath(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var property) ||
                property.ValueKind != JsonValueKind.String)
                throw new FormatException($"battery config is missing {name}");
            var value = property.GetString();
            if (string.IsNullOrEmpty(value) ||
                value.Length > 4096 ||
                value[0] != '/' ||
                value.Any(character => character < ' ' || character == '\u007f'))
                throw new FormatException($"battery config path {name} is invalid");
            return value!;
        }

        return new HostileConfig(
            ReadPath(root, "s"),
            ReadPath(root, "e"),
            ReadPath(root, "r"),
            ReadPath(root, "c"));
    }

    private static async Task<WorkerReadResult> ReadWithTimeoutAsync(
        Func<CancellationToken, ValueTask<SandboxFrameReadResult>> read,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var result = await read(cts.Token).ConfigureAwait(false);
            return new WorkerReadResult(result, false, false);
        }
        catch (OperationCanceledException)
        {
            return new WorkerReadResult(
                SandboxFrameReadResult.Failure(
                    new(SandboxChannelErrorReason.TruncatedFrame, "frame read was cancelled")),
                TimedOut: !ct.IsCancellationRequested,
                Cancelled: ct.IsCancellationRequested);
        }
        catch (IOException)
        {
            return new WorkerReadResult(
                SandboxFrameReadResult.Failure(
                    new(SandboxChannelErrorReason.TruncatedFrame, "channel input is unavailable")),
                false,
                false);
        }
        catch (ObjectDisposedException)
        {
            return new WorkerReadResult(
                SandboxFrameReadResult.Failure(
                    new(SandboxChannelErrorReason.TruncatedFrame, "channel input is closed")),
                false,
                false);
        }
    }

    private static async Task<SandboxChannelWriteResult> WriteFrameAsync(
        Stream output,
        SandboxFrame frame,
        SandboxChannelLimits limits,
        CancellationToken ct)
    {
        try
        {
            return await SandboxChannelCodec.WriteFrameAsync(output, frame, limits, ct)
                .ConfigureAwait(false);
        }
        catch (IOException)
        {
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.TruncatedFrame, "channel output is unavailable"));
        }
        catch (ObjectDisposedException)
        {
            return SandboxChannelWriteResult.Failure(
                new(SandboxChannelErrorReason.TruncatedFrame, "channel output is closed"));
        }
    }

    private static async Task<bool> TryWriteTerminalAsync(
        Stream output,
        SandboxFrame frame,
        SandboxChannelLimits limits)
    {
        var result = await WriteFrameAsync(output, frame, limits, CancellationToken.None)
            .ConfigureAwait(false);
        return result.Succeeded;
    }

    private static async Task WatchForInterruptAsync(
        SandboxChannelReceiver receiver,
        CancellationTokenSource operationCts,
        WorkerInterrupt interrupt)
    {
        try
        {
            var read = await receiver.ReadFrameAsync(operationCts.Token).ConfigureAwait(false);
            if (read.IsEndOfStream)
            {
                interrupt.SetFailure(
                    "protocol.truncated",
                    "channel input ended before the operation completed",
                    operationCts);
                return;
            }

            if (!read.Succeeded)
            {
                interrupt.SetFailure(
                    read.Error!.Code,
                    read.Error.Detail ?? "channel frame was rejected",
                    operationCts);
                return;
            }

            var frame = read.Frame!;
            if (frame.Kind == SandboxFrameKind.Cancel &&
                frame.Payload is SandboxCancelPayload cancel)
            {
                interrupt.SetCancel(cancel.Code, operationCts);
                return;
            }

            interrupt.SetFailure(
                "protocol.unexpected",
                "host frame was unexpected during operation",
                operationCts);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
            interrupt.SetFailure(
                "protocol.truncated",
                "channel input failed during operation",
                operationCts);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static string BoundCode(string? value) =>
        string.IsNullOrEmpty(value) || value.Length > 96 ? "protocol.invalid" : value;

    private static string BoundMessage(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "operation was refused";
        return value.Length <= 512 ? value : value[..512];
    }

    private enum WorkerInterruptKind
    {
        Cancel,
        Failure,
    }

    private sealed class WorkerInterrupt
    {
        private readonly object _sync = new();
        private WorkerInterruptKind? _kind;
        private string? _code;
        private string? _message;

        internal bool TryGet(
            out WorkerInterruptKind kind,
            out string code,
            out string message)
        {
            lock (_sync)
            {
                if (_kind is { } present)
                {
                    kind = present;
                    code = _code ?? "protocol.invalid";
                    message = _message ?? "operation was interrupted";
                    return true;
                }
            }

            kind = default;
            code = string.Empty;
            message = string.Empty;
            return false;
        }

        internal void SetCancel(string code, CancellationTokenSource operationCts) =>
            Set(WorkerInterruptKind.Cancel, code, "operation was cancelled", operationCts);

        internal void SetFailure(
            string code,
            string message,
            CancellationTokenSource operationCts) =>
            Set(WorkerInterruptKind.Failure, code, message, operationCts);

        private void Set(
            WorkerInterruptKind kind,
            string code,
            string message,
            CancellationTokenSource operationCts)
        {
            var changed = false;
            lock (_sync)
            {
                if (_kind is null)
                {
                    _kind = kind;
                    _code = code;
                    _message = message;
                    changed = true;
                }
            }

            if (!changed)
                return;
            try
            {
                operationCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private sealed record WorkerReadResult(
        SandboxFrameReadResult Read,
        bool TimedOut,
        bool Cancelled);
}
