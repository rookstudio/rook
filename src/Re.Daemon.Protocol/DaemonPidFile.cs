using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Re.Daemon.Protocol;

/// <summary>Records the daemon process identity beside the endpoint and gates every signal on that
/// identity still matching the live process. Requests stop politely (SIGTERM) before escalating
/// defensively (SIGKILL); Windows uses verified <see cref="Process.Kill()"/> instead.</summary>
public static class DaemonPidFile
{
    private const int SigTerm = 15;
    private const int SigKill = 9;
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromMilliseconds(250);

    /// <summary>Writes the current process identity to the pid file and returns the record.</summary>
    public static DaemonPidRecord WriteCurrent(string path)
    {
        var pid = Environment.ProcessId;
        var record = new DaemonPidRecord(pid, TryStartTime(pid), TryUid(pid));
        Write(path, record);
        return record;
    }

    /// <summary>Atomically writes one pid identity record.</summary>
    public static void Write(string path, DaemonPidRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(record);
        if (record.Pid <= 0)
            throw new ArgumentException("The daemon pid must be positive.", nameof(record));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            record, DaemonProtocolJsonContext.Default.DaemonPidRecord);
        DaemonProtocolFiles.WriteAtomic(path, bytes);
    }

    /// <summary>Reads the recorded identity, or null when the file is absent, unreadable, malformed
    /// or carries a non-positive pid.</summary>
    public static DaemonPidRecord? Read(string path)
    {
        var bytes = DaemonProtocolFiles.ReadSmall(path);
        if (bytes is null)
            return null;
        try
        {
            var record = JsonSerializer.Deserialize(
                bytes, DaemonProtocolJsonContext.Default.DaemonPidRecord);
            return record is { Pid: > 0 } ? record : null;
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Whether the recorded process is alive and still matches its recorded identity.</summary>
    public static bool IsLive(DaemonPidRecord record) => Matches(record);

    /// <summary>Whether the recorded pid still names the process the launcher started. Comparing the
    /// kernel's process start time makes a reused pid fail: a different process cannot share the
    /// recorded start instant.</summary>
    public static bool Matches(DaemonPidRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Pid <= 0
            || record.StartedAtUnixMs is not { } recorded
            || !IsAlive(record.Pid))
        {
            return false;
        }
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
        var record = Read(path);
        if (record is not null && record.Pid == pid)
            DaemonProtocolFiles.DeleteIfExists(path);
    }

    /// <summary>Sends SIGTERM to a verified record. False when the record no longer names the
    /// launcher's process; the caller reports a stale pid file and signals nothing.</summary>
    public static bool RequestStop(DaemonPidRecord record) => SendSignal(record, SigTerm);

    /// <summary>Sends SIGKILL to a verified record, the defensive step after a bounded graceful
    /// wait. False when identity changed since the check, so a reused pid is never killed.</summary>
    public static bool KillVerified(DaemonPidRecord record) => SendSignal(record, SigKill);

    private static bool SendSignal(DaemonPidRecord record, int signal)
    {
        ArgumentNullException.ThrowIfNull(record);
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
        catch (Exception exception) when (IsProcessLookupFailure(exception))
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
        catch (Exception exception) when (IsProcessLookupFailure(exception))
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
        catch (Exception exception) when (IsProcessLookupFailure(exception))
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
            foreach (var line in File.ReadLines(
                "/proc/" + pid.ToString(CultureInfo.InvariantCulture) + "/status"))
            {
                if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                    continue;
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length > 1
                    && int.TryParse(
                        fields[1],
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var uid))
                {
                    return uid;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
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
