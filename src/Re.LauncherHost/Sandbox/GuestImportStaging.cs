using Re.GameKit;

namespace Re.LauncherHost;

/// <summary>Host-owned staging for one dispatch-consented user directory. The source tree never
/// enters the guest worker; the host validates the exact consent or a granted read root, rejects
/// links/special files/symlinks, copies bounded regular files into a fresh private directory below
/// the module's writable root, and deletes the staging tree on any failure.</summary>
internal static class GuestImportStaging
{
    internal const int MaxFiles = 1_000_000;
    internal const long MaxBytes = 2L * 1024 * 1024 * 1024;
    internal const int MaxPathLength = 4096;

    internal static async Task<StagedImportDirectory> StageDirectoryAsync(
        string sourcePath,
        string destinationRoot,
        IReadOnlyList<string> readRoots,
        IReadOnlyList<string> writableRoots,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var source = ValidateHostDirectory(sourcePath, "source");
        var destination = ValidateHostDirectory(destinationRoot, "destination");
        var authorized = consent is not null && consent.AllowsReadPath(source);
        if (!authorized)
        {
            foreach (var root in readRoots)
            {
                if (TryResolveNoSymlink(root, out var fullRoot)
                    && Directory.Exists(fullRoot)
                    && IsContainedUnder(fullRoot, source))
                {
                    authorized = true;
                    break;
                }
            }
        }

        if (!authorized)
        {
            throw Refuse(
                "host.grant-denied",
                "The selected import source is outside the granted roots and this dispatch's consent.");
        }

        var destinationAuthorized = false;
        foreach (var root in writableRoots)
        {
            if (TryResolveNoSymlink(root, out var fullRoot)
                && Directory.Exists(fullRoot)
                && IsContainedUnder(fullRoot, destination))
            {
                destinationAuthorized = true;
                break;
            }
        }

        if (!destinationAuthorized)
        {
            throw Refuse(
                "host.grant-denied",
                "The import destination is outside the module's granted writable roots.");
        }

        if (IsContainedUnder(source, destination)
            || IsContainedUnder(destination, source))
        {
            throw Refuse(
                "host.grant-denied",
                "The import source and destination must not contain each other.");
        }

        // The source must not be inside any writable module root: a guest must not import its own
        // writable state through the host copy path to bypass path checks.
        foreach (var root in writableRoots)
        {
            if (TryResolveNoSymlink(root, out var fullRoot)
                && Directory.Exists(fullRoot)
                && IsContainedUnder(fullRoot, source))
            {
                throw Refuse(
                    "host.grant-denied",
                    "The import source must live outside the module's writable roots.");
            }
        }

        var stagingRoot = Path.Combine(destination, ".import-stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        var state = new CopyState();
        try
        {
            await CopyDirectoryAsync(source, stagingRoot, state, ct).ConfigureAwait(false);
            return new StagedImportDirectory(stagingRoot, state.Files, state.Bytes);
        }
        catch
        {
            TryDeleteTree(stagingRoot);
            throw;
        }
    }

    private static async Task CopyDirectoryAsync(
        string source,
        string destination,
        CopyState state,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Enumerate deterministic order so tests and diagnostics see stable behavior.
        string[] entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(source)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw Refuse(
                "host.operation-failed",
                "The import source could not be enumerated.");
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryResolveNoSymlink(entry, out _))
            {
                throw Refuse(
                    "host.grant-denied",
                    "The import source contains a symbolic link.");
            }

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(entry);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw Refuse(
                    "host.operation-failed",
                    "The import source could not be read.");
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw Refuse(
                    "host.grant-denied",
                    "The import source contains a link or reparse point.");
            }

            var name = Path.GetFileName(entry);
            if (string.IsNullOrEmpty(name) || name is "." or "..")
            {
                throw Refuse(
                    "host.invalid-request",
                    "The import source contains an invalid entry name.");
            }

            var target = Path.Combine(destination, name);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                Directory.CreateDirectory(target);
                await CopyDirectoryAsync(entry, target, state, ct).ConfigureAwait(false);
                continue;
            }

            if ((attributes & (FileAttributes.Device | FileAttributes.System)) != 0)
            {
                throw Refuse(
                    "host.grant-denied",
                    "The import source contains a special or device file.");
            }

            var info = new FileInfo(entry);
            if (!info.Exists)
            {
                throw Refuse(
                    "host.grant-denied",
                    "The import source contains a non-regular entry.");
            }

            if (state.Files >= MaxFiles)
            {
                throw Refuse(
                    "host.operation-failed",
                    $"The import source exceeds the {MaxFiles} file limit.");
            }
            if (state.Bytes > MaxBytes - info.Length)
            {
                throw Refuse(
                    "host.operation-failed",
                    "The import source exceeds the bounded import size.");
            }

            try
            {
                await using var input = new FileStream(
                    entry,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using var output = new FileStream(
                    target,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var remaining = MaxBytes - state.Bytes;
                var copied = 0L;
                var buffer = new byte[64 * 1024];
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    if (copied + read > remaining)
                    {
                        throw Refuse(
                            "host.operation-failed",
                            "The import source exceeds the bounded import size.");
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    copied += read;
                }

                state.Files++;
                state.Bytes += copied;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw Refuse(
                    "host.operation-failed",
                    "The selected import source could not be copied.");
            }
        }
    }

    private sealed class CopyState
    {
        internal int Files { get; set; }
        internal long Bytes { get; set; }
    }

    private static string ValidateHostDirectory(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > MaxPathLength
            || value.Any(char.IsControl)
            || !Path.IsPathFullyQualified(value))
        {
            throw Refuse("host.invalid-request", $"The import {label} path is invalid.");
        }

        if (!TryResolveNoSymlink(value, out var full) || !Directory.Exists(full))
        {
            throw Refuse(
                "host.invalid-request",
                $"The import {label} directory does not exist or contains a symbolic link.");
        }

        return full;
    }

    internal static bool TryResolveNoSymlink(string path, out string full)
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

    internal static bool IsContainedUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".."
            && !relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static void TryDeleteTree(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static GuestHostRefusal Refuse(string code, string message) => new(code, message);
}

/// <summary>Typed refusal raised by the host-side import staging helper; the guest host bridge maps
/// it to a bounded host-call refusal.</summary>
internal sealed class GuestHostRefusal(string code, string message) : Exception(message)
{
    internal string Code { get; } = code;
}
