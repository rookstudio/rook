namespace Re.Cli;

/// <summary>The single platform group/root/order metadata helper shared by the active composition,
/// the stored command-surface snapshot and the launcher help renderer. A module-declared lazy root
/// can never narrow a platform root: doctor probes, game cards and platform commands always compose
/// the full module set.</summary>
internal static class PlatformSurfaceMetadata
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

    internal static IEnumerable<ReCliGroup> Groups() =>
    [
        new("daemon", "Start, stop, and check the background operation daemon", 200),
        new("ops", "List the operations running in the daemon", 210),
        new("attach", "Follow a running background operation", 220),
        new("module", "List, install, verify, and remove launcher modules", 230),
        new("cache", "Inspect or rebuild launcher caches", 235),
        new("stats", "See play time, sessions and current activity", 240),
        new("storage", "Inspect and verify the kernel content store", 250),
        new("feed", "Install a signed game-pack feed", 260),
        new("backup", "Export or restore launcher data"),
        new("captures", "Browse game captures"),
        new("content", "Inspect game content and manage its updates"),
        new("saves", "Manage game saves"),
        new("session", "Inspect and control game sessions"),
        new("settings", "View and change launcher settings"),
        new("trust", "Inspect launcher trust policy"),
        new("update", "Check and manage launcher updates"),
        new("plan", "Inspect and apply a raw plan", 300),
        new("plugin", "Inspect loaded plugins", 310),
        new("journal", "Read the effect journal", 320),
        new("kernel", "Inspect the kernel workspace", 330),
    ];

    internal static bool IsPlatformRoot(string root) =>
        IsPlatformRoot(root, Groups().Select(group => group.Name));

    internal static bool IsPlatformRoot(string root, IEnumerable<string> groups) =>
        RootOnly.Contains(root)
        || groups.Any(group => string.Equals(group, root, StringComparison.Ordinal));

    internal static GroupKind GroupOf(string name, IReadOnlySet<string> games) => name switch
    {
        "status" or "overview" or "doctor" => GroupKind.Launcher,
        _ when games.Contains(name) => GroupKind.Games,
        "library" => GroupKind.Launcher,
        "account" or "share" or "module" => GroupKind.Setup,
        "daemon" or "ops" or "attach" or "session" => GroupKind.Operations,
        "game" or "targets" or "updates" or "launch" or "snapshot" or "stats" or "saves" or "content" or "captures" or "servers" or "diagnose" => GroupKind.GameTools,
        "feed" or "cache" or "asset" or "settings" or "update" or "trust" or "storage" or "backup" => GroupKind.Maintenance,
        "commands" or "completion" => GroupKind.Tools,
        "plan" or "plugin" or "journal" or "kernel"
            or "present" or "list" or "contain" or "kinds" => GroupKind.Diagnostics,
        _ => GroupKind.Extensions,
    };

    internal enum GroupKind
    {
        Launcher,
        Games,
        GameTools,
        Setup,
        Maintenance,
        Operations,
        Extensions,
        Tools,
        Diagnostics,
    }
}
