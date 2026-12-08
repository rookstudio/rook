namespace Re.Sharing;

/// <summary>The platform policy for bytes a shared profile may carry. An attachment is content the
/// receiving adapter may materialize, so the core refuses executable/loader artifacts and the
/// launcher's own control documents before any adapter sees them. Adapters still validate their own
/// layout; this is the shared floor, not a replacement for it.</summary>
public static class ShareAttachmentPolicy
{
    private static readonly string[] BlockedExtensions =
    [
        ".app", ".bat", ".bin", ".class", ".cmd", ".com", ".dll", ".dylib", ".elf", ".exe",
        ".jar", ".js", ".lua", ".msi", ".ps1", ".py", ".scr", ".sh", ".so", ".vbs",
    ];

    private static readonly string[] BlockedSegments =
    [
        ".relauncher-loader-staging", "active-profile", "dotnet", "doorstop_libs", "loader.json",
        "module.json", "profile.json",
    ];

    /// <summary>True when the normalized path is a data/config attachment the core may store.
    /// A path that names an executable, a library, a loader core or a launcher control document is
    /// refused with a stable reason.</summary>
    public static bool IsAllowed(string path, out string? reason)
    {
        var segments = path.Replace('\\', '/').Split(
            '/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (BlockedSegments.Contains(segment, StringComparer.OrdinalIgnoreCase))
            {
                reason = $"attachment '{path}' names launcher or loader control file '{segment}'";
                return false;
            }
        }
        var extension = Path.GetExtension(path);
        if (!string.IsNullOrEmpty(extension)
            && BlockedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            reason = $"attachment '{path}' is executable or loadable code ({extension})";
            return false;
        }
        if (segments.Length >= 2
            && string.Equals(segments[0], "BepInEx", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], "core", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"attachment '{path}' is inside the BepInEx core";
            return false;
        }
        if (segments.Length >= 1
            && string.Equals(segments[0], "MelonLoader", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"attachment '{path}' is inside MelonLoader";
            return false;
        }
        reason = null;
        return true;
    }
}
