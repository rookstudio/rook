using System.ComponentModel;
using System.Diagnostics;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>Answers process-name queries through one cached snapshot of the host process table.
/// <see cref="Process.GetProcessesByName(string)"/> enumerates the whole table on Linux for every
/// name, so a status surface that asks about several game names paid for the same walk repeatedly.
/// The snapshot is short-lived: a game that starts during one command still becomes visible, and
/// the daemon never serves a stale answer for longer than the window.</summary>
public sealed class SystemProcessQuery : IProcessQuery
{
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private static readonly StringComparer NameComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private Dictionary<string, int[]> _names = new(NameComparer);
    private long _expiresAt;

    /// <inheritdoc />
    public ProcessQueryResult Find(string processName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        lock (_gate)
        {
            RefreshIfExpired();
            return _names.TryGetValue(processName, out var ids)
                ? new ProcessQueryResult(true, ids)
                : new ProcessQueryResult(false, []);
        }
    }

    private void RefreshIfExpired()
    {
        var now = Stopwatch.GetTimestamp();
        if (now < _expiresAt)
            return;

        var byName = new Dictionary<string, List<int>>(NameComparer);
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // Process.GetProcesses creates a managed object and reads /proc/<pid>/stat per
                // process. A game status only needs the name, which lives in a one-line file:
                // reading comm directly is the same table walk without the object churn.
                foreach (var directory in Directory.EnumerateDirectories("/proc"))
                {
                    var pidText = Path.GetFileName(directory);
                    if (!int.TryParse(pidText, out var pid))
                        continue;
                    string name;
                    try
                    {
                        name = File.ReadAllText(Path.Combine(directory, "comm")).TrimEnd('\n');
                    }
                    catch (Exception exception) when (exception is IOException
                        or UnauthorizedAccessException)
                    {
                        continue;
                    }
                    if (name.Length == 0)
                        continue;
                    if (!byName.TryGetValue(name, out var ids))
                        byName[name] = ids = [];
                    ids.Add(pid);
                }
            }
            else
            {
                foreach (var process in Process.GetProcesses())
                {
                    using (process)
                    {
                        string name;
                        try
                        {
                            name = process.ProcessName;
                        }
                        catch (Exception exception) when (exception is InvalidOperationException
                            or Win32Exception or NotSupportedException)
                        {
                            continue;
                        }
                        if (!byName.TryGetValue(name, out var ids))
                            byName[name] = ids = [];
                        ids.Add(process.Id);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is NotSupportedException
            or InvalidOperationException or Win32Exception or UnauthorizedAccessException
            or IOException)
        {
            // Enumeration refused: keep the previous snapshot until it expires, then answer "not
            // running" rather than surfacing an OS-specific failure to a game.
            _expiresAt = now + Stopwatch.Frequency / 10;
            return;
        }

        _names = byName.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.Distinct().Order().ToArray(),
            NameComparer);
        _expiresAt = now + (long)(Stopwatch.Frequency * SnapshotLifetime.TotalSeconds);
    }
}
