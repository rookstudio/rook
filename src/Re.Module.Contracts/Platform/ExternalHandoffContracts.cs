using System.Text.Json.Serialization;

namespace Re.Platform;

/// <summary>The target kind tokens a module may declare in <c>sandbox.grants.json</c> launchable
/// grants and a host may hand off. The host decides how each kind is opened; a guest only names
/// a concrete target.</summary>
public static class ExternalHandoffTargets
{
    /// <summary>A store-owned app reached through a declared store executable, optionally with
    /// arguments.</summary>
    public const string StoreApp = "store-app";

    /// <summary>An external URI opened through the OS shell handler.</summary>
    public const string ExternalUri = "external-uri";

    /// <summary>A game launchable handled by the host launch workflow.</summary>
    public const string Game = "game";

    /// <summary>A tool launchable handled by a host-confined process path.</summary>
    public const string Tool = "tool";
}

/// <summary>One request to hand an external action to the host. The target is either an external
/// URI (validated against a declared scheme allowlist) or an executable target for a declared
/// store app. Arguments are optional for a store-app executable handoff and refused for a URI
/// handoff; <see cref="Scheme"/> optionally states the expected URI scheme so a caller can bind
/// it explicitly to a declared grant.</summary>
/// <param name="Target">The concrete URI or store-app executable target.</param>
/// <param name="Arguments">Optional argument tokens for a store-app executable handoff.</param>
/// <param name="Scheme">Optional lower-case URI scheme token expected for an external URI target.</param>
/// <param name="Name">Optional declared launchable grant name; when present it must match the
/// selected grant exactly.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExternalHandoffRequest(
    string Target,
    IReadOnlyList<string>? Arguments = null,
    string? Scheme = null,
    string? Name = null);

/// <summary>The bounded outcome of one external handoff. Expected OS failures are returned as a
/// typed refusal instead of an exception.</summary>
/// <param name="Started">True when the OS accepted the handoff request.</param>
/// <param name="ErrorCode">A stable refusal code, or null when accepted.</param>
/// <param name="Error">A bounded human-readable failure, or null when accepted.</param>
/// <param name="ProcessId">The short-lived front process id when the OS exposed one.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ExternalHandoffResult(
    bool Started,
    string? ErrorCode = null,
    string? Error = null,
    int? ProcessId = null);

/// <summary>The host-owned external handoff seam. In-process modules receive the host
/// implementation; guest modules receive a host-proxied implementation that enforces declared
/// sandbox launchable grants and per-dispatch process consent.</summary>
public interface IExternalHandoff
{
    /// <summary>Opens one store-app or external-URI handoff and reports whether the OS accepted
    /// it. Expected OS failures are returned as a typed result.</summary>
    Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default);
}
