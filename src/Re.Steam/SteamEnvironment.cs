using System.Globalization;

namespace Re.Steam;

/// <summary>Steam's on-disk view: the client root, every library it knows about, and the app
/// manifests a launcher asks for. Discovery never launches Steam and never writes to it.</summary>
public sealed class SteamEnvironment
{
    private readonly Dictionary<uint, SteamApp> _apps;

    private SteamEnvironment(
        string root,
        string executable,
        bool isFlatpak,
        string? home,
        IReadOnlyList<SteamLibrary> libraries,
        Dictionary<uint, SteamApp> apps)
    {
        Root = root;
        Executable = executable;
        IsFlatpak = isFlatpak;
        Home = home;
        Libraries = libraries;
        _apps = apps;
    }

    /// <summary>The Steam client directory that owns <c>steamapps</c>.</summary>
    public string Root { get; }

    /// <summary>The program a command must start: an absolute Steam executable or <c>flatpak</c>.</summary>
    public string Executable { get; }

    /// <summary>Whether <see cref="Executable"/> routes through the Flatpak client.</summary>
    public bool IsFlatpak { get; }

    /// <summary>The home directory discovery used, so client-state tests do not read the real user's
    /// pid file when a caller supplied a test home.</summary>
    public string? Home { get; }

    /// <summary>Every library, primary root first and duplicates removed.</summary>
    public IReadOnlyList<SteamLibrary> Libraries { get; }

    /// <summary>The client process state, read without starting Steam.</summary>
    public SteamClientState ClientState => SteamClientProbe.Inspect(Root, home: Home);

    /// <summary>The last remembered local login; it does not prove the current session.</summary>
    public SteamSessionState Session => SteamSessionProbe.Inspect(Root);

    /// <summary>Ownership cannot be proven from local Steam files; expose the honest unknown.</summary>
    public SteamOwnershipState Ownership => SteamOwnershipState.Unknown;

    /// <summary>Finds one app by id, or null when Steam has no manifest for it.</summary>
    public SteamApp? FindApp(uint appId) => _apps.GetValueOrDefault(appId);

    /// <summary>Every existing <c>workshop/content/&lt;appid&gt;</c> directory, across libraries.</summary>
    public IReadOnlyList<string> WorkshopContents(uint appId)
    {
        var paths = new List<string>();
        foreach (var library in Libraries)
        {
            var path = Path.Combine(
                library.SteamApps, "workshop", "content",
                appId.ToString(CultureInfo.InvariantCulture));
            if (Directory.Exists(path))
                paths.Add(path);
        }
        return paths;
    }

    /// <summary>The first <c>workshop/content/&lt;appid&gt;</c> directory that exists, or null.</summary>
    public string? WorkshopContent(uint appId) => WorkshopContents(appId).FirstOrDefault();

    /// <summary>One downloaded Workshop item's root directory, or null.</summary>
    public string? WorkshopItem(uint appId, ulong itemId)
    {
        var content = WorkshopContent(appId);
        if (content is null)
            return null;
        var path = Path.Combine(content, itemId.ToString(CultureInfo.InvariantCulture));
        return Directory.Exists(path) ? path : null;
    }

    /// <summary>Discovers Steam from explicit options, the environment, or the usual Linux roots.
    /// Returns null when no <c>steamapps</c> directory exists.</summary>
    public static SteamEnvironment? Discover(
        IReadOnlyCollection<uint> appIds,
        SteamDiscoveryOptions? options = null)
    {
        options ??= new SteamDiscoveryOptions();
        var root = FindRoot(options);
        if (root is null)
            return null;

        var primary = new SteamLibrary(root, Path.Combine(root, "steamapps"));
        var libraries = ReadLibraries(primary);
        var executables = FindExecutables(root, options);
        var apps = ReadApps(libraries, appIds);
        return new SteamEnvironment(
            root,
            executables.Program,
            executables.IsFlatpak,
            options.Home,
            libraries,
            apps);
    }

    /// <summary>Finds the Steam root without reading app manifests. Exposed for a status report
    /// that must work before any app is installed.</summary>
    public static string? FindRoot(SteamDiscoveryOptions? options = null)
    {
        options ??= new SteamDiscoveryOptions();
        if (!string.IsNullOrWhiteSpace(options.Root))
            return NormalizeRoot(options.Root);

        var home = options.Home;
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var data = options.XdgDataHome;
        if (string.IsNullOrWhiteSpace(data))
            data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(data) && !string.IsNullOrWhiteSpace(home))
            data = Path.Combine(home, ".local", "share");

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(home))
        {
            candidates.Add(Path.Combine(home, ".steam", "steam"));
            candidates.Add(Path.Combine(home, ".steam", "root"));
            candidates.Add(Path.Combine(
                home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
            candidates.Add(Path.Combine(
                home, "Library", "Application Support", "Steam"));
        }
        if (!string.IsNullOrWhiteSpace(data))
            candidates.Add(Path.Combine(data, "Steam"));
        if (!string.IsNullOrWhiteSpace(options.ProgramFiles))
            candidates.Add(Path.Combine(options.ProgramFiles, "Steam"));

        foreach (var candidate in candidates)
        {
            var normalized = NormalizeRoot(candidate);
            if (normalized is not null)
                return normalized;
        }
        return null;
    }

    private static string? NormalizeRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }

        if (Directory.Exists(Path.Combine(full, "steamapps")))
            return full;

        // Some callers point at steamapps directly, or at a symlinked root whose target is a
        // steamapps directory. Accept both without making the caller guess.
        if (string.Equals(Path.GetFileName(full), "steamapps", StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(full))
        {
            return Directory.GetParent(full)?.FullName;
        }

        return null;
    }

    private static IReadOnlyList<SteamLibrary> ReadLibraries(SteamLibrary primary)
    {
        var libraries = new List<SteamLibrary> { primary };
        var seen = new HashSet<string>(StringComparer.Ordinal) { primary.Root };
        var file = Path.Combine(primary.SteamApps, "libraryfolders.vdf");
        if (!File.Exists(file))
            return libraries;

        try
        {
            var document = ValveKeyValues.Parse(File.ReadAllText(file));
            var folders = ValveKeyValues.Object(document, "libraryfolders") ?? document;
            foreach (var (key, raw) in folders)
            {
                var path = raw as string;
                if (raw is IReadOnlyDictionary<string, object> entry)
                    path = ValveKeyValues.String(entry, "path");
                if (string.IsNullOrWhiteSpace(path)
                    || (!int.TryParse(key, out _)
                        && !string.Equals(key, "path", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(key, "contentid", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var normalized = NormalizeRoot(path);
                if (normalized is null || !seen.Add(normalized))
                    continue;
                libraries.Add(new SteamLibrary(
                    normalized, Path.Combine(normalized, "steamapps")));
            }
        }
        catch (Exception exception) when (exception is IOException or FormatException)
        {
            // A corrupt optional library list must not hide the primary library.
        }
        return libraries;
    }

    private static Dictionary<uint, SteamApp> ReadApps(
        IReadOnlyList<SteamLibrary> libraries,
        IReadOnlyCollection<uint> appIds)
    {
        var apps = new Dictionary<uint, SteamApp>();
        foreach (var library in libraries)
        {
            foreach (var appId in appIds.Distinct())
            {
                if (apps.ContainsKey(appId))
                    continue;
                var manifest = Path.Combine(
                    library.SteamApps,
                    $"appmanifest_{appId.ToString(CultureInfo.InvariantCulture)}.acf");
                if (!File.Exists(manifest))
                    continue;

                try
                {
                    var document = ValveKeyValues.Parse(File.ReadAllText(manifest));
                    var state = ValveKeyValues.Object(document, "AppState") ?? document;
                    var installDir = ValveKeyValues.String(state, "installdir");
                    var name = ValveKeyValues.String(state, "name") ?? $"App {appId}";
                    var common = Path.Combine(library.SteamApps, "common");
                    var install = string.IsNullOrWhiteSpace(installDir)
                        ? null
                        : Path.GetFullPath(Path.Combine(common, installDir));
                    if (install is null
                        || !install.StartsWith(
                            Path.GetFullPath(common) + Path.DirectorySeparatorChar,
                            StringComparison.Ordinal))
                    {
                        install = null;
                    }

                    var flags = ParseFlags(ValveKeyValues.String(state, "StateFlags"));
                    var updated = ParseUnixTime(
                        ValveKeyValues.String(state, "LastUpdated"));
                    apps[appId] = new SteamApp(
                        appId,
                        name,
                        install ?? Path.Combine(common, installDir ?? string.Empty),
                        library.Root,
                        ValveKeyValues.String(state, "buildid"),
                        updated,
                        (flags & 4) != 0 && install is not null
                            && Directory.Exists(install),
                        flags);
                }
                catch (Exception exception) when (exception is IOException or FormatException)
                {
                    // One unreadable manifest is a missing app, not a broken launcher.
                }
            }
        }
        return apps;
    }

    private static ExecutableChoice FindExecutables(
        string root,
        SteamDiscoveryOptions options)
    {
        var isFlatpak = root.Contains(
            Path.Combine(".var", "app", "com.valvesoftware.Steam"),
            StringComparison.Ordinal);
        if (isFlatpak)
            return new ExecutableChoice("flatpak", true);

        var candidates = OperatingSystem.IsWindows()
            ? new[]
            {
                Path.Combine(root, "steam.exe"),
                Path.Combine(root, "..", "steam.exe"),
            }
            : new[]
            {
                "/usr/bin/steam",
                "/usr/games/steam",
                Path.Combine(root, "steam.sh"),
                Path.Combine(root, "..", "steam.sh"),
            };

        foreach (var candidate in candidates)
        {
            var full = Path.GetFullPath(candidate);
            if (File.Exists(full))
                return new ExecutableChoice(full, false);
        }

        // A Steam root without a visible wrapper is still usable when `steam` is on PATH; the
        // process call will produce the exact error if it is not.
        return new ExecutableChoice("steam", false);
    }

    private static int ParseFlags(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

    private static DateTimeOffset? ParseUnixTime(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private sealed record ExecutableChoice(string Program, bool IsFlatpak);
}
