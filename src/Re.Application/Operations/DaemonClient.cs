using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace Re.Application.Operations;

/// <summary>Connects to a daemon over its Unix domain socket or Windows loopback endpoint, sends
/// one request, and streams the reply frames until the connection closes. Disconnecting mid-stream is a detach, not a cancel: the
/// daemon keeps the operation running so a later call can re-attach.</summary>
public static class DaemonClient
{
    /// <summary>Whether a daemon is currently accepting connections on the endpoint. Linux uses
    /// the Unix socket itself; Windows reads the loopback endpoint record published by the server.</summary>
    public static async Task<bool> IsListeningAsync(string endpointPath, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            if (DaemonEndpoint.Read(endpointPath) is not { } endpoint)
                return false;
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(
                    System.Net.IPAddress.Loopback, endpoint.Port, ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception exception) when (exception is SocketException or IOException)
            {
                return false;
            }
        }

        if (!File.Exists(endpointPath))
            return false;
        try
        {
            using var socket = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpointPath), ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>Sends one request and yields each reply frame in order until the stream ends.</summary>
    public static async IAsyncEnumerable<DaemonFrame> SendAsync(
        string endpointPath, DaemonRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
        {
            if (DaemonEndpoint.Read(endpointPath) is not { } endpoint)
            {
                throw new IOException(
                    $"The daemon endpoint '{endpointPath}' is missing or unreadable.");
            }
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(
                System.Net.IPAddress.Loopback, endpoint.Port, ct).ConfigureAwait(false);
            await using var tcp = client.GetStream();
            await tcp.WriteAsync(
                Encoding.ASCII.GetBytes(endpoint.Token + "\n"), ct).ConfigureAwait(false);
            await tcp.FlushAsync(ct).ConfigureAwait(false);
            await DaemonProtocol.WriteAsync(tcp, request, ct).ConfigureAwait(false);
            using var tcpReader = new StreamReader(tcp, Encoding.UTF8, leaveOpen: true);
            var boundedTcp = new DaemonProtocol.BoundedLineReader(
                tcpReader, DaemonProtocol.MaximumFrameChars);
            while (true)
            {
                var frame = await DaemonProtocol.ReadAsync<DaemonFrame>(boundedTcp, ct)
                    .ConfigureAwait(false);
                if (frame is null)
                    yield break;
                yield return frame;
            }
        }

        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpointPath), ct).ConfigureAwait(false);
        await using var stream = new NetworkStream(socket, ownsSocket: true);
        await DaemonProtocol.WriteAsync(stream, request, ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var bounded = new DaemonProtocol.BoundedLineReader(
            reader, DaemonProtocol.MaximumFrameChars);
        while (true)
        {
            var frame = await DaemonProtocol.ReadAsync<DaemonFrame>(bounded, ct)
                .ConfigureAwait(false);
            if (frame is null)
                yield break;
            yield return frame;
        }
    }
}
