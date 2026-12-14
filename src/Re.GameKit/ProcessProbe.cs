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
        return IsRunning(processes, new ProcessQuerySpec([.. names]), stripExe);
    }

    /// <summary>True when any exact name or runtime-hosted command-line identity in
    /// <paramref name="query"/> is visible. A trailing <c>.exe</c> is ignored in both name clauses
    /// and command-line process names so Linux and Windows process names can share one list.
    /// Command-line clauses are evaluated by the query implementation; a legacy query that only
    /// implements name lookup matches name clauses and ignores command-line clauses.</summary>
    public static bool IsRunning(
        IProcessQuery processes,
        ProcessQuerySpec query,
        bool stripExe = true)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(query);
        var names = Expand(query.Names, stripExe);
        var commandLines = new List<ProcessCommandLineMatch>();
        if (query.CommandLines is { Count: > 0 } requested)
        {
            foreach (var match in requested)
            {
                if (match is null)
                    continue;
                var matchNames = Expand(match.ProcessNames, stripExe);
                if (matchNames.Length == 0)
                    continue;
                commandLines.Add(new ProcessCommandLineMatch(matchNames, match.Arguments));
            }
        }
        if (names.Length == 0 && commandLines.Count == 0)
            return false;
        return processes
            .Find(new ProcessQuerySpec(names, commandLines.Count == 0 ? null : commandLines))
            .Running;
    }

    private static string[] Expand(IReadOnlyList<string>? names, bool stripExe)
    {
        if (names is null || names.Count == 0)
            return [];
        var expanded = new List<string>(names.Count * 2);
        foreach (var raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            AddUnique(expanded, raw);
            if (stripExe && raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                AddUnique(expanded, raw[..^4]);
        }
        return [.. expanded];
    }

    private static void AddUnique(List<string> names, string value)
    {
        foreach (var existing in names)
        {
            if (string.Equals(existing, value, StringComparison.Ordinal))
                return;
        }
        names.Add(value);
    }
}
