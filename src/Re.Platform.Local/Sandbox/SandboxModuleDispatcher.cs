using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Host-to-platform request for one guest module operation. The request names only the
/// admitted module and operation token; authority, resources and the confined worker channel are
/// resolved inside the platform seam. HostCalls optionally lets the guest issue bounded
/// service calls over the same framed channel; null keeps the channel one-way.</summary>
internal sealed record SandboxModuleDispatchRequest(string ModuleId, string Operation)
{
    // Host-only dispatch policy, never supplied by a guest frame.
    internal int StagedResponseBytes { get; init; }
    internal bool WaitForSession { get; init; }

    internal Func<SandboxHostCall, CancellationToken, Task<SandboxHostCallReply>>? HostCalls
    {
        get;
        init;
    }

    /// <summary>Host-selected guest module launch declaration; non-null dispatches the
    /// release-owned module worker instead of the closed fixture worker.</summary>
    internal SandboxGuestModule? Guest
    {
        get;
        init;
    }

    /// <summary>Host-layer guest service callback using transport-neutral types. The platform
    /// worker host adapts it to the framed channel's host-call callback.</summary>
    internal SandboxHostCallHandler? HostCallHandler
    {
        get;
        init;
    }
}

/// <summary>Typed outcome of one sandbox module dispatch. A refusal carries a stable typed code
/// (a <c>sandbox.*</c> code for admission and platform refusals, or the broker/guest refusal code
/// where the host broker or worker produced one); no caller may treat a refusal or a cancellation
/// as permission to run the operation in-process.</summary>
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
/// The generation dispatcher consults this before any guest work; it never falls back to
/// in-process execution when the sandbox is unavailable. Production composes the Linux x86-64
/// worker host with the host broker session and durable ledger; tests may inject a seam.</summary>
internal interface ISandboxModuleDispatcher
{
    Task<SandboxModuleDispatchResult> DispatchAsync(
        SandboxModuleDispatchRequest request,
        CancellationToken ct);
}
