namespace Re.Kernel;

/// <summary>Raised when a workspace's apply lease is already held, so a second apply refuses
/// instead of queueing behind the first. The message is stable so a surface can show it verbatim;
/// the workspace is carried separately so a diagnostic can name where the conflict was.</summary>
public sealed class ApplyLeaseBusyException : IOException
{
    /// <summary>The refusal text, identical for every surface and every workspace.</summary>
    public const string Refusal = "another apply is already running in this workspace";

    /// <summary>Creates the refusal for a workspace whose lease could not be taken.</summary>
    /// <param name="workspaceRoot">The workspace root that already has an apply in flight.</param>
    /// <param name="inner">The sharing violation the operating system reported.</param>
    public ApplyLeaseBusyException(string workspaceRoot, Exception? inner = null)
        : base(Refusal, inner) => WorkspaceRoot = workspaceRoot;

    /// <summary>The workspace root whose apply lease is held elsewhere.</summary>
    public string WorkspaceRoot { get; }
}

/// <summary>An exclusive claim on a kernel workspace's apply path, held for the whole reconciliation
/// span (recovery, then plan, then apply) so a one-shot CLI, the daemon and an operation retry can
/// never write the same journal, stage and world at once.
///
/// The claim is the open handle, not the file: <see cref="FileShare.None"/> is enforced by the
/// operating system, and the operating system closes every descriptor a process owns when that
/// process terminates - normally, by an unhandled exception, or by signal. A crash therefore leaves
/// an <c>apply.lock</c> file behind but never a held lock. That is why the file is opened
/// <see cref="FileMode.OpenOrCreate"/> and never deleted on release: unlinking it would let a
/// newcomer lock a fresh inode while a race with the previous holder is still possible, and an
/// empty stale file is harmless because the lock lives in the handle.
///
/// Acquisition never waits. A second apply is a person-visible conflict, not a queue, and a caller
/// that wants to retry can do so after the refusal.</summary>
public sealed class ApplyLease : IDisposable
{
    private FileStream? _handle;

    private ApplyLease(FileStream handle, string path)
    {
        _handle = handle;
        Path = path;
    }

    /// <summary>Where the lease is recorded in the workspace.</summary>
    public string Path { get; }

    /// <summary>Takes the workspace's apply lease, or throws <see cref="ApplyLeaseBusyException"/>
    /// immediately when another holder has it. Disposing the result releases it; disposing twice is
    /// safe.</summary>
    /// <param name="workspace">The workspace whose apply path is to be claimed.</param>
    public static ApplyLease Acquire(KernelWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var path = workspace.ApplyLock;
        Directory.CreateDirectory(workspace.Root);
        try
        {
            var handle = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
            return new ApplyLease(handle, path);
        }
        catch (IOException exception)
        {
            // A sharing violation is the expected refusal; any other open failure also means this
            // process cannot hold the lease, so it refuses the apply the same way and keeps the
            // underlying error as the inner exception.
            throw new ApplyLeaseBusyException(workspace.Root, exception);
        }
    }

    /// <inheritdoc />
    public void Dispose() => Interlocked.Exchange(ref _handle, null)?.Dispose();
}
