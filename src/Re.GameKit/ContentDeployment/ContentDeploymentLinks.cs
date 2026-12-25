using System.Runtime.InteropServices;
using Re.Product;

namespace Re.GameKit;

/// <summary>Creates the payload of a <c>link</c> operation. A hard link has no BCL API, so it is a
/// P/Invoke; a filesystem refusal returns false instead of throwing. The caller decides whether a
/// refusal is an error (an explicit method) or a fallback (auto).</summary>
internal static class ContentDeploymentLinks
{
    /// <summary>Attempts a hard link at an absent destination. Returns false when the platform or
    /// the volume refuses; the destination is then untouched.</summary>
    internal static bool TryHardlink(string source, string target)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return CreateHardLink(target, source, IntPtr.Zero);
            }
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD())
            {
                return Link(source, target) == 0;
            }
            return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or MarshalDirectiveException)
        {
            return false;
        }
    }

    /// <summary>True when both paths demonstrably live on one volume. Windows answers from the
    /// drive roots; Unix has no portable managed device query here, so the caller attempts the
    /// link and treats a refusal as cross-volume.</summary>
    internal static bool? SameVolume(string first, string second)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            var left = Path.GetPathRoot(Path.GetFullPath(first));
            var right = Path.GetPathRoot(Path.GetFullPath(second));
            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
                return null;
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Creates a symbolic link and returns false when the platform refuses, for example a
    /// Windows process without symlink privilege.</summary>
    internal static bool TrySymlink(string source, string target)
    {
        try
        {
            File.CreateSymbolicLink(target, source);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException
            or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Copies source bytes into an absent destination, flushing through the filesystem so
    /// a crash cannot leave a successful-looking empty file.</summary>
    internal static void Copy(string source, string target)
    {
        RegularFile.EnsureRegular(source);
        using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.SequentialScan);
        // The destination is private until this method succeeds. Make the whole
        // copy durable below, not every intermediate 128 KiB write as well.
        using var output = new FileStream(
            target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.SequentialScan);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(target, File.GetUnixFileMode(source));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
                // A filesystem without Unix modes keeps its default; the bytes are still copied.
            }
        }
    }

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int Link(string oldPath, string newPath);

    [DllImport(
        "kernel32.dll",
        EntryPoint = "CreateHardLinkW",
        CharSet = CharSet.Unicode,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(
        string fileName, string existingFileName, IntPtr securityAttributes);
}
