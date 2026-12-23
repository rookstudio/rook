using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Re.GameKit;

namespace Re.Modules;

public static partial class LauncherModuleLoader
{
    private const string SnapshotObjectsDirectoryName = ".objects";
    private const string SnapshotObjectsSidecarSuffix = ".objects.json";
    private static readonly TimeSpan SnapshotObjectGracePeriod = TimeSpan.FromHours(1);
    private const ulong SnapshotFiClone = 0x40049409UL;

    private sealed record SnapshotObjectReferences(int Version, IReadOnlyList<string> Objects);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int SnapshotIoctl(int fileDescriptor, ulong request, int argument);

    private static string EnsureSnapshotObjectsDirectory(string cacheRoot)
    {
        var objects = Path.Combine(cacheRoot, SnapshotObjectsDirectoryName);
        if (Directory.Exists(objects))
        {
            if (IsReparsePoint(objects))
            {
                throw new IOException(
                    "the snapshot object store directory cannot be a symbolic link");
            }
            return objects;
        }
        Directory.CreateDirectory(objects);
        RestrictDirectory(objects);
        return objects;
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return attributes.HasFlag(FileAttributes.ReparsePoint)
                || new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void CopySnapshotThroughObjectStore(
        string source,
        string destination,
        string objectsDirectory,
        HashSet<string> referencedObjects,
        bool allowHardlink)
    {
        var length = new FileInfo(source).Length;
        var unixMode = GetSnapshotUnixMode(source);
        var digest = HashSnapshotFile(source);
        referencedObjects.Add(digest);
        var objectPath = EnsureSnapshotObject(source, objectsDirectory, digest, length);
        // Copy-on-write clone first: the snapshot gets its own inode (link count one, so the
        // verifier's hard-link refusal stays intact and a tampered snapshot cannot mutate the
        // shared object) while the filesystem still deduplicates the payload extents.
        if (TryCloneSnapshotObject(objectPath, destination, unixMode))
            return;
        if (allowHardlink
            && CanHardlinkSnapshotObject(objectPath, unixMode)
            && ContentDeploymentLinks.TryHardlink(objectPath, destination))
        {
            return;
        }

        // A filesystem that refuses clones and hard links still gets a private snapshot file; the
        // bytes are copied from the immutable object, never the source tree link.
        try
        {
            File.Copy(objectPath, destination, overwrite: false);
        }
        catch (IOException) when (File.Exists(source))
        {
            File.Copy(source, destination, overwrite: false);
        }
        if (unixMode is not null)
            TrySetSnapshotUnixMode(destination, unixMode.Value);
    }

    /// <summary>Linux filesystem copy-on-write clone (<c>FICLONE</c>). The destination is created
    /// exclusively and removed again when the filesystem refuses the ioctl, so the caller can fall
    /// through to a hard link or a plain copy.</summary>
    private static bool TryCloneSnapshotObject(
        string objectPath,
        string destination,
        UnixFileMode? unixMode)
    {
        if (!OperatingSystem.IsLinux())
            return false;
        Microsoft.Win32.SafeHandles.SafeFileHandle? source = null;
        Microsoft.Win32.SafeHandles.SafeFileHandle? target = null;
        var created = false;
        var cloned = false;
        try
        {
            source = File.OpenHandle(objectPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            target = File.OpenHandle(
                destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            created = true;
            if (SnapshotIoctl(
                    target.DangerousGetHandle().ToInt32(),
                    SnapshotFiClone,
                    source.DangerousGetHandle().ToInt32()) != 0)
            {
                return false;
            }
            cloned = true;
            if (unixMode is not null)
                TrySetSnapshotUnixMode(destination, unixMode.Value);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or DllNotFoundException
            or EntryPointNotFoundException
            or PlatformNotSupportedException)
        {
            return false;
        }
        finally
        {
            target?.Dispose();
            source?.Dispose();
            if (created && !cloned)
                TryDeleteFile(destination);
        }
    }

    private static string HashSnapshotFile(string path)
    {
        using var stream = RegularFile.OpenRead(path, bufferSize: 128 * 1024);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string EnsureSnapshotObject(
        string source,
        string objectsDirectory,
        string digest,
        long length)
    {
        var objectPath = Path.Combine(objectsDirectory, digest);
        if (IsUsableSnapshotObject(objectPath, length))
            return objectPath;

        var staging = Path.Combine(
            objectsDirectory,
            "." + digest + "." + Guid.NewGuid().ToString("n") + ".tmp");
        var published = false;
        try
        {
            // The object is an immutable byte copy made from the source, never a hard link to
            // the source tree: a rebuilt module directory must not mutate cached objects.
            ContentDeploymentLinks.Copy(source, staging);
            if (File.Exists(objectPath))
            {
                File.Move(staging, objectPath, overwrite: true);
                published = true;
                return objectPath;
            }
            try
            {
                File.Move(staging, objectPath, overwrite: false);
                published = true;
            }
            catch (IOException) when (File.Exists(objectPath))
            {
                if (IsUsableSnapshotObject(objectPath, length))
                {
                    return objectPath;
                }
                File.Move(staging, objectPath, overwrite: true);
                published = true;
            }
            return objectPath;
        }
        finally
        {
            if (!published)
                TryDeleteFile(staging);
        }
    }

    private static bool IsUsableSnapshotObject(string path, long length)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            var info = new FileInfo(path);
            if (info.LinkTarget is not null
                || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
            RegularFile.EnsureRegularNoFollow(path);
            return info.Length == length;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static UnixFileMode? GetSnapshotUnixMode(string path)
    {
        if (OperatingSystem.IsWindows())
            return null;
        try
        {
            return File.GetUnixFileMode(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static bool CanHardlinkSnapshotObject(string objectPath, UnixFileMode? sourceMode)
    {
        if (OperatingSystem.IsWindows())
            return true;
        if (sourceMode is null)
            return false;
        try
        {
            return File.GetUnixFileMode(objectPath) == sourceMode;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static void TrySetSnapshotUnixMode(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
        }
    }

    /// <summary>Removes persistent module cache directories whose ids no longer exist under any
    /// supplied module root. The cache root itself, hidden directories such as the shared object
    /// store, and any module still present are never removed; errors and files in use leave the
    /// directory for a later run.</summary>
    private static int PruneOrphanSnapshotModules(
        string? cacheRoot,
        IReadOnlySet<string> activeModuleIds)
    {
        var removed = 0;
        if (string.IsNullOrWhiteSpace(cacheRoot))
            return removed;
        try
        {
            var root = Path.GetFullPath(cacheRoot);
            if (!Directory.Exists(root))
                return removed;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            var active = new HashSet<string>(activeModuleIds, comparison);
            foreach (var moduleRoot in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(moduleRoot));
                if (string.IsNullOrEmpty(name)
                    || name.StartsWith('.')
                    || active.Contains(name)
                    || IsReparsePoint(moduleRoot))
                {
                    continue;
                }
                if (LauncherModuleSet.TryDeleteDirectory(moduleRoot))
                    removed++;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
        }
        return removed;
    }

    /// <summary>Deletes shared snapshot objects that no ready snapshot references. A ready
    /// snapshot without a sidecar is a legacy snapshot that never linked objects; a malformed
    /// sidecar aborts the scan instead of guessing. Recent objects are retained as a grace
    /// period for concurrent fills that created an object before publishing its snapshot.</summary>
    private static void GarbageCollectSnapshotObjects(string cacheRoot)
    {
        try
        {
            var root = Path.GetFullPath(cacheRoot);
            var objectsDirectory = Path.Combine(root, SnapshotObjectsDirectoryName);
            if (!Directory.Exists(objectsDirectory) || IsReparsePoint(objectsDirectory))
                return;
            var referenced = new HashSet<string>(StringComparer.Ordinal);
            foreach (var moduleRoot in Directory.EnumerateDirectories(root))
            {
                var moduleName = Path.GetFileName(Path.TrimEndingDirectorySeparator(moduleRoot));
                if (string.IsNullOrEmpty(moduleName)
                    || moduleName.StartsWith('.')
                    || IsReparsePoint(moduleRoot))
                {
                    continue;
                }
                foreach (var ready in Directory.EnumerateFiles(moduleRoot, "*.ready"))
                {
                    var snapshot = ready[..^".ready".Length];
                    if (!Directory.Exists(snapshot))
                        continue;
                    var sidecar = snapshot + SnapshotObjectsSidecarSuffix;
                    if (!File.Exists(sidecar))
                        continue;
                    var stored = AtomicFile.ReadJson<SnapshotObjectReferences>(sidecar);
                    if (stored is not { Version: 1, Objects: not null })
                        return;
                    foreach (var digest in stored.Objects)
                    {
                        if (!string.IsNullOrEmpty(digest))
                            referenced.Add(digest);
                    }
                }
            }

            var cutoff = DateTime.UtcNow - SnapshotObjectGracePeriod;
            foreach (var objectPath in Directory.EnumerateFiles(objectsDirectory))
            {
                var info = new FileInfo(objectPath);
                var name = info.Name;
                if (info.LinkTarget is not null
                    || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }
                if (name.StartsWith('.'))
                {
                    if (info.LastWriteTimeUtc > cutoff)
                        continue;
                    TryDeleteFile(objectPath);
                    continue;
                }
                if (!IsSnapshotObjectDigest(name)
                    || referenced.Contains(name)
                    || info.LastWriteTimeUtc > cutoff)
                {
                    continue;
                }
                TryDeleteFile(objectPath);
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or JsonException)
        {
            // Cache cleanup is best-effort; a later fill or prune retries.
        }
    }

    private static bool IsSnapshotObjectDigest(string name)
    {
        if (name.Length != 64)
            return false;
        foreach (var character in name)
        {
            if (!(character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        }
        return true;
    }
}
