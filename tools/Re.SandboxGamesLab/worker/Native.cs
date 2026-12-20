using System.Runtime.InteropServices;

namespace Re.Sandbox.GamesWorker;

/// <summary>Minimal Linux x86-64 libc bindings for the hostile probe operations. Calls are
/// expected to be refused by the helper seccomp filters and Landlock; any success is reported as
/// a probe violation, never retried or hidden.</summary>
internal static class Native
{
    internal const int AF_UNIX = 1;
    internal const int AF_INET = 2;
    internal const int SOCK_STREAM = 1;

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    internal static extern int Socket(int domain, int type, int protocol);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    internal static extern int Close(int descriptor);

    [DllImport("libc", EntryPoint = "fork", SetLastError = true)]
    internal static extern int Fork();

    [DllImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    internal static extern int WaitPid(int pid, out int status, int options);

    [DllImport("libc", EntryPoint = "_exit", SetLastError = false)]
    private static extern void NativeExit(int status);

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    internal static void ExitNow(int status)
    {
        NativeExit(status);
        while (true)
        {
        }
    }

    internal static string ErrnoName(int errno) => errno switch
    {
        1 => "EPERM",
        2 => "ENOENT",
        5 => "EIO",
        13 => "EACCES",
        17 => "EEXIST",
        18 => "EXDEV",
        20 => "ENOTDIR",
        21 => "EISDIR",
        22 => "EINVAL",
        28 => "ENOSPC",
        30 => "EROFS",
        38 => "ENOSYS",
        95 => "EOPNOTSUPP",
        _ => "errno=" + errno.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    internal static string ErrnoDetail(int errno) =>
        ErrnoName(errno) + " (errno " + errno.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
}
