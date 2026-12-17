namespace Re.Product;

/// <summary>One platform-neutral daemon endpoint layout resolved without touching the filesystem.
/// Unix uses a socket plus a private token file; Windows uses a loopback endpoint record that
/// embeds the per-run token.</summary>
public sealed record DaemonEndpointPathInfo(
    string RuntimeRoot,
    string Endpoint,
    string? TokenFile,
    string PidFile,
    string LockFile,
    bool UsesLoopbackRecord);

/// <summary>Pure daemon endpoint/token/pid/lock path resolver shared by the daemon process and
/// clients. No I/O: callers create private parents and files. Explicit profile/portable roots own
/// their runtime directory and ignore an ambient socket override.</summary>
public static class DaemonEndpointPaths
{
    /// <summary>Environment variable overriding the daemon endpoint when no explicit root is set.</summary>
    public const string SocketOverrideVariable = "ROOK_RL_DAEMON_SOCKET";

    /// <summary>Environment variable naming an isolated developer profile root.</summary>
    public const string ProfileRootVariable = "RL_PROFILE";

    /// <summary>Environment variable naming an explicit portable root.</summary>
    public const string PortableRootVariable = "RL_PORTABLE_ROOT";

    /// <summary>Product directory beneath the user's data/runtime roots.</summary>
    public const string ProductDirectory = "rook";

    /// <summary>Unix socket file name under the runtime root.</summary>
    public const string SocketFileName = "daemon.sock";

    /// <summary>Windows endpoint record file name under the runtime root.</summary>
    public const string EndpointFileName = "daemon.endpoint";

    /// <summary>Unix per-run token file name under the runtime root.</summary>
    public const string TokenFileName = "daemon.token";

    /// <summary>Verified daemon pid file name under the runtime root.</summary>
    public const string PidFileName = "daemon.pid";

    /// <summary>Resolves endpoint paths from explicit values, mirroring the documented precedence:
    /// explicit profile/portable root → <c>ROOK_RL_DAEMON_SOCKET</c> override → Unix XDG runtime/data/home
    /// or Windows <c>%LOCALAPPDATA%\rook\run</c>. <c>%APPDATA%</c> is never consulted.</summary>
    public static DaemonEndpointPathInfo Resolve(
        bool windows,
        string? profileRoot,
        string? portableRoot,
        string? socketOverride,
        string? xdgRuntimeDir,
        string? xdgDataHome,
        string? home,
        string? localAppData)
    {
        string runtimeRoot;
        if (!string.IsNullOrWhiteSpace(profileRoot) || !string.IsNullOrWhiteSpace(portableRoot))
        {
            var root = Normalize(
                windows,
                string.IsNullOrWhiteSpace(profileRoot) ? portableRoot! : profileRoot);
            // Explicit roots select <root>/run/rook and ignore ambient endpoint overrides.
            runtimeRoot = Join(windows, root, "run", ProductDirectory);
            return Layout(windows, runtimeRoot, endpointOverride: null);
        }

        if (!string.IsNullOrWhiteSpace(socketOverride))
        {
            var endpoint = Normalize(windows, socketOverride);
            runtimeRoot = Parent(windows, endpoint);
            return Layout(windows, runtimeRoot, endpoint);
        }

        if (windows)
        {
            var local = !string.IsNullOrWhiteSpace(localAppData)
                ? localAppData
                : !string.IsNullOrWhiteSpace(home)
                    ? Join(windows, home, "AppData", "Local")
                    : null;
            if (string.IsNullOrWhiteSpace(local))
            {
                throw new InvalidOperationException(
                    "The current user's local application data directory is unavailable.");
            }
            runtimeRoot = Join(windows, Normalize(windows, local), ProductDirectory, "run");
            return Layout(windows: true, runtimeRoot, endpointOverride: null);
        }

        var absoluteRuntime = AbsoluteOrNull(xdgRuntimeDir);
        if (absoluteRuntime is not null)
        {
            runtimeRoot = Path.Combine(absoluteRuntime, ProductDirectory);
            return Layout(windows: false, runtimeRoot, endpointOverride: null);
        }

        var dataRoot = AbsoluteOrNull(xdgDataHome);
        if (dataRoot is null)
        {
            if (string.IsNullOrWhiteSpace(home))
                throw new InvalidOperationException("The current user's home directory is unavailable.");
            dataRoot = Path.Combine(Path.GetFullPath(home), ".local", "share");
        }
        runtimeRoot = Path.Combine(dataRoot, ProductDirectory, "run");
        return Layout(windows: false, runtimeRoot, endpointOverride: null);
    }

    /// <summary>Resolves from the process environment. <paramref name="readEnvironment"/> exists for
    /// deterministic tests; the default reads <see cref="Environment.GetEnvironmentVariable(string)"/>.</summary>
    public static DaemonEndpointPathInfo ResolveFromEnvironment(
        bool? windows = null,
        string? profileRoot = null,
        string? portableRoot = null,
        Func<string, string?>? readEnvironment = null)
    {
        var read = readEnvironment ?? Environment.GetEnvironmentVariable;
        var isWindows = windows ?? OperatingSystem.IsWindows();
        profileRoot ??= read(ProfileRootVariable);
        portableRoot ??= read(PortableRootVariable);
        return Resolve(
            isWindows,
            profileRoot,
            portableRoot,
            read(SocketOverrideVariable),
            read("XDG_RUNTIME_DIR"),
            read("XDG_DATA_HOME"),
            read("HOME"),
            read("LOCALAPPDATA"));
    }

    /// <summary>Resolves the endpoint/token/pid/lock layout for an already-owned runtime root.
    /// Explicit product roots ignore ambient endpoint overrides.</summary>
    internal static DaemonEndpointPathInfo ResolveForRuntimeRoot(
        bool windows,
        string runtimeRoot) =>
        Layout(windows, runtimeRoot, endpointOverride: null);

    private static DaemonEndpointPathInfo Layout(
        bool windows,
        string runtimeRoot,
        string? endpointOverride)
    {
        var root = Normalize(windows, runtimeRoot);
        var endpoint = endpointOverride ?? Join(
            windows, root, windows ? EndpointFileName : SocketFileName);
        return new DaemonEndpointPathInfo(
            root,
            endpoint,
            windows ? null : Join(windows, root, TokenFileName),
            Join(windows, root, PidFileName),
            endpoint + ".lock",
            windows);
    }

    private static string Normalize(bool windows, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!windows)
            return Path.GetFullPath(path);
        // Keep Windows simulation deterministic on non-Windows hosts: normalize separators and
        // trim a trailing backslash without asking the host filesystem to resolve the drive.
        var normalized = path.Replace('/', '\\');
        if (normalized.Length > 1
            && normalized.EndsWith('\\')
            && !(normalized.Length == 3 && normalized[1] == ':'))
        {
            normalized = normalized.TrimEnd('\\');
        }
        return normalized;
    }

    private static string Join(bool windows, params string[] parts)
    {
        var separator = windows ? '\\' : Path.DirectorySeparatorChar;
        var builder = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (string.IsNullOrEmpty(part))
                continue;
            if (builder.Length > 0 && builder[^1] != separator)
                builder.Append(separator);
            builder.Append(part.TrimEnd(windows ? '\\' : '/'));
        }
        return builder.ToString();
    }

    private static string Parent(bool windows, string path)
    {
        var separator = windows ? '\\' : '/';
        var index = path.LastIndexOf(separator);
        return index <= 0 ? path : path[..index];
    }

    // XDG values are absolute or ignored; a relative value would scatter runtime state.
    private static string? AbsoluteOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)
            ? null
            : value;
}
