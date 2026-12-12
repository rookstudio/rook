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

    /// <summary>Reads the raw roots for a portable profile: <c>data</c>, <c>config</c> and
    /// <c>cache</c> are siblings under the portable root, while <see cref="Home"/> remains the
    /// user's home for game discovery.</summary>
    public static SystemPlatformPaths FromPortableRoot(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.PortableRoot is not { } root)
            throw new ArgumentException("The paths are not a portable profile.", nameof(paths));
        return FromRoot(root);
    }

    /// <summary>Reads the raw roots for a developer profile: <c>data</c>, <c>config</c> and
    /// <c>cache</c> are siblings under the profile root, while <see cref="Home"/> remains the user's
    /// home for game discovery.</summary>
    public static SystemPlatformPaths FromProfileRoot(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.ProfileRoot is not { } root)
            throw new ArgumentException("The paths are not a developer profile.", nameof(paths));
        return FromRoot(root);
    }

    private static SystemPlatformPaths FromRoot(string root)
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        home = string.IsNullOrWhiteSpace(home) ? root : Path.GetFullPath(home);
        return new SystemPlatformPaths(
            home,
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"));
    }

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
                AbsoluteOr(local, Path.Combine(home, "AppData", "Local")),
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
