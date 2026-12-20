using System.Collections.Immutable;
using Re.Module.Sdk;

namespace Re.Platform.Local.Sandbox;

/// <summary>Host-owned launch declaration for one guest module worker dispatch. The module
/// directory is the verified snapshot; roots and writable directories are host-selected paths
/// bound into the launch plan. The guest never supplies this record.</summary>
internal sealed record SandboxGuestModule(
    string ModuleId,
    string SnapshotDirectory,
    string Assembly,
    string Entry,
    ModuleSandboxGrants Grants,
    IReadOnlyDictionary<string, string> ResolvedRoots,
    IReadOnlyDictionary<string, string> ResolvedWritableRoots,
    ImmutableArray<string> HostWritableRoots);

/// <summary>The closed operation tokens the release-owned module worker accepts.</summary>
internal static class SandboxGuestOperations
{
    internal const string Register = "guest.register@1";
    internal const string Command = "guest.command@1";
    internal const string Status = "guest.status@1";
}

/// <summary>Transport-neutral call from one guest worker to the host over the framed channel.
/// The response is encoded by the host-layer guest service; the sandbox channel only carries the
/// bounded request and reply text.</summary>
internal sealed record SandboxHostCallRequest(
    string Operation,
    string? ResourceId,
    string Arguments);

/// <summary>Transport-neutral outcome of one guest host call. A success may carry bounded value
/// text; a failure carries a stable typed code and optional bounded message.</summary>
internal sealed record SandboxHostCallOutcome(
    bool Succeeded,
    string? Value = null,
    string? Code = null,
    string? Message = null)
{
    internal static SandboxHostCallOutcome Success(string? value = null) =>
        new(true, Value: value);

    internal static SandboxHostCallOutcome Failure(string code, string? message = null) =>
        new(false, Code: code, Message: message);
}

/// <summary>The host-layer callback a production guest dispatch supplies for guest service
/// calls. It intentionally uses only platform-local transport-neutral types so the host
/// composition root does not depend on the shared channel frame copies compiled into this
/// assembly.</summary>
internal delegate Task<SandboxHostCallOutcome> SandboxHostCallHandler(
    SandboxHostCallRequest request,
    CancellationToken ct);
