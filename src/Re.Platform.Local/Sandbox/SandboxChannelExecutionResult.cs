using System.Collections.Immutable;
using Re.Host.Sandbox;

namespace Re.Platform.Local.Sandbox;

/// <summary>Outcome of one helper-managed worker channel invocation. Terminal is present only
/// when the worker emitted a strict terminal guest frame; ProtocolError carries a typed framing
/// refusal for malformed, truncated, oversized or trailing traffic. IsSuccess requires an exit
/// code of zero, a Result frame and no protocol or helper refusal.</summary>
internal sealed record SandboxChannelExecutionResult(
    SandboxExecutionStatus Status,
    SandboxFrame? Terminal,
    SandboxChannelError? ProtocolError,
    int? ExitCode,
    string Stderr,
    bool StderrTruncated,
    TimeSpan Duration,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsSuccess =>
        Status == SandboxExecutionStatus.Exited &&
        ExitCode == 0 &&
        ProtocolError is null &&
        Refusals.IsDefaultOrEmpty &&
        Terminal is { Kind: SandboxFrameKind.Result, Payload: SandboxResultPayload };

    internal string? ResultValue =>
        Terminal?.Payload is SandboxResultPayload result ? result.Value : null;

    internal string? FailureCode => Terminal?.Payload switch
    {
        SandboxFailurePayload failure => failure.Code,
        SandboxCancelledPayload cancelled => cancelled.Code,
        _ => null,
    };

    internal string? FailureMessage =>
        Terminal?.Payload is SandboxFailurePayload failure ? failure.Message : null;
}
