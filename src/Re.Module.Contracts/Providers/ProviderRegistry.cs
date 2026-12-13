namespace Re.Product;

/// <summary>What to do when two providers claim one key.</summary>
public enum ProviderConflictPolicy
{
    /// <summary>Reject the later registration with an exception; the first stays owned.</summary>
    Reject,

    /// <summary>Keep the first registration and return an inactive handle for the later one.</summary>
    FirstWins,

    /// <summary>Replace the earlier registration; its handle becomes inactive.</summary>
    Replace
}

/// <summary>Host-owned metadata for one provider. Contract fields are descriptive until an owner
/// enforces them; the registry keeps them on every entry and in diagnostics.</summary>
public sealed record ProviderMetadata(
    int Priority = 0,
    string? Contract = null,
    int ContractVersion = 0,
    string? Description = null);

/// <summary>One active provider and the host-assigned identity it registered under.</summary>
public sealed record ProviderEntry<TKey, TProvider>(
    TKey Key,
    TProvider Provider,
    ProviderMetadata Metadata,
    string? Owner,
    long Sequence)
    where TProvider : class;

/// <summary>A duplicate that did not become an exception, with both source identities.</summary>
public sealed record ProviderConflict<TKey>(
    TKey Key,
    string Policy,
    string? ExistingOwner,
    string? IncomingOwner,
    string? Reason = null);

/// <summary>A registration handle. Disposing it removes exactly the entry it created; a handle
/// whose entry was replaced or removed earlier is a no-op. Owner strings let a module generation
/// withdraw every entry it registered without relying on reference snapshots.</summary>
public sealed class ProviderRegistration<TKey, TProvider> : IDisposable
    where TKey : notnull
    where TProvider : class
{
    private readonly ProviderRegistry<TKey, TProvider> _registry;
    private int _active = 1;

    internal ProviderRegistration(
        ProviderRegistry<TKey, TProvider> registry,
        TKey key,
        TProvider provider,
        ProviderMetadata metadata,
        string? owner)
    {
        _registry = registry;
        Key = key;
        Provider = provider;
        Metadata = metadata;
        Owner = owner;
    }

    /// <summary>The key this registration owns.</summary>
    public TKey Key { get; }

    /// <summary>The provider instance this registration installed.</summary>
    public TProvider Provider { get; }

    /// <summary>The metadata supplied at registration.</summary>
    public ProviderMetadata Metadata { get; }

    /// <summary>The host-assigned owner, such as a module id; null for a host/test entry.</summary>
    public string? Owner { get; }

    /// <summary>False after disposal or after a replacing registration deactivated this handle.</summary>
    public bool IsActive => Volatile.Read(ref _active) == 1;

    /// <summary>Removes the entry this handle owns; a stale or already-disposed handle is a no-op.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _active, 0) == 1)
            _registry.Unregister(this);
    }

    internal void Deactivate() => Interlocked.Exchange(ref _active, 0);
}

/// <summary>The one keyed provider set the host uses for accounts, share adapters, netplay,
/// server browsers, party providers and game-status sources. It owns duplicate policy, stable
/// priority/insertion order, owner-scoped removal, revision/change events and conflict diagnostics.
/// It is deliberately not a second dependency-injection container: a provider remains a typed
/// object resolved by its key, and the owner decides when to read it.</summary>
public sealed class ProviderRegistry<TKey, TProvider>
    where TKey : notnull
    where TProvider : class
{
    private sealed record Entry(
        TKey Key,
        TProvider Provider,
        ProviderMetadata Metadata,
        string? Owner,
        long Sequence,
        ProviderRegistration<TKey, TProvider> Handle);

    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, Entry> _entries;
    private readonly List<ProviderConflict<TKey>> _conflicts = [];
    private long _sequence;
    private long _revision;

    /// <summary>Creates a registry with an optional key comparer and duplicate policy.</summary>
    public ProviderRegistry(
        IEqualityComparer<TKey>? comparer = null,
        ProviderConflictPolicy conflictPolicy = ProviderConflictPolicy.Reject)
    {
        _entries = new Dictionary<TKey, Entry>(comparer ?? EqualityComparer<TKey>.Default);
        ConflictPolicy = conflictPolicy;
    }

    /// <summary>The duplicate policy applied by <see cref="Register"/>.</summary>
    public ProviderConflictPolicy ConflictPolicy { get; }

    /// <summary>A monotonic counter bumped by every real add or removal.</summary>
    public long Revision
    {
        get
        {
            lock (_gate)
                return _revision;
        }
    }

    /// <summary>Raised after a real add or removal, outside the registry lock.</summary>
    public event EventHandler? Changed;

    /// <summary>The active entries, ordered by descending priority and then declaration order.</summary>
    public IReadOnlyList<ProviderEntry<TKey, TProvider>> Entries()
    {
        lock (_gate)
        {
            return _entries.Values
                .OrderByDescending(entry => entry.Metadata.Priority)
                .ThenBy(entry => entry.Sequence)
                .Select(ToPublic)
                .ToArray();
        }
    }

    /// <summary>Duplicate decisions that did not throw. A rejection still throws; this list is
    /// for the FirstWins/Replace policies and for diagnostics.</summary>
    public IReadOnlyList<ProviderConflict<TKey>> Conflicts
    {
        get
        {
            lock (_gate)
                return _conflicts.ToArray();
        }
    }

    /// <summary>Resolves one active provider by key.</summary>
    public bool TryGet(TKey key, out TProvider? provider)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                provider = entry.Provider;
                return true;
            }

            provider = null;
            return false;
        }
    }

    /// <summary>Resolves one active provider by key, or null.</summary>
    public TProvider? Find(TKey key) => TryGet(key, out var provider) ? provider : null;

    /// <summary>Registers one provider and returns its lifecycle handle. A duplicate under
    /// <see cref="ProviderConflictPolicy.Reject"/> throws; FirstWins returns an inactive handle;
    /// Replace deactivates the previous handle and installs this one.</summary>
    public ProviderRegistration<TKey, TProvider> Register(
        TKey key,
        TProvider provider,
        ProviderMetadata? metadata = null,
        string? owner = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        var meta = metadata ?? new ProviderMetadata();
        EventHandler? changed = null;
        ProviderRegistration<TKey, TProvider> handle;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                var conflict = new ProviderConflict<TKey>(
                    key, ConflictPolicy.ToString(), existing.Owner, owner);
                _conflicts.Add(conflict);
                switch (ConflictPolicy)
                {
                    case ProviderConflictPolicy.FirstWins:
                        handle = new ProviderRegistration<TKey, TProvider>(
                            this, key, provider, meta, owner);
                        handle.Deactivate();
                        return handle;
                    case ProviderConflictPolicy.Replace:
                        existing.Handle.Deactivate();
                        _entries.Remove(key);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"Provider key '{key}' is already registered by "
                            + $"'{existing.Owner ?? "the host"}'.");
                }
            }

            handle = new ProviderRegistration<TKey, TProvider>(
                this, key, provider, meta, owner);
            _entries[key] = new Entry(
                key, provider, meta, owner, ++_sequence, handle);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    /// <summary>Removes the provider under one key. False when no entry owns it.</summary>
    public bool Remove(TKey key)
    {
        EventHandler? changed;
        lock (_gate)
        {
            if (!_entries.Remove(key, out var entry))
                return false;
            entry.Handle.Deactivate();
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Removes every entry registered under <paramref name="owner"/>. Used when a module
    /// generation unloads; a no-op when no entry carries that owner.</summary>
    public int RemoveOwner(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        EventHandler? changed;
        int removed;
        lock (_gate)
        {
            var keys = _entries
                .Where(pair => string.Equals(pair.Value.Owner, owner, StringComparison.Ordinal))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (var key in keys)
            {
                var entry = _entries[key];
                entry.Handle.Deactivate();
                _entries.Remove(key);
            }

            removed = keys.Length;
            if (removed == 0)
                return 0;
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    internal void Unregister(ProviderRegistration<TKey, TProvider> handle)
    {
        EventHandler? changed;
        lock (_gate)
        {
            if (!_entries.TryGetValue(handle.Key, out var entry)
                || !ReferenceEquals(entry.Handle, handle))
            {
                return;
            }

            _entries.Remove(handle.Key);
            _revision++;
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    private static ProviderEntry<TKey, TProvider> ToPublic(Entry entry) =>
        new(entry.Key, entry.Provider, entry.Metadata, entry.Owner, entry.Sequence);
}
