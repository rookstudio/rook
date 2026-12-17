namespace Re.Sandbox.HostileWorker;

/// <summary>Entry point for the hostile managed worker fixture. Like the release-owned worker it
/// only touches the bounded framed channel on stdin/stdout; stdout carries protocol frames (or,
/// for explicit corruption scenarios, deliberately malformed traffic) exclusively.</summary>
internal static class Program
{
    private static async Task<int> Main()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return await HostileSession.RunAsync(input, output, CancellationToken.None)
            .ConfigureAwait(false);
    }
}
