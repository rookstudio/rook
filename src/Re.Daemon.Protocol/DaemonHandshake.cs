using System.Text.Json.Serialization;

namespace Re.Daemon.Protocol;

/// <summary>Capability bits advertised by a daemon and requested by a client. Additive across API
/// minor versions; a client may require only a subset of the server mask.</summary>
[Flags]
public enum DaemonCapabilities : uint
{
    /// <summary>No capabilities required.</summary>
    None = 0,

    /// <summary>Typed queries.</summary>
    Queries = 1,

    /// <summary>Read-only plans.</summary>
    Plans = 2,

    /// <summary>Operation starts, outcome reads and cancellation handles.</summary>
    Operations = 4,

    /// <summary>Prompt watching and answering.</summary>
    Prompts = 8,

    /// <summary>Explicit cooperative operation cancellation.</summary>
    Cancel = 16,

    /// <summary>State event streaming.</summary>
    StateWatch = 32,

    /// <summary>Operation event streaming.</summary>
    OperationWatch = 64,

    /// <summary>Status, stop, drain and cancel-drain control calls.</summary>
    DaemonControl = 128,

    /// <summary>Catalog reload control.</summary>
    Reload = 256,

    /// <summary>Drain control.</summary>
    Drain = 512,

    /// <summary>Scheduler-owned operations.</summary>
    ScheduledOperations = 1024,

    /// <summary>Module-contributed typed operations.</summary>
    ModuleOperations = 2048,

    /// <summary>Read-only typed instance diagnostics and bounded log tail reads.</summary>
    Diagnostics = 4096,
}

/// <summary>First client frame on every connection: token proof, versions, client identity,
/// required capabilities and optional cached catalog/epoch expectations.</summary>
public sealed record HelloRequest(
    [property: JsonRequired] string Token,
    [property: JsonRequired] int WireVersion,
    [property: JsonRequired] int ApiMajor,
    [property: JsonRequired] int ApiMinor,
    [property: JsonRequired] string ClientId,
    [property: JsonRequired] string ClientVersion,
    [property: JsonRequired] string ModuleContractVersion,
    DaemonCapabilities RequiredCapabilities = DaemonCapabilities.None,
    string? ExpectedCatalogGeneration = null,
    string? ExpectedCatalogDigest = null,
    string? ExpectedTrustMode = null,
    string? ResumeDaemonEpoch = null);

/// <summary>First server frame on a connection, sent only after token, wire/API/module-contract
/// and capability validation succeeds.</summary>
public sealed record HelloResponse(
    [property: JsonRequired] int WireVersion,
    [property: JsonRequired] int ApiMajor,
    [property: JsonRequired] int ApiMinor,
    [property: JsonRequired] int NegotiatedApiMinor,
    [property: JsonRequired] string DaemonVersion,
    [property: JsonRequired] int DaemonPid,
    [property: JsonRequired] string DaemonEpoch,
    [property: JsonRequired] string ModuleContractVersion,
    [property: JsonRequired] string CatalogGeneration,
    [property: JsonRequired] string CatalogDigest,
    [property: JsonRequired] string TrustMode,
    [property: JsonRequired] long StateRevision,
    [property: JsonRequired] DaemonCapabilities Capabilities,
    [property: JsonRequired] int MaxFrameBytes,
    [property: JsonRequired] int MaxEventHistory,
    [property: JsonRequired] int MaxRetainedOperations,
    [property: JsonRequired] int MaxInFlightCalls,
    [property: JsonRequired] int MaxStreamsPerConnection,
    [property: JsonRequired] bool Draining);

/// <summary>Pure handshake rules shared by the server, client and tests.</summary>
public static class DaemonHandshake
{
    /// <summary>Additive minor negotiation: the connection uses the lower minor version.</summary>
    public static int NegotiateApiMinor(int clientMinor, int serverMinor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(clientMinor);
        ArgumentOutOfRangeException.ThrowIfNegative(serverMinor);
        return Math.Min(clientMinor, serverMinor);
    }

    /// <summary>Whether the server capability mask covers every required bit.</summary>
    public static bool SatisfiesCapabilities(
        DaemonCapabilities server,
        DaemonCapabilities required) =>
        (required & ~server) == 0;

    /// <summary>The requested capability bits the server does not offer.</summary>
    public static DaemonCapabilities UnsupportedCapabilities(
        DaemonCapabilities server,
        DaemonCapabilities required) =>
        required & ~server;

    /// <summary>Whether the daemon boot epoch matches the resume epoch the client supplied. A
    /// mismatch is a resync signal even when the catalog identity happens to match. An omitted
    /// resume epoch never requests a stale-epoch check.</summary>
    public static bool MatchesResumeEpoch(HelloRequest request, HelloResponse response)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        return request.ResumeDaemonEpoch is null
            || string.Equals(
                request.ResumeDaemonEpoch,
                response.DaemonEpoch,
                StringComparison.Ordinal);
    }

    /// <summary>Whether the response's catalog identity matches every expectation the request
    /// supplied. A mismatch is a client resync signal, never a handshake refusal.</summary>
    public static bool MatchesExpectedCatalog(HelloRequest request, HelloResponse response)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        return (request.ExpectedCatalogGeneration is null
                || string.Equals(
                    request.ExpectedCatalogGeneration,
                    response.CatalogGeneration,
                    StringComparison.Ordinal))
            && (request.ExpectedCatalogDigest is null
                || string.Equals(
                    request.ExpectedCatalogDigest,
                    response.CatalogDigest,
                    StringComparison.Ordinal))
            && (request.ExpectedTrustMode is null
                || string.Equals(
                    request.ExpectedTrustMode,
                    response.TrustMode,
                    StringComparison.Ordinal));
    }
}
