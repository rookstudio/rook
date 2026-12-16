using System.Collections.Immutable;

namespace Re.Platform.Local.Sandbox;

internal enum SandboxExecutionStatus
{
    Exited = 0,
    TimedOut = 1,
    Cancelled = 2,
    Refused = 3,
}

/// <summary>Outcome of one fresh sandbox launch attempt. A helper-side refusal is always
/// <see cref="SandboxExecutionStatus.Refused"/> with typed refusals; a non-zero worker exit is an
/// <see cref="SandboxExecutionStatus.Exited"/> process result and never a successful confinement
/// claim. Output is bounded diagnostic bytes and is never parsed as trusted guest protocol.</summary>
internal sealed record SandboxExecutionResult(
    SandboxExecutionStatus Status,
    int? ExitCode,
    string Stdout,
    string Stderr,
    bool StdoutTruncated,
    bool StderrTruncated,
    TimeSpan Duration,
    ImmutableArray<SandboxRefusal> Refusals)
{
    internal bool IsRefused =>
        Status == SandboxExecutionStatus.Refused && !Refusals.IsDefaultOrEmpty;

    internal bool IsSuccess =>
        Status == SandboxExecutionStatus.Exited &&
        ExitCode == 0 &&
        Refusals.IsDefaultOrEmpty;
}
