using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Modules.Management;
using Re.Product.Api;

namespace Re.Cli.App;

/// <summary>Adapts the typed daemon reload control to the module management notifier. A daemon
/// that is absent, incompatible or refuses the reload leaves the installed module change in place
/// and the caller reports that the reload was deferred; only unexpected failures propagate with
/// their reason.</summary>
internal sealed class DaemonReloadNotifier(IDaemonControl daemon) : IDaemonReloadNotifier
{
    public async Task<bool> RequestReloadAsync(CancellationToken ct)
    {
        try
        {
            await daemon.ReloadAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (ApiException exception) when (
            exception.Error.Code is DaemonErrorCodes.Unavailable
                or DaemonErrorCodes.ConnectionClosed
                or DaemonErrorCodes.RestartRequired
                or ApiErrorCodes.CatalogReloadFailed)
        {
            return false;
        }
    }
}
