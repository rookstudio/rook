using Re.Platform.Local.Sandbox;

namespace Re.Sandbox.Worker;

/// <summary>Entry point for the release-owned managed worker bootstrap. Only the bounded framed
/// channel on stdin/stdout is touched; stdout carries protocol frames exclusively.</summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return await SandboxWorkerSession.RunAsync(input, output, CancellationToken.None)
            .ConfigureAwait(false);
    }
}
