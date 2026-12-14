using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Product;

namespace Re.Application.Captures;

/// <summary>Discovers a game's optional <see cref="ICaptureSource"/> capability from the same
/// registration as its <see cref="IGameStatus"/>, validates the declared roots and builds one
/// bounded, newest-first index. The game owns paths and extensions; the platform owns the scan
/// limits, stable ids, the shared CLI surface and the copy that backs <c>rl captures share</c>.
/// It reads file metadata only and never decodes an image or clip.</summary>
public sealed class CaptureWorkflow(IGameStatusRegistry games)
{
    /// <summary>The default number of captures one listing returns.</summary>
    public const int DefaultLimit = 100;

    /// <summary>The largest number of captures one listing may return.</summary>
    public const int MaximumLimit = 1_000;

    // A scan visits at most this many files, even when most of them are not captures. It keeps a
    // game's screenshot folder from turning `rl captures list` into an unbounded walk.
    private const int MaximumScannedFiles = 25_000;

    private readonly IGameStatusRegistry _games =
        games ?? throw new ArgumentNullException(nameof(games));

    /// <summary>Lists captures across the installed games, newest first. A game or instance filter
    /// narrows the scan; a source filter selects one declared root id.</summary>
    public async Task<CaptureList> ListAsync(
        string? gameId = null,
        string? instanceId = null,
        string? sourceId = null,
        int limit = DefaultLimit,
        CancellationToken ct = default)
    {
        if (limit is < 1 or > MaximumLimit)
        {
            throw new CaptureException(
                CaptureErrorCodes.InvalidRequest,
                $"A capture limit must be between 1 and {MaximumLimit}.");
        }

        var candidates = (await _games.ListAsync(ct).ConfigureAwait(false))
            .OfType<ICaptureSource>()
            .Where(game => string.IsNullOrWhiteSpace(gameId)
                || string.Equals(game.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(game => game.GameId, StringComparer.Ordinal)
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new CaptureException(
                CaptureErrorCodes.NoCapability,
                string.IsNullOrWhiteSpace(gameId)
                    ? "No installed game exposes captures."
                    : $"No installed game exposes captures for '{gameId}'.");
        }

        var warnings = new List<string>();
        var entries = new List<CaptureEntry>();
        var seenPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var scanned = 0;
        var truncated = false;
        var scanLimit = Math.Min(MaximumScannedFiles, limit * 50 + 1_000);

        foreach (var game in candidates)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<CaptureRoot> roots;
            try
            {
                roots = await game.ListRootsAsync(
                        new CaptureSourceRequest(instanceId), ct)
                    .ConfigureAwait(false);
            }
            catch (CaptureException) when (string.IsNullOrWhiteSpace(gameId))
            {
                warnings.Add($"Game '{game.GameId}' did not expose its captures.");
                continue;
            }

            var declared = ValidateRoots(game.GameId, roots, instanceId, sourceId);
            if (declared.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(sourceId))
                    warnings.Add(
                        $"Game '{game.GameId}' declares no capture source '{sourceId}'.");
                continue;
            }

            foreach (var root in declared)
            {
                var rootLimit = Math.Max(0, scanLimit - scanned);
                if (rootLimit == 0)
                {
                    truncated = true;
                    break;
                }

                ScanRoot(game.GameId, root, entries, seenPaths, ref scanned, rootLimit,
                    ref truncated, warnings);
            }
        }

        var ordered = entries
            .OrderByDescending(entry => entry.ModifiedUtc, StringComparer.Ordinal)
            .ThenBy(entry => entry.Path, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length > limit)
            truncated = true;
        return new CaptureList(
            ordered.Take(limit).ToArray(),
            truncated,
            warnings.Distinct(StringComparer.Ordinal).ToArray())
        {
            GameId = gameId,
            InstanceId = instanceId,
            GlobalOnly = string.Equals(
                instanceId, CaptureInstanceIds.Global, StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>Resolves one capture id against the current index. It refuses a stale or filtered
    /// id instead of guessing a file path.</summary>
    public async Task<CaptureEntry> ResolveAsync(
        string captureId,
        string? gameId = null,
        string? instanceId = null,
        string? sourceId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(captureId))
        {
            throw new CaptureException(
                CaptureErrorCodes.InvalidRequest,
                "Pass a capture id from `rl captures list`.");
        }

        var listing = await ListAsync(
                gameId, instanceId, sourceId, MaximumLimit, ct)
            .ConfigureAwait(false);
        var matches = listing.Captures
            .Where(entry => string.Equals(entry.CaptureId, captureId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new CaptureException(
                CaptureErrorCodes.NoCapture,
                $"No capture '{captureId}' is currently indexed"
                + (listing.Truncated ? " (the scan was truncated; narrow the filters)." : ".")),
            _ => throw new CaptureException(
                CaptureErrorCodes.InvalidSource,
                $"Capture id '{captureId}' matches more than one file."),
        };
    }

    /// <summary>Copies one capture into a directory a person chooses. The original stays in place;
    /// an existing destination is never overwritten; a partial copy is removed before a refusal.</summary>
    public async Task<CaptureShare> ShareAsync(
        string captureId,
        string destinationDirectory,
        string? gameId = null,
        string? instanceId = null,
        string? sourceId = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new CaptureException(
                CaptureErrorCodes.InvalidRequest,
                "Pass --to with a destination directory.");
        }

        var capture = await ResolveAsync(captureId, gameId, instanceId, sourceId, ct)
            .ConfigureAwait(false);
        if (!File.Exists(capture.Path))
        {
            throw new CaptureException(
                CaptureErrorCodes.NoCapture,
                $"The capture file '{capture.Path}' no longer exists.");
        }

        var directory = Path.GetFullPath(destinationDirectory);
        var destination = NextAvailablePath(
            directory, SafeName(capture.FileName));
        var temporary = Path.Combine(directory, $".rook-share-{Guid.NewGuid():n}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            await CopyAsync(capture.Path, temporary, ct).ConfigureAwait(false);
            File.Move(temporary, destination);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDelete(temporary);
            throw new CaptureException(
                CaptureErrorCodes.ShareFailed,
                $"Could not copy '{capture.FileName}' to '{directory}': {exception.Message}");
        }

        return new CaptureShare(capture, destination, new FileInfo(destination).Length);
    }

    private static IReadOnlyList<CaptureRoot> ValidateRoots(
        string gameId,
        IReadOnlyList<CaptureRoot>? roots,
        string? instanceId,
        string? sourceId)
    {
        if (roots is null)
        {
            throw new CaptureException(
                CaptureErrorCodes.InvalidSource,
                $"Game '{gameId}' returned no capture root list.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var validated = new List<CaptureRoot>(roots.Count);
        foreach (var root in roots)
        {
            if (root is null
                || string.IsNullOrWhiteSpace(root.Id)
                || (root.InstanceId is not null && string.IsNullOrWhiteSpace(root.InstanceId))
                || !Path.IsPathFullyQualified(root.Path)
                || root.Extensions is null)
            {
                throw new CaptureException(
                    CaptureErrorCodes.InvalidSource,
                    $"Game '{gameId}' declared a capture root without an id or absolute path, "
                    + "or with an empty instance id.");
            }

            var extensions = root.Extensions
                .Where(extension => !string.IsNullOrWhiteSpace(extension))
                .Select(extension => extension.StartsWith('.')
                    ? extension.ToLowerInvariant()
                    : "." + extension.ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (extensions.Length == 0)
            {
                throw new CaptureException(
                    CaptureErrorCodes.InvalidSource,
                    $"Game '{gameId}' declared capture root '{root.Id}' without an extension.");
            }

            var mediaKind = root.MediaKind is CaptureMediaKinds.Image or CaptureMediaKinds.Video
                ? root.MediaKind
                : throw new CaptureException(
                    CaptureErrorCodes.InvalidSource,
                    $"Game '{gameId}' declared capture root '{root.Id}' with an unknown media kind.");
            if (!string.IsNullOrWhiteSpace(sourceId)
                && !string.Equals(sourceId, root.Id, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(instanceId))
            {
                if (string.Equals(
                    instanceId, CaptureInstanceIds.Global, StringComparison.OrdinalIgnoreCase))
                {
                    if (!IsGlobal(root.InstanceId))
                        continue;
                }
                else if (IsGlobal(root.InstanceId)
                    || !string.Equals(
                        instanceId, root.InstanceId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            var key = (root.InstanceId ?? string.Empty) + "\0" + root.Id;
            if (!ids.Add(key))
            {
                throw new CaptureException(
                    CaptureErrorCodes.InvalidSource,
                    $"Game '{gameId}' declared capture root '{root.Id}' twice for instance "
                    + $"'{root.InstanceId ?? CaptureInstanceIds.Global}'.");
            }

            validated.Add(root with
            {
                Path = Path.GetFullPath(root.Path),
                Extensions = extensions,
                MediaKind = mediaKind,
            });
        }

        return validated;
    }

    private static void ScanRoot(
        string gameId,
        CaptureRoot root,
        List<CaptureEntry> entries,
        HashSet<string> seenPaths,
        ref int scanned,
        int rootLimit,
        ref bool truncated,
        List<string> warnings)
    {
        if (!Directory.Exists(root.Path))
            return;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = root.Recursive,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple,
        };
        var extensions = new HashSet<string>(root.Extensions, StringComparer.Ordinal);
        var visited = 0;
        try
        {
            foreach (var path in Directory.EnumerateFiles(root.Path, "*", options))
            {
                if (visited++ >= rootLimit)
                {
                    truncated = true;
                    break;
                }

                scanned++;
                var extension = Path.GetExtension(path);
                if (!extensions.Contains(extension.ToLowerInvariant()))
                    continue;

                var info = new FileInfo(path);
                if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;

                var full = Path.GetFullPath(path);
                if (!IsUnder(root.Path, full))
                    continue;

                if (!seenPaths.Add(full))
                    continue;

                entries.Add(new CaptureEntry(
                    CaptureId(gameId, root.InstanceId, full),
                    gameId,
                    root.InstanceId,
                    root.Id,
                    Path.GetFileName(full),
                    full,
                    root.MediaKind,
                    info.Length,
                    info.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Capture root '{root.Id}' could not be read: {exception.Message}");
        }
    }

    private static bool IsGlobal(string? instanceId) =>
        instanceId is null
        || string.Equals(instanceId, CaptureInstanceIds.Global, StringComparison.OrdinalIgnoreCase);

    private static string CaptureId(string gameId, string? instanceId, string path)
    {
        var effective = instanceId ?? CaptureInstanceIds.Global;
        var bytes = Encoding.UTF8.GetBytes(gameId + "\0" + effective + "\0" + path);
        return Convert.ToHexString(SHA256.HashData(bytes))[..16].ToLowerInvariant();
    }

    private static bool IsUnder(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathFullyQualified(relative);
    }

    private static string SafeName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(character =>
            invalid.Contains(character) ? '_' : character).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
            cleaned = "capture";
        return cleaned;
    }

    private static string NextAvailablePath(string directory, string fileName)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
            return candidate;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 2; ; index++)
        {
            candidate = Path.Combine(directory, $"{stem}-{index}{extension}");
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 81_920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81_920,
            FileOptions.Asynchronous);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
