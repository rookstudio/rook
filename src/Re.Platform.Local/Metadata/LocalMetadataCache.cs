namespace Re.Platform.Local.Metadata;

/// <summary>Reads cache-root presence and readability without constructing a cache, creating the
/// directory, or touching an entry. The launcher no longer ships a metadata transport or body cache:
/// production metadata reads go through the ecosystem's own engine.</summary>
public static class LocalMetadataCache
{
    /// <summary>Classifies <paramref name="root"/> for a doctor probe.</summary>
    public static MetadataCacheRootHealth InspectHealth(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            return MetadataCacheRootHealth.Absent;

        try
        {
            using var enumerator = Directory
                .EnumerateFileSystemEntries(fullRoot).GetEnumerator();
            enumerator.MoveNext();
            return MetadataCacheRootHealth.Ok;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return MetadataCacheRootHealth.Unreadable;
        }
    }
}
