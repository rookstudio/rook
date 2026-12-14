namespace Re.Cli.App;

/// <summary>Command roots the launcher surface owns. A module-declared lazy root can never
/// narrow one of these: doctor probes, game cards and platform commands always compose the full
/// module set. Grouped platform roots come from the CLI groups; root-only commands are listed
/// here so the reservation does not depend on whether a group summary was declared.</summary>
internal static class PlatformCommandRoots
{
    private static readonly HashSet<string> RootOnly = new(StringComparer.Ordinal)
    {
        "asset",
        "captures",
        "commands",
        "completion",
        "contain",
        "content",
        "diagnose",
        "doctor",
        "game",
        "journal",
        "kinds",
        "launch",
        "list",
        "overview",
        "present",
        "profile",
        "saves",
        "servers",
        "snapshot",
        "status",
        "targets",
        "updates",
    };

    internal static bool IsPlatform(string root, IEnumerable<string> groups) =>
        RootOnly.Contains(root)
        || groups.Any(group => string.Equals(group, root, StringComparison.Ordinal));
}
