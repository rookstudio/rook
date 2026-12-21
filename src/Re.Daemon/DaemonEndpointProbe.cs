using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Re.Daemon.Protocol;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Probe used before recovery mutates shared state: verifies that neither a live typed
/// daemon nor an older daemon listening on the same endpoint can be displaced. For an endpoint
/// with a token it performs a read-only authenticated handshake, so a bare TCP listener on a
/// stale loopback port is not mistaken for the real daemon. A tokenless legacy Unix socket keeps
/// the conservative connect-only check.</summary>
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
                using var socket = new Socket(
                    AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                return ProbeSocket(
                    socket,
                    new IPEndPoint(IPAddress.Loopback, record.Port),
                    record.Token,
                    timeout);
            }
            if (!File.Exists(paths.Endpoint))
                return false;
            using var unix = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            var token = paths.TokenFile is null
                ? null
                : DaemonEndpointStore.ReadToken(paths.TokenFile);
            return ProbeSocket(
                unix,
                new UnixDomainSocketEndPoint(paths.Endpoint),
                token,
                timeout);
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or UnauthorizedAccessException
                or ArgumentException
                or OperationCanceledException
                or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool ProbeSocket(
        Socket socket,
        EndPoint endpoint,
        string? token,
        TimeSpan timeout)
    {
        var effective = timeout > TimeSpan.Zero ? timeout : TimeSpan.FromMilliseconds(1);
        using var cts = new CancellationTokenSource(effective);
        socket.ConnectAsync(endpoint, cts.Token).AsTask().GetAwaiter().GetResult();
        if (token is null || !DaemonEndpointStore.IsValidToken(token))
        {
            // A tokenless socket is a legacy or partially initialised daemon: preserve the
            // conservative refusal rather than risk displacing it.
            return true;
        }

        try
        {
            using var stream = new NetworkStream(socket, ownsSocket: true);
            var nonce = DaemonHandshake.NewNonce();
            var request = new HelloRequest(
                string.Empty,
                DaemonWire.WireVersion,
                ApplicationApiVersion.Major,
                ApplicationApiVersion.Minor,
                "rook-daemon-probe",
                "0",
                ModuleContract.Version.ToString(CultureInfo.InvariantCulture))
            {
                ClientNonce = nonce,
                ClientProof = DaemonHandshake.ComputeClientProof(token, nonce),
            };
            DaemonFrameCodec.WriteFrameAsync(
                    stream, DaemonFrameKind.Hello, 0, request, cts.Token)
                .GetAwaiter().GetResult();
            var header = DaemonFrameCodec.ReadHeaderAsync(stream, cts.Token)
                .GetAwaiter().GetResult();
            if (header is null)
                return false;
            if (header.Value.Kind == DaemonFrameKind.Error)
            {
                _ = DaemonFrameCodec.ReadBodyAsync(
                        stream,
                        header.Value,
                        DaemonProtocolJsonContext.Default.ApiError,
                        cts.Token)
                    .GetAwaiter().GetResult();
                // A typed error frame proves a daemon process owns the endpoint, even when the
                // daemon is skewed or refuses our probe.
                return true;
            }
            if (header.Value.Kind != DaemonFrameKind.Hello)
                return false;
            var response = DaemonFrameCodec.ReadBodyAsync(
                    stream,
                    header.Value,
                    DaemonProtocolJsonContext.Default.HelloResponse,
                    cts.Token)
                .GetAwaiter().GetResult();
            return DaemonHandshake.VerifyServerProof(
                token,
                nonce,
                response.ServerNonce,
                response.ServerProof);
        }
        catch (Exception exception) when (
            exception is IOException
                or SocketException
                or OperationCanceledException
                or ObjectDisposedException
                or DaemonProtocolException)
        {
            return false;
        }
    }
}

