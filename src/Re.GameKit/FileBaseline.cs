using System.Globalization;

namespace Re.GameKit;

/// <summary>One file a baseline recorded. A path is relative to the recorded root with forward
/// slashes. <see cref="Hashed"/> says whether <see cref="Sha256"/> is authoritative; a file over the
/// hash limits keeps only its size.</summary>
public sealed record BaselineFile(string Path, long Bytes, string? Sha256, bool Hashed);

/// <summary>Bounds for one baseline. A full client can hold hundreds of thousands of files and
/// gigabytes of bytes, so hashing is capped while sizing stays cheap and complete.</summary>
public sealed record BaselineOptions
{
    /// <summary>Largest single file whose digest is recorded.</summary>
    public long MaxHashedFileBytes { get; init; } = 8L * 1024 * 1024;

    /// <summary>Total bytes hashed across one baseline.</summary>
    public long MaxHashedTotalBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Largest number of files recorded; beyond this the baseline refuses rather than
    /// silently covering part of a tree.</summary>
    public int MaxFiles { get; init; } = 200_000;
}

/// <summary>One difference between a recorded baseline and the tree on disk. <see cref="Kind"/> is a
/// stable token: <c>missing</c>, <c>mismatch</c> or <c>unreadable</c>.</summary>
public sealed record BaselineFinding(string Kind, string Path, string Message);

/// <summary>The result of comparing a tree with its baseline.</summary>
public sealed record BaselineComparison(
    bool Complete,
    int Checked,
    int Missing,
    IReadOnlyList<BaselineFinding> Findings)
{
    /// <summary>True when there was nothing to compare.</summary>
    public bool Empty => Checked == 0;
}

/// <summary>Records and compares a file baseline for a game client that publishes no per-file
/// manifest. It is the honest middle ground between Steam-style file verification and presence-only
/// checks: every file is sized, small files are hashed within a budget, and paths stay confined to the
/// recorded root. A baseline is data, not state: the caller stores it however its game does.</summary>
public static class FileBaseline
{
    /// <summary>Records every file under <paramref name="root"/>: relative path and size, plus
    /// SHA-256 for files that fit the budget. Unreadable entries keep their size and no digest. An
    /// unsafe relative path is skipped rather than recorded.</summary>
    /// <exception cref="InvalidOperationException">The tree holds more than
    /// <see cref="BaselineOptions.MaxFiles"/> files.</exception>
    public static async Task<IReadOnlyList<BaselineFile>> RecordAsync(
        string root,
        BaselineOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var bounds = options ?? new BaselineOptions();
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(full))
            return [];

        var files = new List<BaselineFile>();
        long hashedBytes = 0;
        foreach (var file in Directory
            .EnumerateFiles(full, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (files.Count >= bounds.MaxFiles)
            {
                throw new InvalidOperationException(
                    $"The tree '{full}' holds more than {bounds.MaxFiles} files; a baseline would "
                    + "cover only part of it.");
            }

            var relative = Path.GetRelativePath(full, file).Replace('\\', '/');
            if (!PathSafety.TryRelative(relative, out var safe))
                continue;

            long bytes;
            try
            {
                bytes = new FileInfo(file).Length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            string? sha256 = null;
            var hashed = false;
            if (bytes <= bounds.MaxHashedFileBytes && hashedBytes + bytes <= bounds.MaxHashedTotalBytes)
            {
                try
                {
                    sha256 = await AtomicFile.Sha256Async(file, ct).ConfigureAwait(false);
                    hashed = true;
                    hashedBytes += bytes;
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    // The size is still evidence; the digest remains unknown.
                }
            }

            files.Add(new BaselineFile(safe, bytes, sha256, hashed));
        }

        return files;
    }

    /// <summary>Compares every recorded file with the tree. It reads metadata and, for the recorded
    /// hashed subset, the bytes; it never writes and never fetches.</summary>
    public static async Task<BaselineComparison> CompareAsync(
        string root,
        IReadOnlyList<BaselineFile> baseline,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(baseline);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var findings = new List<BaselineFinding>();
        var checkedFiles = 0;
        var missing = 0;
        foreach (var file in baseline)
        {
            ct.ThrowIfCancellationRequested();
            string path;
            try
            {
                path = PathSafety.CombineWithin(full, file.Path);
            }
            catch (PathSafetyException)
            {
                findings.Add(new BaselineFinding(
                    "unreadable",
                    file.Path,
                    $"The recorded path '{file.Path}' is not a safe relative path."));
                continue;
            }

            checkedFiles++;
            if (!File.Exists(path))
            {
                missing++;
                findings.Add(new BaselineFinding("missing", file.Path, $"{file.Path} is missing."));
                continue;
            }

            long length;
            try
            {
                length = new FileInfo(path).Length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new BaselineFinding(
                    "unreadable",
                    file.Path,
                    $"{file.Path} could not be read: {exception.Message}"));
                continue;
            }

            if (length != file.Bytes)
            {
                findings.Add(new BaselineFinding(
                    "mismatch",
                    file.Path,
                    $"{file.Path} is {length.ToString(CultureInfo.InvariantCulture)} bytes; "
                    + $"{file.Bytes.ToString(CultureInfo.InvariantCulture)} were recorded."));
                continue;
            }

            if (!file.Hashed || file.Sha256 is not { Length: > 0 } expected)
                continue;

            string actual;
            try
            {
                actual = await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new BaselineFinding(
                    "unreadable",
                    file.Path,
                    $"{file.Path} could not be hashed: {exception.Message}"));
                continue;
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(new BaselineFinding(
                    "mismatch",
                    file.Path,
                    $"{file.Path} does not match its recorded SHA-256."));
            }
        }

        return new BaselineComparison(findings.Count == 0, checkedFiles, missing, findings);
    }
}
