using System.Diagnostics;
using Re.Application.Operations;

namespace Re.Cli.App;

/// <summary>Spawns the daemon as a detached child running this same executable's hidden
/// <c>daemon run</c> subcommand. Managing the launcher's own helper process is deliberately not a
/// kernel-world effect, so it goes through an ordinary detached <see cref="Process"/> rather than
/// the effect journal.</summary>
internal sealed class ProcessDaemonLauncher(string executablePath) : IDaemonLauncher
{
    public Task<int?> StartAsync(CancellationToken ct)
    {
        var start = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            RedirectStandardInput = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("daemon");
        start.ArgumentList.Add("run");
        var process = Process.Start(start);
        // Detach: the daemon outlives this CLI invocation, so we do not track or wait on it.
        return Task.FromResult<int?>(process?.Id);
    }
}
