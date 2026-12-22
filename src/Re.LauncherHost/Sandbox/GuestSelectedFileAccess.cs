using System.Security.Cryptography;
using Re.GameKit;

namespace Re.LauncherHost;

/// <summary>Host-owned single-file staging and export for one dispatch. The source tree never
/// enters the guest worker: the host validates the exact consent or granted roots, rejects
/// links/special files/file-type mismatches, copies bounded regular-file bytes into a fresh
/// private path below a module-writable root, and cleans up the staged or temporary file on any
/// failure. Export publishes a guest-produced regular file through a sibling temporary file to an
/// exactly write-consented destination.</summary>
internal static class GuestSelectedFileAccess
{
    internal const long MaxFileBytes = 2L * 1024 * 1024 * 1024;
    private const int MaxPathLength = GuestImportStaging.MaxPathLength;
    private const int BufferSize = 64 * 1024;

    internal static async Task<StagedSelectedFile> StageInputAsync(
        string sourcePath,
        string destinationRoot,
        IReadOnlyList<string> readRoots,
        IReadOnlyList<string> writableRoots,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var source = ValidateHostFile(sourcePath, "source");
        var destination = ValidateHostDirectory(destinationRoot, "destination");
        var authorized = consent is not null && consent.AllowsReadPath(source);
        if (!authorized)
        {
            foreach (var root in readRoots)
            {
                if (GuestImportStaging.TryResolveNoSymlink(root, out var fullRoot)
                    && Directory.Exists(fullRoot)
                    && GuestImportStaging.IsContainedUnder(fullRoot, source))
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
                "The selected file source is outside the granted roots and this dispatch's consent.");
        }

        return await StageValidatedAsync(
                source,
                destination,
                writableRoots,
                rejectSourceInsideWritableRoots: true,
                ct)
            .ConfigureAwait(false);
    }

    internal static async Task<StagedSelectedFile> StageInputTrustedAsync(
        string sourcePath,
        string destinationRoot,
        IReadOnlyList<string> writableRoots,
        CancellationToken ct)
    {
        var source = ValidateHostFile(sourcePath, "source");
        var destination = ValidateHostDirectory(destinationRoot, "destination");
        return await StageValidatedAsync(
                source,
                destination,
                writableRoots,
                rejectSourceInsideWritableRoots: false,
                ct)
            .ConfigureAwait(false);
    }

    internal static async Task<ExportedSelectedFile> ExportOutputAsync(
        string sourcePath,
        string destinationPath,
        bool replace,
        IReadOnlyList<string> writableRoots,
        GuestDispatchConsent? consent,
        CancellationToken ct)
    {
        var source = ValidateHostFile(sourcePath, "source");
        var destination = ValidateExportDestination(destinationPath);
        EnsureUnderWritableRoot(source, writableRoots, "export source");
        if (consent is null || !consent.AllowsWritePath(destination))
        {
            throw Refuse(
                "host.grant-denied",
                "The export destination is not exactly selected by this dispatch's write consent.");
        }

        return await ExportValidatedAsync(source, destination, replace, ct).ConfigureAwait(false);
    }

    internal static async Task<ExportedSelectedFile> ExportOutputTrustedAsync(
        string sourcePath,
        string destinationPath,
        bool replace,
        IReadOnlyList<string> writableRoots,
        CancellationToken ct)
    {
        var source = ValidateHostFile(sourcePath, "source");
        var destination = ValidateExportDestination(destinationPath);
        EnsureUnderWritableRoot(source, writableRoots, "export source");
        return await ExportValidatedAsync(source, destination, replace, ct).ConfigureAwait(false);
    }

    private static async Task<StagedSelectedFile> StageValidatedAsync(
        string source,
        string destination,
        IReadOnlyList<string> writableRoots,
        bool rejectSourceInsideWritableRoots,
        CancellationToken ct)
    {
        EnsureUnderWritableRoot(destination, writableRoots, "stage destination");
        if (rejectSourceInsideWritableRoots)
            EnsureSourceOutsideWritableRoots(source, writableRoots);
        if (GuestImportStaging.IsContainedUnder(source, destination)
            || GuestImportStaging.IsContainedUnder(destination, source))
        {
            throw Refuse(
                "host.grant-denied",
                "The selected-file source and destination must not contain each other.");
        }

        var stagedPath = Path.Combine(
            destination,
            ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var copied = await CopyRegularFileAsync(
                    source,
                    stagedPath,
                    computeSha256: true,
                    ct)
                .ConfigureAwait(false);
            return new StagedSelectedFile(
                stagedPath,
                copied.Bytes,
                copied.Sha256
                    ?? throw Refuse("host.operation-failed", "The staged digest was not computed."));
        }
        catch
        {
            TryDeleteFile(stagedPath);
            throw;
        }
    }

    private static async Task<ExportedSelectedFile> ExportValidatedAsync(
        string source,
        string destination,
        bool replace,
        CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent)
            || !GuestImportStaging.TryResolveNoSymlink(parent, out var fullParent)
            || !Directory.Exists(fullParent))
        {
            throw Refuse(
                "host.invalid-request",
                "The export destination directory does not exist or contains a symbolic link.");
        }

        destination = Path.GetFullPath(Path.Combine(fullParent, Path.GetFileName(destination)));
        if (!GuestImportStaging.TryResolveNoSymlink(destination, out var resolvedDestination)
            || !string.Equals(resolvedDestination, destination, PathComparison))
        {
            throw Refuse(
                "host.grant-denied",
                "The export destination contains a symbolic link or link-like component.");
        }

        var existed = false;
        try
        {
            if (Directory.Exists(destination))
            {
                throw Refuse(
                    "host.invalid-request",
                    "The export destination is a directory, not a regular file.");
            }
            if (File.Exists(destination))
            {
                existed = true;
                var attributes = File.GetAttributes(destination);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    throw Refuse(
                        "host.invalid-request",
                        "The export destination is a directory, not a regular file.");
                }
                if ((attributes
                        & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.System))
                    != 0)
                {
                    throw Refuse(
                        "host.grant-denied",
                        "The export destination is a link or special file.");
                }
                EnsureRegular(destination);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Refuse("host.invalid-request", "The export destination could not be inspected.");
        }

        if (existed && !replace)
        {
            throw Refuse(
                "host.destination-exists",
                "The export destination already exists; replacing it requires replace consent.");
        }

        var temporary = Path.Combine(
            fullParent,
            ".selected-file-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var copied = await CopyRegularFileAsync(
                    source,
                    temporary,
                    computeSha256: false,
                    ct)
                .ConfigureAwait(false);
            try
            {
                File.Move(temporary, destination, overwrite: replace);
            }
            catch (IOException) when (
                !replace && (File.Exists(destination) || Directory.Exists(destination)))
            {
                throw Refuse(
                    "host.destination-exists",
                    "The export destination already exists; replacing it requires replace consent.");
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                throw Refuse(
                    "host.operation-failed",
                    "The exported file could not be published at the destination.");
            }

            return new ExportedSelectedFile(destination, copied.Bytes);
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private static async Task<(long Bytes, string? Sha256)> CopyRegularFileAsync(
        string source,
        string destination,
        bool computeSha256,
        CancellationToken ct)
    {
        IncrementalHash? hash = computeSha256
            ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
            : null;
        try
        {
            await using var input = RegularFile.OpenRead(source, MaxFileBytes, BufferSize);
            await using var output = new FileStream(
                destination,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[BufferSize];
            var copied = 0L;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read == 0)
                    break;
                if (copied > MaxFileBytes - read)
                {
                    throw Refuse(
                        "host.operation-failed",
                        "The selected file exceeds the bounded selected-file size.");
                }

                if (hash is not null)
                    hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                copied += read;
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
            var digest = hash is null
                ? null
                : Convert.ToHexStringLower(hash.GetHashAndReset());
            return (copied, digest);
        }
        catch (GuestHostRefusal)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or CryptographicException)
        {
            throw Refuse(
                "host.operation-failed",
                "The selected file could not be copied within the host bounds.");
        }
        finally
        {
            hash?.Dispose();
        }
    }

    private static string ValidateHostFile(string value, string label)
    {
        if (!IsValidAbsolutePath(value))
        {
            throw Refuse(
                "host.invalid-request",
                $"The selected-file {label} path is invalid.");
        }

        if (!GuestImportStaging.TryResolveNoSymlink(value, out var full)
            || Directory.Exists(full)
            || !File.Exists(full))
        {
            throw Refuse(
                "host.invalid-request",
                $"The selected-file {label} is not an existing regular file or contains a symbolic link.");
        }

        try
        {
            var attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw Refuse(
                    "host.invalid-request",
                    $"The selected-file {label} is a directory, not a regular file.");
            }
            if ((attributes
                    & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.System))
                != 0)
            {
                throw Refuse(
                    "host.grant-denied",
                    $"The selected-file {label} is a link or special file.");
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Refuse(
                "host.invalid-request",
                $"The selected-file {label} could not be inspected.");
        }

        EnsureRegular(full);
        var length = new FileInfo(full).Length;
        if (length > MaxFileBytes)
        {
            throw Refuse(
                "host.operation-failed",
                "The selected file exceeds the bounded selected-file size.");
        }

        return full;
    }

    private static string ValidateHostDirectory(string value, string label)
    {
        if (!IsValidAbsolutePath(value)
            || !GuestImportStaging.TryResolveNoSymlink(value, out var full)
            || !Directory.Exists(full))
        {
            throw Refuse(
                "host.invalid-request",
                $"The selected-file {label} directory does not exist or contains a symbolic link.");
        }

        return full;
    }

    private static string ValidateExportDestination(string value)
    {
        if (!IsValidAbsolutePath(value))
        {
            throw Refuse("host.invalid-request", "The export destination path is invalid.");
        }

        var full = Path.GetFullPath(value);
        var name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(name)
            || name is "." or ".."
            || Path.EndsInDirectorySeparator(full))
        {
            throw Refuse(
                "host.invalid-request",
                "The export destination must name a file path.");
        }

        return full;
    }

    private static void EnsureRegular(string path)
    {
        try
        {
            RegularFile.EnsureRegularNoFollow(path, 0);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw Refuse(
                "host.grant-denied",
                "The selected file is not a regular file or is a link or special file.");
        }
    }

    private static void EnsureUnderWritableRoot(
        string path,
        IReadOnlyList<string> writableRoots,
        string label)
    {
        foreach (var root in writableRoots)
        {
            if (GuestImportStaging.TryResolveNoSymlink(root, out var fullRoot)
                && Directory.Exists(fullRoot)
                && GuestImportStaging.IsContainedUnder(fullRoot, path))
            {
                return;
            }
        }

        throw Refuse(
            "host.grant-denied",
            $"The selected-file {label} is outside the module's granted writable roots.");
    }

    private static void EnsureSourceOutsideWritableRoots(
        string source,
        IReadOnlyList<string> writableRoots)
    {
        foreach (var root in writableRoots)
        {
            if (GuestImportStaging.TryResolveNoSymlink(root, out var fullRoot)
                && Directory.Exists(fullRoot)
                && GuestImportStaging.IsContainedUnder(fullRoot, source))
            {
                throw Refuse(
                    "host.grant-denied",
                    "The selected-file source must live outside the module's writable roots.");
            }
        }
    }

    private static bool IsValidAbsolutePath(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaxPathLength
        && !value.Any(char.IsControl)
        && Path.IsPathFullyQualified(value);

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static GuestHostRefusal Refuse(string code, string message) => new(code, message);
}
