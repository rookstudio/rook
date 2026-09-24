using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace Re.Application.Operations;

/// <summary>Connects to a daemon over its Unix domain socket, sends one request, and streams the
/// reply frames until the connection closes. Disconnecting mid-stream is a detach, not a cancel: the
/// daemon keeps the operation running so a later call can re-attach.</summary>
public static class DaemonClient
{
    /// <summary>Whether a daemon is currently accepting connections on the socket.</summary>
    public static async Task<bool> IsListeningAsync(string socketPath, CancellationToken ct)
    {
        if (!File.Exists(socketPath))
            return false;
        try
        {
            using var socket = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct)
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
        string socketPath, DaemonRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct).ConfigureAwait(false);
        await using var stream = new NetworkStream(socket, ownsSocket: true);
        await DaemonProtocol.WriteAsync(stream, request, ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        while (true)
        {
            var frame = await DaemonProtocol.ReadAsync<DaemonFrame>(reader, ct).ConfigureAwait(false);
            if (frame is null)
                yield break;
            yield return frame;
        }
    }
}
