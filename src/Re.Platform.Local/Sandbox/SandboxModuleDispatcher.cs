namespace Re.Platform.Local.Sandbox;

/// <summary>Host-to-platform request for one guest module operation. The request names only the
/// admitted module and operation token; authority, resources and the confined worker channel are
/// resolved inside the platform seam.</summary>
internal sealed record SandboxModuleDispatchRequest(string ModuleId, string Operation);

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
