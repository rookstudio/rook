using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Release-owned managed worker bootstrap session. It consumes the bounded framed
/// channel on stdin/stdout only, installs the nested no-exec seccomp filter before dispatching a
/// closed operation fixture, emits Ready followed by exactly one terminal frame, and exits without
/// reading host state, environment secrets, product storage or module assemblies.</summary>
internal static class SandboxWorkerSession
{
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    internal static async Task<int> RunAsync(
        Stream input,
        Stream output,
        CancellationToken ct = default,
        Func<SandboxNoExecFilterResult>? noExecInstaller = null,
        TimeSpan? handshakeTimeout = null,
        TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        var limits = SandboxChannelLimits.Default;
        var bootstrapTimeout = handshakeTimeout ?? HandshakeTimeout;
        var activeTimeout = operationTimeout ?? OperationTimeout;
        var installNoExec = noExecInstaller ?? SandboxNoExecSeccomp.Install;

        var hello = await ReadWithTimeoutAsync(
            token => SandboxChannelCodec.ReadFrameAsync(input, limits, token),
            bootstrapTimeout,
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
            bootstrapTimeout,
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

        var seccomp = installNoExec();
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

        if (!SandboxWorkerOperations.TryParse(
                invokePayload.Operation,
                out var operation,
                out var failureCode,
                out var failureDetail))
        {
            var failureWritten = await TryWriteTerminalAsync(
                output,
                SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    failureCode,
                    BoundMessage(failureDetail),
                    sequence: 2),
                limits).ConfigureAwait(false);
            return failureWritten ? 0 : 2;
        }

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (activeTimeout != Timeout.InfiniteTimeSpan)
            operationCts.CancelAfter(activeTimeout < TimeSpan.Zero ? TimeSpan.Zero : activeTimeout);
        var interrupt = new WorkerInterrupt();
        _ = WatchForInterruptAsync(receiver, operationCts, interrupt);

        SandboxWorkerCompletion? completion = null;
        try
        {
            completion = SandboxWorkerOperations.Execute(operation!, operationCts.Token);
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

    private static async Task<WorkerReadResult> ReadWithTimeoutAsync(
        Func<CancellationToken, ValueTask<SandboxFrameReadResult>> read,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout != Timeout.InfiniteTimeSpan)
            cts.CancelAfter(timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout);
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
