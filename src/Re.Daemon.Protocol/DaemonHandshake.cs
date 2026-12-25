using System.Security.Cryptography;
using System.Text;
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

    /// <summary>Module-supplied overview surfaces and typed surface edit dispatch.</summary>
    Surfaces = 8192,

    /// <summary>Optional surface package install planning and operation dispatch.</summary>
    SurfaceInstall = 16384,

    /// <summary>Optional explicit surface package removal planning and dispatch; a removal can
    /// never be interpreted by a daemon that only knows installation.</summary>
    SurfaceRemove = 32768,

    /// <summary>Optional provider-owned surface form planning and reviewed submission dispatch.</summary>
    SurfaceForm = 65536,

    /// <summary>Optional private surface exchange planning, direct read-only dispatch and reviewed
    /// effectful dispatch with short-lived results.</summary>
    SurfaceExchange = 131072,
}

/// <summary>First client frame on every connection: token proof, versions, client identity,
/// required capabilities and optional cached catalog/epoch expectations. <see cref="Token"/> is
/// kept only as an empty compatibility field; the client proves possession with
/// <see cref="ClientProof"/> over its fresh <see cref="ClientNonce"/>.</summary>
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
    string? ResumeDaemonEpoch = null)
{
    /// <summary>Fresh client nonce (64 lower-case hexadecimal characters) for this handshake.</summary>
    [JsonRequired]
    public string ClientNonce { get; init; } = string.Empty;

    /// <summary>HMAC-SHA256 proof that the client knows the daemon token, bound to the client nonce.</summary>
    [JsonRequired]
    public string ClientProof { get; init; } = string.Empty;
}

/// <summary>First server frame on a connection, sent only after token, wire/API/module-contract
/// and capability validation succeeds. The server also proves knowledge of the token over the
/// client and server nonces so a stale loopback endpoint cannot impersonate the daemon.</summary>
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
    [property: JsonRequired] bool Draining)
{
    /// <summary>Fresh server nonce (64 lower-case hexadecimal characters) for this handshake.</summary>
    [JsonRequired]
    public string ServerNonce { get; init; } = string.Empty;

    /// <summary>HMAC-SHA256 proof that the server knows the token, bound to both nonces.</summary>
    [JsonRequired]
    public string ServerProof { get; init; } = string.Empty;
}

/// <summary>Pure handshake rules shared by the server, client and tests.</summary>
public static class DaemonHandshake
{
    /// <summary>Length of a hex-encoded 256-bit handshake nonce.</summary>
    public const int NonceHexLength = 64;

    /// <summary>First API minor that carries optional surface package installation.</summary>
    public const int SurfaceInstallApiMinor = 7;

    /// <summary>First API minor that carries explicit surface package removal and package
    /// target/release/update metadata.</summary>
    public const int SurfaceRemovalApiMinor = 8;

    /// <summary>First API minor that carries provider-owned surface form planning and reviewed
    /// submission dispatch.</summary>
    public const int SurfaceFormApiMinor = 9;

    /// <summary>First API minor that carries private surface exchange planning, direct read-only
    /// dispatch and reviewed effectful dispatch.</summary>
    public const int SurfaceExchangeApiMinor = 10;

    private const string ClientProofDomain = "rook-daemon-client-v1\n";
    private const string ServerProofDomain = "rook-daemon-server-v1\n";

    /// <summary>Creates a fresh 256-bit nonce as 64 lower-case hexadecimal characters.</summary>
    public static string NewNonce() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>Whether a value is a 64-character hexadecimal nonce.</summary>
    public static bool IsValidNonce(string? nonce) =>
        nonce is { Length: NonceHexLength } && nonce.All(char.IsAsciiHexDigit);

    /// <summary>Client proof that it knows the run token, bound to its fresh nonce.</summary>
    public static string ComputeClientProof(string token, string clientNonce) =>
        ComputeProof(token, ClientProofDomain + clientNonce);

    /// <summary>Server proof that it knows the run token, bound to both handshake nonces.</summary>
    public static string ComputeServerProof(
        string token,
        string clientNonce,
        string serverNonce) =>
        ComputeProof(
            token,
            ServerProofDomain + clientNonce + "\n" + serverNonce);

    /// <summary>Verifies the client proof without leaking the token through timing.</summary>
    public static bool VerifyClientProof(
        string token,
        string? clientNonce,
        string? clientProof) =>
        IsValidNonce(clientNonce)
        && !string.IsNullOrEmpty(token)
        && FixedTimeHexEquals(
            ComputeClientProof(token, clientNonce!),
            clientProof);

    /// <summary>Verifies the server proof without leaking the token through timing.</summary>
    public static bool VerifyServerProof(
        string token,
        string? clientNonce,
        string? serverNonce,
        string? serverProof) =>
        IsValidNonce(clientNonce)
        && IsValidNonce(serverNonce)
        && !string.IsNullOrEmpty(token)
        && FixedTimeHexEquals(
            ComputeServerProof(token, clientNonce!, serverNonce!),
            serverProof);

    private static string ComputeProof(string token, string message)
    {
        var key = Encoding.UTF8.GetBytes(token ?? string.Empty);
        var data = Encoding.UTF8.GetBytes(message);
        using var hmac = new HMACSHA256(key);
        return Convert.ToHexStringLower(hmac.ComputeHash(data));
    }

    private static bool FixedTimeHexEquals(string expected, string? actual)
    {
        if (actual is null || actual.Length != expected.Length)
            return false;
        var left = Encoding.UTF8.GetBytes(expected);
        var right = Encoding.UTF8.GetBytes(actual.ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    /// <summary>Additive minor negotiation: the connection uses the lower minor version.</summary>
    public static int NegotiateApiMinor(int clientMinor, int serverMinor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(clientMinor);
        ArgumentOutOfRangeException.ThrowIfNegative(serverMinor);
        return Math.Min(clientMinor, serverMinor);
    }

    /// <summary>Whether a successful handshake negotiated one optional feature: the server
    /// advertises the capability bit and the negotiated minor is at least the introducing minor.</summary>
    public static bool OffersFeature(
        HelloResponse response,
        DaemonCapabilities feature,
        int introducedApiMinor)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfNegative(introducedApiMinor);
        return response.NegotiatedApiMinor >= introducedApiMinor
            && (response.Capabilities & feature) == feature;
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
