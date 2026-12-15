using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Re.GameKit;

/// <summary>Small, durable file writes: a sibling temporary file, an optional Unix mode, a flush
/// and one rename. A reader never observes a half-written document at the destination.</summary>
public static class AtomicFile
{
    /// <summary>The JSON options the kit writes by default. Callers that own a wire format pass
    /// their own options instead.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>Writes bytes through a sibling temporary file and replaces the destination.
    /// The final file is published by <see cref="ConfinedFileSet"/>; Linux and macOS use a no-follow
    /// parent descriptor and Windows uses a parent handle opened relative to the root, so a parent
    /// swapped for a link cannot redirect the write. The parent directory is the caller-selected
    /// root. The destination is replaced even when it is a symbolic link, and no write follows the
    /// link.</summary>
    public static void Write(
        string path,
        ReadOnlySpan<byte> bytes,
        UnixFileMode? mode = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        var effective = mode ?? ExistingMode(full);
        using var set = new ConfinedFileSet(directory);
        set.Write(Path.GetFileName(full), bytes, effective);
        set.Commit();
    }

    /// <summary>Asynchronously writes bytes through a sibling temporary file.</summary>
    public static async Task WriteAsync(
        string path,
        ReadOnlyMemory<byte> bytes,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new ArgumentException("The path has no parent directory.", nameof(path));
        var effective = mode ?? ExistingMode(full);
        using var set = new ConfinedFileSet(directory);
        set.Write(Path.GetFileName(full), bytes.Span, effective);
        await set.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Serializes one value and writes it atomically.</summary>
    public static void WriteJson<T>(
        string path,
        T value,
        JsonSerializerOptions? options = null,
        UnixFileMode? mode = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        Write(path, JsonSerializer.SerializeToUtf8Bytes(value, options ?? JsonOptions), mode);
    }

    /// <summary>Serializes one value and writes it atomically.</summary>
    public static Task WriteJsonAsync<T>(
        string path,
        T value,
        JsonSerializerOptions? options = null,
        UnixFileMode? mode = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        return WriteAsync(
            path,
            JsonSerializer.SerializeToUtf8Bytes(value, options ?? JsonOptions),
            mode,
            ct);
    }

    /// <summary>Reads a JSON document, returning the default when the file is absent. Malformed or
    /// incompatible content throws; silently discarding durable state would be worse.</summary>
    public static T? ReadJson<T>(string path, JsonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<T>(RegularFile.ReadAllText(path), options ?? JsonOptions)
            : default;
    }

    /// <summary>Asynchronously reads a JSON document, returning the default when absent.</summary>
    public static async Task<T?> ReadJsonAsync<T>(
        string path,
        JsonSerializerOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            return default;
        var text = await RegularFile.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(text, options ?? JsonOptions);
    }

    /// <summary>Hashes a file with SHA-256 and returns lower-case hexadecimal.</summary>
    public static async Task<string> Sha256Async(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = RegularFile.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    /// <summary>Hashes a file with SHA-256 and returns lower-case hexadecimal.</summary>
    public static string Sha256File(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = RegularFile.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Hashes bytes with SHA-256 and returns lower-case hexadecimal.</summary>
    public static string Sha256(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static UnixFileMode? ExistingMode(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return null;
        try
        {
            return File.GetUnixFileMode(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Best-effort durability barriers shared by every atomic publish and rename. Linux
/// flushes a directory descriptor opened with <c>O_DIRECTORY</c>; other Unix systems flush a
/// read-only directory descriptor when the kernel supports it; Windows relies on the runtime's
/// rename semantics because it has no portable directory-fsync call. A missing platform symbol or
/// a filesystem that refuses directory fsync never turns a successful rename into a failure.</summary>
internal static class DurableFileSystem
{
    private const int OReadOnly = 0;
    private const int ODirectoryLinux = 0x10000;
    private const int OCloseOnExecLinux = 0x80000;

    internal static bool FlushDirectory(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || OperatingSystem.IsWindows())
            return false;
        var descriptor = -1;
        try
        {
            var flags = OperatingSystem.IsLinux()
                ? OReadOnly | ODirectoryLinux | OCloseOnExecLinux
                : OReadOnly;
            descriptor = Open(directory, flags);
            if (descriptor < 0)
                return false;
            return Fsync(descriptor) == 0;
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or MarshalDirectiveException)
        {
            return false;
        }
        finally
        {
            if (descriptor >= 0)
                _ = Close(descriptor);
        }
    }

    internal static void CloseDescriptor(int descriptor)
    {
        if (descriptor >= 0)
            _ = Close(descriptor);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int descriptor);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
}
