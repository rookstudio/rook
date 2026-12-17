using Re.Application;
using Re.Application.Operations;
using Re.Modules;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Transitional legacy wire host retained until Cut 3 deletes the old JSON-lines daemon
/// stack. It keeps the old `DaemonServer`/`OperationSessionHost`/`CommandSessionHost` behavior
/// alive against the new generation manager: reload asks the manager to build/swap a fresh
/// generation and the legacy listener reopens, while the new application core and generation
/// manager already own recovery, the durable typed ledger and scheduled operations. This bridge is
/// the sole remaining legacy command-process spawner; Cut 3 removes this file with the old wire
/// protocol and typed server landing.</summary>
internal static class LegacyDaemonWireHost
{
    internal static async Task<int> RunAsync(
        HostRuntime runtime,
        LauncherRuntime launcher,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(launcher);
        var paths = runtime.Paths;

        // Legacy ledger/session hosts kept only so existing `rl daemon attach/ops` clients keep
        // working until Cut 3 swaps the server. They write through the same component store as the
        // old daemon so pre-upgrade rows remain readable; the typed W2 ledger lives in
        // LauncherRuntime's core. REMOVAL CONDITION: delete this bridge and the old stack in Cut 3.
        var ledger = new StoreOperationLedger(runtime.Host.Store);
        var operations = new OperationEventHub();
        var sessionHost = new OperationSessionHost(ledger: ledger, events: operations);
        await using var commandHost = CommandSessionHost.WithLedger(
            runtime.ResolveCommandExecutable(),
            operations,
            history: new StoreCommandHistory(runtime.Host.Store),
            ledger: ledger);
        await commandHost.RestoreHistoryAsync(ct).ConfigureAwait(false);
        // Kernel recovery already ran once for the new runtime under the startup lease in
        // LauncherRuntime; the legacy bridge must not repeat a second recovery pass.
        await DaemonRecovery.RunAsync(
            ledger,
            sessionHost,
            _ => Task.FromResult<string?>(null),
            ct,
            commandHost).ConfigureAwait(false);

        while (true)
        {
            var current = launcher.Generations.Current;
            var server = new DaemonServer(
                sessionHost,
                (request, token) => ResolveSubmit(current.Modules, request, token),
                operations,
                commandHost);
            try
            {
                await server.RunAsync(paths.DaemonSocket, ct, paths.DaemonPid).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A stop request or signal tore down the accept loop; that is the graceful shutdown.
            }
            catch (DaemonAlreadyRunningException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            if (!server.ReloadRequested)
                break;

            // Load and swap the next generation under the manager's switch gate. A load or
            // publication failure leaves the old generation and catalog identity current and must
            // not crash the daemon after the wire server already acknowledged the reload.
            try
            {
                await launcher.Generations.ReloadAsync(ct).ConfigureAwait(false);
                Console.Error.WriteLine(
                    $"daemon: reloaded module generation "
                    + $"({launcher.Generations.Current.Modules.Modules.Count} module(s))");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Console.Error.WriteLine(
                    $"daemon: reload failed; keeping the previous generation: {exception.Message}");
            }
        }
        return 0;
    }

    private static async Task<SubmitResolution> ResolveSubmit(
        LauncherModuleSet modules, DaemonRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Kind))
            return SubmitResolution.Refuse("a submit needs an operation kind");
        if (request.Kind == "probe")
        {
            var seconds = int.TryParse(request.Target, out var value)
                ? Math.Clamp(value, 1, 60)
                : 3;
            return SubmitResolution.Accept(new SubmitSpec(
                "daemon:probe",
                "Daemon attach probe",
                async (progress, token) =>
                {
                    for (var second = 1; second <= seconds; second++)
                    {
                        progress.Report(new OperationProgress(
                            "daemon:probe",
                            OperationStatus.Running,
                            $"probe {second}/{seconds}",
                            $"probe {second}/{seconds}",
                            second / (double)seconds,
                            0,
                            0,
                            0,
                            0));
                        await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                    }
                    return new OperationTerminal(OperationStatus.Succeeded);
                }));
        }
        return modules.DaemonHandlers.TryGetValue(request.Kind, out var handler)
            ? await handler(request, token).ConfigureAwait(false)
            : SubmitResolution.Refuse($"no module provides operation kind '{request.Kind}'");
    }
}
