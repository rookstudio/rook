using System.IO.Compression;

namespace Re.GameKit;

/// <summary>One file mapped into a package archive. <see cref="ArchivePath"/> is relative and is
/// normalized through <see cref="PathSafety"/> before it reaches the ZIP.</summary>
public sealed record GamePackageEntry(string SourcePath, string ArchivePath);

/// <summary>What one package create wrote.</summary>
public sealed record GamePackageResult(int Files, long Bytes);

/// <summary>Progress for a package create.</summary>
public sealed record GamePackageProgress(int Files, long Bytes, string? Current);

/// <summary>One package create request. <see cref="SourceRoots"/> keeps the destination outside
/// the tree being read; the caller still owns the manifest envelope.</summary>
public sealed record GamePackageCreateRequest(
    string Destination,
    IReadOnlyList<GamePackageEntry> Entries,
    IReadOnlyList<string> SourceRoots);

/// <summary>Safe ZIP packaging over <see cref="Archives"/>: caller-supplied entries are confined,
/// linked files are skipped, and the archive is written to a temporary sibling before it replaces
/// the destination. A manifest writer runs first so a package always carries its envelope.</summary>
public static class GamePackageArchive
{
    /// <summary>Creates a ZIP package. The manifest callback runs before any entry is written.</summary>
    public static async Task<GamePackageResult> CreateAsync(
        GamePackageCreateRequest request,
        Func<ZipArchive, CancellationToken, Task>? writeManifest = null,
        IProgress<GamePackageProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Destination);
        ArgumentNullException.ThrowIfNull(request.Entries);
        ArgumentNullException.ThrowIfNull(request.SourceRoots);

        var destination = Path.GetFullPath(request.Destination);
        RefuseInsideSource(destination, request.SourceRoots);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new GamePackageException(
                "package.invalid-destination",
                $"The package destination '{destination}' has no folder.");
        Directory.CreateDirectory(directory);
        var temporary = destination + ".part-" + Guid.NewGuid().ToString("n");
        var files = 0;
        long bytes = 0;
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                useAsync: true))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                if (writeManifest is not null)
                    await writeManifest(zip, ct).ConfigureAwait(false);
                foreach (var entry in request.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var archivePath = PathSafety.Relative(entry.ArchivePath);
                    var source = Path.GetFullPath(entry.SourcePath);
                    if (!File.Exists(source))
                    {
                        throw new GamePackageException(
                            "package.source-missing",
                            $"Package source '{source}' does not exist.");
                    }

                    var attributes = File.GetAttributes(source);
                    if (IsLink(source, attributes))
                        continue;

                    RegularFile.EnsureRegular(source);
                    var info = new FileInfo(source);
                    var zipEntry = zip.CreateEntry(archivePath, CompressionLevel.Optimal);
                    await using var input = new FileStream(
                        source,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        128 * 1024,
                        useAsync: true);
                    await using var output = zipEntry.Open();
                    await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    files++;
                    bytes += info.Length;
                    progress?.Report(new GamePackageProgress(files, bytes, archivePath));
                }
            }

            File.Move(temporary, destination, overwrite: true);
            return new GamePackageResult(files, bytes);
        }
        catch (Exception exception)
        {
            TryDelete(temporary);
            if (exception is OperationCanceledException)
                throw;
            if (exception is GamePackageException or PathSafetyException)
                throw;
            throw new GamePackageException(
                "package.create-failed",
                $"The package could not be written: {exception.Message}",
                exception);
        }
    }

    /// <summary>Extracts a package through the shared archive limits and confinement rules.</summary>
    public static Task ExtractAsync(
        string archive,
        string destination,
        ArchiveLimits? limits = null,
        CancellationToken ct = default) =>
        Archives.ExtractAsync(archive, destination, limits, ct: ct);

    private static void RefuseInsideSource(
        string destination,
        IReadOnlyList<string> sourceRoots)
    {
        foreach (var root in sourceRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;
            if (PathSafety.IsWithin(root, destination))
            {
                throw new GamePackageException(
                    "package.destination-inside-source",
                    $"Refusing to write '{destination}', inside the source tree '{root}'.");
            }
        }
    }

    private static bool IsLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return true;
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temporary file never replaces the destination.
        }
    }
}

/// <summary>A stable package create/extract failure.</summary>
public sealed class GamePackageException(
    string code,
    string message,
    Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Stable token a caller can map to its own surface.</summary>
    public string Code { get; } = code;
}
