namespace Re.Application.Operations;

/// <summary>What a submit request resolves to: the work to host, or a reason it could not be
/// accepted. Kept surface-neutral so the server never learns what an operation actually does.</summary>
public sealed record SubmitSpec(
    string OperationId,
    string Title,
    Func<IProgress<OperationProgress>, CancellationToken, Task<OperationTerminal>> Run);

/// <summary>The outcome of resolving a submit: the work to host, or a human reason it was refused.
/// Exactly one side is set.</summary>
public sealed record SubmitResolution(SubmitSpec? Spec, string? Error)
{
    /// <summary>Accepts the request, naming the work to host.</summary>
    public static SubmitResolution Accept(SubmitSpec spec) => new(spec, null);

    /// <summary>Refuses the request with a human-readable reason.</summary>
    public static SubmitResolution Refuse(string error) => new(null, error);
}

/// <summary>Resolves a submit request into hostable work, asynchronously so a target name can be
/// resolved to an id before the operation is acked. The composition root supplies it, so the
/// transport stays free of any product knowledge.</summary>
public delegate Task<SubmitResolution> DaemonSubmitResolver(
    DaemonRequest request, CancellationToken ct);
