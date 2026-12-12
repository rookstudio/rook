using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Re.Kernel;

/// <summary>Descriptor-relative filesystem operations on Linux. A path is resolved once against a
/// trusted root, then every parent component is opened with <c>O_DIRECTORY|O_NOFOLLOW</c> and the
/// final mutation is a <c>renameat</c>/<c>unlinkat</c> through those descriptors. Replacing a parent
/// with a symbolic link between the check and the mutation therefore fails the open instead of
/// redirecting the rename, and a swapped final entry is unlinked rather than followed.</summary>
internal static class SafeTree
{
    /// <summary>Whether descriptor-relative operations are available here.</summary>
    public static bool Available => OperatingSystem.IsLinux();

    /// <summary>Opens one directory below <paramref name="root"/> without following any symbolic
    /// link in the walked suffix, creating missing directories when asked.</summary>
    public static int OpenDirectory(string root, string relative, bool create)
    {
        if (!Available)
            throw new PlatformNotSupportedException("descriptor-relative paths require Linux");

        var full = Path.GetFullPath(root);
        var handle = Native.open(
            full, Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec, 0);
        if (handle < 0)
        {
            if (!create)
                throw Native.Error($"cannot open '{full}'");
            Directory.CreateDirectory(full);
            handle = Native.open(
                full, Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec, 0);
            if (handle < 0)
                throw Native.Error($"cannot open '{full}'");
        }
        try
        {
            foreach (var segment in Segments(relative))
            {
                var next = Native.openat(
                    handle, segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec, 0);
                if (next < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error != Native.ENoEnt || !create)
                        throw Native.Error($"cannot open '{Path.Combine(full, relative)}'", error);
                    if (Native.mkdirat(handle, segment, Native.Mode0755) != 0
                        && Marshal.GetLastPInvokeError() != Native.EExist)
                        throw Native.Error(
                            $"cannot create '{Path.Combine(full, relative)}'");
                    next = Native.openat(
                        handle, segment,
                        Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec, 0);
                    if (next < 0)
                        throw Native.Error(
                            $"cannot open '{Path.Combine(full, relative)}'");
                }
                _ = Native.close(handle);
                handle = next;
            }
            return handle;
        }
        catch
        {
            _ = Native.close(handle);
            throw;
        }
    }

    /// <summary>Closes a descriptor owned by a caller that is not wrapping it in a safe handle.</summary>
    public static int Close(int descriptor) => Native.close(descriptor);

    /// <summary>Opens a regular file below an already-opened directory without following a final
    /// symbolic link.</summary>
    public static SafeFileHandle OpenRead(int directory, string name)
    {
        var handle = Native.openat(
            directory, name, Native.OReadOnly | Native.ONoFollow | Native.OCloseOnExec, 0);
        if (handle < 0)
            throw Native.Error($"cannot open '{name}'");
        return new SafeFileHandle((IntPtr)handle, ownsHandle: true);
    }

    /// <summary>Creates a private file for writing below <paramref name="root"/>. A pre-existing
    /// entry at the final name is removed without following it, and creation uses
    /// <c>O_CREAT|O_EXCL|O_NOFOLLOW</c>, so a link planted between the unlink and the open makes
    /// creation fail rather than writing through it.</summary>
    public static FileStream CreateFile(string root, string relative)
    {
        var parts = Segments(relative).ToArray();
        if (parts.Length == 0)
            throw new IOException($"'{relative}' does not name a file");
        var parent = OpenDirectory(root, string.Join('/', parts[..^1]), create: true);
        try
        {
            _ = Native.unlinkat(parent, parts[^1], 0);
            var handle = Native.openat(
                parent, parts[^1],
                Native.OReadWrite | Native.OCreate | Native.OExclusive
                    | Native.ONoFollow | Native.OCloseOnExec,
                Native.Mode0600);
            if (handle < 0)
                throw Native.Error($"cannot create '{relative}'");
            return new FileStream(
                new SafeFileHandle((IntPtr)handle, ownsHandle: true),
                FileAccess.Write, 1 << 16);
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    /// <summary>Opens a regular file by a path relative to <paramref name="root"/> without
    /// following a symbolic link in any component, including the final one.</summary>
    public static SafeFileHandle OpenReadAt(string root, string relative)
    {
        var parts = Segments(relative).ToArray();
        if (parts.Length == 0)
            throw new IOException($"'{relative}' does not name a file");
        var parent = OpenDirectory(root, string.Join('/', parts[..^1]), create: false);
        try
        {
            return OpenRead(parent, parts[^1]);
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    /// <summary>Creates a temporary entry beside the destination, writes a clone/copy of
    /// <paramref name="source"/> into it, and publishes it by an atomic rename or no-replace link.
    /// The temporary name is random and created with <c>O_EXCL|O_NOFOLLOW</c>, so a planted entry
    /// can never be written through. A hard link from the source descriptor is tried first; a
    /// copy-on-write clone and then a byte copy are the fallbacks.</summary>
    public static Materialization Publish(
        int directory,
        string name,
        int source,
        MaterializationPolicy policy,
        bool replace)
    {
        var temporary = ".re-" + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            var how = Place(directory, temporary, source, policy);
            if (replace)
            {
                if (Native.renameat(directory, temporary, directory, name) != 0)
                    throw Native.Error($"cannot replace '{name}'");
            }
            else if (Native.linkat(directory, temporary, directory, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                throw Native.Error(
                    error == Native.EExist
                        ? $"'{name}' already exists."
                        : $"cannot publish '{name}'",
                    error);
            }
            return how;
        }
        finally
        {
            _ = Native.unlinkat(directory, temporary, 0);
        }
    }

    /// <summary>Publishes a file from a path by opening it once and handing the descriptor to
    /// <see cref="Publish"/>; the caller's path is not used for the final rename.</summary>
    public static Materialization PublishPath(
        int directory,
        string name,
        string sourcePath,
        MaterializationPolicy policy,
        bool replace)
    {
        using var source = File.OpenHandle(
            sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Publish(directory, name, (int)source.DangerousGetHandle(), policy, replace);
    }

    /// <summary>Renames one directory from a source tree into a target tree without following a
    /// link in either walked suffix. The target is never replaced; the no-replace flag is part of
    /// the rename, not a check-then-act.</summary>
    public static void PublishDirectory(
        string sourceRoot, string sourceRelative,
        string targetRoot, string targetRelative)
    {
        var sourceParts = Segments(sourceRelative).ToArray();
        var targetParts = Segments(targetRelative).ToArray();
        if (sourceParts.Length == 0 || targetParts.Length == 0)
            throw new IOException("a directory publication needs a source and a target name");
        var sourceParent = OpenDirectory(
            sourceRoot, string.Join('/', sourceParts[..^1]), create: false);
        try
        {
            var targetParent = OpenDirectory(
                targetRoot, string.Join('/', targetParts[..^1]), create: true);
            try
            {
                if (Native.renameat2(
                        sourceParent, sourceParts[^1],
                        targetParent, targetParts[^1], Native.RenameNoReplace) != 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    throw Native.Error(
                        error == Native.EExist
                            ? $"'{targetRelative}' already exists."
                            : $"cannot publish '{targetRelative}'",
                        error);
                }
            }
            finally
            {
                _ = Native.close(targetParent);
            }
        }
        finally
        {
            _ = Native.close(sourceParent);
        }
    }

    /// <summary>Removes one entry below <paramref name="root"/> through an opened parent. A
    /// symbolic link is removed as a link; a directory only disappears when it is empty. An absent
    /// parent or entry is a successful no-op.</summary>
    public static void Delete(string root, string relative)
    {
        var parts = Segments(relative).ToArray();
        if (parts.Length == 0)
            throw new IOException($"'{relative}' does not name an entry");
        int parent;
        try
        {
            parent = OpenDirectory(root, string.Join('/', parts[..^1]), create: false);
        }
        catch (IOException exception) when (IsMissing(exception))
        {
            return;
        }

        try
        {
            var name = parts[^1];
            if (Native.unlinkat(parent, name, 0) == 0)
                return;
            var error = Marshal.GetLastPInvokeError();
            if (error == Native.ENoEnt)
                return;
            if (error is Native.EIsDir or Native.EPerm)
            {
                if (Native.unlinkat(parent, name, Native.ATRemovedir) == 0)
                    return;
                error = Marshal.GetLastPInvokeError();
                if (error == Native.ENoEnt)
                    return;
            }
            throw Native.Error($"cannot delete '{relative}'", error);
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    /// <summary>Applies the store's read-only seal through the same no-follow walk.</summary>
    public static void Seal(string root, string relative)
    {
        var parts = Segments(relative).ToArray();
        if (parts.Length == 0)
            throw new IOException($"'{relative}' does not name a file");
        using var parent = new SafeFileHandle(
            (IntPtr)OpenDirectory(root, string.Join('/', parts[..^1]), create: false),
            ownsHandle: true);
        using var file = OpenRead((int)parent.DangerousGetHandle(), parts[^1]);
        _ = Native.fchmod((int)file.DangerousGetHandle(), Native.Mode0444);
    }

    private static Materialization Place(
        int directory, string temporary, int source, MaterializationPolicy policy)
    {
        if (policy.Hardlink && TryHardLink(directory, temporary, source))
            return Materialization.Hardlink;

        var clone = Native.openat(
            directory, temporary,
            Native.OWriteOnly | Native.OCreate | Native.OExclusive
                | Native.ONoFollow | Native.OCloseOnExec,
            Native.Mode0600);
        if (clone < 0)
            throw Native.Error($"cannot create '{temporary}'");
        try
        {
            if (policy.Reflink && Native.ioctl(clone, Native.FiClone, source) == 0)
            {
                _ = Native.fchmod(clone, Native.Mode0644);
                _ = Native.close(clone);
                return Materialization.Reflink;
            }

            using var destination = new FileStream(
                new SafeFileHandle((IntPtr)clone, ownsHandle: true),
                FileAccess.Write, 1 << 16);
            using var input = new FileStream(
                new SafeFileHandle((IntPtr)source, ownsHandle: false),
                FileAccess.Read, 1 << 16);
            input.Position = 0; // a live stage descriptor is at EOF after its write
            input.CopyTo(destination);
            destination.Flush(flushToDisk: true);
            _ = Native.fchmod(clone, Native.Mode0644);
            return Materialization.Copy;
        }
        catch
        {
            _ = Native.unlinkat(directory, temporary, 0);
            throw;
        }
    }

    private static bool TryHardLink(int directory, string temporary, int source)
    {
        // AT_EMPTY_PATH links the inode behind the descriptor; many unprivileged kernels refuse it.
        if (Native.linkat(source, "", directory, temporary, Native.ATEmptyPath) == 0)
            return true;

        // The procfs magic link names the same inode without exposing the caller's path; both the
        // source descriptor and the destination directory are already anchored.
        var proc = $"/proc/self/fd/{source}";
        return Native.linkat(
            Native.ATFdcwd, proc, directory, temporary, Native.ATSymlinkFollow) == 0;
    }

    private static IEnumerable<string> Segments(string relative)
    {
        foreach (var segment in relative.Split(
            ['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..")
                throw new IOException(
                    $"'{relative}' contains a relative path component");
            yield return segment;
        }
    }

    private static bool IsMissing(IOException exception) =>
        exception.InnerException is Win32Exception { NativeErrorCode: Native.ENoEnt };

    private static class Native
    {
        internal const int OReadOnly = 0;
        internal const int OWriteOnly = 1;
        internal const int OReadWrite = 2;
        internal const int OCreate = 0x40;
        internal const int OExclusive = 0x80;
        internal const int ODirectory = 0x10000;
        internal const int ONoFollow = 0x20000;
        internal const int OCloseOnExec = 0x80000;
        internal const int Mode0600 = 0x180;
        internal const int Mode0644 = 0x1A4;
        internal const int Mode0444 = 0x124;
        internal const int Mode0755 = 0x1ED;
        internal const int ENoEnt = 2;
        internal const int EIsDir = 21;
        internal const int EExist = 17;
        internal const int EPerm = 1;
        internal const int ATFdcwd = -100;
        internal const int ATRemovedir = 0x200;
        internal const int ATSymlinkFollow = 0x400;
        internal const int ATEmptyPath = 0x1000;
        internal const ulong FiClone = 0x40049409;
        internal const int RenameNoReplace = 1;

        [DllImport("libc", SetLastError = true)]
        internal static extern int open(string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat(
            int olddirfd, string oldpath, int newdirfd, string newpath);

        [DllImport("libc", SetLastError = true)]
        internal static extern int linkat(
            int olddirfd, string oldpath, int newdirfd, string newpath, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat2(
            int olddirfd, string oldpath, int newdirfd, string newpath, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int fchmod(int fd, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int ioctl(int fd, ulong request, int argument);

        [DllImport("libc", SetLastError = true)]
        internal static extern int close(int fd);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new Win32Exception(error ?? Marshal.GetLastPInvokeError()));
    }
}
