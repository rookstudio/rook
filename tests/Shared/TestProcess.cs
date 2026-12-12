using System.Diagnostics;

namespace Re.Tests.Support;

/// <summary>Prepares a real executable that runs the shared <c>Re.Test.Fixture</c> script on every
/// platform. Tests that need a child process (a launcher core, a managed runtime, a worker) use
/// this instead of a POSIX shell script, which Windows cannot start.</summary>
public static class TestProcess
{
    private const string HostName = "Re.Test.Fixture";
    private const string ScriptName = "fixture.script";

    /// <summary>Copies the fixture into <paramref name="directory"/> as <c>rl</c> (or
    /// <c>rl.exe</c>) and writes the directives beside it.</summary>
    public static string Executable(string directory, params string[] directives) =>
        ExecutableNamed(directory, "rl", directives);

    /// <summary>Copies the fixture into <paramref name="directory"/> under <paramref name="name"/>
    /// and writes the directives beside it.</summary>
    public static string ExecutableNamed(string directory, string name, params string[] directives)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Directory.CreateDirectory(directory);

        var target = Path.Combine(
            directory,
            OperatingSystem.IsWindows() ? name + ".exe" : name);
        CopyRuntime(directory, target);
        File.WriteAllText(
            Path.Combine(directory, ScriptName),
            string.Join('\n', directives) + "\n");
        return target;
    }

    /// <summary>Copies the fixture runtime into <paramref name="directory"/> with the apphost named
    /// <paramref name="target"/> but no script; the caller supplies one.</summary>
    public static void CopyRuntime(string directory, string target)
    {
        var source = FixtureDirectory();
        var host = Path.Combine(
            source,
            OperatingSystem.IsWindows() ? HostName + ".exe" : HostName);
        if (!File.Exists(host))
        {
            throw new FileNotFoundException(
                $"the test fixture is missing at {host}; it is a project reference of every test "
                + "project, so build the test project before running it",
                host);
        }

        File.Copy(host, target, overwrite: true);
        foreach (var suffix in new[] { ".dll", ".runtimeconfig.json", ".deps.json" })
        {
            var sourceFile = Path.Combine(source, HostName + suffix);
            if (File.Exists(sourceFile))
                File.Copy(sourceFile, Path.Combine(directory, HostName + suffix), overwrite: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                target,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    /// <summary>The fixture's build output for this test assembly's configuration and framework.
    /// The layout mirrors the crash harness: walk out of the test project's own bin directory.</summary>
    public static string FixtureDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        while (directory is not null && directory.Name != "tests")
            directory = directory.Parent;

        if (directory is null)
        {
            throw new DirectoryNotFoundException(
                $"the test must run from inside the repository's tests tree; started at "
                + $"'{AppContext.BaseDirectory}'");
        }

        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent?.Name ?? "Release";
        return Path.Combine(
            directory.FullName, HostName, "bin", configuration, framework);
    }

    /// <summary>Starts the fixture directly, for tests that own the process boundary.</summary>
    public static ProcessStartInfo StartInfo(string executable) => new(executable)
    {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        RedirectStandardInput = true,
        CreateNoWindow = true,
    };
}
