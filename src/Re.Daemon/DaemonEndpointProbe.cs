using System.Net;
using System.Net.Sockets;
using Re.Daemon.Protocol;
using Re.Product;

namespace Re.Daemon;

/// <summary>Connect-only probe used before recovery mutates shared state: verifies that neither a
/// live typed daemon nor an older daemon listening on the same endpoint can be displaced. A
/// successful connection proves a process is accepting; the probe never reads or writes frames.</summary>
internal static class DaemonEndpointProbe
{
    internal static bool IsAnswering(DaemonEndpointPathInfo paths, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            if (paths.UsesLoopbackRecord)
            {
                var record = DaemonEndpointStore.ReadEndpoint(paths.Endpoint);
                if (record is null)
                    return false;
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                return TryConnect(socket, new IPEndPoint(IPAddress.Loopback, record.Port), timeout);
            }
            if (!File.Exists(paths.Endpoint))
                return false;
            using var unix = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            return TryConnect(unix, new UnixDomainSocketEndPoint(paths.Endpoint), timeout);
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or UnauthorizedAccessException
                or ArgumentException
                or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryConnect(Socket socket, EndPoint endpoint, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMilliseconds(1));
        try
        {
            socket.ConnectAsync(endpoint, cts.Token).AsTask().GetAwaiter().GetResult();
            return true;
        }
        catch (Exception exception) when (
            exception is SocketException or OperationCanceledException or ObjectDisposedException)
        {
            return false;
        }
    }
}
