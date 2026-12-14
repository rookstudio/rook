using Re.Abi;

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
/// withdraw every entry it registered without relying on reference snapshots. A handle can also be
/// suspended and resumed with its owning plugin: suspension hides the provider without removing
/// it, so a later resume restores the same instance.</summary>
public sealed class ProviderRegistration<TKey, TProvider> : IPluginAttachment
    where TKey : notnull
    where TProvider : class
{
    internal const int StateStale = 0;
    internal const int StateActive = 1;
    internal const int StateSuspended = 2;

    private readonly ProviderRegistry<TKey, TProvider> _registry;
    private int _state = StateActive;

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

    /// <summary>False while suspended, after disposal, or after a replacing registration
    /// deactivated this handle.</summary>
    public bool IsActive => Volatile.Read(ref _state) == StateActive;

    /// <summary>True while the entry is suspended; false when active or stale.</summary>
    public bool IsSuspended => Volatile.Read(ref _state) == StateSuspended;

    internal int State => Volatile.Read(ref _state);

    /// <summary>Hides the entry without removing it. Idempotent; a stale or disposed handle no-ops.</summary>
    public void Suspend() => _registry.Suspend(this);

    /// <summary>Restores a suspended entry. Idempotent; a stale or disposed handle no-ops, and a
    /// key registered by another handle in the meantime stays with that owner.</summary>
    public void Resume() => _registry.Resume(this);

    /// <summary>Removes the entry this handle owns; a stale or already-disposed handle is a no-op.</summary>
    public void Dispose() => _registry.Unregister(this);

    internal void MarkSuspended() => Volatile.Write(ref _state, StateSuspended);

    internal void MarkActive() => Volatile.Write(ref _state, StateActive);

    internal void Deactivate() => Volatile.Write(ref _state, StateStale);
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
        ProviderRegistration<TKey, TProvider> Handle,
        bool Suspended = false);

    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, Entry> _entries;
    private readonly List<ProviderConflict<TKey>> _conflicts = [];
    private long _sequence;
    private long _revision;
    private EntriesSnapshot? _entriesSnapshot;
    private IReadOnlyList<ProviderConflict<TKey>>? _conflictsSnapshot;

    private sealed record EntriesSnapshot(
        long Revision,
        IReadOnlyList<ProviderEntry<TKey, TProvider>> Entries);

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
    public long Revision => Volatile.Read(ref _revision);

    /// <summary>Raised after a real add or removal, outside the registry lock.</summary>
    public event EventHandler? Changed;

    /// <summary>The active entries, ordered by descending priority and then declaration order.
    /// Suspended entries are retained for resume but omitted from this view.</summary>
    public IReadOnlyList<ProviderEntry<TKey, TProvider>> Entries()
    {
        var revision = Volatile.Read(ref _revision);
        var snapshot = Volatile.Read(ref _entriesSnapshot);
        if (snapshot is not null && snapshot.Revision == revision)
            return snapshot.Entries;

        lock (_gate)
        {
            revision = _revision;
            snapshot = _entriesSnapshot;
            if (snapshot is not null && snapshot.Revision == revision)
                return snapshot.Entries;

            var entries = _entries.Values
                .Where(entry => !entry.Suspended)
                .OrderByDescending(entry => entry.Metadata.Priority)
                .ThenBy(entry => entry.Sequence)
                .Select(ToPublic)
                .ToArray();
            IReadOnlyList<ProviderEntry<TKey, TProvider>> view = Array.AsReadOnly(entries);
            snapshot = new EntriesSnapshot(revision, view);
            Volatile.Write(ref _entriesSnapshot, snapshot);
            return view;
        }
    }

    /// <summary>Duplicate decisions that did not throw. A rejection still throws; this list is
    /// for the FirstWins/Replace policies and for diagnostics.</summary>
    public IReadOnlyList<ProviderConflict<TKey>> Conflicts
    {
        get
        {
            var snapshot = Volatile.Read(ref _conflictsSnapshot);
            if (snapshot is not null)
                return snapshot;

            lock (_gate)
            {
                snapshot = _conflictsSnapshot;
                if (snapshot is not null)
                    return snapshot;

                snapshot = Array.AsReadOnly(_conflicts.ToArray());
                Volatile.Write(ref _conflictsSnapshot, snapshot);
                return snapshot;
            }
        }
    }

    /// <summary>Resolves one active provider by key; a suspended entry resolves as absent.</summary>
    public bool TryGet(TKey key, out TProvider? provider)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry) && !entry.Suspended)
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
    /// Replace deactivates the previous handle and installs this one. A suspended entry keeps its
    /// key free: the new registration displaces it and the old handle becomes stale.</summary>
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
                if (existing.Suspended)
                {
                    existing.Handle.Deactivate();
                    _entries.Remove(key);
                }
                else
                {
                    var conflict = new ProviderConflict<TKey>(
                        key, ConflictPolicy.ToString(), existing.Owner, owner);
                    _conflicts.Add(conflict);
                    Volatile.Write(ref _conflictsSnapshot, null);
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
            }

            handle = new ProviderRegistration<TKey, TProvider>(
                this, key, provider, meta, owner);
            _entries[key] = new Entry(
                key, provider, meta, owner, ++_sequence, handle);
            Volatile.Write(ref _revision, _revision + 1);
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
            Volatile.Write(ref _revision, _revision + 1);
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
            Volatile.Write(ref _revision, _revision + 1);
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    internal void Unregister(ProviderRegistration<TKey, TProvider> handle)
    {
        EventHandler? changed = null;
        lock (_gate)
        {
            if (handle.State == ProviderRegistration<TKey, TProvider>.StateStale)
                return;

            handle.Deactivate();
            if (!_entries.TryGetValue(handle.Key, out var entry)
                || !ReferenceEquals(entry.Handle, handle))
            {
                return;
            }

            _entries.Remove(handle.Key);
            Volatile.Write(ref _revision, _revision + 1);
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Suspend(ProviderRegistration<TKey, TProvider> handle)
    {
        EventHandler? changed = null;
        lock (_gate)
        {
            if (handle.State != ProviderRegistration<TKey, TProvider>.StateActive)
                return;

            if (!_entries.TryGetValue(handle.Key, out var entry)
                || !ReferenceEquals(entry.Handle, handle))
            {
                handle.Deactivate();
                return;
            }

            handle.MarkSuspended();
            if (entry.Suspended)
                return;

            _entries[handle.Key] = entry with { Suspended = true };
            Volatile.Write(ref _revision, _revision + 1);
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    internal void Resume(ProviderRegistration<TKey, TProvider> handle)
    {
        EventHandler? changed = null;
        lock (_gate)
        {
            if (handle.State != ProviderRegistration<TKey, TProvider>.StateSuspended)
                return;

            if (!_entries.TryGetValue(handle.Key, out var entry)
                || !ReferenceEquals(entry.Handle, handle))
            {
                handle.Deactivate();
                return;
            }

            handle.MarkActive();
            if (!entry.Suspended)
                return;

            _entries[handle.Key] = entry with { Suspended = false };
            Volatile.Write(ref _revision, _revision + 1);
            changed = Changed;
        }

        changed?.Invoke(this, EventArgs.Empty);
    }

    private static ProviderEntry<TKey, TProvider> ToPublic(Entry entry) =>
        new(entry.Key, entry.Provider, entry.Metadata, entry.Owner, entry.Sequence);
}
