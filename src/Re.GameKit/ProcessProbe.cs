using Re.Platform;

namespace Re.GameKit;

/// <summary>Answers "is this game running?" through the host's process seam, with one name policy
/// for every game. It never uses <c>Process.GetProcesses</c> directly.</summary>
public static class ProcessProbe
{
    /// <summary>True when one of <paramref name="names"/> is visible. A trailing <c>.exe</c> is
    /// ignored so Linux and Windows process names can share one list.</summary>
    public static bool IsRunning(
        IProcessQuery processes,
        IEnumerable<string> names,
        bool stripExe = true)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(names);
        foreach (var raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var name = stripExe && raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? raw[..^4]
                : raw;
            if (processes.Find(name).Running)
                return true;
        }
        return false;
    }
}
