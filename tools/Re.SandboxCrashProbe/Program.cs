namespace Re.SandboxCrashProbe;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Console.Error.WriteLine("sandbox-crash-probe: " + options.Error);
            return 2;
        }

        try
        {
            return await Scenarios.RunAsync(options).ConfigureAwait(false);
        }
        catch (MarkerTimeoutException exception)
        {
            ProbeJson.Write(new
            {
                schema = ProbeConstants.Schema,
                command = options.Command,
                outcome = "timeout",
                error = "MarkerTimeout",
                detail = exception.Message,
            });
            return 4;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ProbeJson.Write(new
            {
                schema = ProbeConstants.Schema,
                command = options.Command,
                outcome = "error",
                error = exception is System.Text.Json.JsonException
                    ? "JsonException"
                    : exception.GetType().Name,
                detail = exception.Message,
            });
            return 1;
        }
    }
}
