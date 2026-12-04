using Re.Platform;

namespace Re.GameKit;

/// <summary>What a game needs from a Java runtime: a minimum major and optional roots to inspect
/// before the conventional system locations.</summary>
public readonly record struct JavaRequirement(
    int MinimumMajor,
    IReadOnlyList<string>? ExtraRoots = null);

/// <summary>A Java home whose runtime satisfies the requirement.</summary>
public readonly record struct JavaHome(string Home, int Major);

/// <summary>Finds a Java home without deciding where the required version comes from. A managed
/// runtime or a game-bundled JRE is passed as an extra root; Adoptium downloads stay game policy.</summary>
public static class JavaHomes
{
    /// <summary>The launcher executable name on this host.</summary>
    public static string ExecutableName => OperatingSystem.IsWindows() ? "java.exe" : "java";

    /// <summary>The launcher inside a Java home.</summary>
    public static string Executable(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        return Path.Combine(Path.GetFullPath(home), "bin", ExecutableName);
    }

    /// <summary>Normalizes a directory or a launcher path to its home.</summary>
    public static string Home(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (File.Exists(path))
        {
            var bin = Path.GetDirectoryName(path);
            return Path.GetDirectoryName(bin) ?? Path.GetFullPath(path);
        }
        return Path.GetFullPath(path);
    }

    /// <summary>Parses a Java version token into its feature major; legacy <c>1.8</c> reads as 8.</summary>
    public static int? ParseMajor(string version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var text = version.AsSpan().Trim();
        var first = LeadingInteger(text);
        if (first is not { } major)
            return null;
        if (major != 1)
            return major;
        var dot = text.IndexOf('.');
        if (dot < 0)
            return null;
        return LeadingInteger(text[(dot + 1)..]);
    }

    /// <summary>Reads <c>JAVA_VERSION</c> from a home's <c>release</c> file.</summary>
    public static int? ReadRelease(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        var path = Path.Combine(Path.GetFullPath(home), "release");
        if (!File.Exists(path))
            return null;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (!line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                    continue;
                var value = line["JAVA_VERSION=".Length..].Trim().Trim('"');
                return ParseMajor(value);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return null;
    }

    /// <summary>Identifies one home through its release file or the injected probe.</summary>
    public static async Task<JavaHome?> InspectAsync(
        string home,
        IJavaRuntimeProbe probe,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentNullException.ThrowIfNull(probe);
        var normalized = Home(home);
        var executable = Executable(normalized);
        if (!File.Exists(executable))
            return null;
        if (ReadRelease(normalized) is { } declared)
            return new JavaHome(normalized, declared);
        var info = await probe.InspectAsync(executable, 1, ct).ConfigureAwait(false);
        return info.Exists && info.Major is { } major
            ? new JavaHome(normalized, major)
            : null;
    }

    /// <summary>Finds the first Java executable on <c>JAVA_HOME</c> or <c>PATH</c>. This is the
    /// fallback for a caller that has no platform-environment service; it does not inspect version.</summary>
    public static string? FindOnPath()
    {
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
        {
            var fromHome = Executable(javaHome);
            if (File.Exists(fromHome))
                return fromHome;
        }
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;
        foreach (var directory in path.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, ExecutableName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException)
            {
                // A malformed PATH entry is not a Java runtime; keep looking.
            }
        }
        return null;
    }

    /// <summary>Finds the highest qualifying home. Earlier sources win a tie, so a managed or
    /// game-bundled JRE is preferred over a system JDK of the same major.</summary>
    public static async Task<JavaHome?> FindAsync(
        IPlatformEnvironment environment,
        IJavaRuntimeProbe probe,
        JavaRequirement requirement,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(probe);
        if (requirement.MinimumMajor <= 0)
            throw new ArgumentOutOfRangeException(nameof(requirement));

        JavaHome? best = null;
        var seen = new HashSet<string>(PathComparer);
        foreach (var candidate in Candidates(environment, requirement.ExtraRoots))
        {
            ct.ThrowIfCancellationRequested();
            string home;
            try
            {
                home = Home(candidate);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (!seen.Add(home))
                continue;
            if (await InspectAsync(home, probe, ct).ConfigureAwait(false) is not { } found)
                continue;
            if (found.Major < requirement.MinimumMajor)
                continue;
            if (best is null || found.Major > best.Value.Major)
                best = found;
        }
        return best;
    }

    /// <summary>The PATH and <c>JAVA_HOME</c> locations, without scanning distribution roots. A
    /// game with its own bundled JRE uses this after its explicit candidates.</summary>
    public static IEnumerable<string> PathCandidates(IPlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var javaHome = environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
            yield return javaHome;
        var path = environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            yield break;
        foreach (var directory in path.Split(
            Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(directory, ExecutableName);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                continue;
            }
            if (File.Exists(candidate))
                yield return candidate;
        }
    }

    private static IEnumerable<string> Candidates(
        IPlatformEnvironment environment,
        IReadOnlyList<string>? extraRoots)
    {
        if (extraRoots is not null)
        {
            foreach (var root in extraRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                    yield return root;
            }
        }
        foreach (var candidate in PathCandidates(environment))
            yield return candidate;

        if (!environment.IsLinux)
            yield break;
        var roots = new List<string>
        {
            "/usr/lib/jvm",
            "/usr/lib64/jvm",
            "/usr/local/lib/jvm",
            "/opt/java",
            "/opt/jdk",
            "/opt/jdks",
            "/nix/var/nix/profiles/default",
            "/run/current-system/sw",
        };
        if (environment.UserName is { Length: > 0 } user)
            roots.Add(Path.Combine("/etc/profiles/per-user", user));
        var profile = environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0)
        {
            roots.Add(Path.Combine(profile, ".sdkman", "candidates", "java"));
            roots.Add(Path.Combine(profile, ".asdf", "installs", "java"));
            roots.Add(Path.Combine(profile, ".local", "share", "mise", "installs", "java"));
            roots.Add(Path.Combine(profile, ".nix-profile"));
        }
        foreach (var root in roots)
        {
            foreach (var home in HomesIn(root))
                yield return home;
        }
    }

    private static IEnumerable<string> HomesIn(string directory)
    {
        if (!Directory.Exists(directory))
            yield break;
        if (File.Exists(Executable(Home(directory))))
            yield return Home(directory);
        IEnumerable<string> children;
        try
        {
            children = Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (var child in children)
            yield return child;
    }

    private static int? LeadingInteger(ReadOnlySpan<char> text)
    {
        var length = 0;
        while (length < text.Length && char.IsAsciiDigit(text[length]))
            length++;
        if (length == 0)
            return null;
        return int.TryParse(text[..length], out var value) && value > 0 ? value : null;
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
}
