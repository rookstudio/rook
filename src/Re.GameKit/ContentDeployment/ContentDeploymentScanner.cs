using Re.Product;

namespace Re.GameKit;

/// <summary>One file found below a root. <see cref="Sha256"/> is null when the hash budget skipped
/// it or the read failed; <see cref="Unreadable"/> says the last read failed, which is evidence the
/// file exists, never evidence it is absent.</summary>
internal sealed record ScannedFile(
    string RootId,
    string RelativePath,
    long Size,
    DateTimeOffset LastWriteUtc,
    string? Sha256,
    bool IsSymlink,
    bool Unreadable,
    string? Detail);

/// <summary>Evidence below the roots at one point in time. <see cref="Directories"/> lets the
/// planner refuse a file target whose path is a folder; <see cref="UnreadableDirectories"/> keeps a
/// plan from deleting a file it could not see.</summary>
internal sealed class ScannedTree
{
    internal Dictionary<string, ScannedFile> Files { get; } =
        new(StringComparer.Ordinal);

    internal HashSet<string> Directories { get; } = new(StringComparer.Ordinal);

    /// <summary>Directories that are themselves links. They are never traversed and a target
    /// below one is refused, because lexical confinement cannot stop a resolved link.</summary>
    internal HashSet<string> SymlinkDirectories { get; } = new(StringComparer.Ordinal);

    internal List<(string RootId, string RelativePath)> UnreadableDirectories { get; } = [];

    internal List<string> Warnings { get; } = [];

    internal static string Key(string rootId, string relativePath) => rootId + "\0" + relativePath;

    internal bool UnderUnreadableDirectory(string rootId, string relativePath)
    {
        foreach (var (unreadableRoot, prefix) in UnreadableDirectories)
        {
            if (!string.Equals(unreadableRoot, rootId, StringComparison.Ordinal))
                continue;
            if (prefix.Length == 0
                || relativePath.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>Read-only enumeration of the declared roots. A directory link is never followed and a
/// file link is reported as a link rather than resolved, so a plan cannot be tricked into writing
/// outside a root or deleting what a link points at.</summary>
internal static class ContentDeploymentScanner
{
    internal static async Task<ScannedTree> ScanAsync(
        IReadOnlyDictionary<string, string> roots,
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        ContentDeploymentLimits limits,
        IReadOnlySet<string>? requiredHashes,
        bool deep,
        IReadOnlyDictionary<string, ContentLockedFile>? metadataProofs = null,
        CancellationToken ct = default)
    {
        var tree = new ScannedTree();
        long hashedBytes = 0;
        var hashedFiles = 0;
        var hashCapReported = false;
        foreach (var (rootId, rootPath) in roots.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(rootPath))
                continue;

            var pending = new Stack<(string Absolute, string Relative)>();
            pending.Push((rootPath, string.Empty));
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (directory, relativeDirectory) = pending.Pop();
                FileSystemInfo[] entries;
                try
                {
                    entries = new DirectoryInfo(directory).GetFileSystemInfos();
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                    tree.UnreadableDirectories.Add((rootId, relativeDirectory));
                    tree.Warnings.Add(
                        $"The directory '{Describe(relativeDirectory)}' could not be read: "
                        + exception.Message);
                    continue;
                }

                foreach (var entry in entries.OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    var relative = relativeDirectory.Length == 0
                        ? entry.Name
                        : relativeDirectory + "/" + entry.Name;
                    if (IsIgnored(ignored, rootId, relative))
                        continue;
                    if (entry is DirectoryInfo)
                    {
                        if (entry.LinkTarget is not null)
                        {
                            tree.SymlinkDirectories.Add(ScannedTree.Key(rootId, relative));
                            continue;
                        }
                        if (PathSafety.TryRelative(relative, out var safeDirectory))
                            tree.Directories.Add(ScannedTree.Key(rootId, safeDirectory));
                        pending.Push((entry.FullName, relative));
                        continue;
                    }

                    if (!PathSafety.TryRelative(relative, out var safe))
                        continue;

                    var isLink = entry.LinkTarget is not null;
                    if (isLink)
                    {
                        // Never read a link's target: its bytes and metadata may live outside the
                        // root. The link itself is evidence only, and every decision treats it as
                        // unproven so it is backed up rather than deleted.
                        tree.Files[ScannedTree.Key(rootId, safe)] = new ScannedFile(
                            rootId, safe, 0, DateTimeOffset.MinValue, null, true, false, null);
                        continue;
                    }

                    long size;
                    DateTimeOffset lastWrite;
                    try
                    {
                        size = ((FileInfo)entry).Length;
                        lastWrite = entry.LastWriteTimeUtc;
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException)
                    {
                        tree.Files[ScannedTree.Key(rootId, safe)] = new ScannedFile(
                            rootId, safe, 0, DateTimeOffset.MinValue, null, isLink, true,
                            exception.Message);
                        tree.Warnings.Add(
                            $"The file '{Describe(safe)}' could not be read: {exception.Message}");
                        continue;
                    }

                    string? sha256 = null;
                    var unreadable = false;
                    var isRequired = requiredHashes?.Contains(
                        ScannedTree.Key(rootId, safe)) == true;
                    var hasProof = false;
                    ContentLockedFile? proof = null;
                    var hasRecord = false;
                    if (!deep && metadataProofs is not null)
                    {
                        hasRecord = metadataProofs.TryGetValue(
                            ScannedTree.Key(rootId, safe), out proof);
                        hasProof = hasRecord
                            && proof!.Size == size
                            && proof.ModifiedUtc == lastWrite
                            && proof.Sha256.Length == 64;
                    }
                    if (hasProof)
                    {
                        // The ownership record is a hash cache keyed by the file's size and
                        // modification time. A shallow inspection may reuse that proof instead of
                        // reading every byte; a deep verify deliberately bypasses it. A same-size,
                        // same-timestamp edit is the accepted fast-path risk, and doctor/verify
                        // provide the byte-proof path. The proof is consulted before the hash
                        // budget: reusing a recorded digest costs no bytes, and a large tracked
                        // artifact must not become permanently "unhashed" merely because it is
                        // over the per-file read limit.
                        sha256 = proof!.Sha256;
                    }
                    else
                    {
                        if (hashedFiles >= limits.MaxHashedFiles && !hashCapReported)
                        {
                            hashCapReported = true;
                            tree.Warnings.Add(
                                $"The roots hold more than {limits.MaxHashedFiles} files; only the "
                                + "first files are hashed.");
                        }
                        // An untracked file never gains a proof: the planner leaves it alone, so
                        // hashing its bytes on every shallow inspection buys no decision and can
                        // consume the whole budget before tracked files are reached.
                        var untracked = !deep && metadataProofs is not null && !hasRecord;
                        var withinBudget = !untracked
                            && hashedFiles < limits.MaxHashedFiles
                            && (deep
                                ? requiredHashes is null || isRequired
                                : size <= limits.MaxHashedFileBytes
                                    && hashedBytes + size <= limits.MaxHashedBytes);
                        if (withinBudget)
                        {
                            hashedFiles++;
                            try
                            {
                                sha256 = await AtomicFile.Sha256Async(entry.FullName, ct)
                                    .ConfigureAwait(false);
                                if (!deep)
                                    hashedBytes += size;
                            }
                            catch (Exception exception) when (exception is IOException
                                or UnauthorizedAccessException)
                            {
                                unreadable = true;
                                tree.Warnings.Add(
                                    $"The file '{Describe(safe)}' could not be hashed: "
                                    + exception.Message);
                            }
                        }
                    }

                    tree.Files[ScannedTree.Key(rootId, safe)] = new ScannedFile(
                        rootId, safe, size, lastWrite, sha256, isLink, unreadable, null);
                }
            }
        }

        return tree;
    }

    private static bool IsIgnored(
        IReadOnlyList<(string RootId, string RelativePath)> ignored,
        string rootId,
        string relativePath)
    {
        foreach (var (ignoredRoot, prefix) in ignored)
        {
            if (!string.Equals(ignoredRoot, rootId, StringComparison.Ordinal))
                continue;
            if (relativePath.Equals(prefix, StringComparison.Ordinal)
                || relativePath.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string Describe(string relative) =>
        relative.Length == 0 ? "<root>" : relative;
}
