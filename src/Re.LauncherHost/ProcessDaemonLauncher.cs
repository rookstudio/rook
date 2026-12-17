using System.Diagnostics;
using System.Text;
using Re.Application.Operations;

namespace Re.LauncherHost;

/// <summary>Spawns the daemon as a detached child running this same executable's hidden
/// <c>daemon run</c> subcommand. Managing the launcher's own helper process is deliberately not a
/// kernel-world effect, so it goes through an ordinary detached <see cref="Process"/> rather than
/// the effect journal.
///
/// The daemon must outlive the terminal it was started from. On Linux the child is therefore placed
/// in its own session with <c>setsid</c> (no controlling terminal, so closing the terminal cannot
/// SIGHUP it), falling back to <c>nohup</c>, which at least ignores the terminal hangup. Its stdin,
/// stdout and stderr are detached from the terminal: stdin is <c>/dev/null</c> and output appends to
/// the runtime daemon log (or <c>/dev/null</c> when no log path is given), so neither the daemon nor
/// the terminal holds the other's pipe.</summary>
internal sealed class ProcessDaemonLauncher(
    string executablePath,
    string? logPath = null,
    string? portableRoot = null,
    string? profileRoot = null)
    : IDaemonLauncher
{
    /// <summary>Starts the detached daemon and returns the spawned wrapper's pid. The pid that
    /// matters is the one the daemon writes to its own pid file once it is listening; the caller
    /// waits for the socket and reads that identity from the file.</summary>
    public Task<int?> StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(BuildStartInfo());
        return Task.FromResult<int?>(process?.Id);
    }

    private ProcessStartInfo BuildStartInfo()
    {
        if (OperatingSystem.IsWindows())
        {
            // No console window and no inherited stdio: cmd opens the log and the daemon survives
            // the CLI. Returning the cmd pid is deliberate; the daemon writes its own verified pid
            // once it owns the endpoint.
            var windowsLog = string.IsNullOrWhiteSpace(logPath)
                ? "NUL"
                : Path.GetFullPath(logPath);
            var windowsLogDirectory = string.Equals(
                windowsLog, "NUL", StringComparison.OrdinalIgnoreCase)
                ? null
                : Path.GetDirectoryName(windowsLog);
            if (windowsLogDirectory is not null)
                Directory.CreateDirectory(windowsLogDirectory);
            var windows = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = false,
                RedirectStandardError = false,
                RedirectStandardInput = false,
                CreateNoWindow = true,
            };
            // Keep this as one raw command line: ArgumentList would escape the inner quotes that
            // cmd's /s /c needs for the executable and redirection targets.
            var rootArgument = RootArgument();
            windows.Arguments =
                $"/d /s /c \"\"{executablePath}\"{rootArgument} daemon run >>\"{windowsLog}\" 2>&1\"";
            return windows;
        }

        var log = string.IsNullOrWhiteSpace(logPath) ? "/dev/null" : Path.GetFullPath(logPath);
        var logDirectory = log == "/dev/null" ? null : Path.GetDirectoryName(log);
        if (logDirectory is not null)
            Directory.CreateDirectory(logDirectory);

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
        start.ArgumentList.Add(DetachCommand(log));
        return start;
    }

    // `exec` keeps one process: the shell is replaced by setsid/nohup, which execs the daemon.
    private string DetachCommand(string log)
    {
        var command = new StringBuilder("exec ");
        var detacher = FindOnPath("setsid") ?? FindOnPath("nohup");
        if (detacher is not null)
            command.Append(Quote(detacher)).Append(' ');
        command.Append(Quote(executablePath));
        AppendRootArgument(command);
        command.Append(" daemon run </dev/null >>")
            .Append(Quote(log))
            .Append(" 2>&1");
        return command.ToString();
    }

    private string RootArgument()
    {
        if (!string.IsNullOrWhiteSpace(profileRoot))
            return $" --profile \"{profileRoot}\"";
        return string.IsNullOrWhiteSpace(portableRoot)
            ? string.Empty
            : $" --root \"{portableRoot}\"";
    }

    private void AppendRootArgument(StringBuilder command)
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
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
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
