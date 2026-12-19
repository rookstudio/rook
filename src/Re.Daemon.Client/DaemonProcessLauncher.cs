using System.Diagnostics;
using System.Text;

namespace Re.Daemon.Client;

/// <summary>Spawns the daemon as a detached child running this same executable's hidden
/// <c>daemon run</c> subcommand. Managing the launcher's own helper process is deliberately not a
/// kernel-world effect, so it goes through an ordinary detached <see cref="Process"/> rather than
/// the effect journal.
///
/// The daemon must outlive the terminal it was started from. On Unix the child is placed in its
/// own session with <c>setsid</c> (no controlling terminal, so closing the terminal cannot SIGHUP
/// it), falling back to <c>nohup</c>. Its stdin is <c>/dev/null</c> and output appends to the
/// runtime daemon log (or <c>/dev/null</c> when no log path is given), so neither the daemon nor
/// the terminal holds the other's pipe.</summary>
public sealed class DaemonProcessLauncher : IDaemonProcessLauncher
{
    private readonly string _executablePath;
    private readonly string? _logPath;
    private readonly string? _portableRoot;
    private readonly string? _profileRoot;

    /// <summary>Creates a launcher for the executable at <paramref name="executablePath"/>.</summary>
    public DaemonProcessLauncher(
        string executablePath,
        string? logPath = null,
        string? portableRoot = null,
        string? profileRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        _executablePath = executablePath;
        _logPath = logPath;
        _portableRoot = portableRoot;
        _profileRoot = profileRoot;
    }

    /// <summary>Starts the detached daemon and returns the spawned wrapper's pid. The pid that
    /// matters is the one the daemon writes to its own pid file once it is listening; the caller
    /// polls the endpoint for a typed handshake.</summary>
    public Task<int?> StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(BuildStartInfo());
        return Task.FromResult<int?>(process?.Id);
    }

    internal ProcessStartInfo BuildStartInfo() =>
        OperatingSystem.IsWindows()
            ? BuildWindowsStartInfo(_executablePath, _logPath, _portableRoot, _profileRoot)
            : BuildUnixStartInfo(_executablePath, _logPath, _portableRoot, _profileRoot);

    internal static ProcessStartInfo BuildWindowsStartInfo(
        string executablePath,
        string? logPath,
        string? portableRoot,
        string? profileRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var windowsLog = string.IsNullOrWhiteSpace(logPath)
            ? "NUL"
            : Path.GetFullPath(logPath);
        var windowsLogDirectory = string.Equals(
            windowsLog, "NUL", StringComparison.OrdinalIgnoreCase)
            ? null
            : Path.GetDirectoryName(windowsLog);
        if (windowsLogDirectory is not null)
            Directory.CreateDirectory(windowsLogDirectory);
        var windows = new ProcessStartInfo(
            Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        // Keep this as one raw command line: ArgumentList would escape the inner quotes that
        // cmd's /s /c needs for the executable and redirection targets. <NUL detaches stdin so the
        // daemon cannot hold the launcher's console or redirected pipe input.
        var rootArgument = RootArgument(portableRoot, profileRoot);
        windows.Arguments =
            $"/d /s /c \"\"{executablePath}\"{rootArgument} daemon run <NUL >>\"{windowsLog}\" 2>&1\"";
        return windows;
    }

    internal static ProcessStartInfo BuildUnixStartInfo(
        string executablePath,
        string? logPath,
        string? portableRoot,
        string? profileRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        var log = string.IsNullOrWhiteSpace(logPath) ? "/dev/null" : Path.GetFullPath(logPath);
        var logDirectory = log == "/dev/null" ? null : Path.GetDirectoryName(log);
        if (logDirectory is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(logDirectory);
            }
            else
            {
                var created = !Directory.Exists(logDirectory);
                Directory.CreateDirectory(logDirectory);
                if (created)
                    File.SetUnixFileMode(
                        logDirectory,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        if (logDirectory is not null)
            start.WorkingDirectory = logDirectory;
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(BuildDetachCommand(
            executablePath,
            log,
            portableRoot,
            profileRoot,
            FindOnPath("setsid") ?? FindOnPath("nohup")));
        return start;
    }

    // `exec` keeps one process: the shell is replaced by setsid/nohup, which execs the daemon.
    internal static string BuildDetachCommand(
        string executablePath,
        string log,
        string? portableRoot,
        string? profileRoot,
        string? detacher)
    {
        var command = new StringBuilder("exec ");
        if (detacher is not null)
            command.Append(Quote(detacher)).Append(' ');
        command.Append(Quote(executablePath));
        AppendRootArgument(command, portableRoot, profileRoot);
        command.Append(" daemon run </dev/null >>")
            .Append(Quote(log))
            .Append(" 2>&1");
        return command.ToString();
    }

    private static string RootArgument(string? portableRoot, string? profileRoot)
    {
        if (!string.IsNullOrWhiteSpace(profileRoot))
            return $" --profile \"{profileRoot}\"";
        return string.IsNullOrWhiteSpace(portableRoot)
            ? string.Empty
            : $" --root \"{portableRoot}\"";
    }

    private static void AppendRootArgument(
        StringBuilder command, string? portableRoot, string? profileRoot)
    {
        if (!string.IsNullOrWhiteSpace(profileRoot))
            command.Append(" --profile ").Append(Quote(profileRoot));
        else if (!string.IsNullOrWhiteSpace(portableRoot))
            command.Append(" --root ").Append(Quote(portableRoot));
    }

    private static string? FindOnPath(string tool)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;
        foreach (var directory in path.Split(
                     Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, tool);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    // Single-quote so a path with spaces or shell metacharacters reaches exec unchanged.
    private static string Quote(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
