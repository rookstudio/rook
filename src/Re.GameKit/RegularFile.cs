using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Re.GameKit;

/// <summary>A read boundary for files whose path comes from a manifest, a game installation or a
/// user-selected folder. A FIFO or device at that path makes an ordinary read wait forever; statx
/// checks the type first, on Linux, before any open. The check follows a symlink to its target, so
/// a symlinked regular config still works; a symlink to a FIFO does not. Other platforms keep the
/// platform's ordinary file semantics.
/// <para>On Linux the descriptor is opened non-blocking and inspected again with <c>statx</c>.
/// The second check closes the window between the path check and the open: a path swapped for a
/// FIFO after the first check is still refused without waiting for a writer.</para></summary>
public static class RegularFile
{
    /// <summary>Text this boundary will read into memory in one call.</summary>
    public const int DefaultTextLimit = 64 * 1024 * 1024;

    /// <summary>Reads UTF-8 text after proving the path is a regular file within the limit.</summary>
    public static string ReadAllText(string path, int limit = DefaultTextLimit)
    {
        using var stream = OpenRead(path, limit);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Reads UTF-8 text asynchronously after the same type and size check.</summary>
    public static async Task<string> ReadAllTextAsync(
        string path, CancellationToken ct = default, int limit = DefaultTextLimit)
    {
        using var stream = OpenRead(path, limit);
        using var reader = new StreamReader(
            stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads bytes after proving the path is a regular file.</summary>
    public static byte[] ReadAllBytes(string path, long limit = 0)
    {
        using var stream = OpenRead(path, limit);
        if (stream.Length > int.MaxValue)
            throw new IOException($"'{path}' is too large to read into one array.");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Reads bytes asynchronously after the same type check.</summary>
    public static async Task<byte[]> ReadAllBytesAsync(
        string path, CancellationToken ct = default, long limit = 0)
    {
        using var stream = OpenRead(path, limit);
        if (stream.Length > int.MaxValue)
            throw new IOException($"'{path}' is too large to read into one array.");
        var bytes = new byte[stream.Length];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>Opens a regular file for reading; a FIFO or device is refused before open.
    /// <paramref name="bufferSize"/> lets a metadata reader avoid a 64 KiB buffer per small
    /// assembly; the verification path is unchanged.</summary>
    public static FileStream OpenRead(string path, long limit = 0, int bufferSize = 64 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bufferSize, 1);
        EnsureRegular(path, limit);
        if (!OperatingSystem.IsLinux())
        {
            return new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize);
        }
        return OpenVerified(path, limit, bufferSize);
    }

    /// <summary>Opens and verifies the object behind the descriptor, without trusting the path
    /// check that ran before it. Internal so the descriptor-level guard is testable against a
    /// real FIFO without the advisory path check hiding the race.</summary>
    internal static FileStream OpenVerified(
        string path, long limit = 0, int bufferSize = 64 * 1024)
    {
        var descriptor = OpenReadOnlyNonBlocking(path);
        try
        {
            var stream = new FileStream(
                descriptor,
                FileAccess.Read,
                bufferSize,
                isAsync: false);
            try
            {
                EnsureRegularDescriptor(descriptor, path, limit);
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch
        {
            descriptor.Dispose();
            throw;
        }
    }

    /// <summary>Refuses a path that is not a regular file, follows symlinks only when the target is
    /// regular, or is larger than <paramref name="limit"/> when that is positive.</summary>
    public static void EnsureRegular(string path, long limit = 0) =>
        EnsureRegularCore(path, limit, noFollow: false);

    /// <summary>Refuses any symbolic link at the final component as well as non-regular files.
    /// Used by admission and snapshot code that must never copy through a link.</summary>
    public static void EnsureRegularNoFollow(string path, long limit = 0) =>
        EnsureRegularCore(path, limit, noFollow: true);

    private static void EnsureRegularCore(string path, long limit, bool noFollow)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!OperatingSystem.IsLinux())
            return;

        var buffer = new byte[256];
        var flags = noFollow ? AtSymlinkNoFollow : 0;
        if (Statx(ATFdcwd, path, flags, StatxType | StatxSize, buffer) != 0)
            throw StatFailure(path, Marshal.GetLastPInvokeError());
        ValidateStat(buffer, path, limit);
    }

    private static SafeFileHandle OpenReadOnlyNonBlocking(string path)
    {
        var descriptor = Open(path, OReadOnly | ONonBlock | OCloseOnExec);
        if (descriptor < 0)
            throw StatFailure(path, Marshal.GetLastPInvokeError());
        return new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
    }

    private static void EnsureRegularDescriptor(SafeFileHandle descriptor, string path, long limit)
    {
        var buffer = new byte[256];
        if (Statx(
                descriptor.DangerousGetHandle().ToInt32(),
                string.Empty,
                AtEmptyPath,
                StatxType | StatxSize,
                buffer) != 0)
        {
            throw StatFailure(path, Marshal.GetLastPInvokeError());
        }

        ValidateStat(buffer, path, limit);
    }

    private static void ValidateStat(byte[] buffer, string path, long limit)
    {
        var mode = BitConverter.ToUInt16(buffer, 28) & 0xF000;
        if (mode != SIfRegular)
            throw new IOException(
                $"'{path}' is not a regular file; refusing a blocking or device read.");

        if (limit > 0)
        {
            var size = BitConverter.ToInt64(buffer, 40);
            if (size > limit)
                throw new IOException(
                    $"'{path}' is {size} bytes, above the {limit}-byte read limit.");
        }
    }

    private static IOException StatFailure(string path, int error) =>
        error == ENoEnt
            ? new FileNotFoundException($"'{path}' does not exist.", path)
            : new IOException(
                $"'{path}' could not be inspected before reading.",
                new System.ComponentModel.Win32Exception(error));

    private const int ATFdcwd = -100;
    private const int AtEmptyPath = 0x1000;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxType = 0x1;
    private const uint StatxSize = 0x2;
    private const int ENoEnt = 2;
    private const int SIfRegular = 0x8000;
    private const int OReadOnly = 0;
    private const int ONonBlock = 0x800;
    private const int OCloseOnExec = 0x80000;

    [DllImport("libc", SetLastError = true, EntryPoint = "statx")]
    private static extern int Statx(
        int dirfd, string pathname, int flags, uint mask, [Out] byte[] buffer);

    [DllImport("libc", SetLastError = true, EntryPoint = "open")]
    private static extern int Open(string pathname, int flags);
}
