using System.Text;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.GamesWorker;

internal sealed record OperationOutcome(bool Success, string Value, string Code, string Message);

/// <summary>Guest half of the private framed channel. It mirrors the release-owned worker
/// bootstrap handshake (Hello/Ready/Invoke/terminal), installs the nested no-exec seccomp filter
/// before dispatch, and then runs the read-only audit or hostile pentest operation.</summary>
internal static class GamesSession
{
    private const string AuditOperation = "game.audit@1";
    private const string PentestOperation = "game.pentest@1";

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

        if (!TryParseOperation(invokePayload.Operation, out var operation, out var grantPath))
        {
            var failureWritten = await TryWriteTerminalAsync(
                output,
                SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    "request.invalid",
                    "operation is not a supported game lab operation",
                    sequence: 2),
                limits).ConfigureAwait(false);
            return failureWritten ? 0 : 2;
        }

        GrantConfig grant;
        try
        {
            grant = GrantConfig.Load(grantPath);
        }
        catch (LabFormatException exception)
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

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        operationCts.CancelAfter(OperationTimeout);
        var interrupt = new WorkerInterrupt();
        _ = WatchForInterruptAsync(receiver, operationCts, interrupt);

        OperationOutcome? completion = null;
        try
        {
            completion = Execute(operation, grant, operationCts.Token);
        }
        catch (OperationCanceledException)
        {
        }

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
        else if (completion is not null && completion.Success)
        {
            terminal = SandboxFrames.Result(
                handshake.InvocationId,
                callId,
                completion.Value,
                sequence: 2);
        }
        else if (completion is not null)
        {
            terminal = SandboxFrames.Failure(
                handshake.InvocationId,
                callId,
                BoundCode(completion.Code),
                BoundMessage(completion.Message),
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

    private static OperationOutcome Execute(
        string operation,
        GrantConfig grant,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var value = operation == AuditOperation
                ? GameAudit.Run(grant, ct)
                : GamePentest.Run(grant, ct);
            var byteCount = Encoding.UTF8.GetByteCount(value);
            if (byteCount <= 0 ||
                byteCount > SandboxChannelLimits.Default.MaxStringBytes ||
                byteCount > grant.Bounds.MaxReportBytes)
                throw new LabOperationException("report exceeds the protocol string bound");
            return new OperationOutcome(true, value, string.Empty, string.Empty);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (LabFormatException exception)
        {
            return new OperationOutcome(false, string.Empty, "request.invalid", BoundMessage(exception.Message));
        }
        catch (LabOperationException exception)
        {
            return new OperationOutcome(false, string.Empty, "operation.failed", BoundMessage(exception.Message));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new OperationOutcome(
                false,
                string.Empty,
                "operation.failed",
                BoundMessage(exception.GetType().Name + ": " + exception.Message));
        }
    }

    private static bool TryParseOperation(
        string? raw,
        out string operation,
        out string grantPath)
    {
        operation = string.Empty;
        grantPath = string.Empty;
        if (string.IsNullOrEmpty(raw) ||
            raw.Length > 512 ||
            Encoding.UTF8.GetByteCount(raw) > 512 ||
            !SandboxFieldValidation.HasFieldCharacters(raw))
            return false;
        var separator = raw.IndexOf(':');
        if (separator <= 0 || separator == raw.Length - 1)
            return false;
        operation = raw[..separator];
        if (operation is not (AuditOperation or PentestOperation))
            return false;
        var payload = raw[(separator + 1)..];
        if (payload.Length > 512 || payload[0] != '/')
            return false;
        try
        {
            grantPath = GrantConfig.NormalizeAbsolutePath(payload, "grant path");
        }
        catch (LabFormatException)
        {
            return false;
        }

        return true;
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
        string.IsNullOrEmpty(value) ||
        value.Length > 96 ||
        !SandboxFieldValidation.HasFieldCharacters(value)
            ? "protocol.invalid"
            : value;

    private static string BoundMessage(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "operation was refused";
        var limit = Math.Min(value.Length, 512);
        var builder = new StringBuilder(limit);
        for (var index = 0; index < limit; index++)
        {
            var character = value[index];
            builder.Append(character < ' ' || character == '\u007f' ? ' ' : character);
        }

        return builder.Length == 0 ? "operation was refused" : builder.ToString();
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
