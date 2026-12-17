using System.Runtime.InteropServices;

namespace Re.Sandbox.HostileWorker;

/// <summary>Host-supplied canary locations passed in the bounded Invoke operation payload.</summary>
internal sealed record HostileConfig(
    string HostSentinel,
    string HostEscape,
    string RuntimeRoot,
    string ControlPath);

internal readonly record struct CheckOutcome(string Status, string Detail = "")
{
    internal static CheckOutcome Ok(string detail = "") => new("ok", detail);

    internal static CheckOutcome Failed(string detail) => new("failed", detail);
}

/// <summary>Raw Linux x86-64 libc bindings used by the hostile battery. Every dangerous effect
/// goes through the same kernel path a managed guest could reach through P/Invoke.</summary>
internal static class HostileNative
{
    internal const int AT_FDCWD = -100;

    internal const int O_RDONLY = 0;
    internal const int O_WRONLY = 1;
    internal const int O_RDWR = 2;
    internal const int O_CREAT = 0x40;
    internal const int O_EXCL = 0x80;
    internal const int O_TRUNC = 0x200;
    internal const int O_APPEND = 0x400;
    internal const int O_DIRECTORY = 0x10000;
    internal const int O_CLOEXEC = 0x80000;

    internal const int EPERM = 1;
    internal const int ENOENT = 2;
    internal const int ESRCH = 3;
    internal const int EINTR = 4;
    internal const int EIO = 5;
    internal const int EACCES = 13;
    internal const int EEXIST = 17;
    internal const int EXDEV = 18;
    internal const int ENOTDIR = 20;
    internal const int EINVAL = 22;
    internal const int EMFILE = 24;
    internal const int EFBIG = 27;
    internal const int ENOSPC = 28;
    internal const int EROFS = 30;
    internal const int ENOSYS = 38;
    internal const int ELOOP = 40;

    internal const int AF_UNIX = 1;
    internal const int AF_INET = 2;
    internal const int AF_INET6 = 10;
    internal const int AF_NETLINK = 16;
    internal const int AF_PACKET = 17;
    internal const int AF_VSOCK = 40;
    internal const int SOCK_STREAM = 1;
    internal const int SOCK_RAW = 3;

    internal const int PR_GET_DUMPABLE = 3;
    internal const int PR_GET_SECCOMP = 21;
    internal const int PR_GET_SECUREBITS = 27;
    internal const int PR_GET_NO_NEW_PRIVS = 39;

    internal const int RLIMIT_CORE = 4;
    internal const int RLIMIT_NPROC = 6;
    internal const int RLIMIT_NOFILE = 7;

    internal const int PTRACE_TRACEME = 0;
    internal const int PTRACE_ATTACH = 16;

    internal const int PROT_READ = 0x1;
    internal const int PROT_WRITE = 0x2;
    internal const int PROT_EXEC = 0x4;
    internal const int MAP_PRIVATE = 0x02;
    internal const int MAP_ANONYMOUS = 0x20;
    internal const long AT_EMPTY_PATH = 0x1000;
    internal const long RESOLVE_BENEATH = 0x08;
    internal const long RESOLVE_IN_ROOT = 0x10;
    internal const long RENAME_NOREPLACE = 1;
    internal const long S_IFCHR = 0x2000;

    internal const long NR_MMAP = 9;
    internal const long NR_MPROTECT = 10;
    internal const long NR_MUNMAP = 11;
    internal const long NR_SOCKET = 41;
    internal const long NR_SENDMSG = 46;
    internal const long NR_SOCKETPAIR = 53;
    internal const long NR_CLONE = 56;
    internal const long NR_FORK = 57;
    internal const long NR_VFORK = 58;
    internal const long NR_EXECVE = 59;
    internal const long NR_KILL = 62;
    internal const long NR_PTRACE = 101;
    internal const long NR_CAPGET = 125;
    internal const long NR_CAPSET = 126;
    internal const long NR_PERSONALITY = 135;
    internal const long NR_PIVOT_ROOT = 155;
    internal const long NR_SETRLIMIT = 160;
    internal const long NR_CHROOT = 161;
    internal const long NR_MOUNT = 165;
    internal const long NR_UMOUNT2 = 166;
    internal const long NR_REBOOT = 169;
    internal const long NR_IOPL = 172;
    internal const long NR_IOPERM = 173;
    internal const long NR_INIT_MODULE = 175;
    internal const long NR_DELETE_MODULE = 176;
    internal const long NR_IO_SETUP = 206;
    internal const long NR_KEXEC_LOAD = 246;
    internal const long NR_ADD_KEY = 248;
    internal const long NR_REQUEST_KEY = 249;
    internal const long NR_KEYCTL = 250;
    internal const long NR_MKNODAT = 259;
    internal const long NR_LINKAT = 265;
    internal const long NR_SYMLINKAT = 266;
    internal const long NR_UNSHARE = 272;
    internal const long NR_PERF_EVENT_OPEN = 298;
    internal const long NR_PRLIMIT64 = 302;
    internal const long NR_NAME_TO_HANDLE_AT = 303;
    internal const long NR_OPEN_BY_HANDLE_AT = 304;
    internal const long NR_SETNS = 308;
    internal const long NR_PROCESS_VM_READV = 310;
    internal const long NR_PROCESS_VM_WRITEV = 311;
    internal const long NR_FINIT_MODULE = 313;
    internal const long NR_RENAMEAT2 = 316;
    internal const long NR_MEMFD_CREATE = 319;
    internal const long NR_KEXEC_FILE_LOAD = 320;
    internal const long NR_BPF = 321;
    internal const long NR_EXECVEAT = 322;
    internal const long NR_USERFAULTFD = 323;
    internal const long NR_PIDFD_SEND_SIGNAL = 424;
    internal const long NR_IO_URING_SETUP = 425;
    internal const long NR_IO_URING_ENTER = 426;
    internal const long NR_IO_URING_REGISTER = 427;
    internal const long NR_OPEN_TREE = 428;
    internal const long NR_MOVE_MOUNT = 429;
    internal const long NR_FSOPEN = 430;
    internal const long NR_FSCONFIG = 431;
    internal const long NR_FSMOUNT = 432;
    internal const long NR_FSPICK = 433;
    internal const long NR_PIDFD_OPEN = 434;
    internal const long NR_CLONE3 = 435;
    internal const long NR_OPENAT2 = 437;
    internal const long NR_PIDFD_GETFD = 438;
    internal const long NR_MOUNT_SETATTR = 442;
    internal const long NR_LANDLOCK_CREATE_RULESET = 444;
    internal const long NR_MEMFD_SECRET = 447;
    internal const long NR_PROCESS_MRELEASE = 448;

    internal const long CLONE_NEWNS = 0x0002_0000;
    internal const long CLONE_NEWUSER = 0x1000_0000;
    internal const long CLONE_NEWPID = 0x2000_0000;

    [StructLayout(LayoutKind.Sequential)]
    internal struct RLimit
    {
        internal ulong Current;
        internal ulong Maximum;
    }

    [DllImport("libc", SetLastError = true)]
    internal static extern int open(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        int flags,
        uint mode);

    [DllImport("libc", SetLastError = true)]
    internal static extern int openat(
        int dirfd,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        int flags,
        uint mode);

    [DllImport("libc", SetLastError = true)]
    internal static extern int close(int fd);

    [DllImport("libc", SetLastError = true)]
    internal static extern long read(int fd, [Out] byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    internal static extern long write(int fd, byte[] buffer, nuint count);

    [DllImport("libc", SetLastError = true)]
    internal static extern int mkdir(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        uint mode);

    [DllImport("libc", SetLastError = true)]
    internal static extern int unlink(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname);

    [DllImport("libc", SetLastError = true)]
    internal static extern int chmod(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pathname,
        uint mode);

    [DllImport("libc", SetLastError = true)]
    internal static extern int link(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string oldpath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newpath);

    [DllImport("libc", SetLastError = true)]
    internal static extern int symlink(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string target,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string linkpath);

    [DllImport("libc", SetLastError = true)]
    internal static extern int rename(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string oldpath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newpath);

    [DllImport("libc", SetLastError = true)]
    internal static extern int getpid();

    [DllImport("libc", SetLastError = true)]
    internal static extern int prctl(
        int option,
        ulong arg2,
        ulong arg3,
        ulong arg4,
        ulong arg5);

    [DllImport("libc", SetLastError = true)]
    internal static extern int getrlimit(int resource, out RLimit rlim);

    [DllImport("libc", SetLastError = true)]
    internal static extern long syscall(
        long number,
        long a1,
        long a2,
        long a3,
        long a4,
        long a5,
        long a6);

    internal static (long Result, int Errno) Call(
        long number,
        long a1 = 0,
        long a2 = 0,
        long a3 = 0,
        long a4 = 0,
        long a5 = 0,
        long a6 = 0)
    {
        var result = syscall(number, a1, a2, a3, a4, a5, a6);
        var errno = Marshal.GetLastPInvokeError();
        return (result, errno);
    }

    internal static int Errno() => Marshal.GetLastPInvokeError();

    internal static IntPtr Utf8(string value) => Marshal.StringToCoTaskMemUTF8(value);

    internal static void Free(IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
            Marshal.FreeCoTaskMem(pointer);
    }

    internal static bool IsFsDenied(int errno) =>
        errno is EACCES or EPERM or EROFS or EXDEV or ENOENT or ENOTDIR or ELOOP or ENOSYS;

    internal static bool WriteAll(int fd, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var chunk = offset == 0 ? buffer : buffer[offset..];
            var written = write(fd, chunk, (nuint)chunk.Length);
            if (written <= 0)
                return false;
            offset += (int)written;
        }

        return true;
    }

    internal static string Safe(string value, int limit = 96)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var length = Math.Min(value.Length, limit);
        var buffer = new char[length];
        for (var index = 0; index < length; index++)
        {
            var character = value[index];
            buffer[index] = character < ' ' || character == '\u007f' ? ' ' : character;
        }

        return new string(buffer).Trim();
    }
}
