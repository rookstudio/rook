namespace Rook.Desktop.App.Composition;

/// <summary>Resolves the minimal desktop paths that are not part of the shared daemon endpoint
/// layout: local UI preferences, bundled launcher location and daemon log path.</summary>
public static class PlatformPaths
{
    /// <summary>Preferences file name beneath the Rook config directory.</summary>
    public const string PreferencesFileName = "desktop.json";

    /// <summary>Directory holding local desktop UI preferences.</summary>
    public static string ConfigDirectory()
    {
        string? root;
        if (OperatingSystem.IsWindows())
        {
            root = Environment.GetEnvironmentVariable("APPDATA");
            if (string.IsNullOrWhiteSpace(root))
                root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        else
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            root = !string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg)
                ? xdg
                : Path.Combine(
                    Environment.GetEnvironmentVariable("HOME")
                        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".config");
        }
        if (string.IsNullOrWhiteSpace(root))
            root = Path.GetTempPath();
        return Path.Combine(root, "rook");
    }

    /// <summary>Full path of the local desktop preferences file.</summary>
    public static string PreferencesFilePath() =>
        Path.Combine(ConfigDirectory(), PreferencesFileName);

    /// <summary>Full path of the local desktop preferences file for an explicit developer profile
    /// root, matching the shared <c>&lt;root&gt;/config/rook</c> product layout without touching
    /// the process environment.</summary>
    internal static string PreferencesFilePath(string? profileRoot) =>
        string.IsNullOrWhiteSpace(profileRoot)
            ? PreferencesFilePath()
            : Path.Combine(
                Path.GetFullPath(profileRoot),
                "config",
                Re.Product.DaemonEndpointPaths.ProductDirectory,
                PreferencesFileName);

    /// <summary>Path of a bundled <c>rl</c> launcher placed beside the desktop executable.</summary>
    public static string BundledLauncherPath() =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "rl.exe" : "rl");

    /// <summary>Daemon log file used by the detached daemon launcher.</summary>
    public static string DaemonLogPath(Re.Product.DaemonEndpointPathInfo paths) =>
        Path.Combine(paths.RuntimeRoot, "daemon.log");
}
