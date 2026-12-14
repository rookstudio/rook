using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>Answers process queries through one cached snapshot of the host process table.
/// <see cref="Process.GetProcessesByName(string)"/> enumerates the whole table on Linux for every
/// name, so a status surface that asks about several game names paid for the same walk repeatedly.
/// The snapshot is short-lived: a game that starts during one command still becomes visible, and
/// the daemon never serves a stale answer for longer than the window.</summary>
public sealed class SystemProcessQuery : IProcessQuery
{
    private const int MaxCommandLineBytes = 64 * 1024;
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private static readonly StringComparer NameComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private Dictionary<string, int[]> _names = new(NameComparer);
    private ProcessEntry[] _entries = [];
    private readonly Dictionary<int, string[]?> _commandLines = new();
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

    /// <inheritdoc />
    public ProcessQueryResult Find(ProcessQuerySpec query)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (_gate)
        {
            RefreshIfExpired();
            var ids = new SortedSet<int>();
            if (query.Names is not null)
            {
                foreach (var name in query.Names)
                {
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    if (!_names.TryGetValue(name, out var named))
                        continue;
                    foreach (var id in named)
                        ids.Add(id);
                }
            }
            if (query.CommandLines is { Count: > 0 } clauses)
            {
                foreach (var clause in clauses)
                {
                    if (clause is null || clause.ProcessNames is null
                        || clause.ProcessNames.Count == 0)
                    {
                        continue;
                    }
                    foreach (var entry in _entries)
                    {
                        if (ids.Contains(entry.Pid)
                            || !MatchesAnyName(entry.Name, clause.ProcessNames))
                        {
                            continue;
                        }
                        var arguments = CommandLine(entry);
                        if (arguments is not null
                            && ArgumentsMatch(arguments, clause.Arguments))
                        {
                            ids.Add(entry.Pid);
                        }
                    }
                }
            }
            return ids.Count == 0
                ? new ProcessQueryResult(false, [])
                : new ProcessQueryResult(true, [.. ids]);
        }
    }

    private string[]? CommandLine(ProcessEntry entry)
    {
        if (_commandLines.TryGetValue(entry.Pid, out var cached))
            return cached;
        // Linux exposes another process's argv through /proc/<pid>/cmdline with a bounded read.
        // Windows and macOS have no bounded managed reader for another process's argv here, so
        // command-line clauses are a documented no-match on those hosts; exact-name queries keep
        // working everywhere. No shell or external process is spawned to fill the gap.
        string[]? arguments = null;
        if (OperatingSystem.IsLinux() && entry.Directory is not null)
            arguments = ReadLinuxCommandLine(Path.Combine(entry.Directory, "cmdline"));
        _commandLines[entry.Pid] = arguments;
        return arguments;
    }

    private static bool MatchesAnyName(string actual, IReadOnlyList<string> expected)
    {
        foreach (var name in expected)
        {
            if (!string.IsNullOrWhiteSpace(name) && NameComparer.Equals(actual, name))
                return true;
        }
        return false;
    }

    private static bool ArgumentsMatch(string[] actual, IReadOnlyList<string>? expected)
    {
        if (expected is null || expected.Count == 0)
            return true;
        if (actual.Length == 0)
            return false;
        foreach (var want in expected)
        {
            if (string.IsNullOrWhiteSpace(want))
                continue;
            var found = false;
            foreach (var argument in actual)
            {
                if (ArgumentMatches(argument, want))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
                return false;
        }
        return true;
    }

    private static bool ArgumentMatches(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.Ordinal))
            return true;
        if (actual.Length <= expected.Length
            || !actual.EndsWith(expected, StringComparison.Ordinal))
        {
            return false;
        }
        var separator = actual[actual.Length - expected.Length - 1];
        return separator is '/' or '\\';
    }

    private static string[]? ReadLinuxCommandLine(string path)
    {
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bufferSize: 4096, FileOptions.SequentialScan);
            var buffer = new byte[MaxCommandLineBytes];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0)
                    break;
                total += read;
            }
            if (total == 0)
                return null;
            var arguments = new List<string>();
            var start = 0;
            for (var index = 0; index <= total; index++)
            {
                if (index < total && buffer[index] != 0)
                    continue;
                if (index > start)
                    arguments.Add(Encoding.UTF8.GetString(buffer, start, index - start));
                start = index + 1;
            }
            return arguments.Count == 0 ? null : arguments.ToArray();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private void RefreshIfExpired()
    {
        var now = Stopwatch.GetTimestamp();
        if (now < _expiresAt)
            return;

        var byName = new Dictionary<string, List<int>>(NameComparer);
        var entries = new List<ProcessEntry>();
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
                    entries.Add(new ProcessEntry(pid, name, directory));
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
                        entries.Add(new ProcessEntry(process.Id, name, Directory: null));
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
        _entries = [.. entries];
        _commandLines.Clear();
        _expiresAt = now + (long)(Stopwatch.Frequency * SnapshotLifetime.TotalSeconds);
    }

    private readonly record struct ProcessEntry(int Pid, string Name, string? Directory);
}
