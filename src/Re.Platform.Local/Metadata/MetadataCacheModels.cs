namespace Re.Platform.Local.Metadata;

/// <summary>Presence and readability of the metadata cache root, read without touching any entry.</summary>
public enum MetadataCacheRootHealth
{
    /// <summary>The root exists and its listing is readable.</summary>
    Ok,
    /// <summary>No cache root exists yet and is rebuilt on demand.</summary>
    Absent,
    /// <summary>The root exists but its listing could not be read.</summary>
    Unreadable,
}
