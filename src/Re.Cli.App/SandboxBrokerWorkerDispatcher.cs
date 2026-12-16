using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Cli.App;

/// <summary>Composition-root adapter binding the host broker's dispatch seam to one prepared
/// confined worker launch. The host session chooses the validated invocation identity, policy
/// epoch and approval ticket; this adapter only forwards that identity to the real executor
/// channel and translates the closed outcome.</summary>
internal sealed class SandboxBrokerWorkerDispatcher : ISandboxWorkerDispatcher
{
    private readonly SandboxWorkerBridge _bridge;
    private readonly SandboxLaunchPlan? _plan;
    private readonly SandboxLaunchRequest? _request;

    internal SandboxBrokerWorkerDispatcher(
        SandboxExecutor executor,
        SandboxLaunchPlan? plan,
        SandboxLaunchRequest? request)
    {
        ArgumentNullException.ThrowIfNull(executor);
        _bridge = new SandboxWorkerBridge(executor);
        _plan = plan;
        _request = request;
    }

    public async Task<SandboxWorkerDispatchResult> InvokeAsync(
        SandboxWorkerDispatchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = await _bridge.InvokeAsync(
                _plan,
                _request,
                request.ProfileId,
                request.ProfileVersion,
                request.DescriptorDigest,
                request.InvocationId,
                request.SessionId,
                request.Operation,
                ct)
            .ConfigureAwait(false);
        return outcome.Kind switch
        {
            SandboxWorkerBridge.ResultKind => SandboxWorkerDispatchResult.Success(
                outcome.Value ?? string.Empty),
            SandboxWorkerBridge.FailureKind => SandboxWorkerDispatchResult.Failure(
                outcome.Code ?? "sandbox.worker-failure",
                outcome.Message),
            SandboxWorkerBridge.CancelledKind => SandboxWorkerDispatchResult.Cancelled(
                outcome.Code ?? "sandbox.cancelled"),
            _ => SandboxWorkerDispatchResult.TransportFailure(
                outcome.Code ?? "sandbox.unavailable",
                outcome.Message),
        };
    }
}
