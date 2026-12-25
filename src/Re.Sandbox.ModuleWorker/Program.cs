using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.ModuleWorker;

/// <summary>Entry point for the release-owned managed module worker bootstrap. Only the bounded
/// framed channel on stdin/stdout is touched; stdout carries protocol frames exclusively.</summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return await SandboxWorkerSession.RunGuestAsync(
                input,
                output,
                ModuleWorkerHandler.HandleAsync,
                CancellationToken.None,
                // The supervisor times worker execution separately from host calls.
                // A local 30 s timer would close the pipe mid-download or mid-game.
                operationTimeout: Timeout.InfiniteTimeSpan)
            .ConfigureAwait(false);
    }
}
