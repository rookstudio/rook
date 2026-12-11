using System.Runtime.InteropServices;

namespace Re.GameKit;

/// <summary>A read boundary for files whose path comes from a manifest, a game installation or a
/// user-selected folder. A FIFO or device at that path makes an ordinary read wait forever; statx
/// checks the type first, on Linux, before any open. The check follows a symlink to its target, so
/// a symlinked regular config still works; a symlink to a FIFO does not. Other platforms keep the
/// platform's ordinary file semantics.</summary>
internal static class RegularFile
{
    /// <summary>Text this boundary will read into memory in one call.</summary>
    public const int DefaultTextLimit = 64 * 1024 * 1024;

    /// <summary>Reads UTF-8 text after proving the path is a regular file within the limit.</summary>
    public static string ReadAllText(string path, int limit = DefaultTextLimit)
    {
        EnsureRegular(path, limit);
        return File.ReadAllText(path);
    }

    /// <summary>Reads UTF-8 text asynchronously after the same type and size check.</summary>
    public static async Task<string> ReadAllTextAsync(
        string path, CancellationToken ct = default, int limit = DefaultTextLimit)
    {
        EnsureRegular(path, limit);
        return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
    }

    /// <summary>Reads bytes after proving the path is a regular file.</summary>
    public static byte[] ReadAllBytes(string path, long limit = 0)
    {
        EnsureRegular(path, limit);
        return File.ReadAllBytes(path);
    }

    /// <summary>Reads bytes asynchronously after the same type check.</summary>
    public static async Task<byte[]> ReadAllBytesAsync(
        string path, CancellationToken ct = default, long limit = 0)
    {
        EnsureRegular(path, limit);
        return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
    }

    /// <summary>Opens a regular file for reading; a FIFO or device is refused before open.</summary>
    public static FileStream OpenRead(string path)
    {
        EnsureRegular(path);
        return File.OpenRead(path);
    }

    /// <summary>Refuses a path that is not a regular file, or is larger than
    /// <paramref name="limit"/> when that is positive.</summary>
    public static void EnsureRegular(string path, long limit = 0)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!OperatingSystem.IsLinux())
            return;

        var buffer = new byte[256];
        if (Statx(ATFdcwd, path, 0, StatxType | StatxSize, buffer) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == ENoEnt)
                throw new FileNotFoundException($"'{path}' does not exist.", path);
            throw new IOException(
                $"'{path}' could not be inspected before reading.",
                new System.ComponentModel.Win32Exception(error));
        }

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

    private const int ATFdcwd = -100;
    private const uint StatxType = 0x1;
    private const uint StatxSize = 0x2;
    private const int ENoEnt = 2;
    private const int SIfRegular = 0x8000;

    [DllImport("libc", SetLastError = true, EntryPoint = "statx")]
    private static extern int Statx(
        int dirfd, string pathname, int flags, uint mask, [Out] byte[] buffer);
}
