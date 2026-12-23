using Re.Product;

namespace Re.Modules;

/// <summary>Registration-time view of <see cref="IModuleSurfaceRegistry"/> for one module. A
/// provider registered during <c>Configure</c> is staged under the loader-assigned module id and
/// reaches the live registry only after the module passes admission. A rejected module therefore
/// leaves no provider behind and cannot claim another module's owner namespace.</summary>
internal sealed class StagedModuleSurfaceRegistry : IModuleSurfaceRegistry
{
    private readonly IModuleSurfaceRegistry _live;
    private readonly string _owner;
    private readonly List<IModuleSurfaceProvider> _pending = [];
    private readonly Dictionary<IModuleSurfaceProvider, IDisposable> _committed =
        new(ReferenceEqualityComparer.Instance);
    private readonly Lock _gate = new();

    internal StagedModuleSurfaceRegistry(IModuleSurfaceRegistry live, string owner)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        _live = live;
        _owner = owner;
    }

    public long Revision => _live.Revision;

    public event EventHandler? Changed
    {
        add => _live.Changed += value;
        remove => _live.Changed -= value;
    }

    public IDisposable Register(IModuleSurfaceProvider provider, string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!string.IsNullOrWhiteSpace(owner)
            && !string.Equals(owner, _owner, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Module '{_owner}' cannot register a surface provider for owner '{owner}'.");
        }
        lock (_gate)
        {
            if (_pending.Contains(provider)
                || _live.Snapshot().Any(entry => ReferenceEquals(entry.Provider, provider)))
            {
                throw new InvalidOperationException(
                    $"Module '{_owner}' registered the same surface provider twice.");
            }
            _pending.Add(provider);
            return new PendingHandle(this, provider);
        }
    }

    public bool Unregister(IModuleSurfaceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_gate)
        {
            if (_pending.Remove(provider))
                return true;
            if (_committed.Remove(provider, out var handle))
            {
                handle.Dispose();
                return true;
            }
            return false;
        }
    }

    public int RemoveOwner(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (!string.Equals(owner, _owner, StringComparison.Ordinal))
            return 0;
        lock (_gate)
        {
            var removed = _pending.Count;
            _pending.Clear();
            foreach (var handle in _committed.Values)
            {
                handle.Dispose();
                removed++;
            }
            _committed.Clear();
            return removed;
        }
    }

    public IReadOnlyList<ModuleSurfaceRegistration> Snapshot()
    {
        lock (_gate)
        {
            var live = _live.Snapshot();
            if (_pending.Count == 0)
                return live;
            var result = new List<ModuleSurfaceRegistration>(live.Count + _pending.Count);
            result.AddRange(live);
            foreach (var provider in _pending)
                result.Add(new ModuleSurfaceRegistration(provider, _owner));
            return result;
        }
    }

    /// <summary>Commits every staged provider to the live registry under the admitted module id.
    /// The returned handles are owned by the module generation so unload withdraws them.</summary>
    internal IReadOnlyList<IDisposable> Commit()
    {
        lock (_gate)
        {
            if (_pending.Count == 0)
                return [];
            var handles = new List<IDisposable>(_pending.Count);
            try
            {
                foreach (var provider in _pending)
                    handles.Add(_live.Register(provider, _owner));
            }
            catch
            {
                foreach (var handle in handles)
                    handle.Dispose();
                throw;
            }
            for (var index = 0; index < _pending.Count; index++)
                _committed[_pending[index]] = handles[index];
            _pending.Clear();
            return handles;
        }
    }

    private sealed class PendingHandle(
        StagedModuleSurfaceRegistry registry,
        IModuleSurfaceProvider provider) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            registry.Unregister(provider);
        }
    }
}
