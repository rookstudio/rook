namespace Re.Sandbox.GamesWorker;

/// <summary>Entry point for the test-only combined-game worker. It only speaks the bounded
/// strict framed channel on stdin/stdout; stdout carries protocol frames exclusively.</summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return await GamesSession.RunAsync(input, output, CancellationToken.None)
            .ConfigureAwait(false);
    }
}
