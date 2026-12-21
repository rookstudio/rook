using Re.GameKit;
using Re.Platform;

namespace Re.LauncherHost;

/// <summary>Host-owned inspection of an explicit Java home. The path must be an exact
/// dispatch-consented directory or under a granted read-only root, must not be inside any module
/// writable root, and must not traverse links. A <c>release</c> file is read host-side first so a
/// probe executes only a host-approved, non-guest-writable launcher.</summary>
internal static class GuestJavaHomeInspection
{
    private const int MaxPathLength = 4096;

    internal static async Task<JavaRuntimeInfo?> InspectAsync(
        string requested,
        int minimumMajor,
        IReadOnlyList<string> readRoots,
        IReadOnlyList<string> writableRoots,
        IJavaRuntimeProbe probe,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (minimumMajor is <= 0 or > 1000)
            throw new GuestHostRefusal("host.invalid-request", "Java minimum major is out of range.");
        if (string.IsNullOrWhiteSpace(requested)
            || requested.Length > MaxPathLength
            || requested.Any(char.IsControl)
            || !Path.IsPathFullyQualified(requested))
        {
            throw new GuestHostRefusal("host.invalid-request", "Java home path is invalid.");
        }

        string requestedFull;
        try
        {
            requestedFull = Path.GetFullPath(requested);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new GuestHostRefusal("host.invalid-request", "Java home path is invalid.");
        }

        // Authorization and the writable-root ceiling come before any filesystem probe, so a
        // denied path cannot be used as an existence or symlink oracle.
        if (IsUnderAny(requestedFull, writableRoots))
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "A module-writable path cannot be inspected or executed as a Java home.");
        }

        var authorized = consent is not null
            && (consent.AllowsReadPath(requested) || consent.AllowsReadPath(requestedFull));
        if (!authorized)
            authorized = IsUnderAny(requestedFull, readRoots);
        if (!authorized)
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "The Java home is outside the granted roots and this dispatch's selected paths.");
        }

        if (!TryResolveNoSymlink(requestedFull, out _))
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "The Java home path must not traverse symbolic links.");
        }

        var home = JavaHomes.Home(requestedFull);
        if (IsUnderAny(home, writableRoots))
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "A module-writable path cannot be inspected or executed as a Java home.");
        }
        if (!TryResolveNoSymlink(home, out var fullHome) || !Directory.Exists(fullHome))
        {
            return new JavaRuntimeInfo(
                JavaHomes.Executable(home),
                Exists: false,
                Compatible: false,
                Major: null,
                Detail: "Java home does not exist or contains a symbolic link.");
        }

        var executable = JavaHomes.Executable(fullHome);
        if (!TryResolveNoSymlink(executable, out var fullExecutable)
            || IsLinkedFile(executable))
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "The Java executable must not be a symbolic link.");
        }
        if (!File.Exists(fullExecutable))
        {
            return new JavaRuntimeInfo(
                executable,
                Exists: false,
                Compatible: false,
                Major: null,
                Detail: "Java home has no bin/java executable.");
        }

        var release = Path.Combine(fullHome, "release");
        if (File.Exists(release)
            && (!TryResolveNoSymlink(release, out _) || IsLinkedFile(release)))
        {
            throw new GuestHostRefusal(
                "host.grant-denied",
                "The Java release metadata must not be a symbolic link.");
        }

        if (File.Exists(release) && JavaHomes.ReadRelease(fullHome) is { } major)
        {
            return new JavaRuntimeInfo(
                fullExecutable,
                Exists: true,
                Compatible: major >= minimumMajor,
                Major: major,
                Detail: $"Java {major}");
        }

        // A home without a release file can only be probed when its launcher is not guest-writable;
        // the writable-root checks above already established that invariant.
        ct.ThrowIfCancellationRequested();
        var probed = await probe.InspectAsync(fullExecutable, minimumMajor, ct).ConfigureAwait(false);
        if (!probed.Exists)
        {
            return probed with
            {
                Executable = fullExecutable,
                Exists = true,
                Compatible = false,
                Detail = probed.Detail ?? "Java version could not be determined.",
            };
        }

        return probed with { Executable = fullExecutable };
    }

    private static bool IsLinkedFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.LinkTarget is not null
                || (OperatingSystem.IsWindows()
                    && info.Exists
                    && (info.Attributes & FileAttributes.ReparsePoint) != 0);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }

    private static bool IsUnderAny(string path, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (!TryResolveNoSymlink(root, out var fullRoot) || !Directory.Exists(fullRoot))
                continue;
            if (IsContainedUnder(fullRoot, path))
                return true;
        }
        return false;
    }

    private static bool TryResolveNoSymlink(string path, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > MaxPathLength
            || path.Any(char.IsControl)
            || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        var normalized = Path.GetFullPath(path);
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root))
            return false;
        var current = root;
        var parts = normalized[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo info = Directory.Exists(current)
                ? new DirectoryInfo(current)
                : new FileInfo(current);
            try
            {
                if (info.LinkTarget is not null)
                    return false;
                if (OperatingSystem.IsWindows()
                    && info.Exists
                    && (info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return false;
            }
            if (!info.Exists)
                break;
        }

        full = normalized;
        return true;
    }

    private static bool IsContainedUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }
}
