using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Guest-side seam the worker runtime uses to issue bounded service calls to the host
/// over the same strict framed channel. Calls are serialized, strictly increasing and answered
/// from the channel demux loop; cancellation or channel loss cancels pending calls.</summary>
internal interface ISandboxHostCallClient
{
    ValueTask<SandboxHostCallReply> CallAsync(
        string operation,
        string? resourceId,
        string arguments,
        CancellationToken ct);
}

/// <summary>Release-owned managed worker bootstrap session. It consumes the bounded framed
/// channel on stdin/stdout only, installs the nested no-exec seccomp filter before dispatching a
/// closed operation fixture or a guest-supplied operation, emits Ready, demultiplexes host
/// Response/Cancel frames and emits exactly one terminal frame. It exits without reading host
/// state, environment secrets, product storage or module assemblies.</summary>
internal static class SandboxWorkerSession
{
    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);

    internal static Task<int> RunAsync(
        Stream input,
        Stream output,
        CancellationToken ct = default,
        Func<SandboxNoExecFilterResult>? noExecInstaller = null,
        TimeSpan? handshakeTimeout = null,
        TimeSpan? operationTimeout = null) =>
        RunCoreAsync(
            input,
            output,
            ExecuteFixtureOperationAsync,
            ct,
            noExecInstaller,
            handshakeTimeout,
            operationTimeout);

    /// <summary>Runs an arbitrary guest operation handler against the strict framed channel. The
    /// handler receives the Invoke operation token, the host-call client and the operation
    /// cancellation token; its return value becomes the terminal Result value.</summary>
    internal static Task<int> RunGuestAsync(
        Stream input,
        Stream output,
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler,
        CancellationToken ct = default,
        Func<SandboxNoExecFilterResult>? noExecInstaller = null,
        TimeSpan? handshakeTimeout = null,
        TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return RunCoreAsync(
            input,
            output,
            handler,
            ct,
            noExecInstaller,
            handshakeTimeout,
            operationTimeout);
    }

    private static async Task<int> RunCoreAsync(
        Stream input,
        Stream output,
        Func<string, ISandboxHostCallClient, CancellationToken, ValueTask<string>> handler,
        CancellationToken ct,
        Func<SandboxNoExecFilterResult>? noExecInstaller,
        TimeSpan? handshakeTimeout,
        TimeSpan? operationTimeout)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(handler);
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

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (activeTimeout != Timeout.InfiniteTimeSpan)
            operationCts.CancelAfter(activeTimeout < TimeSpan.Zero ? TimeSpan.Zero : activeTimeout);
        var interrupt = new WorkerInterrupt();
        var channel = new GuestCallChannel(
            output,
            limits,
            receiver,
            handshake.InvocationId,
            operationCts,
            interrupt);
        try
        {
            string? completionValue = null;
            WorkerOperationFailure? operationFailure = null;
            try
            {
                completionValue = await handler(invokePayload.Operation, channel, operationCts.Token)
                    .AsTask()
                    .WaitAsync(operationCts.Token)
                    .ConfigureAwait(false);
                if (completionValue is null)
                {
                    operationFailure = new WorkerOperationFailure(
                        "operation.invalid",
                        "guest operation returned no result");
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (WorkerOperationFailureException exception)
            {
                operationFailure = new WorkerOperationFailure(exception.Code, exception.Detail);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                operationFailure = new WorkerOperationFailure(
                    "operation.failed",
                    "guest operation failed");
            }

            await channel.StopAsync().ConfigureAwait(false);
            var terminal = BuildTerminal(
                handshake,
                callId,
                interrupt,
                operationFailure,
                completionValue,
                ct);
            try
            {
                operationCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            var terminalWritten = await channel.WriteTerminalAsync(terminal).ConfigureAwait(false);
            return terminalWritten ? 0 : 2;
        }
        finally
        {
            channel.Dispose();
        }
    }

    private static Func<long, SandboxFrame> BuildTerminal(
        SandboxHandshake handshake,
        long callId,
        WorkerInterrupt interrupt,
        WorkerOperationFailure? operationFailure,
        string? completionValue,
        CancellationToken ct) =>
        sequence =>
        {
            if (interrupt.TryGet(out var interruptKind, out var interruptCode, out var interruptMessage))
            {
                return interruptKind == WorkerInterruptKind.Cancel
                    ? SandboxFrames.Cancelled(
                        handshake.InvocationId,
                        callId,
                        BoundCode(interruptCode),
                        sequence)
                    : SandboxFrames.Failure(
                        handshake.InvocationId,
                        callId,
                        BoundCode(interruptCode),
                        BoundMessage(interruptMessage),
                        sequence);
            }

            if (operationFailure is not null)
            {
                return SandboxFrames.Failure(
                    handshake.InvocationId,
                    callId,
                    BoundCode(operationFailure.Code),
                    BoundMessage(operationFailure.Message),
                    sequence);
            }

            if (completionValue is not null)
            {
                return SandboxFrames.Result(
                    handshake.InvocationId,
                    callId,
                    completionValue,
                    sequence);
            }

            if (ct.IsCancellationRequested)
            {
                return SandboxFrames.Cancelled(
                    handshake.InvocationId,
                    callId,
                    "sandbox.cancelled",
                    sequence);
            }

            return SandboxFrames.Failure(
                handshake.InvocationId,
                callId,
                "protocol.timeout",
                "operation exceeded the bootstrap deadline",
                sequence);
        };

    private static ValueTask<string> ExecuteFixtureOperationAsync(
        string rawOperation,
        ISandboxHostCallClient client,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SandboxWorkerOperations.TryParse(
                rawOperation,
                out var operation,
                out var failureCode,
                out var failureDetail))
        {
            throw new WorkerOperationFailureException(failureCode, failureDetail);
        }

        return ValueTask.FromResult(
            SandboxWorkerOperations.Execute(operation!, ct).Value);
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

    private sealed record WorkerOperationFailure(string Code, string? Message);

    private sealed class WorkerOperationFailureException(string code, string? detail)
        : Exception(detail ?? code)
    {
        internal string Code { get; } = code;
        internal string? Detail { get; } = detail;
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

    /// <summary>Guest-side channel client and demultiplexer. One writer lock serializes Request
    /// and terminal frames and owns the shared output sequence; one read loop completes pending
    /// calls from host Response frames, applies host Cancel frames and fails closed on EOF or
    /// protocol errors. After a terminal frame no further write is accepted.</summary>
    private sealed class GuestCallChannel : ISandboxHostCallClient, IDisposable
    {
        private readonly Stream _output;
        private readonly SandboxChannelLimits _limits;
        private readonly SandboxChannelReceiver _receiver;
        private readonly string _invocationId;
        private readonly CancellationTokenSource _operationCts;
        private readonly WorkerInterrupt _interrupt;
        private readonly CancellationTokenSource _readCts;
        private readonly SemaphoreSlim _writeGate = new(1, 1);
        private readonly object _sync = new();
        private readonly Dictionary<long, PendingCall> _pending = new();
        private readonly HashSet<long> _abandoned = new();
        private readonly Task _readTask;
        private long _nextSequence = 2;
        private long _nextRequestCallId;
        private bool _terminalWritten;
        private volatile bool _closed;

        internal GuestCallChannel(
            Stream output,
            SandboxChannelLimits limits,
            SandboxChannelReceiver receiver,
            string invocationId,
            CancellationTokenSource operationCts,
            WorkerInterrupt interrupt)
        {
            _output = output;
            _limits = limits;
            _receiver = receiver;
            _invocationId = invocationId;
            _operationCts = operationCts;
            _interrupt = interrupt;
            _readCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
            _readTask = ReadLoopAsync(_readCts.Token);
        }

        public async ValueTask<SandboxHostCallReply> CallAsync(
            string operation,
            string? resourceId,
            string arguments,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var hostCall = new SandboxHostCall(operation, resourceId, arguments);
            var validation = hostCall.Validate(_limits);
            if (validation is not null)
            {
                return SandboxHostCallReply.Failure(
                    "request.invalid",
                    BoundMessage(validation.Detail ?? "host call is invalid"));
            }

            PendingCall? pending = null;
            var callId = 0L;
            var holdGate = false;
            try
            {
                await _writeGate.WaitAsync(ct).ConfigureAwait(false);
                holdGate = true;
                if (_terminalWritten || _closed)
                {
                    return SandboxHostCallReply.Failure(
                        "protocol.closed",
                        "channel is not accepting host calls");
                }

                callId = ++_nextRequestCallId;
                var sequence = _nextSequence++;
                pending = new PendingCall();
                lock (_sync)
                {
                    _pending[callId] = pending;
                }

                var frame = SandboxFrames.Request(
                    _invocationId,
                    callId,
                    operation,
                    resourceId,
                    arguments,
                    sequence);
                var written = await WriteFrameAsync(_output, frame, _limits, ct).ConfigureAwait(false);
                if (!written.Succeeded)
                {
                    RemovePending(callId, pending);
                    InterruptFailure(
                        written.Error?.Code ?? SandboxRefusalCodes.ProtocolTruncated,
                        written.Error?.Detail ?? "host call request could not be written");
                    return SandboxHostCallReply.Failure(
                        "protocol.truncated",
                        "host call request could not be written");
                }
            }
            catch (OperationCanceledException)
            {
                if (pending is not null)
                    AbandonPending(callId, pending);
                throw;
            }
            finally
            {
                if (holdGate)
                    _writeGate.Release();
            }

            var awaiting = pending!;
            try
            {
                return await awaiting.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                AbandonPending(callId, awaiting);
                throw;
            }
        }

        internal Task StopAsync()
        {
            _closed = true;
            InterruptCancelPending();
            try
            {
                _readCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            // Do not await the read loop here: it may be blocked on a pipe read that does not
            // observe cancellation. The host closes stdin only after it receives the terminal
            // frame, so waiting would deadlock every real worker invocation.
            return Task.CompletedTask;
        }

        internal async ValueTask<bool> WriteTerminalAsync(Func<long, SandboxFrame> build)
        {
            await _writeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (_terminalWritten)
                    return false;
                _terminalWritten = true;
                _closed = true;
                var sequence = _nextSequence++;
                var result = await WriteFrameAsync(
                        _output,
                        build(sequence),
                        _limits,
                        CancellationToken.None)
                    .ConfigureAwait(false);
                return result.Succeeded;
            }
            finally
            {
                _writeGate.Release();
            }
        }

        public void Dispose()
        {
            _closed = true;
            InterruptCancelPending();
            try
            {
                _readCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            _readCts.Dispose();
            _writeGate.Dispose();
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                while (true)
                {
                    var read = await _receiver.ReadFrameAsync(ct).ConfigureAwait(false);
                    if (read.IsEndOfStream)
                    {
                        InterruptFailure(
                            SandboxRefusalCodes.ProtocolTruncated,
                            "channel input ended before the operation completed");
                        return;
                    }

                    if (!read.Succeeded)
                    {
                        InterruptFailure(
                            read.Error!.Code,
                            read.Error.Detail ?? "channel frame was rejected");
                        return;
                    }

                    var frame = read.Frame!;
                    if (frame.Kind == SandboxFrameKind.Response &&
                        frame.Payload is SandboxResponsePayload response)
                    {
                        HandleResponse(frame, response);
                        if (_closed)
                            return;
                        continue;
                    }

                    if (frame.Kind == SandboxFrameKind.Cancel &&
                        frame.Payload is SandboxCancelPayload cancel)
                    {
                        InterruptCancel(cancel.Code);
                        return;
                    }

                    InterruptFailure(
                        SandboxRefusalCodes.ProtocolUnexpected,
                        "host frame was unexpected during operation");
                    return;
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
                if (!ct.IsCancellationRequested)
                {
                    InterruptFailure(
                        SandboxRefusalCodes.ProtocolTruncated,
                        "channel input failed during operation");
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void HandleResponse(SandboxFrame frame, SandboxResponsePayload response)
        {
            if (frame.CallId is not { } callId || callId <= 0)
            {
                InterruptFailure(
                    SandboxRefusalCodes.ProtocolInvalid,
                    "host response is missing a call id");
                return;
            }

            PendingCall? pending = null;
            var abandoned = false;
            lock (_sync)
            {
                if (!_pending.Remove(callId, out pending))
                    abandoned = _abandoned.Remove(callId);
            }

            if (pending is null)
            {
                if (abandoned)
                    return;
                InterruptFailure(
                    SandboxRefusalCodes.ProtocolUnexpected,
                    "host response did not match a pending call");
                return;
            }

            var decoded = SandboxHostCallCodec.Decode(response.Value, _limits);
            if (!decoded.Succeeded || decoded.Reply is null)
            {
                InterruptFailure(
                    decoded.Error?.Code ?? SandboxRefusalCodes.ProtocolInvalid,
                    decoded.Error?.Detail ?? "host call reply envelope is invalid");
                pending.Completion.TrySetCanceled();
                return;
            }

            pending.Completion.TrySetResult(decoded.Reply);
        }

        private void InterruptFailure(string code, string message)
        {
            _closed = true;
            _interrupt.SetFailure(BoundCode(code), BoundMessage(message), _operationCts);
            InterruptCancelPending();
        }

        private void InterruptCancel(string code)
        {
            _closed = true;
            _interrupt.SetCancel(BoundCode(code), _operationCts);
            InterruptCancelPending();
        }

        private void InterruptCancelPending()
        {
            List<PendingCall> pending;
            lock (_sync)
            {
                pending = [.. _pending.Values];
                _pending.Clear();
                _abandoned.Clear();
            }

            foreach (var call in pending)
                call.Completion.TrySetCanceled();
        }

        private void RemovePending(long callId, PendingCall pending)
        {
            lock (_sync)
            {
                if (_pending.TryGetValue(callId, out var existing) &&
                    ReferenceEquals(existing, pending))
                {
                    _pending.Remove(callId);
                }
            }
        }

        private void AbandonPending(long callId, PendingCall pending)
        {
            lock (_sync)
            {
                if (_pending.TryGetValue(callId, out var existing) &&
                    ReferenceEquals(existing, pending))
                {
                    _pending.Remove(callId);
                    _abandoned.Add(callId);
                }
            }
        }

        private sealed class PendingCall
        {
            internal TaskCompletionSource<SandboxHostCallReply> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private sealed record WorkerReadResult(
        SandboxFrameReadResult Read,
        bool TimedOut,
        bool Cancelled);
}
