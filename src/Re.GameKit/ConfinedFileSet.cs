using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Re.GameKit;

/// <summary>A set of writes and deletions confined to one root and committed without following a
/// symbolic link. On Linux every parent directory is opened with <c>O_DIRECTORY|O_NOFOLLOW</c> and
/// the final rename happens through that descriptor, so replacing a parent with a link between the
/// check and the write is refused rather than followed. Other platforms keep the lexical check and
/// reparse-point refusal. Sealed roots are refused before the first byte, independently of the
/// caller's own consent flags.</summary>
public sealed class ConfinedFileSet : IDisposable
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly string _root;
    private readonly string[] _seals;
    private readonly List<(string Relative, byte[] Bytes)> _writes = [];
    private readonly List<string> _deletes = [];
    private bool _committed;

    /// <summary>Creates a set over <paramref name="root"/>. Every target is relative to it.</summary>
    /// <param name="root">The absolute or relative directory every write stays below.</param>
    /// <param name="sealedRoots">Directories nothing may write or delete below.</param>
    public ConfinedFileSet(string root, IEnumerable<string>? sealedRoots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _seals = (sealedRoots ?? [])
            .Where(seal => !string.IsNullOrWhiteSpace(seal))
            .Select(Path.GetFullPath)
            .ToArray();
    }

    /// <summary>The root every target is relative to.</summary>
    public string Root => _root;

    /// <summary>Stages one write. The path is validated and its target sealed-checked immediately,
    /// so an invalid plan fails before any byte reaches the filesystem.</summary>
    public void Write(string relative, ReadOnlySpan<byte> bytes) =>
        _writes.Add((Target(relative), bytes.ToArray()));

    /// <summary>Stages one file deletion.</summary>
    public void Remove(string relative) => _deletes.Add(Target(relative));

    /// <summary>Commits every staged write and deletion. Each file is replaced atomically; a
    /// failure leaves earlier files committed and names the failing path.</summary>
    public void Commit()
    {
        EnsureReady();
        if (_writes.Count > 0)
            Directory.CreateDirectory(_root);
        foreach (var (relative, bytes) in _writes)
        {
            var target = Path.Combine(_root, relative);
            if (OperatingSystem.IsLinux())
                WriteLinux(target, bytes, _root);
            else
                WritePortable(target, bytes);
        }
        foreach (var relative in _deletes)
        {
            var target = Path.Combine(_root, relative);
            if (OperatingSystem.IsLinux())
                DeleteLinux(target, _root);
            else
                DeletePortable(target);
        }
        _committed = true;
    }

    /// <summary>Asynchronously commits every staged write and deletion.</summary>
    public async Task CommitAsync(CancellationToken ct = default)
    {
        EnsureReady();
        if (_writes.Count > 0)
            Directory.CreateDirectory(_root);
        foreach (var (relative, bytes) in _writes)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(_root, relative);
            if (OperatingSystem.IsLinux())
            {
                await WriteLinuxAsync(target, bytes, _root, ct).ConfigureAwait(false);
            }
            else
            {
                RefuseLinkedParent(_root, relative);
                await AtomicFile.WriteAsync(target, bytes, ct: ct).ConfigureAwait(false);
            }
        }
        foreach (var relative in _deletes)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(_root, relative);
            if (OperatingSystem.IsLinux())
                DeleteLinux(target, _root);
            else
                DeletePortable(target);
        }
        _committed = true;
    }

    /// <summary>Discards staged bytes. No filesystem change has happened before commit.</summary>
    public void Dispose() => _writes.Clear();

    private string Target(string relative)
    {
        if (!PathSafety.TryRelative(relative, out var normalized)
            || !string.Equals(normalized, relative, StringComparison.Ordinal)
            || normalized.Contains('\\', StringComparison.Ordinal))
        {
            throw new PathSafetyException(
                $"'{relative}' is not a normalized relative path for a confined write.");
        }
        var target = Path.GetFullPath(Path.Combine(_root, normalized));
        if (!string.Equals(target, _root, PathComparison)
            && !target.StartsWith(
                _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                PathComparison))
        {
            throw new PathSafetyException($"'{relative}' escapes the confined root.");
        }
        foreach (var seal in _seals)
        {
            if (string.Equals(target, seal, PathComparison)
                || target.StartsWith(
                    seal.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    PathComparison))
            {
                throw new PathSafetyException(
                    $"'{relative}' is inside sealed '{seal}'.");
            }
        }
        return normalized;
    }

    private void EnsureReady()
    {
        if (_committed)
            throw new InvalidOperationException("A confined file set commits once.");
    }

    private static void RefuseLinkedParent(string root, string relative)
    {
        var current = root;
        var segments = relative.Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            if (!Directory.Exists(current))
                return;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0
                || new DirectoryInfo(current).LinkTarget is not null)
            {
                throw new PathSafetyException(
                    $"'{relative}' would be written through a symbolic link.");
            }
        }
    }

    private void WritePortable(string target, byte[] bytes)
    {
        var relative = Path.GetRelativePath(_root, target).Replace('\\', '/');
        RefuseLinkedParent(_root, relative);
        AtomicFile.Write(target, bytes);
    }

    private static void DeletePortable(string target)
    {
        if (!File.Exists(target) && !Directory.Exists(target))
            return;
        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0
            || new DirectoryInfo(target).LinkTarget is not null)
        {
            File.Delete(target);
            return;
        }
        if (File.Exists(target))
            File.Delete(target);
    }

    private static void WriteLinux(string target, byte[] bytes, string root)
    {
        WriteLinuxAsync(target, bytes, root, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static async Task WriteLinuxAsync(
        string target,
        byte[] bytes,
        string root,
        CancellationToken ct)
    {
        var (directory, name) = Split(target);
        var parent = OpenParent(root, directory);
        var temporary = "." + name + "." + Guid.NewGuid().ToString("n") + ".tmp";
        var handle = Native.openat(
            parent,
            temporary,
            Native.OWriteOnly | Native.OCreate | Native.OExclusive | Native.OCloseOnExec
                | Native.ONoFollow,
            Native.Mode0600);
        if (handle < 0)
            throw Native.Error($"cannot create '{target}'");
        try
        {
            await using (var stream = new FileStream(
                new SafeFileHandle((IntPtr)handle, ownsHandle: true),
                FileAccess.Write,
                bufferSize: 64 * 1024,
                isAsync: false))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            if (Native.renameat(parent, temporary, parent, name) != 0)
                throw Native.Error($"cannot replace '{target}'");
        }
        finally
        {
            _ = Native.unlinkat(parent, temporary, 0);
            _ = Native.close(parent);
        }
    }

    private static void DeleteLinux(string target, string root)
    {
        var (directory, name) = Split(target);
        var parent = OpenParent(root, directory, create: false);
        if (parent < 0)
            return;
        try
        {
            if (Native.unlinkat(parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != Native.ENoEnt)
                    throw Native.Error($"cannot delete '{target}'", error);
            }
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    private static (string Directory, string Name) Split(string target)
    {
        var directory = Path.GetDirectoryName(target)
            ?? throw new PathSafetyException($"'{target}' has no parent directory.");
        return (directory, Path.GetFileName(target));
    }

    private static int OpenParent(string root, string directory, bool create = true)
    {
        var full = Path.GetFullPath(directory);
        var trustedRoot = Path.GetFullPath(root);
        // The configured root itself is trusted and may sit behind a symlinked home or library
        // path; only the remainder below it is walked with O_NOFOLLOW.
        var handle = Native.open(
            trustedRoot,
            Native.ODirectory | Native.OCloseOnExec);
        if (handle < 0)
        {
            if (!create)
                return -1;
            Directory.CreateDirectory(trustedRoot);
            handle = Native.open(trustedRoot, Native.ODirectory | Native.OCloseOnExec);
        }
        if (handle < 0)
            throw Native.Error($"cannot open '{trustedRoot}'");
        var relative = Path.GetRelativePath(trustedRoot, full);
        if (relative == ".")
            return handle;
        if (relative.StartsWith("..", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            _ = Native.close(handle);
            throw new PathSafetyException($"'{directory}' is outside the confined root.");
        }
        foreach (var segment in relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Native.openat(
                handle,
                segment,
                Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                0);
            if (next < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != Native.ENoEnt)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot open '{Path.Combine(directory, segment)}'", error);
                }
                if (!create)
                {
                    _ = Native.close(handle);
                    return -1;
                }
                if (Native.mkdirat(handle, segment, Native.Mode0755) != 0
                    && Marshal.GetLastPInvokeError() != Native.EExist)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot create '{Path.Combine(directory, segment)}'");
                }
                next = Native.openat(
                    handle,
                    segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (next < 0)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot open '{Path.Combine(directory, segment)}'");
                }
            }
            _ = Native.close(handle);
            handle = next;
        }
        return handle;
    }

    private static class Native
    {
        internal const int OReadOnly = 0;
        internal const int OWriteOnly = 1;
        internal const int OCreate = 0x40;
        internal const int OExclusive = 0x80;
        internal const int ODirectory = 0x10000;
        internal const int ONoFollow = 0x20000;
        internal const int OCloseOnExec = 0x80000;
        internal const int Mode0600 = 0x180;
        internal const int Mode0755 = 0x1ED;
        internal const int ENoEnt = 2;
        internal const int EExist = 17;

        [DllImport("libc", SetLastError = true)]
        internal static extern int open(string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat(int olddirfd, string oldpath, int newdirfd, string newpath);

        [DllImport("libc", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int close(int fd);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new System.ComponentModel.Win32Exception(
                error ?? Marshal.GetLastPInvokeError()));
    }
}
