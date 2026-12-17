using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon;

/// <summary>Bound listener for the typed daemon endpoint: a private Unix-domain socket on Unix or
/// a loopback TCP socket whose port/token are published in the private endpoint record on
/// Windows-style layouts. The caller owns publication, token and pid files.</summary>
internal sealed class DaemonEndpointListener : IDisposable
{
    private readonly Socket _socket;
    private int _disposed;

    private DaemonEndpointListener(Socket socket, bool loopback, int? port)
    {
        _socket = socket;
        IsLoopback = loopback;
        Port = port;
    }

    /// <summary>The loopback port for a published endpoint record; null for a Unix socket.</summary>
    internal int? Port { get; }

    internal bool IsLoopback { get; }

    internal static (DaemonEndpointListener? Listener, string? Error) Bind(
        DaemonEndpointPathInfo paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        try
        {
            DaemonProtocolFiles.EnsurePrivateDirectory(paths.RuntimeRoot);
            if (paths.UsesLoopbackRecord)
            {
                var loopback = new Socket(
                    AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    loopback.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    loopback.Listen(16);
                    var port = ((IPEndPoint)loopback.LocalEndPoint!).Port;
                    return (new DaemonEndpointListener(loopback, loopback: true, port), null);
                }
                catch
                {
                    loopback.Dispose();
                    throw;
                }
            }
            var unix = new Socket(
                AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                unix.Bind(new UnixDomainSocketEndPoint(paths.Endpoint));
                unix.Listen(16);
                if (!OperatingSystem.IsWindows())
                {
                    try
                    {
                        File.SetUnixFileMode(
                            paths.Endpoint,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    }
                    catch (Exception exception) when (
                        exception is IOException
                            or UnauthorizedAccessException
                            or PlatformNotSupportedException)
                    {
                        // The private parent directory mode is the primary barrier; a filesystem
                        // that rejects chmod on socket nodes still keeps the socket owner-only.
                    }
                }
                return (new DaemonEndpointListener(unix, loopback: false, port: null), null);
            }
            catch
            {
                unix.Dispose();
                throw;
            }
        }
        catch (Exception exception) when (
            exception is SocketException
                or IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or ArgumentException)
        {
            return (
                null,
                $"Could not bind the daemon endpoint '{paths.Endpoint}': "
                + ApiRedaction.RedactText(exception.Message));
        }
    }

    private Func<CancellationToken, Task>? _acceptFault;

    /// <summary>Test seam invoked before each accept attempt; throwing a <see cref="SocketException"/>
    /// simulates a transient accept failure without breaking the bound listener.</summary>
    internal Func<CancellationToken, Task>? AcceptFault
    {
        get => _acceptFault;
        set => _acceptFault = value;
    }

    internal async Task<Socket?> AcceptAsync(CancellationToken ct)
    {
        var failures = 0;
        while (true)
        {
            if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                return null;
            try
            {
                if (_acceptFault is { } fault)
                    await fault(ct).ConfigureAwait(false);
                return await _socket.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
            catch (SocketException exception)
            {
                if (ct.IsCancellationRequested || Volatile.Read(ref _disposed) != 0)
                    return null;
                failures++;
                var delay = RetryDelay(failures);
                Console.Error.WriteLine(
                    "daemon: accepting a connection failed: "
                    + ApiRedaction.RedactText(exception.Message)
                    + "; retrying in "
                    + delay.TotalMilliseconds.ToString(
                        CultureInfo.InvariantCulture) + " ms.");
                try
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }
    }

    private static TimeSpan RetryDelay(int failures)
    {
        var exponent = Math.Min(Math.Max(failures - 1, 0), 6);
        return TimeSpan.FromMilliseconds(Math.Min(500, 10 * (1 << exponent)));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        try
        {
            _socket.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}
