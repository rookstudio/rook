using Re.Abi;

namespace Re.Product;

/// <summary>Stable ids for library point contracts. The owner module declares each point; a
/// provider module contributes without referencing the owner assembly.</summary>
public static class LibraryExtensionPoints
{
    /// <summary>Single-slot managed-runner provider owned by <c>library.local</c> and contributed
    /// by <c>proton</c>.</summary>
    public static readonly ExtensionPointId Compatibility = new("library/compatibility@1");

    /// <summary>Ordered online-metadata provider chain owned by <c>library.metadata</c>.</summary>
    public static readonly ExtensionPointId Metadata = new("library/metadata@1");

    /// <summary>Ordered launcher-import scanner chain owned by <c>library.import</c>.</summary>
    public static readonly ExtensionPointId Import = new("library/import@1");
}
