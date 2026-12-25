using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>The narrow executor seam used by the host bridge. Production supplies the real
/// <see cref="SandboxExecutor"/>; tests inject a fake channel executor to observe the exact plan,
/// request and identity without starting a process.</summary>
internal interface ISandboxChannelExecutor
{
    Task<SandboxChannelExecutionResult> ExecuteChannelAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        CancellationToken ct = default);

    /// <summary>Full-duplex channel execution where the guest may issue Request frames that the
    /// host answers with Response frames. Implementations that do not support host calls keep the
    /// single-direction exchange; a Request from the guest is then never answered by the fake.</summary>
    Task<SandboxChannelExecutionResult> ExecuteChannelWithCallsAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? hostCall,
        CancellationToken ct = default) =>
        ExecuteChannelAsync(plan, request, handshake, operation, ct);
}

/// <summary>Launches one fresh confined worker through the release-owned native helper. The
/// executor owns only the process boundary: it validates the plan and request shape, enforces the
/// wall-time deadline and cancellation, kills and reaps the helper/worker tree, and caps output.
/// It never starts the target directly, never composes product store or host module state, and
/// returns a typed <c>sandbox.unavailable</c> refusal when evidence or controls are missing.</summary>
internal sealed class SandboxExecutor : ISandboxChannelExecutor
{
    private readonly SandboxHelperLocator _helperLocator;

    internal SandboxExecutor(SandboxHelperLocator helperLocator)
    {
        ArgumentNullException.ThrowIfNull(helperLocator);
        _helperLocator = helperLocator;
    }

    internal SandboxHelperLocator HelperLocator => _helperLocator;

    Task<SandboxChannelExecutionResult> ISandboxChannelExecutor.ExecuteChannelAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        CancellationToken ct) =>
        ExecuteChannelAsync(plan, request, handshake, operation, ct);

    Task<SandboxChannelExecutionResult> ISandboxChannelExecutor.ExecuteChannelWithCallsAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? hostCall,
        CancellationToken ct) =>
        ExecuteChannelWithCallsAsync(plan, request, handshake, operation, hostCall, ct);

    /// <summary>Propagates a planner refusal unchanged instead of looking for a helper or starting
    /// anything when the plan was not allowed.</summary>
    internal Task<SandboxExecutionResult> ExecuteAsync(
        SandboxPlanResult planResult,
        SandboxLaunchRequest? request,
        CancellationToken ct = default)
    {
        if (planResult is null)
            return Task.FromResult(Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "plan result is null"),
                TimeSpan.Zero));
        if (!planResult.IsAllowed || planResult.Plan is null)
        {
            var refusals = planResult.Refusals.IsDefaultOrEmpty
                ? ImmutableArray.Create(new SandboxRefusal(
                    SandboxRefusalReason.PlanUnavailable,
                    "plan was not allowed"))
                : planResult.Refusals;
            return Task.FromResult(Refused(refusals, TimeSpan.Zero));
        }

        return ExecuteAsync(planResult.Plan, request, ct);
    }

    internal async Task<SandboxExecutionResult> ExecuteAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        if (plan is null)
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanUnavailable,
                    "launch plan is null"),
                stopwatch.Elapsed);
        if (request is null)
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "launch request is null"),
                stopwatch.Elapsed);

        var validation = ValidatePlan(plan, request, out var cgroupParent);
        if (!validation.IsEmpty)
            return Refused(validation, stopwatch.Elapsed);

        var location = _helperLocator.Locate();
        if (!location.IsFound || location.Helper is null)
            return Refused(
                location.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.HelperMissing,
                        "helper is unavailable"))
                    : location.Refusals,
                stopwatch.Elapsed);
        if (ct.IsCancellationRequested)
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Cancelled,
                null,
                string.Empty,
                string.Empty,
                false,
                false,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);

        var canonicalPlan = plan;
        var requestBytes = SandboxHelperProtocol.EncodeRequest(canonicalPlan, cgroupParent);
        if (requestBytes.Length > SandboxHelperProtocol.MaximumRequestBytes)
        {
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "encoded launch request exceeds the helper bound"),
                stopwatch.Elapsed);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = location.Helper.Path,
            WorkingDirectory = _helperLocator.ReleaseRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The helper receives no inherited environment. It builds the worker environment from the
        // validated plan alone.
        startInfo.Environment.Clear();

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return Refused(
                    new SandboxRefusal(
                        SandboxRefusalReason.HelperInvalid,
                        "operating system declined to start the helper"),
                    stopwatch.Elapsed);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or Win32Exception
                or IOException
                or UnauthorizedAccessException)
        {
            return Refused(
                new SandboxRefusal(
                    SandboxRefusalReason.HelperInvalid,
                    "helper could not be started"),
                stopwatch.Elapsed);
        }

        var outputLimit = checked((int)canonicalPlan.Limits.OutputBytes);
        var stdoutTask = ReadBoundedAsync(process.StandardOutput.BaseStream, outputLimit);
        var stderrTask = ReadBoundedAsync(process.StandardError.BaseStream, outputLimit);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(canonicalPlan.Limits.WallTime);
        var cancelled = false;
        var timedOut = false;
        try
        {
            try
            {
                await process.StandardInput.BaseStream
                    .WriteAsync(requestBytes.AsMemory(), linked.Token)
                    .ConfigureAwait(false);
                await process.StandardInput.BaseStream
                    .FlushAsync(linked.Token)
                    .ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The helper may refuse and exit before consuming the full request; the exit code
                // and typed refusal line remain authoritative.
                if (linked.IsCancellationRequested)
                    throw new OperationCanceledException(linked.Token);
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (Exception exception) when (
                    exception is IOException or ObjectDisposedException or InvalidOperationException)
                {
                }
            }

            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
                cancelled = true;
            else
                timedOut = true;
            TryKillTree(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            CleanupAbandonedCgroup(cgroupParent, process.Id);
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var exitCode = process.ExitCode;

        if (cancelled)
        {
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Cancelled,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);
        }

        if (timedOut)
        {
            return new SandboxExecutionResult(
                SandboxExecutionStatus.TimedOut,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);
        }

        if (exitCode == SandboxHelperProtocol.RefusalExitCode)
        {
            var refusals = SandboxHelperProtocol.ParseRefusal(stderr.Value);
            return new SandboxExecutionResult(
                SandboxExecutionStatus.Refused,
                null,
                stdout.Value,
                stderr.Value,
                stdout.Truncated,
                stderr.Truncated,
                stopwatch.Elapsed,
                refusals);
        }

        return new SandboxExecutionResult(
            SandboxExecutionStatus.Exited,
            exitCode,
            stdout.Value,
            stderr.Value,
            stdout.Truncated,
            stderr.Truncated,
            stopwatch.Elapsed,
            ImmutableArray<SandboxRefusal>.Empty);
    }

    /// <summary>Launches the release-owned worker through the real helper on one shared
    /// stdin/stdout pipe pair. The bounded launch request ends at the cgroup-parent line and is
    /// followed by strict framed channel traffic without closing stdin: Hello, await Ready,
    /// Invoke, await exactly one terminal frame, close stdin, reap, then verify no trailing frame.
    /// Missing controls, helper refusals, malformed/truncated/oversized/trailing traffic, timeout
    /// and cancellation are typed fail-closed outcomes; the worker is never run unconfined.</summary>
    internal Task<SandboxChannelExecutionResult> ExecuteChannelAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        CancellationToken ct = default) =>
        ExecuteChannelWithCallsAsync(plan, request, handshake, operation, null, ct);

    /// <summary>Full-duplex variant of <see cref="ExecuteChannelAsync"/>. After Invoke is written
    /// the guest may emit strictly increasing Request frames; each is handed sequentially to
    /// <paramref name="hostCall"/> and answered with a Response frame carrying the next host
    /// sequence number. A terminal guest frame ends the exchange. Requests without a handler get
    /// a bounded error response so the guest never hangs. Every other refusal, timeout,
    /// cancellation, output-bound and trailing-frame rule matches the single-direction path.</summary>
    internal async Task<SandboxChannelExecutionResult> ExecuteChannelWithCallsAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        SandboxHandshake? handshake,
        string operation,
        Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? hostCall,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        if (plan is null)
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanUnavailable,
                    "launch plan is null"),
                stopwatch.Elapsed);
        if (request is null)
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "launch request is null"),
                stopwatch.Elapsed);
        if (handshake is null ||
            !handshake.IsWellFormed(SandboxChannelLimits.Default))
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.HelperProtocolInvalid,
                    "channel handshake is invalid"),
                stopwatch.Elapsed);
        if (string.IsNullOrEmpty(operation) ||
            !SandboxFieldValidation.IsField(
                operation,
                SandboxChannelLimits.Default.MaxFieldBytes))
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "channel operation is invalid"),
                stopwatch.Elapsed);

        var validation = ValidatePlan(plan, request, out var cgroupParent);
        if (!validation.IsEmpty)
            return ChannelRefused(validation, stopwatch.Elapsed);
        var location = _helperLocator.Locate();
        if (!location.IsFound || location.Helper is null)
            return ChannelRefused(
                location.Refusals.IsDefaultOrEmpty
                    ? ImmutableArray.Create(new SandboxRefusal(
                        SandboxRefusalReason.HelperMissing,
                        "helper is unavailable"))
                    : location.Refusals,
                stopwatch.Elapsed);
        if (ct.IsCancellationRequested)
            return new SandboxChannelExecutionResult(
                SandboxExecutionStatus.Cancelled,
                null,
                null,
                null,
                string.Empty,
                false,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);

        var requestBytes = SandboxHelperProtocol.EncodeRequest(plan, cgroupParent);
        if (requestBytes.Length > SandboxHelperProtocol.MaximumRequestBytes)
        {
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.PlanInvalid,
                    "encoded launch request exceeds the helper bound"),
                stopwatch.Elapsed);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = location.Helper.Path,
            WorkingDirectory = _helperLocator.ReleaseRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment.Clear();

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                return ChannelRefused(
                    new SandboxRefusal(
                        SandboxRefusalReason.HelperInvalid,
                        "operating system declined to start the helper"),
                    stopwatch.Elapsed);
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or Win32Exception
                or IOException
                or UnauthorizedAccessException)
        {
            return ChannelRefused(
                new SandboxRefusal(
                    SandboxRefusalReason.HelperInvalid,
                    "helper could not be started"),
                stopwatch.Elapsed);
        }

        var outputLimit = checked((int)plan.Limits.OutputBytes);
        var boundedStdout = new BoundedReadStream(process.StandardOutput.BaseStream, outputLimit);
        var receiver = new SandboxChannelReceiver(
            boundedStdout,
            SandboxChannelRole.Host,
            handshake,
            SandboxChannelLimits.Default);
        var stderrTask = ReadBoundedAsync(process.StandardError.BaseStream, outputLimit);
        var stdin = process.StandardInput.BaseStream;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(plan.Limits.WallTime);
        using var workerTime = plan.Limits.WallTime > SandboxProfiles.LinuxX64ManagedV1.Limits.WallTime && hostCall is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(linked.Token) : null;
        var channelToken = workerTime?.Token ?? linked.Token;
        var workerBudget = SandboxProfiles.LinuxX64ManagedV1.Limits.WallTime;
        var workerStarted = stopwatch.Elapsed;
        workerTime?.CancelAfter(workerBudget);
        var cancelled = false;
        var timedOut = false;
        SandboxFrame? terminal = null;
        SandboxChannelError? protocolError = null;

        try
        {
            try
            {
                await stdin.WriteAsync(requestBytes.AsMemory(), channelToken).ConfigureAwait(false);
                await stdin.FlushAsync(channelToken).ConfigureAwait(false);
                await WriteFrameOrThrowAsync(
                    stdin,
                    SandboxFrames.Hello(handshake, sequence: 1),
                    channelToken).ConfigureAwait(false);
                var ready = await receiver.ReadFrameAsync(channelToken).ConfigureAwait(false);
                if (ready.IsEndOfStream)
                {
                    protocolError = new(
                        SandboxChannelErrorReason.TruncatedFrame,
                        "helper stdout ended before ready");
                }
                else if (!ready.Succeeded)
                {
                    protocolError = ready.Error;
                }
                else if (ready.Frame!.Kind != SandboxFrameKind.Ready ||
                         ready.Frame.Payload is not SandboxReadyPayload)
                {
                    protocolError = new(
                        SandboxChannelErrorReason.UnexpectedFrame,
                        "worker did not answer with ready");
                }
                else
                {
                    await WriteFrameOrThrowAsync(
                        stdin,
                        SandboxFrames.Invoke(
                            handshake.InvocationId,
                            callId: 1,
                            operation,
                            sequence: 2),
                        channelToken).ConfigureAwait(false);
                    long hostSequence = 3;
                    while (true)
                    {
                        var guestRead = await receiver.ReadFrameAsync(channelToken).ConfigureAwait(false);
                        if (guestRead.IsEndOfStream)
                        {
                            protocolError = new(
                                SandboxChannelErrorReason.TruncatedFrame,
                                "worker stdout ended before a terminal frame");
                            break;
                        }

                        if (!guestRead.Succeeded)
                        {
                            protocolError = guestRead.Error;
                            break;
                        }

                        var guestFrame = guestRead.Frame!;
                        if (guestFrame.Kind == SandboxFrameKind.Request &&
                            guestFrame.Payload is SandboxRequestPayload requestPayload &&
                            guestFrame.CallId is { } requestCallId)
                        {
                            var call = new SandboxHostCall(
                                requestPayload.Operation,
                                requestPayload.ResourceId,
                                requestPayload.Arguments);
                            if (workerTime is not null)
                            {
                                workerBudget -= stopwatch.Elapsed - workerStarted;
                                workerTime.CancelAfter(Timeout.InfiniteTimeSpan);
                                if (workerBudget <= TimeSpan.Zero)
                                    throw new OperationCanceledException();
                            }
                            var reply = await InvokeHostCallAsync(
                                    hostCall,
                                    call,
                                    linked.Token)
                                .ConfigureAwait(false);
                            if (workerTime is not null)
                            {
                                workerStarted = stopwatch.Elapsed;
                                workerTime.CancelAfter(workerBudget);
                            }
                            var encoded = SandboxHostCallCodec.Encode(
                                reply,
                                SandboxChannelLimits.Default);
                            if (!encoded.Succeeded)
                            {
                                reply = SandboxHostCallReply.Failure(
                                    "host_call.invalid",
                                    "host call reply was invalid");
                                encoded = SandboxHostCallCodec.Encode(
                                    reply,
                                    SandboxChannelLimits.Default);
                            }

                            if (!encoded.Succeeded || encoded.Envelope is null)
                            {
                                protocolError = new(
                                    SandboxChannelErrorReason.InvalidFrame,
                                    "host call reply could not be encoded");
                                break;
                            }

                            await WriteFrameOrThrowAsync(
                                stdin,
                                SandboxFrames.Response(
                                    handshake.InvocationId,
                                    requestCallId,
                                    encoded.Envelope,
                                    sequence: hostSequence++),
                                channelToken).ConfigureAwait(false);
                            continue;
                        }

                        if (SandboxFrameKinds.IsTerminal(guestFrame.Kind))
                        {
                            terminal = guestFrame;
                            break;
                        }

                        protocolError = new(
                            SandboxChannelErrorReason.UnexpectedFrame,
                            "worker emitted a non-terminal frame before terminal");
                        break;
                    }
                }
            }
            catch (IOException)
            {
                protocolError ??= new(
                    SandboxChannelErrorReason.TruncatedFrame,
                    "helper pipe could not be written");
            }
            catch (ObjectDisposedException)
            {
                protocolError ??= new(
                    SandboxChannelErrorReason.TruncatedFrame,
                    "helper pipe is closed");
            }
            catch (InvalidOperationException)
            {
                protocolError ??= new(
                    SandboxChannelErrorReason.TruncatedFrame,
                    "helper pipe is no longer writable");
            }
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
                cancelled = true;
            else
                timedOut = true;
        }
        catch (OutputLimitExceededException)
        {
            protocolError = new(
                SandboxChannelErrorReason.FrameTooLarge,
                "worker stdout exceeds the plan output bound");
        }

        try
        {
            process.StandardInput.Close();
        }
        catch (Exception exception) when (
            exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }

        if (!cancelled && !timedOut)
        {
            if (protocolError is not null)
            {
                await StopAbandonedHelperAsync(process, cgroupParent).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await process.WaitForExitAsync(channelToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested)
                        cancelled = true;
                    else
                        timedOut = true;
                    await StopAbandonedHelperAsync(process, cgroupParent).ConfigureAwait(false);
                }
            }
        }
        else
        {
            await StopAbandonedHelperAsync(process, cgroupParent).ConfigureAwait(false);
        }

        if (terminal is not null &&
            protocolError is null &&
            !cancelled &&
            !timedOut)
        {
            try
            {
                var trailing = await receiver.ReadFrameAsync(channelToken).ConfigureAwait(false);
                if (!trailing.IsEndOfStream)
                {
                    protocolError = trailing.Error ?? new(
                        SandboxChannelErrorReason.TerminalViolation,
                        "worker emitted a frame after its terminal response");
                }
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                    cancelled = true;
                else
                    timedOut = true;
                await StopAbandonedHelperAsync(process, cgroupParent).ConfigureAwait(false);
            }
            catch (OutputLimitExceededException)
            {
                protocolError = new(
                    SandboxChannelErrorReason.FrameTooLarge,
                    "worker stdout exceeds the plan output bound");
            }
            catch (IOException)
            {
                protocolError = new(
                    SandboxChannelErrorReason.TruncatedFrame,
                    "worker stdout could not be drained");
            }
        }

        var stderr = await stderrTask.ConfigureAwait(false);
        int? exitCode = process.HasExited ? process.ExitCode : null;

        if (cancelled || timedOut)
        {
            return new SandboxChannelExecutionResult(
                cancelled ? SandboxExecutionStatus.Cancelled : SandboxExecutionStatus.TimedOut,
                terminal,
                protocolError,
                exitCode,
                stderr.Value,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray<SandboxRefusal>.Empty);
        }

        if (exitCode == SandboxHelperProtocol.RefusalExitCode)
        {
            return new SandboxChannelExecutionResult(
                SandboxExecutionStatus.Refused,
                null,
                null,
                exitCode,
                stderr.Value,
                stderr.Truncated,
                stopwatch.Elapsed,
                SandboxHelperProtocol.ParseRefusal(stderr.Value));
        }

        if (protocolError is not null)
        {
            return new SandboxChannelExecutionResult(
                SandboxExecutionStatus.Refused,
                terminal,
                protocolError,
                exitCode,
                stderr.Value,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray.Create(new SandboxRefusal(
                    SandboxRefusalReason.HelperProtocolInvalid,
                    $"{protocolError.Code}: {protocolError.Detail ?? "protocol error"}")));
        }

        if (terminal is null)
        {
            protocolError = new(
                SandboxChannelErrorReason.TruncatedFrame,
                "worker exited without a terminal frame");
            return new SandboxChannelExecutionResult(
                SandboxExecutionStatus.Refused,
                null,
                protocolError,
                exitCode,
                stderr.Value,
                stderr.Truncated,
                stopwatch.Elapsed,
                ImmutableArray.Create(new SandboxRefusal(
                    SandboxRefusalReason.HelperProtocolInvalid,
                    $"{protocolError.Code}: {protocolError.Detail}")));
        }

        return new SandboxChannelExecutionResult(
            SandboxExecutionStatus.Exited,
            terminal,
            null,
            exitCode,
            stderr.Value,
            stderr.Truncated,
            stopwatch.Elapsed,
            ImmutableArray<SandboxRefusal>.Empty);
    }

    private static async Task<SandboxHostCallReply> InvokeHostCallAsync(
        Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? hostCall,
        SandboxHostCall call,
        CancellationToken ct)
    {
        if (hostCall is null)
        {
            return SandboxHostCallReply.Failure(
                "host_call.unavailable",
                "host calls are not enabled for this invocation");
        }

        try
        {
            var task = hostCall(call, ct);
            if (task is null)
            {
                return SandboxHostCallReply.Failure(
                    "host_call.invalid",
                    "host call handler returned no reply");
            }

            var reply = await task.WaitAsync(ct).ConfigureAwait(false);
            return reply ?? SandboxHostCallReply.Failure(
                "host_call.invalid",
                "host call handler returned no reply");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return SandboxHostCallReply.Failure(
                "host_call.failed",
                "host call handler failed");
        }
    }

    private static async Task WriteFrameOrThrowAsync(
        Stream output,
        SandboxFrame frame,
        CancellationToken ct)
    {
        var result = await SandboxChannelCodec.WriteFrameAsync(
            output,
            frame,
            SandboxChannelLimits.Default,
            ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            throw new IOException(
                result.Error?.Detail ?? "channel frame could not be written");
        }
    }

    private static async Task WaitForExitIgnoringErrorsAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static async Task StopAbandonedHelperAsync(Process process, string cgroupParent)
    {
        TryKillTree(process);
        await WaitForExitIgnoringErrorsAsync(process).ConfigureAwait(false);
        CleanupAbandonedCgroup(cgroupParent, process.Id);
    }

    private static void CleanupAbandonedCgroup(string cgroupParent, int helperPid)
    {
        if (!OperatingSystem.IsLinux()
            || helperPid <= 0
            || !SandboxHelperProtocol.IsValidCgroupParent(cgroupParent))
        {
            return;
        }

        var baseName = "rook-sandbox-" + helperPid.ToString(System.Globalization.CultureInfo.InvariantCulture);
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var name = attempt == 0 ? baseName : baseName + "-" + attempt.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            var path = Path.Combine(cgroupParent, name);
            if (!Directory.Exists(path))
                continue;
            for (var retry = 0; retry < 20; retry++)
            {
                try
                {
                    Directory.Delete(path, recursive: false);
                    break;
                }
                catch (DirectoryNotFoundException)
                {
                    break;
                }
                catch (IOException)
                {
                    Thread.Sleep(10);
                }
                catch (UnauthorizedAccessException)
                {
                    break;
                }
            }
        }
    }

    private ImmutableArray<SandboxRefusal> ValidatePlan(
        SandboxLaunchPlan plan,
        SandboxLaunchRequest request,
        out string cgroupParent)
    {
        cgroupParent = string.Empty;
        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        if (plan.Probe is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanUnavailable,
                "plan has no probe evidence"));
            return refusals.ToImmutable();
        }

        if (!plan.Probe.IsAvailable)
        {
            if (plan.Probe.Refusals.IsDefaultOrEmpty)
                refusals.Add(new(
                    SandboxRefusalReason.PlanUnavailable,
                    "plan probe is unavailable"));
            else
                refusals.AddRange(plan.Probe.Refusals);
            return refusals.ToImmutable();
        }

        if (plan.Probe.Snapshot is null)
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanUnavailable,
                "plan probe snapshot is null"));
            return refusals.ToImmutable();
        }

        // Re-run the pure planner against the probe snapshot captured in the plan. This checks the
        // supplied launch request, path/environment rules and control evidence without recapturing
        // real host state or starting anything.
        var revalidated = LinuxSandboxPlanner.Plan(
            plan.Profile,
            request,
            plan.Probe.Snapshot);
        if (!revalidated.IsAllowed || revalidated.Plan is null)
        {
            if (revalidated.Refusals.IsDefaultOrEmpty)
                refusals.Add(new(
                    SandboxRefusalReason.PlanInvalid,
                    "launch request did not validate against the plan"));
            else
                refusals.AddRange(revalidated.Refusals);
            return refusals.ToImmutable();
        }

        var canonical = revalidated.Plan;
        if (!MatchesPlan(plan, canonical))
        {
            refusals.Add(new(
                SandboxRefusalReason.PlanInvalid,
                "plan does not match the validated launch request"));
            return refusals.ToImmutable();
        }

        var bounds = SandboxHelperProtocol.ValidateBounds(canonical);
        if (!bounds.IsEmpty)
        {
            refusals.AddRange(bounds);
            return refusals.ToImmutable();
        }

        var snapshot = canonical.Probe.Snapshot;
        if (!snapshot.CgroupV2.UnifiedV2 ||
            snapshot.CgroupV2.CurrentPath is not { } currentPath ||
            !LinuxSandboxProbe.TryParseCgroupV2Path(
                "0::" + currentPath + "\n",
                out var parsed) ||
            !string.Equals(parsed, currentPath, StringComparison.Ordinal))
        {
            refusals.Add(new(
                SandboxRefusalReason.CgroupV2Unavailable,
                "delegated cgroup v2 path is unavailable"));
            return refusals.ToImmutable();
        }

        cgroupParent = string.Equals(currentPath, "/", StringComparison.Ordinal)
            ? LinuxSandboxHostProbe.CgroupV2MountPath
            : LinuxSandboxHostProbe.CgroupV2MountPath + currentPath;
        if (!SandboxHelperProtocol.IsValidCgroupParent(cgroupParent))
        {
            refusals.Add(new(
                SandboxRefusalReason.CgroupV2Unavailable,
                "delegated cgroup v2 path is not safe"));
            return refusals.ToImmutable();
        }

        return refusals.ToImmutable();
    }

    private static bool MatchesPlan(SandboxLaunchPlan supplied, SandboxLaunchPlan canonical)
    {
        if (supplied.Profile is null || canonical.Profile is null ||
            supplied.Limits is null || canonical.Limits is null)
            return false;
        if (!string.Equals(supplied.Profile.Id, canonical.Profile.Id, StringComparison.Ordinal) ||
            supplied.Profile.Version != canonical.Profile.Version ||
            supplied.Profile.MinimumLandlockAbi != canonical.Profile.MinimumLandlockAbi ||
            !SequenceEqual(
                supplied.Profile.RequiredCgroupControllers,
                canonical.Profile.RequiredCgroupControllers) ||
            !Equals(supplied.Limits, canonical.Limits) ||
            !string.Equals(supplied.Executable, canonical.Executable, StringComparison.Ordinal) ||
            !string.Equals(
                supplied.PrivateRuntimeRoot,
                canonical.PrivateRuntimeRoot,
                StringComparison.Ordinal) ||
            !SequenceEqual(supplied.ReadOnlyRoots, canonical.ReadOnlyRoots) ||
            !SequenceEqual(supplied.WritableRoots, canonical.WritableRoots) ||
            supplied.Mode != canonical.Mode ||
            !SequenceEqual(supplied.Arguments, canonical.Arguments) ||
            !string.Equals(
                supplied.WorkingDirectory,
                canonical.WorkingDirectory,
                StringComparison.Ordinal) ||
            !EnvironmentEqual(supplied.Environment, canonical.Environment))
            return false;
        return supplied.Probe.IsAvailable && canonical.Probe.IsAvailable;
    }

    private static bool SequenceEqual(
        ImmutableArray<string> left,
        ImmutableArray<string> right)
    {
        if (left.IsDefault || right.IsDefault)
            return left.IsDefault && right.IsDefault;
        if (left.Length != right.Length)
            return false;
        for (var index = 0; index < left.Length; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static bool EnvironmentEqual(
        ImmutableDictionary<string, string>? left,
        ImmutableDictionary<string, string>? right)
    {
        if (left is null || right is null)
            return left is null && right is null;
        if (left.Count != right.Count)
            return false;
        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var other) ||
                !string.Equals(value, other, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static async Task<BoundedOutput> ReadBoundedAsync(Stream stream, int limit)
    {
        var buffer = new byte[4096];
        using var retained = new MemoryStream(Math.Min(limit, 4096));
        var truncated = false;
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);
            }
            catch (IOException)
            {
                break;
            }

            if (read == 0)
                break;
            var space = limit - checked((int)retained.Length);
            if (space > 0)
                retained.Write(buffer, 0, Math.Min(space, read));
            if (read > space)
                truncated = true;
        }

        return new BoundedOutput(
            Encoding.UTF8.GetString(retained.ToArray()),
            truncated);
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
        catch (Win32Exception)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill();
            }
            catch (Exception exception) when (
                exception is InvalidOperationException or Win32Exception or NotSupportedException)
            {
            }
        }
        catch (NotSupportedException)
        {
        }
    }

    private static SandboxExecutionResult Refused(
        SandboxRefusal refusal,
        TimeSpan duration) =>
        Refused(ImmutableArray.Create(refusal), duration);

    private static SandboxExecutionResult Refused(
        ImmutableArray<SandboxRefusal> refusals,
        TimeSpan duration) =>
        new(
            SandboxExecutionStatus.Refused,
            null,
            string.Empty,
            string.Empty,
            false,
            false,
            duration,
            refusals);

    private static SandboxChannelExecutionResult ChannelRefused(
        SandboxRefusal refusal,
        TimeSpan duration) =>
        ChannelRefused(ImmutableArray.Create(refusal), duration);

    private static SandboxChannelExecutionResult ChannelRefused(
        ImmutableArray<SandboxRefusal> refusals,
        TimeSpan duration) =>
        new(
            SandboxExecutionStatus.Refused,
            null,
            null,
            null,
            string.Empty,
            false,
            duration,
            refusals);

    private sealed record BoundedOutput(string Value, bool Truncated);

    private sealed class OutputLimitExceededException : Exception;

    private sealed class BoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _limit;
        private long _read;

        internal BoundedReadStream(Stream inner, long limit)
        {
            _inner = inner;
            _limit = limit;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_read >= _limit)
                throw new OutputLimitExceededException();
            var maximum = (int)Math.Min(count, _limit - _read);
            var read = _inner.Read(buffer, offset, maximum);
            _read += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0)
                return ValueTask.FromResult(0);
            if (_read >= _limit)
                throw new OutputLimitExceededException();
            return ReadBoundedAsync(buffer, cancellationToken);
        }

        private async ValueTask<int> ReadBoundedAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken)
        {
            var maximum = (int)Math.Min(buffer.Length, _limit - _read);
            var read = await _inner
                .ReadAsync(buffer[..maximum], cancellationToken)
                .ConfigureAwait(false);
            _read += read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
