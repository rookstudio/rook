namespace Re.Daemon.Client;

/// <summary>Starts the daemon process. A thin seam so lifecycle logic is testable with a fake that
/// brings an endpoint up in-process rather than spawning a real executable.</summary>
public interface IDaemonProcessLauncher
{
    /// <summary>Spawns a detached daemon and returns its process id, or null when the platform hides
    /// it. The call returns once the process is launched, not once it is listening; the caller polls
    /// the endpoint for a typed handshake.</summary>
    Task<int?> StartAsync(CancellationToken ct);
}
