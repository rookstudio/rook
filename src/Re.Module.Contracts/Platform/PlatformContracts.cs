namespace Re.Platform;

/// <summary>The host's process environment, exposed as a seam instead of calling
/// <see cref="System.Environment"/> from every game. Implementations are deliberately thin: this is
/// an adapter for testability and platform branching, not a sandbox.</summary>
public interface IPlatformEnvironment
{
    /// <summary>Reads a process environment variable, or null when it is absent.</summary>
    string? GetEnvironmentVariable(string name);

    /// <summary>Returns a well-known folder without verifying that it exists.</summary>
    string GetFolderPath(Environment.SpecialFolder folder);

    /// <summary>Expands <c>%VAR%</c>/<c>$VAR</c> forms the current platform understands.</summary>
    string ExpandEnvironmentVariables(string value);

    /// <summary>The current user's login name, or an empty string when the platform cannot say.</summary>
    string UserName { get; }

    /// <summary>True on Windows, false everywhere else.</summary>
    bool IsWindows { get; }

    /// <summary>True on Linux, false everywhere else.</summary>
    bool IsLinux { get; }
}

/// <summary>The host's raw per-user paths. A game chooses its own subtree; this interface only
/// answers where the platform keeps home, durable data, configuration and cache.</summary>
public interface IPlatformPaths
{
    /// <summary>The current user's home directory.</summary>
    string Home { get; }

    /// <summary>Durable application data root (XDG data, APPDATA, Application Support).</summary>
    string DataHome { get; }

    /// <summary>Configuration root (XDG config, APPDATA, Application Support).</summary>
    string ConfigHome { get; }

    /// <summary>Rebuildable cache root (XDG cache, LOCALAPPDATA, Library/Caches).</summary>
    string CacheHome { get; }
}

/// <summary>The host's own identity and active profile. A module that needs to launch the same
/// launcher, report where state lives, or point a surface at the active daemon reads this seam
/// instead of guessing from the process environment.</summary>
public interface IHostInfo
{
    /// <summary>The running launcher executable, absolute when the runtime exposes one. It is the
    /// same executable a development command should re-enter with a new profile; a host launched
    /// through the dotnet driver may expose the command name instead.</summary>
    string Executable { get; }

    /// <summary>The application directory containing bundled modules, <c>sdk-feed</c> and sibling
    /// runtime assets.</summary>
    string BaseDirectory { get; }

    /// <summary>The durable product-data root for the active profile, including the product
    /// directory; for example <c>.../data/rook</c> on a portable or developer profile.</summary>
    string ProductData { get; }

    /// <summary>The explicit portable or developer root, or null for the per-user profile.</summary>
    string? ActiveRoot { get; }

    /// <summary>The daemon endpoint the active profile and module set use.</summary>
    string DaemonSocket { get; }

    /// <summary>True when this process is the operation daemon rather than a one-shot CLI.</summary>
    bool IsDaemon { get; }
}

/// <summary>One bounded answer about a host process, without leaking an OS-specific process API
/// into a game module.</summary>
public sealed record ProcessQueryResult(
    bool Running,
    IReadOnlyList<int> ProcessIds);

/// <summary>One runtime-hosted process identity, such as <c>dotnet tModLoader.dll</c> or
/// <c>java -jar app.jar</c>. A process matches when its name is one of
/// <see cref="ProcessNames"/> and every entry in <see cref="Arguments"/> appears in its argument
/// list, either as an exact argument or as a path suffix separated by a directory separator.
/// Command-line matching is evaluated on Linux via <c>/proc/&lt;pid&gt;/cmdline</c>; hosts without
/// a bounded argument reader treat a command-line clause as unmatched (platform limitation).</summary>
public sealed record ProcessCommandLineMatch(
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> Arguments);

/// <summary>One bounded process identity query. A process matches when either its exact name is
/// in <see cref="Names"/> or it satisfies one entry in <see cref="CommandLines"/>.</summary>
public sealed record ProcessQuerySpec(
    IReadOnlyList<string> Names,
    IReadOnlyList<ProcessCommandLineMatch>? CommandLines = null);

/// <summary>Answers whether a named or runtime-hosted process is running. Names are platform
/// process names, not command lines; command-line identity travels in
/// <see cref="ProcessQuerySpec"/> so a game never needs a parallel process API.</summary>
public interface IProcessQuery
{
    /// <summary>Finds processes with the exact name (case sensitivity follows the OS).</summary>
    ProcessQueryResult Find(string processName);

    /// <summary>Finds processes matching any exact name or command-line identity in
    /// <paramref name="query"/>. Implementations that do not override this default answer the
    /// name clauses through <see cref="Find(string)"/> and ignore command-line clauses, which
    /// keeps existing modules loadable while hosts that support command lines return the full
    /// match.</summary>
    ProcessQueryResult Find(ProcessQuerySpec query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Names is null || query.Names.Count == 0)
            return new ProcessQueryResult(false, []);
        var ids = new SortedSet<int>();
        foreach (var name in query.Names)
        {
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var result = Find(name);
            if (!result.Running)
                continue;
            foreach (var id in result.ProcessIds)
                ids.Add(id);
        }
        return ids.Count == 0
            ? new ProcessQueryResult(false, [])
            : new ProcessQueryResult(true, [.. ids]);
    }
}

/// <summary>What a Java executable reports about itself, bounded and parser-neutral.</summary>
public sealed record JavaRuntimeInfo(
    string Executable,
    bool Exists,
    bool Compatible,
    int? Major,
    string? Detail);

/// <summary>Probes one Java executable. The implementation owns the process start, timeout and
/// version parsing; a game supplies the path and the minimum major it needs.</summary>
public interface IJavaRuntimeProbe
{
    /// <summary>Inspects <paramref name="executable"/> and reports whether it reaches
    /// <paramref name="minimumMajor"/>.</summary>
    Task<JavaRuntimeInfo> InspectAsync(
        string executable,
        int minimumMajor,
        CancellationToken ct = default);
}

/// <summary>One long-lived process a module starts outside the kernel's launch workflow, such as
/// an engine host or a tool that must be observed and stopped by id. The platform owns the process,
/// output capture and inherited-environment scrub; the module owns the arguments and the decision
/// to start it.</summary>
public sealed record ProcessSessionSpec(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>Literal values replaced in captured output, keyed by the literal; the value is
    /// the replacement text. A module should add every secret it projects.</summary>
    public IReadOnlyDictionary<string, string> Censor { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Whether inherited credential-shaped variables are removed. Defaults to true.</summary>
    public bool ScrubSensitiveEnvironment { get; init; } = true;

    /// <summary>Optional UTF-8 text written to the child's standard input and then closed.
    /// The value is never persisted in durable session records or rendered by
    /// <see cref="ToString"/>.</summary>
    public string? StandardInput { get; init; }

    /// <summary>Renders only non-sensitive invocation shape; standard input, environment values
    /// and censor replacements are deliberately omitted.</summary>
    public override string ToString()
    {
        var argumentList = Arguments is null
            ? "null"
            : "[" + string.Join(", ", Arguments) + "]";
        var environmentKeys = Environment is null
            ? "null"
            : "[" + string.Join(", ", Environment.Keys) + "]";
        var censorKeys = Censor is null
            ? "null"
            : "[" + string.Join(", ", Censor.Keys) + "]";
        return $"ProcessSessionSpec {{ Executable = {Executable}, Arguments = {argumentList}, " +
            $"WorkingDirectory = {WorkingDirectory}, Environment = {environmentKeys}, " +
            $"Censor = {censorKeys}, ScrubSensitiveEnvironment = {ScrubSensitiveEnvironment} }}";
    }
}

/// <summary>The terminal conclusion of one session process.</summary>
public sealed record ProcessSessionResult(
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    TimeSpan Duration);

/// <summary>A process the platform started and can observe, read and stop by id. Disposing a
/// running session stops it; a caller that wants the process to outlive the command must use a
/// detached handoff instead.</summary>
public interface IProcessSession : IAsyncDisposable
{
    /// <summary>Stable id for this session, unique within the process and log directory.</summary>
    string Id { get; }

    /// <summary>Operating-system process id, or null when the process never started.</summary>
    int? ProcessId { get; }

    /// <summary>Whether the process has exited.</summary>
    bool HasExited { get; }

    /// <summary>Exit code after exit, or null while running or when unknown.</summary>
    int? ExitCode { get; }

    /// <summary>The captured combined stdout/stderr log, or null when capture is unavailable.</summary>
    string? OutputPath { get; }

    /// <summary>Waits for exit. Cancelling the wait does not kill the process; call
    /// <see cref="StopAsync"/> for that.</summary>
    Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default);

    /// <summary>Terminates the process tree and waits for it to exit.</summary>
    Task StopAsync(CancellationToken ct = default);

    /// <summary>Reads a bounded tail of the captured output.</summary>
    Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default);
}

/// <summary>The host-owned process-session seam. It is for module-owned long-lived processes; an
/// approved game launch belongs to the kernel's <c>IProcessStarter</c> and keeps its journal and
/// capability semantics, while a detached launch reaches this seam through the kernel's managed
/// host.</summary>
public interface IProcessSessions
{
    /// <summary>Starts one process and returns its observable session.</summary>
    Task<IProcessSession> StartAsync(ProcessSessionSpec spec, CancellationToken ct = default);

    /// <summary>Every session in this host's log directory, including finished and adopted ones
    /// retained for inspection.</summary>
    IReadOnlyList<IProcessSession> List();

    /// <summary>Finds a live or retained session by id.</summary>
    IProcessSession? Find(string id);
}
