using Re.Platform;

namespace Re.Platform.Local;

/// <summary>The platform's raw per-user roots. macOS uses Application Support for durable data,
/// matching the official game launchers; Linux follows XDG; Windows uses APPDATA/LOCALAPPDATA.</summary>
public sealed class SystemPlatformPaths : IPlatformPaths
{
    private SystemPlatformPaths(string home, string data, string config, string cache)
    {
        Home = home;
        DataHome = data;
        ConfigHome = config;
        CacheHome = cache;
    }

    /// <inheritdoc />
    public string Home { get; }

    /// <inheritdoc />
    public string DataHome { get; }

    /// <inheritdoc />
    public string ConfigHome { get; }

    /// <inheritdoc />
    public string CacheHome { get; }

    /// <summary>Reads the current user's roots from the environment. Relative XDG values are
    /// ignored, as the XDG base-directory spec requires.</summary>
    public static SystemPlatformPaths FromEnvironment()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The current user's home directory is unavailable.");
        home = Path.GetFullPath(home);

        if (OperatingSystem.IsWindows())
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new SystemPlatformPaths(
                home,
                AbsoluteOr(roaming, Path.Combine(home, "AppData", "Roaming")),
                AbsoluteOr(roaming, Path.Combine(home, "AppData", "Roaming")),
                AbsoluteOr(local, Path.Combine(home, "AppData", "Local")));
        }

        if (OperatingSystem.IsMacOS())
        {
            var support = Path.Combine(home, "Library", "Application Support");
            return new SystemPlatformPaths(
                home,
                support,
                support,
                Path.Combine(home, "Library", "Caches"));
        }

        return new SystemPlatformPaths(
            home,
            Xdg("XDG_DATA_HOME", Path.Combine(home, ".local", "share")),
            Xdg("XDG_CONFIG_HOME", Path.Combine(home, ".config")),
            Xdg("XDG_CACHE_HOME", Path.Combine(home, ".cache")));
    }

    private static string Xdg(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return AbsoluteOr(value, fallback);
    }

    private static string AbsoluteOr(string? value, string fallback) =>
        !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value)
            ? Path.GetFullPath(value)
            : Path.GetFullPath(fallback);
}
