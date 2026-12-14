using System.Diagnostics;

namespace Re.Modules;

/// <summary>
/// Opt-in startup phase trace for performance work. It is silent unless <c>RL_TRACE_TIMING=1</c>
/// is set, so normal commands pay one boolean check per mark and no formatting or allocation.
/// </summary>
public static class StartupTrace
{
    private static readonly bool Enabled =
        string.Equals(Environment.GetEnvironmentVariable("RL_TRACE_TIMING"), "1", StringComparison.Ordinal);

    private static readonly long Started = Stopwatch.GetTimestamp();

    public static bool IsEnabled => Enabled;

    /// <summary>Writes one elapsed-since-process-start mark to stderr when tracing is enabled.</summary>
    public static void Mark(string label)
    {
        if (!Enabled)
            return;
        var elapsed = Stopwatch.GetElapsedTime(Started).TotalMilliseconds;
        Console.Error.WriteLine($"timing {elapsed,8:F1} ms  {label}");
    }
}
