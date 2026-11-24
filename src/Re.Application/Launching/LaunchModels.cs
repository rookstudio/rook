using Re.Abi;
using Re.Kernel.Contracts;

namespace Re.Application.Launching;

/// <summary>An opaque subject selected for one supervised launch.</summary>
public sealed record LaunchTarget(string Subject, string? Kind = null);

/// <summary>Input for describing and optionally starting one process.</summary>
public sealed record ApplicationLaunchRequest(
    LaunchTarget Target,
    string? Identity = null,
    string? Executable = null,
    bool AllowLaunch = false,
    bool Offline = false);

/// <summary>A GUI-neutral result for one supervised launch.</summary>
public sealed record ApplicationLaunchResult(
    PluginId Source,
    EntityRef Subject,
    bool Approved,
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    string Consent,
    string? Caveat,
    IReadOnlyList<string> Recovered,
    string? Refusal = null,
    bool RecoveryRequired = false,
    string? Diagnostics = null)
{
    /// <summary>Whether the consent gate or approved process completed as intended.</summary>
    public bool Succeeded =>
        !RecoveryRequired && Refusal is null && (!Approved || (Started && Successful));
}
