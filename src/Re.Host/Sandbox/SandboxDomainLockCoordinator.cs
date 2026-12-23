namespace Re.Host.Sandbox;

/// <summary>Canonical multi-domain lock coordinator. Distinct trust domains are always acquired
/// in ascending ordinal id order and released in reverse. Each domain has a host-owned lock file
/// opened with no sharing, plus an in-process gate for non-reentrant serialization. Acquisition is
/// bounded and failures release every partially acquired lock. Callers must never hold a scope
/// across guest execution or other async work.</summary>
internal sealed class SandboxDomainLockCoordinator
{
    private static readonly object ProcessGateSync = new();
    private static readonly Dictionary<string, ProcessGate> ProcessGates =
        new(StringComparer.Ordinal);

    private readonly string _root;
    private readonly TimeSpan _lockTimeout;
    private readonly Action<string>? _onAcquired;
    private readonly Action<string>? _onReleased;

    internal SandboxDomainLockCoordinator(
        string root,
        TimeSpan? lockTimeout = null,
        Action<string>? onAcquired = null,
        Action<string>? onReleased = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(1);
        if (_lockTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(lockTimeout), "The domain lock timeout must be positive.");
        _onAcquired = onAcquired;
        _onReleased = onReleased;
        Directory.CreateDirectory(Path.Combine(_root, SandboxRevocationPaths.DirectoryName));
    }

    internal SandboxRevocationLockResult Acquire(IEnumerable<string> domains)
    {
        ArgumentNullException.ThrowIfNull(domains);
        var distinct = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in domains)
        {
            if (!SandboxRevocationDomain.IsValid(domain))
            {
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.UnknownDomain,
                    "revocation domain id is invalid"));
            }

            if (seen.Add(domain))
                distinct.Add(domain);
        }

        distinct.Sort(StringComparer.Ordinal);
        var held = new List<HeldDomain>(distinct.Count);
        var deadline = Environment.TickCount64 + (long)_lockTimeout.TotalMilliseconds;
        foreach (var domain in distinct)
        {
            var lockPath = SandboxRevocationPaths.LockPath(_root, domain);
            var gate = RentProcessGate(lockPath);
            var remaining = deadline - Environment.TickCount64;
            if (remaining < 0)
                remaining = 0;
            if (!gate.Semaphore.Wait((int)Math.Min(remaining, int.MaxValue)))
            {
                ReturnProcessGate(lockPath, gate);
                Release(held);
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.Busy,
                    "revocation domain lock is busy"));
            }

            FileStream? stream = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
                var delay = 5;
                while (true)
                {
                    try
                    {
                        stream = new FileStream(
                            lockPath,
                            FileMode.OpenOrCreate,
                            FileAccess.ReadWrite,
                            FileShare.None,
                            1,
                            FileOptions.None);
                        break;
                    }
                    catch (IOException) when (Environment.TickCount64 < deadline)
                    {
                        Thread.Sleep(delay);
                        delay = Math.Min(delay * 2, 50);
                    }
                }
            }
            catch (IOException)
            {
                ReleaseProcessGate(lockPath, gate);
                Release(held);
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.Busy,
                    "revocation domain lock is busy"));
            }
            catch (UnauthorizedAccessException)
            {
                ReleaseProcessGate(lockPath, gate);
                Release(held);
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.Unavailable,
                    "revocation domain lock file is unavailable"));
            }
            catch
            {
                ReleaseProcessGate(lockPath, gate);
                Release(held);
                throw;
            }

            held.Add(new HeldDomain(domain, lockPath, gate, stream!));
            _onAcquired?.Invoke(domain);
        }

        return SandboxRevocationLockResult.Success(new SandboxRevocationLockScope(held, _onReleased));
    }

    private void Release(List<HeldDomain> held)
    {
        for (var index = held.Count - 1; index >= 0; index--)
            held[index].Release(_onReleased);
        held.Clear();
    }

    private static ProcessGate RentProcessGate(string lockPath)
    {
        lock (ProcessGateSync)
        {
            if (!ProcessGates.TryGetValue(lockPath, out var gate))
            {
                gate = new ProcessGate();
                ProcessGates.Add(lockPath, gate);
            }
            gate.References++;
            return gate;
        }
    }

    private static void ReleaseProcessGate(string lockPath, ProcessGate gate)
    {
        gate.Semaphore.Release();
        ReturnProcessGate(lockPath, gate);
    }

    private static void ReturnProcessGate(string lockPath, ProcessGate gate)
    {
        var dispose = false;
        lock (ProcessGateSync)
        {
            if (--gate.References == 0)
            {
                ProcessGates.Remove(lockPath);
                dispose = true;
            }
        }
        if (dispose)
            gate.Semaphore.Dispose();
    }

    internal sealed class ProcessGate
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    internal readonly record struct HeldDomain(
        string Domain,
        string LockPath,
        ProcessGate Gate,
        FileStream Stream)
    {
        internal void Release(Action<string>? onReleased)
        {
            try
            {
                Stream.Dispose();
            }
            finally
            {
                SandboxDomainLockCoordinator.ReleaseProcessGate(LockPath, Gate);
                onReleased?.Invoke(Domain);
            }
        }
    }
}

/// <summary>Held multi-domain locks in canonical ascending order. Disposing releases them in
/// reverse order and is idempotent. A disposed scope reports no membership so callers fail closed.</summary>
internal sealed class SandboxRevocationLockScope : IDisposable
{
    private readonly IReadOnlyList<SandboxDomainLockCoordinator.HeldDomain> _held;
    private readonly IReadOnlyList<string> _domains;
    private readonly Action<string>? _onReleased;
    private int _disposed;

    internal SandboxRevocationLockScope(
        IReadOnlyList<SandboxDomainLockCoordinator.HeldDomain> held,
        Action<string>? onReleased)
    {
        _held = held;
        _onReleased = onReleased;
        _domains = Array.AsReadOnly(held.Select(entry => entry.Domain).ToArray());
    }

    internal IReadOnlyList<string> Domains => _domains;

    internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal bool Contains(string? domain)
    {
        if (domain is null || IsDisposed)
            return false;
        foreach (var heldDomain in _domains)
        {
            if (string.Equals(heldDomain, domain, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        for (var index = _held.Count - 1; index >= 0; index--)
            _held[index].Release(_onReleased);
    }
}

/// <summary>Result of acquiring a canonical domain lock scope.</summary>
internal sealed record SandboxRevocationLockResult(
    SandboxRevocationLockScope? Scope,
    SandboxRevocationRefusal? Refusal)
{
    internal bool Succeeded => Scope is not null;

    internal static SandboxRevocationLockResult Success(SandboxRevocationLockScope scope) =>
        new(scope, null);

    internal static SandboxRevocationLockResult Denied(SandboxRevocationRefusal refusal) =>
        new(null, refusal);
}
