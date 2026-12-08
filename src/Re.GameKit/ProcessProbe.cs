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
            // Wine exposes Windows process names with their .exe suffix on Linux, while a
            // native Linux name usually has none. Query the exact name first, then the stripped
            // alias, so both shapes match without guessing the host OS.
            if (processes.Find(raw).Running)
                return true;
            if (stripExe && raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                && processes.Find(raw[..^4]).Running)
                return true;
        }
        return false;
    }
}
