using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Re.Application.Operations;

/// <summary>The identity recorded next to a daemon pid: the pid itself plus the process start time
/// (and, when the platform exposes it, the real uid). A pid alone is not an identity — the kernel
/// reuses pids — so anything that signals a recorded pid must first prove it still names the process
/// the launcher started. A record without a start time is the plain-integer shape older launchers
/// wrote: it may be reported, but it can never be verified and so is never signalled.</summary>
internal sealed record DaemonPidRecord(int Pid, long? StartedAtUnixMs, int? Uid);

/// <summary>The daemon's pid file: writes the current process's identity, reads it back, and gates
/// every signal on that identity still matching the live process. Two signals are offered so a
/// verified stop asks politely (SIGTERM) before escalating defensively (SIGKILL).</summary>
internal static class DaemonPidFile
{
    private const int SigTerm = 15;
    private const int SigKill = 9;
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromMilliseconds(250);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Records the current process's identity at <paramref name="path"/>.</summary>
    public static void WriteCurrent(string path)
    {
        var pid = Environment.ProcessId;
        var record = new DaemonPidRecord(pid, TryStartTime(pid), TryUid(pid));
        File.WriteAllText(path, JsonSerializer.Serialize(record, Json));
    }

    /// <summary>Reads the recorded identity, or null when the file is absent or unreadable.</summary>
    public static DaemonPidRecord? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path).Trim();
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var legacyPid))
                return new DaemonPidRecord(legacyPid, null, null);
            return JsonSerializer.Deserialize<DaemonPidRecord>(text, Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Whether the recorded process is alive. A verified record must still match; a legacy
    /// record with no start time falls back to bare liveness for reporting only.</summary>
    public static bool IsLive(DaemonPidRecord record) =>
        record.StartedAtUnixMs is null ? IsAlive(record.Pid) : Matches(record);

    /// <summary>Whether the recorded pid still names the process the launcher started. Comparing the
    /// kernel's process start time is what makes a reused pid fail: a different process cannot share
    /// the recorded start instant. A legacy record never matches.</summary>
    public static bool Matches(DaemonPidRecord record)
    {
        if (record.StartedAtUnixMs is not { } recorded || !IsAlive(record.Pid))
            return false;
        var started = TryStartTime(record.Pid);
        if (started is null
            || Math.Abs(started.Value - recorded) > (long)StartTimeTolerance.TotalMilliseconds)
        {
            return false;
        }
        return record.Uid is not { } recordedUid
            || TryUid(record.Pid) is not { } actualUid
            || actualUid == recordedUid;
    }

    /// <summary>Deletes the pid file only while it still names <paramref name="pid"/>, so a daemon
    /// shutting down late cannot erase a newer daemon's record.</summary>
    public static void DeleteIfOwned(string path, int pid)
    {
        try
        {
            if (Read(path) is { } record && record.Pid == pid)
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The record is advisory; a file that cannot be removed is replaced on the next start.
        }
    }

    /// <summary>Sends SIGTERM to a verified record. False when the record no longer names the
    /// launcher's process — the caller must report a stale pid file, not signal anything.</summary>
    public static bool RequestStop(DaemonPidRecord record) => SendSignal(record, SigTerm);

    /// <summary>Sends SIGKILL to a verified record, the defensive step after a bounded graceful
    /// wait. False when identity changed since the check, so a reused pid is never killed.</summary>
    public static bool KillVerified(DaemonPidRecord record) => SendSignal(record, SigKill);

    private static bool SendSignal(DaemonPidRecord record, int signal)
    {
        if (!Matches(record))
            return false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.GetProcessById(record.Pid);
                process.Kill();
            }
            else if (KillSignal(record.Pid, signal) != 0)
            {
                return false;
            }
            return true;
        }
        catch (Exception ex) when (IsProcessLookupFailure(ex))
        {
            return false;
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (IsProcessLookupFailure(ex))
        {
            return false;
        }
    }

    private static long? TryStartTime(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return ToUnixMilliseconds(process.StartTime);
        }
        catch (Exception ex) when (IsProcessLookupFailure(ex))
        {
            return null;
        }
    }

    private static long ToUnixMilliseconds(DateTime localStartTime) =>
        new DateTimeOffset(localStartTime.ToUniversalTime()).ToUnixTimeMilliseconds();

    // The real uid is exposed through /proc on Linux; elsewhere the start time alone is the identity.
    private static int? TryUid(int pid)
    {
        if (!OperatingSystem.IsLinux())
            return null;
        try
        {
            foreach (var line in File.ReadLines($"/proc/{pid}/status"))
            {
                if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                    continue;
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length > 1
                    && int.TryParse(fields[1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var uid))
                {
                    return uid;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A process that vanished or hides its status has no additional identity to compare.
        }
        return null;
    }

    private static bool IsProcessLookupFailure(Exception exception) =>
        exception is ArgumentException
            or InvalidOperationException
            or Win32Exception
            or NotSupportedException;

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static extern int KillSignal(int pid, int signal);
}
