namespace Re.Application.Operations;

/// <summary>One cross-process startup lease beside the daemon endpoint. Recovery mutates the
/// shared ledger, so it must run only after a start has been elected; a second process that loses
/// the lease must not consume the in-flight rows before its bind fails.</summary>
internal sealed class DaemonStartupLock : IDisposable
{
    private readonly FileStream _stream;

    private DaemonStartupLock(FileStream stream)
    {
        _stream = stream;
    }

    /// <summary>Acquires the lease without waiting. A null result carries the refusal reason; a
    /// live daemon or a start in progress holds the same file with no sharing.</summary>
    public static DaemonStartupLock? TryAcquire(string socketPath, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(socketPath);
        var path = socketPath + ".startup";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var stream = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                1,
                FileOptions.None);
            error = null;
            return new DaemonStartupLock(stream);
        }
        catch (IOException exception)
        {
            error =
                $"Another launcher is starting or running on '{socketPath}': {exception.Message}";
            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            error = $"The daemon startup lease '{path}' is not writable: {exception.Message}";
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
