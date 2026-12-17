using Re.Daemon.Protocol;

namespace Re.Daemon.Client;

/// <summary>Point-in-time view of the daemon endpoint for status surfaces. <see cref="PidAlive"/>
/// is true only when the recorded pid still matches its recorded start identity, so a reused pid
/// reads as stale. <see cref="IncompatibleReason"/> carries a stable daemon error code when the
/// endpoint answered with an incompatible or pre-typed protocol.</summary>
public sealed record DaemonClientStatus(
    bool Listening,
    int? Pid,
    bool PidAlive,
    string Endpoint,
    DaemonStatusSnapshot? Snapshot = null,
    string? IncompatibleReason = null)
{
    /// <summary>Whether the endpoint answered with a compatible typed handshake.</summary>
    public bool Compatible => IncompatibleReason is null;

    /// <summary>Whether a compatible daemon answered the status call.</summary>
    public bool Running => Listening && Compatible && Snapshot is not null;
}
