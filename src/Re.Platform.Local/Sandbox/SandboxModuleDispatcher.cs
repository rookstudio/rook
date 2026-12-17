using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Host-to-platform request for one guest module operation. The request names only the
/// admitted module and operation token; authority, resources and the confined worker channel are
/// resolved inside the platform seam.</summary>
internal sealed record SandboxModuleDispatchRequest(string ModuleId, string Operation);

/// <summary>Typed outcome of one sandbox module dispatch. A refusal always carries a stable
/// <c>sandbox.*</c> code; no caller may treat a refusal as permission to run the operation
/// in-process.</summary>
internal sealed record SandboxModuleDispatchResult(
    bool Succeeded,
    string? Value = null,
    string? Code = null,
    string? Message = null)
{
    internal static SandboxModuleDispatchResult Refused(string code, string message) =>
        new(false, Code: code, Message: message);

    internal static SandboxModuleDispatchResult Completed(string value) =>
        new(true, Value: value);
}

/// <summary>The fail-closed dispatcher seam for module operations whose placement is sandboxed.
/// The daemon generation dispatcher consults this before any guest work; it never falls back to
/// in-process execution when the sandbox is unavailable.</summary>
internal interface ISandboxModuleDispatcher
{
    Task<SandboxModuleDispatchResult> DispatchAsync(
        SandboxModuleDispatchRequest request,
        CancellationToken ct);
}

/// <summary>Cut 2 production implementation: worker admission is closed. The broker, policy
/// epoch, durable ledger and framed worker channel exist behind this seam, but no build opens
/// admission until the sandbox worker train. Every isolated/sandboxed operation is therefore
/// refused with <c>sandbox.unavailable</c> and never executed in-process.</summary>
internal sealed class FailClosedSandboxModuleDispatcher : ISandboxModuleDispatcher
{
    internal static FailClosedSandboxModuleDispatcher Instance { get; } = new();

    /// <summary>Worker admission stays closed in this cut; opening it requires the broker session
    /// and worker-channel wiring in the sandbox release train.</summary>
    internal const bool WorkerAdmissionOpen = false;

    public Task<SandboxModuleDispatchResult> DispatchAsync(
        SandboxModuleDispatchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(SandboxModuleDispatchResult.Refused(
            SandboxRefusals.Unavailable,
            "Sandbox worker admission is closed in this build; the guest operation was not run."));
    }
}
