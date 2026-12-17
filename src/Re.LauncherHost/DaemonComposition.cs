using System.Runtime.InteropServices;
using Re.Host;
using Re.Platform.Local;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>The daemon composition root: one host-owned process-scoped runtime (durable operation
/// store, application core, generation manager) plus the legacy wire host retained only until
/// Cut 3 replaces it with the typed protocol server. No CLI plugin, daemon gateway or presentation
/// type is created here.</summary>
internal static class DaemonComposition
{
    internal static async Task<PluginHost> ComposeHostAsync(
        HostRuntime runtime, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return await runtime.EnsureDaemonHostAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(HostRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        var paths = runtime.Paths;
        Directory.CreateDirectory(paths.RuntimeRoot);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                paths.RuntimeRoot,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        using var daemonCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            daemonCts.Cancel();
        };
        using var sigterm = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                daemonCts.Cancel();
            });

        try
        {
            // Refuse before recovery touches the shared journal: a second `daemon run` must not echo the
            // live daemon's work and then discover the socket is taken.
            await Re.Application.Operations.DaemonServer.EnsureStartableAsync(
                paths.DaemonSocket, paths.DaemonPid, daemonCts.Token);
        }
        catch (Re.Application.Operations.DaemonAlreadyRunningException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        // Recovery rewrites the shared ledger. Only the process that owns the startup lease may run
        // it, or a loser's recovery consumes the winner's in-flight rows before both bind the socket.
        using var startupLock = Re.Application.Operations.DaemonStartupLock.TryAcquire(
            paths.DaemonSocket, out var startupLockError);
        if (startupLock is null)
        {
            Console.Error.WriteLine(startupLockError);
            return 1;
        }
        try
        {
            await using var launcher = await LauncherRuntime
                .CreateAsync(runtime, daemonCts.Token)
                .ConfigureAwait(false);
            launcher.StartScheduling(daemonCts.Token);
            return await LegacyDaemonWireHost
                .RunAsync(runtime, launcher, daemonCts.Token)
                .ConfigureAwait(false);
        }
        catch (ModuleRecoveryFailedException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
    }
}
