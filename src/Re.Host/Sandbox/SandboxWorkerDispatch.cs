namespace Re.Host.Sandbox;

/// <summary>How one dispatched worker channel invocation ended. The transport adapter translates
/// its runner-specific outcome into this closed set; the broker session decides the ledger
/// transition and never treats a transport outcome as authority by itself.</summary>
internal enum SandboxWorkerDispatchKind
{
    Result,
    Failure,
    Cancelled,
    TransportFailure,
}

/// <summary>Supervisor-owned channel identity passed to a worker transport. Every field is
/// bounded and validated before the worker process is started.</summary>
internal sealed record SandboxWorkerDispatchRequest(
    string ProfileId,
    int ProfileVersion,
    string DescriptorDigest,
    string InvocationId,
    string SessionId,
    string Operation)
{
    internal bool IsWellFormed(SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        return SandboxFieldValidation.IsField(ProfileId, effective.MaxFieldBytes)
            && ProfileVersion > 0
            && SandboxFieldValidation.IsDigest(DescriptorDigest)
            && SandboxFieldValidation.IsField(InvocationId, effective.MaxFieldBytes)
            && SandboxFieldValidation.IsField(SessionId, effective.MaxFieldBytes)
            && SandboxFieldValidation.IsField(Operation, effective.MaxFieldBytes);
    }
}

internal sealed record SandboxWorkerDispatchResult(
    SandboxWorkerDispatchKind Kind,
    string? Value = null,
    string? Code = null,
    string? Message = null)
{
    internal static SandboxWorkerDispatchResult Success(string value) =>
        new(SandboxWorkerDispatchKind.Result, Value: value);

    internal static SandboxWorkerDispatchResult Failure(string code, string? message) =>
        new(SandboxWorkerDispatchKind.Failure, Code: code, Message: message);

    internal static SandboxWorkerDispatchResult Cancelled(string code) =>
        new(SandboxWorkerDispatchKind.Cancelled, Code: code);

    internal static SandboxWorkerDispatchResult TransportFailure(string code, string? message) =>
        new(SandboxWorkerDispatchKind.TransportFailure, Code: code, Message: message);

    internal bool IsWellFormed(SandboxChannelLimits? limits = null)
    {
        var effective = limits ?? SandboxChannelLimits.Default;
        var codeOk = Code is null
            || SandboxFieldValidation.IsField(Code, effective.MaxFieldBytes);
        var messageOk = Message is null
            || SandboxFieldValidation.IsBoundedString(Message, effective.MaxStringBytes);
        return Kind switch
        {
            SandboxWorkerDispatchKind.Result =>
                Value is not null
                && SandboxFieldValidation.IsBoundedString(Value, effective.MaxStringBytes)
                && Code is null
                && Message is null,
            SandboxWorkerDispatchKind.Failure =>
                Value is null && codeOk && messageOk,
            SandboxWorkerDispatchKind.Cancelled =>
                Value is null && codeOk && Message is null,
            SandboxWorkerDispatchKind.TransportFailure =>
                Value is null && codeOk && messageOk,
            _ => false,
        };
    }
}

/// <summary>The host-facing seam from a broker session to the release-owned worker runner.
/// Implementations bind the dispatch identity to the strict framed Hello/Ready/Invoke/terminal
/// exchange and return only the closed outcome; they never receive authority or raw handles.</summary>
internal interface ISandboxWorkerDispatcher
{
    Task<SandboxWorkerDispatchResult> InvokeAsync(
        SandboxWorkerDispatchRequest request,
        CancellationToken ct);
}
