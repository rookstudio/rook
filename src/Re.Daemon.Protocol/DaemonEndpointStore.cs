using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Daemon.Protocol;

/// <summary>Private runtime file helpers shared by the endpoint, token, pid and lock records.
/// Missing runtime directories are created mode 0700 on Unix and every file is created mode 0600
/// before its content is written, so a credential is never briefly world-readable. A pre-existing
/// directory is never chmodded: it must already belong to the current user and carry no group or
/// other permissions, otherwise the helper refuses it without mutating anything.</summary>
internal static class DaemonProtocolFiles
{
    private const int MaxSmallRecordBytes = 64 * 1024;
    private const int AccessWriteExecute = 2 | 1;
    private const UnixFileMode PrivateDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode SharedDirectoryBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static void EnsurePrivateDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        var target = Path.GetFullPath(directory);
        if (File.Exists(target))
        {
            throw new IOException(
                $"The daemon runtime path '{target}' exists but is not a directory.");
        }
        if (Directory.Exists(target))
        {
            ValidatePrivateDirectory(target);
            return;
        }

        var missing = new Stack<string>();
        var current = target;
        while (!Directory.Exists(current))
        {
            if (File.Exists(current))
            {
                throw new IOException(
                    $"The daemon runtime path '{current}' exists but is not a directory.");
            }
            missing.Push(current);
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                break;
            current = parent;
        }
        if (!Directory.Exists(current))
        {
            throw new IOException(
                $"The daemon runtime path '{current}' is not an existing directory.");
        }
        // The pre-existing anchor (for example $HOME/.local/share or /tmp) may legitimately be
        // shared; it is never validated or chmodded here. Directory creation below enforces
        // writability, and every segment created from it is private and validated.

        while (missing.Count > 0)
        {
            var segment = missing.Pop();
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(segment);
                continue;
            }
            Directory.CreateDirectory(segment, PrivateDirectoryMode);
            // Only directories created here are tightened; pre-existing directories are validated
            // only when the target itself already exists and are never modified. The umask can
            // only remove bits, so restore the exact mode.
            File.SetUnixFileMode(segment, PrivateDirectoryMode);
            ValidatePrivateDirectory(segment);
        }
    }

    private static void ValidatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not accessible: {exception.Message}",
                exception);
        }
        if ((mode & SharedDirectoryBits) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' has group or other permissions (mode "
                + Convert.ToString((int)mode, 8)
                + "); refusing to use a shared parent directory.");
        }
        if ((mode & (UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            != (UnixFileMode.UserWrite | UnixFileMode.UserExecute))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not writable by its owner (mode "
                + Convert.ToString((int)mode, 8)
                + ").");
        }
        if (Access(path, AccessWriteExecute) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not owned by the current user or is not "
                + "accessible only to that user.");
        }
    }

    [DllImport("libc", EntryPoint = "access", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int Access(string path, int mode);

    public static void WriteAtomic(string path, ReadOnlySpan<byte> content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        EnsurePrivateDirectory(Path.GetDirectoryName(path));
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(content);
            }
            Publish(temporary, path);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // The temporary file is inside the private runtime directory.
            }
        }
    }

    public static byte[]? ReadSmall(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxSmallRecordBytes)
                return null;
            return File.ReadAllBytes(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void DeleteIfExists(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // A stale record is replaced by the next start.
        }
    }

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
}

/// <summary>Owns the per-run daemon token and loopback endpoint record files. Both are written
/// atomically inside the private runtime directory and deleted only while they still name this
/// run. Token values never appear in exception messages.</summary>
public static class DaemonEndpointStore
{
    /// <summary>Length of the lower-case hexadecimal per-run token.</summary>
    public const int TokenHexLength = 64;

    /// <summary>Generates a fresh 256-bit token rendered as lower-case hexadecimal.</summary>
    public static string NewToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Whether a value is a 64-character hexadecimal token.</summary>
    public static bool IsValidToken(string? token) =>
        token is { Length: TokenHexLength } && token.All(char.IsAsciiHexDigit);

    /// <summary>Atomically writes the Unix token file with private directory and file modes.</summary>
    public static void WriteToken(string path, string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!IsValidToken(token))
            throw new ArgumentException("The daemon token must be 64 hexadecimal characters.", nameof(token));
        DaemonProtocolFiles.WriteAtomic(path, Encoding.UTF8.GetBytes(token));
    }

    /// <summary>Reads the token file, or null when it is absent, unreadable or malformed.</summary>
    public static string? ReadToken(string path)
    {
        var bytes = DaemonProtocolFiles.ReadSmall(path);
        if (bytes is null)
            return null;
        var token = Encoding.UTF8.GetString(bytes).Trim();
        return IsValidToken(token) ? token : null;
    }

    /// <summary>Deletes the token file only while it still matches this run's token.</summary>
    public static void DeleteTokenIfOwned(string path, string token)
    {
        var current = ReadToken(path);
        if (current is not null && TokensEqual(current, token))
            DaemonProtocolFiles.DeleteIfExists(path);
    }

    /// <summary>Deletes a token file known not to belong to a live daemon.</summary>
    public static void DeleteToken(string path) => DaemonProtocolFiles.DeleteIfExists(path);

    /// <summary>Atomically writes the Windows loopback endpoint record.</summary>
    public static void WriteEndpoint(string path, DaemonEndpointRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(record);
        if (!IsValidEndpoint(record) || record.WireVersion != DaemonWire.WireVersion)
            throw new ArgumentException("The daemon endpoint record is invalid.", nameof(record));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(
            record, DaemonProtocolJsonContext.Default.DaemonEndpointRecord);
        DaemonProtocolFiles.WriteAtomic(path, bytes);
    }

    /// <summary>Reads a published endpoint record, or null when absent or malformed. A legacy
    /// record without <c>wireVersion</c> reads with version 0 and a future version reads as-is so
    /// the server and client can probe for a pre-typed/upgraded daemon and report skew instead of
    /// mistaking a live daemon for an absent one.</summary>
    public static DaemonEndpointRecord? ReadEndpoint(string path)
    {
        var bytes = DaemonProtocolFiles.ReadSmall(path);
        if (bytes is null)
            return null;
        try
        {
            var record = JsonSerializer.Deserialize(
                bytes, DaemonProtocolJsonContext.Default.DaemonEndpointRecord);
            return record is not null
                && record.Port is >= 1 and <= 65535
                && record.WireVersion >= 0
                && IsValidToken(record.Token)
                ? record
                : null;
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Deletes the endpoint record only while it still names this run.</summary>
    public static void DeleteEndpointIfOwned(string path, DaemonEndpointRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var current = ReadEndpoint(path);
        if (current is not null
            && current.Port == record.Port
            && current.WireVersion == record.WireVersion
            && TokensEqual(current.Token, record.Token))
        {
            DaemonProtocolFiles.DeleteIfExists(path);
        }
    }

    /// <summary>Deletes an endpoint record known not to answer a live daemon.</summary>
    public static void DeleteEndpoint(string path) => DaemonProtocolFiles.DeleteIfExists(path);

    private static bool IsValidEndpoint(DaemonEndpointRecord record) =>
        record.Port is >= 1 and <= 65535
        && IsValidToken(record.Token);

    private static bool TokensEqual(string? left, string? right)
    {
        if (left is null || right is null)
            return false;
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }
}
