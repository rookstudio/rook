namespace Re.Platform.Local;

/// <summary>Presence and schema support of the durable product-state database, read without
/// opening it read-write or reading any component it holds.</summary>
public enum ProductStoreHealth
{
    /// <summary>Present with a supported, readable schema and the expected component table.</summary>
    Ok,
    /// <summary>No database file exists yet, as before first use.</summary>
    Absent,
    /// <summary>Present but its schema is newer than this build supports.</summary>
    SchemaUnsupported,
    /// <summary>Present but could not be opened, is uninitialized, or is missing its schema.</summary>
    Unreadable,
}
