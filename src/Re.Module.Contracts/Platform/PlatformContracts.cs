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

/// <summary>One bounded answer about a host process, without leaking an OS-specific process API
/// into a game module.</summary>
public sealed record ProcessQueryResult(
    bool Running,
    IReadOnlyList<int> ProcessIds);

/// <summary>Answers whether a named process is running. Names are platform process names, not
/// command lines; a game that needs a command line keeps that logic local.</summary>
public interface IProcessQuery
{
    /// <summary>Finds processes with the exact name (case sensitivity follows the OS).</summary>
    ProcessQueryResult Find(string processName);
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
