namespace Re.Platform.Local;

/// <summary>XDG-aware locations on Unix and roaming/local application-data roots on Windows for
/// durable product data, configuration and cache.</summary>
public sealed record ProductPaths
{
    private const string ProductDirectory = "rook";

    private readonly string? _runtimeHome;

    /// <summary>Creates product paths from explicit XDG roots. The runtime home holds the ephemeral
    /// daemon socket and pid; when omitted it falls back under <see cref="Data"/>.</summary>
    public ProductPaths(
        string dataHome, string configHome, string cacheHome, string? runtimeHome = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(configHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheHome);

        Data = ProductPath(dataHome);
        Config = ProductPath(configHome);
        Cache = ProductPath(cacheHome);
        _runtimeHome = string.IsNullOrWhiteSpace(runtimeHome) ? null : runtimeHome;
    }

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

    /// <summary>The installed CLI tree (<c>rl</c> plus <c>modules/</c>). An update swaps this
    /// directory atomically; product data and user modules live outside it.</summary>
    public string CliRoot => Path.Combine(Data, "cli");

    /// <summary>The installed desktop bundle. It is a separate tree from <see cref="CliRoot"/> so a
    /// CLI update never replaces the shell and a desktop update never replaces the CLI.</summary>
    public string DesktopRoot => Path.Combine(Data, "app");

    /// <summary>User-installed startup modules. This deliberately lives outside the launcher
    /// bundle so replacing the application tree never deletes a separately shipped game.</summary>
    public string UserModules => Path.Combine(Data, "user-modules");

    /// <summary>Ephemeral per-user runtime root holding the daemon socket and pid. Lives under
    /// <c>XDG_RUNTIME_DIR</c> when one exists (tmpfs, cleared on logout); otherwise falls back under
    /// durable data so a headless box without a runtime dir still has a stable location.</summary>
    public string RuntimeRoot => _runtimeHome is null
        ? Path.Combine(Data, "run")
        : Path.GetFullPath(Path.Combine(_runtimeHome, ProductDirectory));

    /// <summary>The daemon endpoint clients connect to. Unix writes a Unix-domain socket; Windows
    /// writes a private endpoint record because its loopback transport needs a port and a per-run
    /// token. The explicit override points the gRPC edge and the daemon at one test endpoint; both
    /// sides read this same variable.</summary>
    public string DaemonSocket
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("ROOK_RL_DAEMON_SOCKET");
            if (!string.IsNullOrWhiteSpace(configured))
                return Path.GetFullPath(configured);
            return Path.Combine(
                RuntimeRoot,
                OperatingSystem.IsWindows() ? "daemon.endpoint" : "daemon.sock");
        }
    }

    /// <summary>File recording the running daemon's process id, for status and graceful stop.</summary>
    public string DaemonPid => Path.Combine(RuntimeRoot, "daemon.pid");

    /// <summary>Creates paths from XDG environment variables and the current user's home.</summary>
    public static ProductPaths FromEnvironment()
    {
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
            return new ProductPaths(roaming, roaming, local);
        }

        return new ProductPaths(
            AbsoluteOrNull("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share"),
            AbsoluteOrNull("XDG_CONFIG_HOME") ?? Path.Combine(home, ".config"),
            AbsoluteOrNull("XDG_CACHE_HOME") ?? Path.Combine(home, ".cache"),
            AbsoluteOrNull("XDG_RUNTIME_DIR"));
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
