namespace Re.Modules.Management;

/// <summary>Asks a running daemon to reload its module generation through the surface adapter
/// that owns the daemon transport. Returning false means no live compatible daemon accepted the
/// reload, so the caller leaves the change installed for the next daemon start.</summary>
internal interface IDaemonReloadNotifier
{
    /// <summary>Requests a catalog generation reload; false when there is no live daemon to
    /// reload or the daemon refused the reload.</summary>
    Task<bool> RequestReloadAsync(CancellationToken ct);
}
