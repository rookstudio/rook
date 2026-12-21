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
    private const int EExist = 17;
    private const int AtFdcwd = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const uint StatxBasicStats = 0x7ff;
    private const uint PrivateDirectoryCreateMode = 0x1c0; // 0700
    private const uint DirectoryFileType = 0x4000;
    private const uint PermissionMask = 0x1ff;
    private const uint SharedWriteBits = 0x012; // group/other write (0022)
    private const uint StickyBit = 0x200; // 01000
    private const UnixFileMode SharedDirectoryBits =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    public static void EnsurePrivateDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        var target = Path.GetFullPath(directory);
        if (IsSymlinkOrReparse(target))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime path '{target}' is a symbolic link or reparse point.");
        }
        if (File.Exists(target))
        {
            throw new IOException(
                $"The daemon runtime path '{target}' exists but is not a directory.");
        }
        if (Directory.Exists(target))
        {
            ValidatePrivateDirectory(target);
            ValidateSafeParent(target);
            return;
        }

        var missing = new Stack<string>();
        var current = target;
        while (!Directory.Exists(current))
        {
            if (IsSymlinkOrReparse(current))
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime path '{current}' is a symbolic link or reparse point.");
            }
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
                $"The daemon runtime path '{current}' is not an existing private anchor directory.");
        }
        if (IsSymlinkOrReparse(current))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime path '{current}' is a symbolic link or reparse point.");
        }
        ValidateAnchorDirectory(current);
        ValidateSafeParent(current);

        while (missing.Count > 0)
        {
            var segment = missing.Pop();
            CreatePrivateDirectory(segment);
        }
        ValidatePrivateDirectory(target);
        ValidateSafeParent(target);
    }

    private static void CreatePrivateDirectory(string segment)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(segment);
            ValidatePrivateDirectory(segment);
            return;
        }

        // mkdir is atomic and refuses to follow a link planted between the existence check and
        // creation. A 0700 request is only narrowed by umask, never widened; Validate below fails
        // closed if the resulting directory is not private.
        if (Mkdir(segment, PrivateDirectoryCreateMode) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != EExist)
            {
                throw new IOException(
                    $"The daemon runtime directory '{segment}' could not be created.",
                    new System.ComponentModel.Win32Exception(error));
            }
        }
        ValidatePrivateDirectory(segment);
    }

    private static void ValidatePrivateDirectory(string path)
    {
        if (IsSymlinkOrReparse(path))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is a symbolic link or reparse point.");
        }
        if (OperatingSystem.IsWindows())
            return;
        if (OperatingSystem.IsLinux())
        {
            var buffer = new byte[256];
            if (Statx(AtFdcwd, path, AtSymlinkNoFollow, StatxBasicStats, buffer) != 0)
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime directory '{path}' could not be inspected.");
            }
            var mode = BitConverter.ToUInt16(buffer, 28);
            if ((mode & 0xf000u) != DirectoryFileType)
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime directory '{path}' is not a directory.");
            }
            var owner = BitConverter.ToUInt32(buffer, 20);
            if (owner != GetEuid())
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime directory '{path}' is owned by another user.");
            }
            var permissions = mode & PermissionMask;
            if ((permissions & 0x03fu) != 0)
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime directory '{path}' has group or other permissions (mode "
                    + Convert.ToString(permissions, 8)
                    + "); refusing to use a shared parent directory.");
            }
            if ((permissions & 0x0c0u) != 0x0c0u) // user write + user execute
            {
                throw new UnauthorizedAccessException(
                    $"The daemon runtime directory '{path}' is not writable by its owner (mode "
                    + Convert.ToString(permissions, 8)
                    + ").");
            }
            return;
        }

        UnixFileMode unixMode;
        try
        {
            unixMode = File.GetUnixFileMode(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not accessible: {exception.Message}",
                exception);
        }
        if ((unixMode & SharedDirectoryBits) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' has group or other permissions (mode "
                + Convert.ToString((int)unixMode, 8)
                + "); refusing to use a shared parent directory.");
        }
        if ((unixMode & (UnixFileMode.UserWrite | UnixFileMode.UserExecute))
            != (UnixFileMode.UserWrite | UnixFileMode.UserExecute))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not writable by its owner (mode "
                + Convert.ToString((int)unixMode, 8)
                + ").");
        }
        if (Access(path, AccessWriteExecute) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' is not owned by the current user or is not "
                + "accessible only to that user.");
        }
    }

    private static void ValidateAnchorDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        if (IsSymlinkOrReparse(path))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime anchor '{path}' is a symbolic link or reparse point.");
        }
        if (!OperatingSystem.IsLinux())
            return;
        var buffer = new byte[256];
        if (Statx(AtFdcwd, path, AtSymlinkNoFollow, StatxBasicStats, buffer) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime anchor '{path}' could not be inspected.");
        }
        var mode = BitConverter.ToUInt16(buffer, 28);
        var permissions = mode & PermissionMask;
        if ((permissions & SharedWriteBits) != 0
            && (mode & StickyBit) == 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime anchor '{path}' is writable by group or others without the "
                + "sticky bit; refusing an endpoint another user could replace.");
        }
    }

    private static void ValidateSafeParent(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            return;
        if (IsSymlinkOrReparse(parent))
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime directory '{path}' has a linked parent '{parent}'.");
        }
        if (!OperatingSystem.IsLinux())
            return;

        var buffer = new byte[256];
        if (Statx(AtFdcwd, parent, AtSymlinkNoFollow, StatxBasicStats, buffer) != 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime parent '{parent}' could not be inspected.");
        }
        var mode = BitConverter.ToUInt16(buffer, 28);
        var permissions = mode & PermissionMask;
        if ((permissions & SharedWriteBits) != 0
            && (mode & StickyBit) == 0)
        {
            throw new UnauthorizedAccessException(
                $"The daemon runtime parent '{parent}' is writable by group or others without the "
                + "sticky bit; refusing an endpoint that another user could replace.");
        }
    }

    private static bool IsSymlinkOrReparse(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null
                || new DirectoryInfo(path).LinkTarget is not null)
            {
                return true;
            }
            if (!File.Exists(path) && !Directory.Exists(path))
                return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return true;
        }
    }

    [DllImport("libc", EntryPoint = "access", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int Access(string path, int mode);

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int Mkdir(string path, uint mode);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(
        int dirfd, string pathname, int flags, uint mask, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEuid();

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
            if (IsSymlinkOrReparse(path))
                return null;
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
