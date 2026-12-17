namespace Re.Daemon.Protocol;

/// <summary>One cross-process startup lease beside the daemon endpoint. Recovery mutates shared
/// durable state, so it runs only after a start is elected; a second process that loses the lease
/// must not consume in-flight rows before its bind fails. The lease is an exclusive
/// <see cref="FileShare.None"/> handle kept open for the process lifetime.</summary>
public sealed class DaemonLockFile : IDisposable
{
    private readonly FileStream _stream;

    private DaemonLockFile(FileStream stream)
    {
        _stream = stream;
    }

    /// <summary>Acquires the lease without waiting. A null result carries the refusal reason; a
    /// live daemon or a start in progress holds the same file with no sharing.</summary>
    public static DaemonLockFile? TryAcquire(string lockPath, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        try
        {
            DaemonProtocolFiles.EnsurePrivateDirectory(Path.GetDirectoryName(lockPath));
            var options = new FileStreamOptions
            {
                Mode = FileMode.OpenOrCreate,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 1,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            var stream = new FileStream(lockPath, options);
            error = null;
            return new DaemonLockFile(stream);
        }
        catch (IOException exception)
        {
            error = $"Another launcher is starting or running on '{lockPath}': {exception.Message}";
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = $"The daemon startup lease '{lockPath}' is not writable: {exception.Message}";
            return null;
        }
    }

    /// <summary>Releases the startup lease.</summary>
    public void Dispose() => _stream.Dispose();
}
