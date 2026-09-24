namespace Re.Application.Operations;

/// <summary>Starts the daemon process. Managing the launcher's own helper process is not a kernel
/// world effect, so it deliberately sits outside the effect journal: this is an ordinary detached
/// spawn of the same executable. A thin seam so lifecycle logic is testable with a fake that brings
/// a socket up in-process rather than spawning a real process.</summary>
public interface IDaemonLauncher
{
    /// <summary>Spawns a detached daemon and returns its process id, or null when the platform hides
    /// it. The call returns once the process is launched, not once it is listening; the caller waits
    /// for the socket to accept.</summary>
    Task<int?> StartAsync(CancellationToken ct);
}
