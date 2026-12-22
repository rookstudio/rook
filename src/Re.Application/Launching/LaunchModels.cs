using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Launching;

/// <summary>An opaque subject selected for one supervised launch.</summary>
public sealed record LaunchTarget(string Subject, string? Kind = null);

/// <summary>Input for describing and optionally starting one process.</summary>
/// <param name="Target">The subject selected for launch.</param>
/// <param name="Identity">The identity selected for this launch, interpreted by the ecosystem.</param>
/// <param name="Executable">An exact executable target; null lets the ecosystem discover one.</param>
/// <param name="AllowLaunch">Explicit consent to the irreversible process effect.</param>
/// <param name="Offline">Start without an online session; ecosystems without one ignore it.</param>
/// <param name="ServerAddress">An optional server address to join.</param>
/// <param name="ServerPort">An optional port paired with <paramref name="ServerAddress"/>.</param>
/// <param name="Detach">Return as soon as the OS accepted the main process and keep the session
/// durable. Refused when the launch declares post-exit hooks.</param>
/// <param name="Arguments">Optional bounded argument overrides carried with this request; null
/// lets the ecosystem derive its own argument list.</param>
public sealed record ApplicationLaunchRequest(
    LaunchTarget Target,
    LaunchIdentity? Identity = null,
    string? Executable = null,
    bool AllowLaunch = false,
    bool Offline = false,
    string? ServerAddress = null,
    ushort? ServerPort = null,
    bool Detach = false,
    IReadOnlyList<string>? Arguments = null);

/// <summary>A stable launch refusal. A surface reads <see cref="Code"/> instead of matching an
/// exception message; <see cref="Next"/> is the command that resolves the refusal when one exists.</summary>
public sealed record LaunchRefusal(
    string Code,
    string Message,
    string? Next = null);

/// <summary>The exact process a launch would start, plus the effects and consent text a surface
/// shows before asking for approval. When no extension changes the process, the same
/// <see cref="Description"/> is passed to the ecosystem's <c>StartAsync</c>; when an extension
/// changes process fields, the workflow still hands the ecosystem its original resolution for
/// consistency checks and applies this effective description at the process boundary.</summary>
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

    /// <summary>The durable managed-session id for a detached launch, or null when the launch was
    /// supervised or no managed host was composed.</summary>
    public string? SessionId { get; init; }

    /// <summary>Whether the main process was started detached and the launch returned without
    /// waiting for it.</summary>
    public bool Detached { get; init; }

    /// <summary>Whether the consent gate or approved process completed as intended.</summary>
    public bool Succeeded =>
        !RecoveryRequired && Refusal is null && (!Approved || (Started && Successful));
}
