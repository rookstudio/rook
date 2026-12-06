using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Launching;

/// <summary>An opaque subject selected for one supervised launch.</summary>
public sealed record LaunchTarget(string Subject, string? Kind = null);

/// <summary>Input for describing and optionally starting one process.</summary>
public sealed record ApplicationLaunchRequest(
    LaunchTarget Target,
    LaunchIdentity? Identity = null,
    string? Executable = null,
    bool AllowLaunch = false,
    bool Offline = false,
    string? ServerAddress = null,
    ushort? ServerPort = null);

/// <summary>A stable launch refusal. A surface reads <see cref="Code"/> instead of matching an
/// exception message; <see cref="Next"/> is the command that resolves the refusal when one exists.</summary>
public sealed record LaunchRefusal(
    string Code,
    string Message,
    string? Next = null);

/// <summary>The exact process a launch would start, plus the effects and consent text a surface
/// shows before asking for approval. The same <see cref="Description"/> is passed to the
/// ecosystem's <c>StartAsync</c>, so a preview and an approved launch cannot diverge.</summary>
public sealed record LaunchPreview(
    PluginId Source,
    EntityRef Subject,
    LaunchDescription Description,
    IReadOnlyList<Effect> Effects,
    string Consent,
    string? Caveat);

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
    LaunchRefusal? Refusal = null,
    bool RecoveryRequired = false,
    string? Diagnostics = null)
{
    /// <summary>The exact preview this result described or started. Present for a dry run and for
    /// an approved launch, so a surface never calls the ecosystem a second time to render argv.</summary>
    public LaunchPreview? Preview { get; init; }

    /// <summary>Whether the consent gate or approved process completed as intended.</summary>
    public bool Succeeded =>
        !RecoveryRequired && Refusal is null && (!Approved || (Started && Successful));
}
