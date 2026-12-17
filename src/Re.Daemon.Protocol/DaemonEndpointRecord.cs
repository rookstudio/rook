using System.Text.Json.Serialization;

namespace Re.Daemon.Protocol;

/// <summary>Loopback endpoint publication for platforms without a user-private Unix socket. The
/// token is the per-run bearer credential embedded only in this private record. <c>WireVersion</c>
/// stays optional on decode so a legacy record without it reads as version 0 for skew probing.</summary>
public sealed record DaemonEndpointRecord(
    [property: JsonRequired] int Port,
    [property: JsonRequired] string Token,
    int WireVersion);

/// <summary>Process identity recorded beside the daemon endpoint: the pid alone is not an identity
/// because the kernel reuses pids, so verified signals compare the recorded start time and, when
/// available, the real uid.</summary>
public sealed record DaemonPidRecord(
    [property: JsonRequired] int Pid,
    long? StartedAtUnixMs,
    int? Uid);
