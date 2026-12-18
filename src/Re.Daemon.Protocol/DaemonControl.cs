using System.Text.Json.Serialization;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Client acknowledgement of a resync/resume point after refreshing state snapshots.
/// The daemon validates the supplied cursor against the live epoch, catalog generation, revision
/// and retained state history before accepting it.</summary>
public sealed record AcknowledgeResyncCall(
    [property: JsonRequired] StateCursor Cursor) : DaemonCall;

/// <summary>Reads the daemon status snapshot.</summary>
public sealed record StatusCall() : DaemonCall;

/// <summary>Full status snapshot for machine consumers and lifecycle decisions.</summary>
public sealed record StatusReply([property: JsonRequired] DaemonStatusSnapshot Status) : DaemonReply;

/// <summary>Requests daemon shutdown and optionally cancellation of active operations.</summary>
public sealed record StopCall(
    [property: JsonRequired] int GraceSeconds,
    [property: JsonRequired] bool CancelActive) : DaemonCall;

/// <summary>Whether the stop request was accepted; shutdown begins after the reply.</summary>
public sealed record StopReply([property: JsonRequired] bool Accepted) : DaemonReply;

/// <summary>Requests daemon drain: refuse new operation starts while queries continue.</summary>
public sealed record DrainCall([property: JsonRequired] int TimeoutSeconds) : DaemonCall;

/// <summary>Whether the daemon became idle within the requested timeout.</summary>
public sealed record DrainReply([property: JsonRequired] bool Drained) : DaemonReply;

/// <summary>Cancels an active daemon drain.</summary>
public sealed record CancelDrainCall() : DaemonCall;

/// <summary>Acknowledgement for a control call with no payload.</summary>
public sealed record ControlOkReply() : DaemonReply;

/// <summary>Requests a catalog generation reload on the open daemon.</summary>
public sealed record ReloadCall() : DaemonCall;

/// <summary>Authoritative state identity confirmed for an accepted resync acknowledgement. The
/// cursor is the daemon's current resume point; digest and trust mode update reconnect handshake
/// expectations without a stale catalog resync.</summary>
public sealed record AcknowledgeResyncReply(
    [property: JsonRequired] StateCursor Cursor,
    string? CatalogDigest = null,
    string? TrustMode = null) : DaemonReply;

/// <summary>Identity of the catalog generation after a successful reload.</summary>
public sealed record ReloadReply(
    [property: JsonRequired] string CatalogGeneration,
    [property: JsonRequired] string CatalogDigest,
    [property: JsonRequired] string TrustMode,
    [property: JsonRequired] string ModuleContractVersion,
    [property: JsonRequired] IReadOnlyList<string> ChangedModules) : DaemonReply;

/// <summary>Heartbeat ping body on a Ping frame; correlation id is always 0.</summary>
public sealed record PingCall([property: JsonRequired] long Nonce);

/// <summary>Heartbeat reply body on a Pong frame; echoes the ping nonce.</summary>
public sealed record PongReply([property: JsonRequired] long Nonce);

/// <summary>Daemon status reported by <see cref="StatusReply"/> and compared with
/// <see cref="HelloResponse"/> during version skew checks.</summary>
public sealed record DaemonStatusSnapshot(
    [property: JsonRequired] string DaemonVersion,
    [property: JsonRequired] int WireVersion,
    [property: JsonRequired] int ApiMajor,
    [property: JsonRequired] int ApiMinor,
    [property: JsonRequired] string DaemonEpoch,
    [property: JsonRequired] int Pid,
    [property: JsonRequired] string ModuleContractVersion,
    [property: JsonRequired] string CatalogGeneration,
    [property: JsonRequired] string CatalogDigest,
    [property: JsonRequired] string TrustMode,
    [property: JsonRequired] long StateRevision,
    [property: JsonRequired] DateTimeOffset StartedAt,
    [property: JsonRequired] int ActiveOperations,
    [property: JsonRequired] int Connections,
    [property: JsonRequired] int ActiveStreams,
    [property: JsonRequired] bool Draining,
    [property: JsonRequired] DaemonCapabilities Capabilities,
    [property: JsonRequired] int MaxFrameBytes,
    [property: JsonRequired] int MaxEventHistory,
    [property: JsonRequired] int MaxRetainedOperations,
    [property: JsonRequired] int MaxInFlightCalls,
    [property: JsonRequired] int MaxStreamsPerConnection);
