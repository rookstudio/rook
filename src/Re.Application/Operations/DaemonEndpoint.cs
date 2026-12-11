using System.Security.Cryptography;
using System.Text.Json;

namespace Re.Application.Operations;

/// <summary>The Windows daemon endpoint. Windows has no Unix-domain socket with the same
/// process-local lifetime and permission shape as the Unix transport, so the daemon binds a
/// loopback TCP port and publishes the port plus a per-run bearer token in this file. The token is
/// required by every connection; the file lives under the user's runtime root. The Unix transport
/// keeps its socket and never writes this record.</summary>
internal sealed record DaemonEndpointRecord(int Port, string Token);

internal static class DaemonEndpoint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>A fresh 256-bit token rendered as lower-case hexadecimal.</summary>
    public static string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Reads a published endpoint, or null when it is absent, malformed or out of range.</summary>
    public static DaemonEndpointRecord? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var record = JsonSerializer.Deserialize<DaemonEndpointRecord>(
                File.ReadAllText(path), Json);
            if (record is null
                || record.Port is < 1 or > 65535
                || !IsToken(record.Token))
            {
                return null;
            }
            return record;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Publishes an endpoint atomically. A stale endpoint is replaced only after the
    /// server owns its listener, so a reader never sees a port before it is accepting.</summary>
    public static void Write(string path, DaemonEndpointRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(record);
        if (record.Port is < 1 or > 65535 || !IsToken(record.Token))
            throw new ArgumentException("The daemon endpoint is invalid.", nameof(record));

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(record, Json));
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Publish(temporary, path);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
                // The temporary file is inside the private runtime directory.
            }
        }
    }

    /// <summary>Publishes the finished record. A client may read the previous endpoint at the same
    /// moment; Windows' MoveFileEx refuses to replace a file with an open reader, while
    /// File.Replace is the atomic-replace primitive that tolerates one.</summary>
    private static void Publish(string temporary, string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (OperatingSystem.IsWindows() && File.Exists(path))
                    File.Replace(temporary, path, destinationBackupFileName: null);
                else
                    File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (attempt < 20
                && exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(5);
            }
        }
    }

    /// <summary>Removes the file only when it still names this run, so a late shutdown cannot erase
    /// a newer daemon's endpoint.</summary>
    public static void DeleteIfOwned(string path, DaemonEndpointRecord record)
    {
        try
        {
            if (Read(path) is { } current
                && current.Port == record.Port
                && string.Equals(current.Token, record.Token, StringComparison.Ordinal))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A stale endpoint is replaced by the next start.
        }
    }

    /// <summary>Deletes an endpoint that is known not to answer a live daemon.</summary>
    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next start reports the bind/read failure rather than hiding it.
        }
    }

    private static bool IsToken(string? token) =>
        token is { Length: 64 } && token.All(char.IsAsciiHexDigit);
}
