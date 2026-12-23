using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Re.LauncherHost;

/// <summary>Active-dispatch lease coordinator for durable sandbox module dispatch recovery.
/// A lease is acquired before the broker claims durable intent and released after the terminal
/// outcome. Recovery seals an unfinished intent as indeterminate only when its lease is absent
/// or unlocked; a live process (or another dispatcher instance in this process) keeps its lease
/// locked, so active work is never clobbered. File leases use an exclusive OS lock, which the
/// operating system releases when the owning process dies. Lease creation, stale-file cleanup
/// and lease unlink all serialize under one stable state-root lock file so a cleanup can never
/// unlink a newly acquired lease inode.</summary>
internal sealed class SandboxModuleDispatchLeases
{
    internal const string DirectoryName = "active";
    private const string StateLockFileName = "active.lock";

    private static readonly ConcurrentDictionary<string, byte> ProcessLeases =
        new(StringComparer.Ordinal);
    private static readonly object ProcessStateGateSync = new();
    private static readonly Dictionary<string, ProcessStateGate> ProcessStateGates =
        new(StringComparer.Ordinal);

    private readonly string? _root;
    private readonly string? _directory;
    private readonly ConcurrentDictionary<string, byte>? _memoryLeases;

    internal SandboxModuleDispatchLeases(string? stateRoot)
    {
        if (string.IsNullOrWhiteSpace(stateRoot))
        {
            _memoryLeases = new ConcurrentDictionary<string, byte>(
                StringComparer.Ordinal);
            return;
        }

        _root = Path.GetFullPath(stateRoot);
        _directory = Path.Combine(_root, DirectoryName);
    }

    internal static string LeaseFilePath(
        string stateRoot,
        string operation,
        string step) =>
        Path.Combine(
            Path.GetFullPath(stateRoot),
            DirectoryName,
            LeaseKey(operation, step) + ".lock");

    internal IDisposable Acquire(string operation, string step)
    {
        var key = LeaseKey(operation, step);
        if (_root is null)
        {
            var memoryKey = "memory:" + key;
            if (!_memoryLeases!.TryAdd(memoryKey, 0))
                throw new IOException("A sandbox dispatch lease is already active.");
            return new Lease(null, null, null, _memoryLeases, memoryKey);
        }

        var path = Path.Combine(_directory!, key + ".lock");
        using var stateLock = AcquireStateLock(_root);
        if (!ProcessLeases.TryAdd(path, 0))
            throw new IOException("A sandbox dispatch lease is already active.");
        FileStream? stream = null;
        try
        {
            Directory.CreateDirectory(_directory!);
            stream = new FileStream(
                path,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                1,
                FileOptions.None);
            return new Lease(_root, path, stream, ProcessLeases, path);
        }
        catch
        {
            stream?.Dispose();
            ProcessLeases.TryRemove(path, out _);
            throw;
        }
    }

    internal bool IsActive(string operation, string step)
    {
        var key = LeaseKey(operation, step);
        if (_root is null)
            return _memoryLeases!.ContainsKey("memory:" + key);

        var path = Path.Combine(_directory!, key + ".lock");
        try
        {
            using var stateLock = AcquireStateLock(_root);
            if (ProcessLeases.ContainsKey(path))
                return true;
            if (!File.Exists(path))
                return false;
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1,
                    FileOptions.None);
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Removes every unlocked lease file left by a crashed or otherwise completed
    /// process. Files still locked by a live process and this process's active leases are kept;
    /// the whole sweep runs under the stable state-root lock.</summary>
    internal void CleanupStaleOrphans()
    {
        if (_root is null || _directory is null || !Directory.Exists(_directory))
            return;
        try
        {
            using var stateLock = AcquireStateLock(_root);
            foreach (var path in Directory.EnumerateFiles(_directory, "*.lock"))
            {
                if (ProcessLeases.ContainsKey(path))
                    continue;
                try
                {
                    using (var stream = new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        1,
                        FileOptions.None))
                    {
                    }

                    File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static IDisposable AcquireStateLock(string root)
    {
        Directory.CreateDirectory(root);
        var lockPath = Path.Combine(root, StateLockFileName);
        var gate = RentProcessStateGate(lockPath);
        if (!gate.Semaphore.Wait(TimeSpan.FromSeconds(5)))
        {
            ReturnProcessStateGate(lockPath, gate);
            throw new IOException("The sandbox dispatch lease state lock is busy.");
        }
        try
        {
            var deadline = Environment.TickCount64 + 2000;
            var delay = 5;
            while (true)
            {
                try
                {
                    var stream = new FileStream(
                        lockPath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        1,
                        FileOptions.None);
                    return new StateLock(stream, lockPath, gate);
                }
                catch (IOException) when (Environment.TickCount64 < deadline)
                {
                    Thread.Sleep(delay);
                    delay = Math.Min(delay * 2, 50);
                }
            }
        }
        catch
        {
            ReleaseProcessStateGate(lockPath, gate);
            throw;
        }
    }

    private static ProcessStateGate RentProcessStateGate(string lockPath)
    {
        lock (ProcessStateGateSync)
        {
            if (!ProcessStateGates.TryGetValue(lockPath, out var gate))
            {
                gate = new ProcessStateGate();
                ProcessStateGates.Add(lockPath, gate);
            }
            gate.References++;
            return gate;
        }
    }

    private static void ReleaseProcessStateGate(string lockPath, ProcessStateGate gate)
    {
        gate.Semaphore.Release();
        ReturnProcessStateGate(lockPath, gate);
    }

    private static void ReturnProcessStateGate(string lockPath, ProcessStateGate gate)
    {
        var dispose = false;
        lock (ProcessStateGateSync)
        {
            if (--gate.References == 0)
            {
                ProcessStateGates.Remove(lockPath);
                dispose = true;
            }
        }
        if (dispose)
            gate.Semaphore.Dispose();
    }

    private sealed class ProcessStateGate
    {
        internal readonly SemaphoreSlim Semaphore = new(1, 1);
        internal int References;
    }

    private static string LeaseKey(string operation, string step)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(step);
        var text = operation + "\n" + step;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private sealed class StateLock(
        FileStream stream,
        string lockPath,
        ProcessStateGate gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            try
            {
                stream.Dispose();
            }
            finally
            {
                ReleaseProcessStateGate(lockPath, gate);
            }
        }
    }

    private sealed class Lease : IDisposable
    {
        private readonly string? _root;
        private readonly string? _path;
        private FileStream? _stream;
        private readonly ConcurrentDictionary<string, byte> _leases;
        private readonly string _key;
        private int _disposed;

        internal Lease(
            string? root,
            string? path,
            FileStream? stream,
            ConcurrentDictionary<string, byte> leases,
            string key)
        {
            _root = root;
            _path = path;
            _stream = stream;
            _leases = leases;
            _key = key;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            if (_root is null || _path is null)
            {
                _stream?.Dispose();
                _stream = null;
                _leases.TryRemove(_key, out _);
                return;
            }

            try
            {
                using var stateLock = AcquireStateLock(_root);
                _stream?.Dispose();
                _stream = null;
                try
                {
                    File.Delete(_path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                _leases.TryRemove(_key, out _);
            }
            catch (IOException)
            {
                _stream?.Dispose();
                _stream = null;
                _leases.TryRemove(_key, out _);
            }
            catch (UnauthorizedAccessException)
            {
                _stream?.Dispose();
                _stream = null;
                _leases.TryRemove(_key, out _);
            }
        }
    }
}
