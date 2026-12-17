using System.Collections.Concurrent;

namespace Re.Host.Sandbox;

/// <summary>Canonical multi-domain lock coordinator. Distinct trust domains are always acquired
/// in ascending ordinal id order and released in reverse. Each domain has a host-owned lock file
/// opened with no sharing, plus an in-process gate for non-reentrant serialization. Acquisition is
/// bounded and failures release every partially acquired lock. Callers must never hold a scope
/// across guest execution or other async work.</summary>
internal sealed class SandboxDomainLockCoordinator
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ProcessGates =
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
            var gate = ProcessGates.GetOrAdd(lockPath, static _ => new SemaphoreSlim(1, 1));
            var remaining = deadline - Environment.TickCount64;
            if (remaining < 0)
                remaining = 0;
            if (!gate.Wait((int)Math.Min(remaining, int.MaxValue)))
            {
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
                gate.Release();
                Release(held);
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.Busy,
                    "revocation domain lock is busy"));
            }
            catch (UnauthorizedAccessException)
            {
                gate.Release();
                Release(held);
                return SandboxRevocationLockResult.Denied(new(
                    SandboxRevocationRefusalReason.Unavailable,
                    "revocation domain lock file is unavailable"));
            }

            held.Add(new HeldDomain(domain, gate, stream!));
            _onAcquired?.Invoke(domain);
        }

        return SandboxRevocationLockResult.Success(new SandboxRevocationLockScope(held, _onReleased));
    }

    private void Release(List<HeldDomain> held)
    {
        for (var index = held.Count - 1; index >= 0; index--)
        {
            var entry = held[index];
            entry.Stream.Dispose();
            entry.Gate.Release();
            _onReleased?.Invoke(entry.Domain);
        }

        held.Clear();
    }

    internal readonly record struct HeldDomain(string Domain, SemaphoreSlim Gate, FileStream Stream);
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
        {
            var entry = _held[index];
            entry.Stream.Dispose();
            entry.Gate.Release();
            _onReleased?.Invoke(entry.Domain);
        }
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
