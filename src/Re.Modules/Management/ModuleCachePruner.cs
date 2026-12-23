namespace Re.Modules.Management;

/// <summary>What one cache prune removed. Bytes are the sizes before deletion; a dry run reports
/// what would be removed without touching the cache.</summary>
internal sealed record ModuleCachePruneResult(
    string Root,
    bool DryRun,
    int Deleted,
    int Kept,
    long Bytes,
    IReadOnlyList<string> Errors);

/// <summary>Prunes the rebuildable registry cache by age while retaining the newest package
/// archives for offline reinstall. Downloads and verification never depend on cache history.</summary>
internal static class ModuleCachePruner
{
    /// <summary>The default age after which rebuildable cache entries expire.</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

    /// <summary>The default number of newest package archives retained for offline reinstall.</summary>
    public const int DefaultKeepPackages = 20;

    private static readonly TimeSpan TemporaryGrace = TimeSpan.FromHours(1);

    /// <summary>Runs the default prune policy without ever surfacing a cache failure to the
    /// caller. The cache is rebuildable, so an inaccessible directory or racing writer is ignored.</summary>
    public static void PruneBestEffort(string root)
    {
        try
        {
            Prune(root, DefaultMaxAge, DefaultKeepPackages, dryRun: false);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
        }
    }

    /// <summary>Removes registry documents and package archives older than <paramref name="maxAge"/>,
    /// except the newest <paramref name="keepPackages"/> package archives. Temporary downloads are
    /// removed only when they are stale enough that no live download plausibly owns them.</summary>
    public static ModuleCachePruneResult Prune(
        string root,
        TimeSpan maxAge,
        int keepPackages,
        bool dryRun)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            return new ModuleCachePruneResult(fullRoot, dryRun, 0, 0, 0, []);

        var cutoff = DateTime.UtcNow - maxAge;
        var errors = new List<string>();
        long bytes = 0;
        var deleted = 0;
        var kept = 0;

        var packages = Directory.Exists(Path.Combine(fullRoot, "packages"))
            ? Directory.EnumerateFiles(Path.Combine(fullRoot, "packages"), "*", SearchOption.TopDirectoryOnly)
                .Where(path => path.EndsWith(".pkg", StringComparison.OrdinalIgnoreCase))
                .Select(path => new FileInfo(path))
                .Where(file => file.Exists)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToArray()
            : [];
        var keep = Math.Max(0, keepPackages);
        for (var index = 0; index < packages.Length; index++)
        {
            var package = packages[index];
            if (index < keep || package.LastWriteTimeUtc >= cutoff)
            {
                kept++;
                continue;
            }

            TryDelete(package, dryRun, ref deleted, ref bytes, errors);
        }

        foreach (var file in Directory.EnumerateFiles(fullRoot, "*", SearchOption.TopDirectoryOnly)
                     .Where(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                         || path.EndsWith(".json.tmp", StringComparison.OrdinalIgnoreCase))
                     .Select(path => new FileInfo(path)))
        {
            if (!file.Exists || file.LastWriteTimeUtc >= cutoff)
                continue;
            TryDelete(file, dryRun, ref deleted, ref bytes, errors);
        }

        var temporaryCutoff = DateTime.UtcNow - TemporaryGrace;
        foreach (var file in Directory.EnumerateFiles(fullRoot, "*.tmp", SearchOption.TopDirectoryOnly)
                     .Select(path => new FileInfo(path)))
        {
            if (!file.Exists || file.LastWriteTimeUtc >= temporaryCutoff)
                continue;
            TryDelete(file, dryRun, ref deleted, ref bytes, errors);
        }

        return new ModuleCachePruneResult(fullRoot, dryRun, deleted, kept, bytes, errors);
    }

    private static void TryDelete(
        FileInfo file,
        bool dryRun,
        ref int deleted,
        ref long bytes,
        List<string> errors)
    {
        try
        {
            var size = file.Length;
            if (!dryRun)
                file.Delete();
            deleted++;
            bytes += size;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{file.FullName}: {exception.Message}");
        }
    }
}
