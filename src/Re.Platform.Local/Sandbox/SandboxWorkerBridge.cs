using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Transport-neutral result of one confined worker channel invocation. The broker
/// bridge lives in the host layer; this record carries only closed outcome fields and bounded
/// detail text, never a guest frame, handle or secret.</summary>
internal sealed record SandboxWorkerBridgeResult(
    string Kind,
    string? Value = null,
    string? Code = null,
    string? Message = null);

/// <summary>Adapts the release-owned executor channel to a name-based dispatch seam. The broker
/// validates the invocation and approval ticket before calling this bridge; the bridge then
/// launches the helper with a handshake whose identity fields came from that validated binding,
/// performs the strict Hello/Ready/Invoke/terminal exchange and maps the typed result back.</summary>
internal sealed class SandboxWorkerBridge
{
    internal const string ResultKind = "result";
    internal const string FailureKind = "failure";
    internal const string CancelledKind = "cancelled";
    internal const string TransportFailureKind = "transport-failure";

    private readonly ISandboxChannelExecutor _executor;

    internal SandboxWorkerBridge(ISandboxChannelExecutor executor)
    {
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
    }

    internal async Task<SandboxWorkerBridgeResult> InvokeAsync(
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request,
        string profileId,
        int profileVersion,
        string descriptorDigest,
        string invocationId,
        string sessionId,
        string operation,
        CancellationToken ct = default,
        Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? hostCall = null)
    {
        var handshake = new SandboxHandshake(
            profileId,
            profileVersion,
            descriptorDigest,
            invocationId,
            sessionId);
        var outcome = await _executor.ExecuteChannelWithCallsAsync(
                plan,
                request,
                handshake,
                operation,
                hostCall,
                ct)
            .ConfigureAwait(false);
        if (outcome.IsSuccess)
        {
            return new SandboxWorkerBridgeResult(
                ResultKind,
                Value: outcome.ResultValue ?? string.Empty);
        }

        if (outcome.Terminal?.Payload is SandboxFailurePayload failure)
        {
            return new SandboxWorkerBridgeResult(
                FailureKind,
                Code: failure.Code,
                Message: failure.Message);
        }
        if (outcome.Terminal?.Payload is SandboxCancelledPayload cancelled)
        {
            return new SandboxWorkerBridgeResult(
                CancelledKind,
                Code: cancelled.Code);
        }
        if (outcome.ProtocolError is { } protocolError)
        {
            return new SandboxWorkerBridgeResult(
                TransportFailureKind,
                Code: protocolError.Code,
                Message: protocolError.Detail);
        }
        if (!outcome.Refusals.IsDefaultOrEmpty)
        {
            var refusal = outcome.Refusals[0];
            return new SandboxWorkerBridgeResult(
                TransportFailureKind,
                Code: refusal.Code,
                Message: refusal.Detail);
        }
        if (outcome.Status == SandboxExecutionStatus.Cancelled)
        {
            return new SandboxWorkerBridgeResult(
                CancelledKind,
                Code: "sandbox.cancelled");
        }
        if (outcome.Status == SandboxExecutionStatus.TimedOut)
        {
            return new SandboxWorkerBridgeResult(
                TransportFailureKind,
                Code: "sandbox.timeout",
                Message: "worker channel exceeded its wall-time budget");
        }

        return new SandboxWorkerBridgeResult(
            TransportFailureKind,
            Code: "sandbox.unavailable",
            Message: "worker channel produced no terminal result");
    }
}
