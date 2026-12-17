using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Re.Daemon;

internal enum PeerIdentityResult
{
    Allowed,
    Rejected,
    Unavailable,
}

/// <summary>Unix peer identity check shared by the daemon listener: a same-user peer is required
/// when the platform exposes credentials (<c>SO_PEERCRED</c> on Linux, <c>getpeereid</c> on macOS).
/// When the platform or runtime cannot expose the peer uid, the check reports
/// <see cref="PeerIdentityResult.Unavailable"/> and the listener relies on the private runtime
/// directory and per-run token. No credential value is ever logged.</summary>
internal static class DaemonPeerIdentity
{
    private const int SolSocket = 1;
    private const int SoPeerCred = 17;
    private const int UcredSize = 12;
    private const int UcredUidOffset = 4;

    internal static PeerIdentityResult Verify(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                Span<byte> buffer = stackalloc byte[UcredSize];
                var read = socket.GetRawSocketOption(SolSocket, SoPeerCred, buffer);
                if (read < UcredSize)
                    return PeerIdentityResult.Unavailable;
                var peerUid = MemoryMarshal.Read<uint>(buffer.Slice(UcredUidOffset, 4));
                return IsSameUser(peerUid, EffectiveUid())
                    ? PeerIdentityResult.Allowed
                    : PeerIdentityResult.Rejected;
            }
            if (OperatingSystem.IsMacOS())
            {
                if (GetPeerEid((int)socket.Handle, out var peerUid, out _) != 0)
                    return PeerIdentityResult.Unavailable;
                return IsSameUser(peerUid, EffectiveUid())
                    ? PeerIdentityResult.Allowed
                    : PeerIdentityResult.Rejected;
            }
            return PeerIdentityResult.Unavailable;
        }
        catch (Exception exception) when (
            exception is SocketException
                or NotSupportedException
                or PlatformNotSupportedException
                or DllNotFoundException
                or EntryPointNotFoundException
                or InvalidOperationException
                or ObjectDisposedException)
        {
            return PeerIdentityResult.Unavailable;
        }
    }

    internal static bool IsSameUser(uint peerUid, uint effectiveUid) => peerUid == effectiveUid;

    private static uint EffectiveUid()
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        return GetEuid();
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

    [DllImport("libc", EntryPoint = "getpeereid")]
    private static extern int GetPeerEid(int fd, out uint uid, out uint gid);
}
