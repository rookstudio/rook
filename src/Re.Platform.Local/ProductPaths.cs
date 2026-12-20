using Re.Product;

namespace Re.Platform.Local;

/// <summary>XDG-aware locations on Unix and roaming/local application-data roots on Windows for
/// durable product data, configuration and cache.</summary>
public sealed record ProductPaths
{
    private const string ProductDirectory = "rook";

    /// <summary>Environment variable naming an explicit portable root.</summary>
    public const string PortableRootVariable = "RL_PORTABLE_ROOT";

    /// <summary>Environment variable naming an isolated developer profile. It has the same
    /// directory shape as a portable root, but never installs or identifies itself as portable.</summary>
    public const string ProfileRootVariable = "RL_PROFILE";

    /// <summary>Marker file that turns the directory beside the executable into a portable root.</summary>
    public const string PortableMarker = "rook.portable";

    private readonly string? _runtimeRoot;
    private readonly string? _installRoot;
    private readonly bool _resolveEndpointFromEnvironment;

    /// <summary>Creates product paths from explicit XDG roots. The runtime home holds the ephemeral
    /// daemon socket and pid; when omitted it falls back under <see cref="Data"/>.</summary>
    public ProductPaths(
        string dataHome,
        string configHome,
        string cacheHome,
        string? runtimeHome = null,
        string? portableRoot = null)
        : this(
            ProductPath(dataHome),
            ProductPath(configHome),
            ProductPath(cacheHome),
            runtimeHome is null
                ? null
                : Path.GetFullPath(Path.Combine(runtimeHome, ProductDirectory)),
            portableRoot,
            installRoot: null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(configHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheHome);
    }

    private ProductPaths(
        string data,
        string config,
        string cache,
        string? runtimeRoot,
        string? portableRoot,
        string? installRoot,
        string? profileRoot = null,
        bool resolveEndpointFromEnvironment = false)
    {
        Data = data;
        Config = config;
        Cache = cache;
        _runtimeRoot = runtimeRoot;
        _installRoot = installRoot;
        _resolveEndpointFromEnvironment = resolveEndpointFromEnvironment;
        PortableRoot = string.IsNullOrWhiteSpace(portableRoot)
            ? null
            : Path.GetFullPath(portableRoot);
        ProfileRoot = string.IsNullOrWhiteSpace(profileRoot)
            ? null
            : Path.GetFullPath(profileRoot);
    }

    /// <summary>The portable root this profile was opened from, or null for a per-user or
    /// developer profile.</summary>
    public string? PortableRoot { get; }

    /// <summary>The isolated developer profile root, or null for a per-user or portable profile.
    /// A profile is selected by <c>--profile</c> or <see cref="ProfileRootVariable"/>.</summary>
    public string? ProfileRoot { get; }

    /// <summary>Durable product data root.</summary>
    public string Data { get; }

    /// <summary>User configuration root.</summary>
    public string Config { get; }

    /// <summary>Rebuildable cache root.</summary>
    public string Cache { get; }

    /// <summary>Durable product-state database, separate from the kernel effect journal.</summary>
    public string Store => Path.Combine(Data, "product.db");

    /// <summary>Durable kernel workspace containing the journal and converged content.</summary>
    public string KernelWorkspace => Path.Combine(Data, "kernel");

    /// <summary>The installed CLI tree (<c>rl</c> plus its bundled <c>modules/</c>). An update swaps
    /// this directory atomically; product data and user modules live outside it. On Windows the
    /// per-user installer owns <c>%LOCALAPPDATA%\Programs\Rook\bin</c>, so binaries never roam with
    /// the profile data.</summary>
    public string CliRoot => _installRoot is null
        ? Path.Combine(Data, "cli")
        : Path.Combine(_installRoot, "bin");

    /// <summary>The installed desktop bundle. It is a separate tree from <see cref="CliRoot"/> so a
    /// CLI update never replaces the shell and a desktop update never replaces the CLI.</summary>
    public string DesktopRoot => _installRoot is null
        ? Path.Combine(Data, "app")
        : Path.Combine(_installRoot, "app");

    /// <summary>User-installed startup modules. This deliberately lives outside the launcher
    /// bundle so replacing the application tree never deletes a separately shipped game.</summary>
    public string UserModules => Path.Combine(Data, "user-modules");

    /// <summary>Ephemeral per-user runtime root holding the daemon socket and pid. Lives under
    /// <c>XDG_RUNTIME_DIR</c> when one exists (tmpfs, cleared on logout); otherwise falls back under
    /// durable data so a headless box without a runtime dir still has a stable location.</summary>
    public string RuntimeRoot => _runtimeRoot ?? Path.Combine(Data, "run");

    /// <summary>The daemon endpoint/token/pid/lock layout shared with the typed daemon process
    /// and client. Explicit profile/portable roots own their runtime directory and ignore an
    /// ambient socket override; the per-user environment layout honors the override and XDG
    /// runtime/data roots.</summary>
    internal DaemonEndpointPathInfo DaemonEndpointInfo
    {
        get
        {
            var windows = OperatingSystem.IsWindows();
            if (ProfileRoot is not null)
            {
                return DaemonEndpointPaths.Resolve(
                    windows,
                    ProfileRoot,
                    portableRoot: null,
                    socketOverride: null,
                    xdgRuntimeDir: null,
                    xdgDataHome: null,
                    home: null,
                    localAppData: null);
            }
            if (PortableRoot is not null)
            {
                return DaemonEndpointPaths.Resolve(
                    windows,
                    profileRoot: null,
                    PortableRoot,
                    socketOverride: null,
                    xdgRuntimeDir: null,
                    xdgDataHome: null,
                    home: null,
                    localAppData: null);
            }
            if (_resolveEndpointFromEnvironment)
            {
                var home = Environment.GetEnvironmentVariable("HOME");
                if (string.IsNullOrWhiteSpace(home))
                    home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string? local = null;
                if (windows)
                {
                    local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrWhiteSpace(local) && !string.IsNullOrWhiteSpace(home))
                        local = Path.Combine(home, "AppData", "Local");
                }
                return DaemonEndpointPaths.Resolve(
                    windows,
                    profileRoot: null,
                    portableRoot: null,
                    Environment.GetEnvironmentVariable(DaemonEndpointPaths.SocketOverrideVariable),
                    Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"),
                    Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
                    home,
                    local);
            }
            return DaemonEndpointPaths.ResolveForRuntimeRoot(windows, RuntimeRoot);
        }
    }

    /// <summary>The daemon endpoint clients connect to. Unix writes a Unix-domain socket; Windows
    /// writes a private endpoint record because its loopback transport needs a port and a per-run
    /// token. The explicit override points typed clients and the daemon at one test endpoint; both
    /// sides read this same variable through <see cref="DaemonEndpointInfo"/>.</summary>
    public string DaemonSocket => DaemonEndpointInfo.Endpoint;

    /// <summary>File recording the running daemon's process id, for status and graceful stop.</summary>
    public string DaemonPid => DaemonEndpointInfo.PidFile;

    /// <summary>Private per-run Unix token file; null on Windows where the endpoint record embeds
    /// the token.</summary>
    internal string? DaemonToken => DaemonEndpointInfo.TokenFile;

    /// <summary>Exclusive daemon startup lease file shared with the typed daemon process.</summary>
    internal string DaemonLock => DaemonEndpointInfo.LockFile;

    /// <summary>Creates a self-contained profile under one portable root. Product data, config,
    /// cache and the daemon runtime live in sibling <c>data/rook</c>, <c>config/rook</c>,
    /// <c>cache/rook</c> and <c>run/rook</c> directories, so moving the root moves everything.</summary>
    public static ProductPaths FromPortableRoot(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root);
        return new ProductPaths(
            Path.Combine(full, "data"),
            Path.Combine(full, "config"),
            Path.Combine(full, "cache"),
            Path.Combine(full, "run"),
            full);
    }

    /// <summary>Creates an isolated developer profile under one root. The layout is the same as a
    /// portable root, but <see cref="PortableRoot"/> stays null so updates, backups and completion
    /// do not treat the profile as a shipped portable installation.</summary>
    public static ProductPaths FromProfileRoot(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root);
        return new ProductPaths(
            Path.Combine(full, "data", ProductDirectory),
            Path.Combine(full, "config", ProductDirectory),
            Path.Combine(full, "cache", ProductDirectory),
            Path.Combine(full, "run", ProductDirectory),
            portableRoot: null,
            installRoot: null,
            profileRoot: full);
    }

    /// <summary>Restores the exact host layout inside a guest worker bootstrap. Host-only; the
    /// values are validated by the bootstrap document before this is called.</summary>
    internal static ProductPaths RestoreForGuest(
        string data,
        string config,
        string cache,
        string? runtimeRoot,
        string? portableRoot,
        string? installRoot,
        string? profileRoot,
        bool resolveEndpointFromEnvironment) =>
        new(
            data,
            config,
            cache,
            runtimeRoot,
            portableRoot,
            installRoot,
            profileRoot,
            resolveEndpointFromEnvironment);

    internal string? InstallRoot => _installRoot;

    internal bool ResolveEndpointFromEnvironment => _resolveEndpointFromEnvironment;

    /// <summary>Creates the per-user Windows layout. Binaries live under
    /// <c>%LOCALAPPDATA%\Programs\Rook</c>, durable and rebuildable state under
    /// <c>%LOCALAPPDATA%\rook</c>, and only small configuration roams under
    /// <c>%APPDATA%\rook</c>. The runtime root holds the loopback endpoint record and pid; it never
    /// roams.</summary>
    internal static ProductPaths ForWindows(
        string localApplicationData,
        string roamingApplicationData,
        bool resolveEndpointFromEnvironment = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);
        ArgumentException.ThrowIfNullOrWhiteSpace(roamingApplicationData);
        var local = Path.GetFullPath(localApplicationData);
        var roaming = Path.GetFullPath(roamingApplicationData);
        return new ProductPaths(
            Path.Combine(local, ProductDirectory),
            Path.Combine(roaming, ProductDirectory),
            Path.Combine(local, ProductDirectory, "cache"),
            Path.Combine(local, ProductDirectory, "run"),
            portableRoot: null,
            installRoot: Path.Combine(local, "Programs", "Rook"),
            profileRoot: null,
            resolveEndpointFromEnvironment: resolveEndpointFromEnvironment);
    }

    /// <summary>Creates paths from XDG environment variables and the current user's home. An
    /// explicit <paramref name="portableRoot"/>, a <see cref="ProfileRootVariable"/>,
    /// <see cref="PortableRootVariable"/>, or a <see cref="PortableMarker"/> beside the executable
    /// selects an isolated root instead.</summary>
    public static ProductPaths FromEnvironment(
        string? portableRoot = null,
        string? markerDirectory = null)
        => FromEnvironment(portableRoot, markerDirectory, profileRoot: null);

    /// <summary>Creates paths with an explicit developer profile. An explicit portable root still
    /// wins over an ambient <see cref="ProfileRootVariable"/>; the two explicit roots are the
    /// caller's conflict to reject.</summary>
    public static ProductPaths FromEnvironment(
        string? portableRoot,
        string? markerDirectory,
        string? profileRoot)
    {
        var explicitProfile = !string.IsNullOrWhiteSpace(profileRoot);
        var explicitPortable = !string.IsNullOrWhiteSpace(portableRoot);
        if (!explicitProfile && !explicitPortable)
        {
            profileRoot = Environment.GetEnvironmentVariable(ProfileRootVariable);
        }
        if (!string.IsNullOrWhiteSpace(profileRoot))
            return FromProfileRoot(profileRoot);

        if (!explicitPortable)
        {
            portableRoot = Environment.GetEnvironmentVariable(PortableRootVariable);
        }
        var markerRoot = string.IsNullOrWhiteSpace(portableRoot)
            ? markerDirectory ?? AppContext.BaseDirectory
            : null;
        if (markerRoot is not null
            && File.Exists(Path.Combine(markerRoot, PortableMarker)))
        {
            portableRoot = markerRoot;
        }
        if (!string.IsNullOrWhiteSpace(portableRoot))
            return FromPortableRoot(portableRoot);
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The current user's home directory is unavailable.");

        if (OperatingSystem.IsWindows())
        {
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(roaming))
                roaming = Path.Combine(home, "AppData", "Roaming");
            if (string.IsNullOrWhiteSpace(local))
                local = Path.Combine(home, "AppData", "Local");
            return ForWindows(local, roaming, resolveEndpointFromEnvironment: true);
        }

        var dataHome = AbsoluteOrNull("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
        var configHome = AbsoluteOrNull("XDG_CONFIG_HOME") ?? Path.Combine(home, ".config");
        var cacheHome = AbsoluteOrNull("XDG_CACHE_HOME") ?? Path.Combine(home, ".cache");
        var runtimeHome = AbsoluteOrNull("XDG_RUNTIME_DIR");
        return new ProductPaths(
            ProductPath(dataHome),
            ProductPath(configHome),
            ProductPath(cacheHome),
            runtimeHome is null ? null : Path.GetFullPath(Path.Combine(runtimeHome, ProductDirectory)),
            portableRoot: null,
            installRoot: null,
            profileRoot: null,
            resolveEndpointFromEnvironment: true);
    }

    // The XDG base-directory spec says an empty, relative, or otherwise unusable value is ignored
    // rather than resolved against the current directory. A relative XDG_DATA_HOME would otherwise
    // scatter product state wherever the user happened to run rl from.
    private static string? AbsoluteOrNull(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)
            ? null
            : value;
    }

    private static string ProductPath(string root) =>
        Path.GetFullPath(Path.Combine(root, ProductDirectory));
}
