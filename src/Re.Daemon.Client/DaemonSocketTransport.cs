using System.Net;
using System.Net.Sockets;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Client;

/// <summary>One opened transport connection plus the per-run token read immediately before the
/// handshake. The stream owns the underlying socket.</summary>
internal sealed record DaemonTransportConnection(Stream Stream, string Token);

/// <summary>Opens the raw duplex stream and resolves the per-run token for one endpoint. The
/// default implementation speaks Unix domain sockets and the Windows loopback endpoint record;
/// tests supply a deterministic in-memory transport.</summary>
internal interface IDaemonTransport
{
    ValueTask<DaemonTransportConnection> ConnectAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct);
}

/// <summary>Default transport for the shared <see cref="DaemonEndpointPathInfo"/> layout. Unix
/// connects to the private socket and reads the token file; Windows reads the private loopback
/// endpoint record and re-reads it once when a connection is refused so a restarted daemon with a
/// new port/token is picked up.</summary>
internal sealed class DaemonSocketTransport : IDaemonTransport
{
    public ValueTask<DaemonTransportConnection> ConnectAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return paths.UsesLoopbackRecord
            ? ConnectLoopbackAsync(paths, ct)
            : ConnectUnixAsync(paths, ct);
    }

    private static async ValueTask<DaemonTransportConnection> ConnectUnixAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!File.Exists(paths.Endpoint))
            throw new IOException("The daemon endpoint is absent.");
        var token = paths.TokenFile is { } tokenFile
            ? DaemonEndpointStore.ReadToken(tokenFile) ?? string.Empty
            : string.Empty;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(paths.Endpoint), ct)
                .ConfigureAwait(false);
        }
        catch (SocketException exception)
        {
            socket.Dispose();
            throw new IOException("The daemon endpoint refused the connection.", exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return new DaemonTransportConnection(new NetworkStream(socket, ownsSocket: true), token);
    }

    private static async ValueTask<DaemonTransportConnection> ConnectLoopbackAsync(
        DaemonEndpointPathInfo paths, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var record = ReadValidatedRecord(paths.Endpoint);
        Socket socket;
        try
        {
            socket = await ConnectLoopbackSocketAsync(record.Port, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // A restarted daemon publishes a new port/token. Re-read once before failing.
            var refreshed = DaemonEndpointStore.ReadEndpoint(paths.Endpoint);
            if (refreshed is null)
                throw new IOException("The daemon endpoint record disappeared.");
            ValidateRecordVersion(refreshed);
            if (refreshed.Port == record.Port
                && string.Equals(refreshed.Token, record.Token, StringComparison.Ordinal))
            {
                throw;
            }
            record = refreshed;
            socket = await ConnectLoopbackSocketAsync(record.Port, ct).ConfigureAwait(false);
        }
        return new DaemonTransportConnection(new NetworkStream(socket, ownsSocket: true), record.Token);
    }

    private static DaemonEndpointRecord ReadValidatedRecord(string endpoint)
    {
        var record = DaemonEndpointStore.ReadEndpoint(endpoint)
            ?? throw new IOException("The daemon endpoint record is absent or unreadable.");
        ValidateRecordVersion(record);
        return record;
    }

    private static void ValidateRecordVersion(DaemonEndpointRecord record)
    {
        if (record.WireVersion == 0)
        {
            throw new ApiException(new ApiError(
                DaemonErrorCodes.RestartRequired,
                "The running daemon speaks a pre-typed protocol; stop/restart it."));
        }
        if (record.WireVersion != DaemonWire.WireVersion)
        {
            throw new ApiException(new ApiError(
                DaemonErrorCodes.ProtocolMismatch,
                "The published daemon endpoint record carries an incompatible wire version.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["expected"] = DaemonWire.WireVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["actual"] = record.WireVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }));
        }
    }

    private static async Task<Socket> ConnectLoopbackSocketAsync(int port, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), ct)
                .ConfigureAwait(false);
            return socket;
        }
        catch (SocketException exception)
        {
            socket.Dispose();
            throw new IOException("The daemon loopback endpoint refused the connection.", exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
