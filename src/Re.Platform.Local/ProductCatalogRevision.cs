namespace Re.Platform.Local;

/// <summary>Monotonic-ish marker that invalidates completion snapshots when the command catalog
/// changes outside a file the snapshot already fingerprints.</summary>
/// <remarks>
/// A snapshot header records file size and modification time. The revision file is deliberately
/// small and rewritten on every catalog mutation; the next completion then misses and rebuilds
/// from the live catalog. A failure to write is not fatal to the mutating command: the cache is
/// best-effort and the next snapshot write still records whatever revision file exists.
/// </remarks>
internal static class ProductCatalogRevision
{
    /// <summary>The revision file name under <see cref="ProductPaths.Cache"/>.</summary>
    internal const string FileName = "catalog.revision";

    /// <summary>Gets the revision path for a profile.</summary>
    internal static string PathFor(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Path.Combine(paths.Cache, FileName);
    }

    /// <summary>Reads the current revision marker, or null when none has been recorded or it is
    /// unreadable. Never creates or modifies anything.</summary>
    internal static string? Read(ProductPaths? paths)
    {
        if (paths is null)
        {
            return null;
        }

        try
        {
            var path = PathFor(paths);
            if (!File.Exists(path))
            {
                return null;
            }
            var revision = File.ReadAllText(path).Trim();
            return revision.Length == 0 ? null : revision;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Records one catalog mutation, or reports that the cache root is not writable.</summary>
    internal static bool Bump(ProductPaths? paths)
    {
        if (paths is null)
        {
            return false;
        }

        string? temp = null;
        try
        {
            Directory.CreateDirectory(paths.Cache);
            var path = PathFor(paths);
            temp = Path.Combine(paths.Cache, $".{FileName}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temp, Guid.NewGuid().ToString("N"));
            File.Move(temp, path, overwrite: true);
            temp = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (temp is not null)
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A cache marker must not mask the command's actual result.
                }
            }
        }
    }
}
