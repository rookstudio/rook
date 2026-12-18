using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>Lifecycle and control surface over the typed daemon. Implemented by
/// <see cref="DaemonClient"/>; surfaces depend on this interface so they can be tested against a
/// fake control without a socket.</summary>
public interface IDaemonControl
{
    /// <summary>Reads local endpoint/pid identity and, when the endpoint answers, the daemon's
    /// status snapshot. A missing daemon is a successful read with <c>Listening=false</c>; an
    /// incompatible or pre-typed endpoint is reported through <c>IncompatibleReason</c> instead
    /// of throwing.</summary>
    Task<DaemonClientStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Starts the daemon unless one is already accepting typed connections. A concurrent
    /// start is single-flight and the process launcher is invoked at most once.</summary>
    Task<DaemonLifecycle> StartAsync(CancellationToken ct = default);

    /// <summary>Requests graceful shutdown, waits for the endpoint to stop answering, and falls
    /// back to a verified pid signal only when the endpoint cannot be asked.</summary>
    Task<DaemonLifecycle> StopAsync(
        int graceSeconds = 10, bool cancelActive = false, CancellationToken ct = default);

    /// <summary>Ensures the daemon is running for autostart/background policy. The process
    /// launcher is invoked at most once for this client's lifetime.</summary>
    Task<DaemonLifecycle> EnsureRunningAsync(CancellationToken ct = default);

    /// <summary>Requests daemon drain for an update and waits up to <paramref name="timeout"/> for
    /// active work to finish. A <c>daemon.busy</c> refusal is thrown as an <c>ApiException</c>
    /// carrying the active operation ids in its error details.</summary>
    Task<bool> DrainForUpdateAsync(TimeSpan timeout, CancellationToken ct = default);

    /// <summary>Cancels an active daemon drain.</summary>
    Task CancelDrainAsync(CancellationToken ct = default);

    /// <summary>Reloads the daemon catalog generation; a <c>catalog.reload-failed</c> refusal is
    /// thrown as an <c>ApiException</c> and leaves the old generation current.</summary>
    Task<ReloadReply> ReloadAsync(CancellationToken ct = default);

    /// <summary>Acknowledges a resync/resume point to the daemon. The daemon validates that the
    /// supplied cursor matches the live daemon epoch, catalog generation, revision and retained
    /// state history; a stale point fails with a typed <c>daemon.reload-required</c> refusal and
    /// leaves the client resync guard in place. On success the client clears its resync guard and
    /// adopts the returned authoritative cursor and catalog identity. Cancellation abandons only
    /// the wait and never acknowledges locally.</summary>
    Task<AcknowledgeResyncReply> AcknowledgeResyncAsync(
        StateCursor cursor, CancellationToken ct = default) =>
        throw Unavailable();

    /// <summary>Acknowledges the client's current known resume point (or the handshake cursor
    /// when none was observed yet) through the same server-validated control path.</summary>
    Task<AcknowledgeResyncReply> AcknowledgeResyncAsync(CancellationToken ct = default) =>
        throw Unavailable();

    private static ApiException Unavailable() => new(new ApiError(
        ApiErrorCodes.CapabilityUnavailable,
        "This daemon control implementation does not provide resync acknowledgement.",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["capability"] = "resync-acknowledgement",
        }));
}
