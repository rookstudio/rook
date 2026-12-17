using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.State;

/// <summary>Stamp-aware, single-flight query cache over host snapshots. An entry is served only
/// while its catalog generation and daemon epoch match the coordinator, its reset version is
/// unchanged and no matching domain invalidation removed it. A load that is overtaken by a state
/// event is retried against the new stamp and never stored as current.</summary>
public sealed class QueryCache : IDisposable
{
    private const int MaxStaleRetries = 3;
    private readonly ApplicationStateCoordinator _state;
    private readonly object _gate = new();
    private readonly Dictionary<QueryKey, IEntry> _entries = [];
    private readonly Dictionary<QueryKey, IInFlight> _inFlight = [];
    private readonly Dictionary<QueryKey, long> _keyVersions = [];
    private readonly CancellationTokenSource _lifetime = new();
    private bool _disposed;
    private long _observedResetVersion;
    private long _clearVersion;

    /// <summary>Creates a cache bound to a running state coordinator.</summary>
    public QueryCache(ApplicationStateCoordinator state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _state = state;
        _observedResetVersion = state.ResetVersion;
        state.DomainInvalidated += OnDomainInvalidated;
        state.CatalogChanged += OnFullReset;
        state.ResyncRequired += OnFullReset;
        state.StampChanged += OnStampChanged;
    }

    /// <summary>Number of currently cached entries.</summary>
    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>Tries to read a valid cached value without loading.</summary>
    public bool TryGet<T>(QueryKey key, out T value)
    {
        lock (_gate)
        {
            if (!_disposed && TryGetLocked<T>(key, out value))
                return true;
            value = default!;
            return false;
        }
    }

    /// <summary>Returns a valid cached value or loads it once for all concurrent callers. The
    /// shared load is owned by this cache, so cancelling one caller's wait does not cancel the
    /// load for other callers.</summary>
    public async ValueTask<T> GetOrLoadAsync<T>(
        QueryDescriptor descriptor,
        Func<CancellationToken, Task<T>> load,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(descriptor.Domains);
        ct.ThrowIfCancellationRequested();

        InFlight<T>? created = null;
        InFlight<T> flight;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (TryGetLocked<T>(descriptor.Key, out var cached))
                return cached;
            if (_inFlight.TryGetValue(descriptor.Key, out var existing))
            {
                if (existing is not InFlight<T> typed)
                {
                    throw new InvalidOperationException(
                        "The query key is already loading with a different result type.");
                }
                flight = typed;
            }
            else
            {
                created = new InFlight<T>();
                flight = created;
                _inFlight[descriptor.Key] = created;
            }
        }

        if (created is not null)
            _ = RunLoadAsync(created, descriptor, load, _lifetime.Token);

        var result = await flight.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Removes one cached entry without clearing other keys. An in-flight load for the
    /// same key is detached so its stale result is never stored after the invalidation.</summary>
    public void Invalidate(QueryKey key)
    {
        lock (_gate)
        {
            _entries.Remove(key);
            _keyVersions[key] = _keyVersions.GetValueOrDefault(key) + 1;
            _inFlight.Remove(key);
        }
    }

    /// <summary>Removes every cached entry and detaches all in-flight loads so none can store a
    /// value loaded before the clear.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _clearVersion++;
            _inFlight.Clear();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _entries.Clear();
            _inFlight.Clear();
            _keyVersions.Clear();
        }
        _state.DomainInvalidated -= OnDomainInvalidated;
        _state.CatalogChanged -= OnFullReset;
        _state.ResyncRequired -= OnFullReset;
        _state.StampChanged -= OnStampChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private bool TryGetLocked<T>(QueryKey key, out T value)
    {
        if (!_entries.TryGetValue(key, out var entry))
        {
            value = default!;
            return false;
        }
        if (entry is not Entry<T> typed || !IsValidLocked(entry))
        {
            _entries.Remove(key);
            value = default!;
            return false;
        }
        value = typed.Value;
        return true;
    }

    private bool IsValidLocked(IEntry entry)
    {
        var current = _state.CurrentStamp;
        if (current is null)
            return false;
        if (entry.ResetVersion != _state.ResetVersion)
            return false;
        return entry.Stamp.SameEpoch(current.Value)
            && entry.Stamp.Revision <= current.Value.Revision;
    }

    private async Task RunLoadAsync<T>(
        InFlight<T> flight,
        QueryDescriptor descriptor,
        Func<CancellationToken, Task<T>> load,
        CancellationToken lifetime)
    {
        try
        {
            for (var attempt = 0; attempt < MaxStaleRetries; attempt++)
            {
                lifetime.ThrowIfCancellationRequested();
                var beforeStamp = _state.CurrentStamp
                    ?? throw new InvalidOperationException(
                        "The state coordinator has no current stamp; start it before loading cached queries.");
                var beforeReset = _state.ResetVersion;
                long beforeClear;
                long beforeKeyVersion;
                lock (_gate)
                {
                    beforeClear = _clearVersion;
                    beforeKeyVersion = _keyVersions.GetValueOrDefault(descriptor.Key);
                }
                T value;
                try
                {
                    value = await load(lifetime).ConfigureAwait(false);
                }
                catch (ApiException exception) when (
                    exception.Error.Code == ApiErrorCodes.StaleCursor
                    && attempt + 1 < MaxStaleRetries)
                {
                    continue;
                }

                var stale = false;
                var disposed = false;
                lock (_gate)
                {
                    var current = _state.CurrentStamp;
                    var reset = _state.ResetVersion;
                    if (_disposed)
                    {
                        disposed = true;
                    }
                    else if (current is null || current.Value != beforeStamp || reset != beforeReset)
                    {
                        stale = true;
                    }
                    else if (_clearVersion == beforeClear
                        && _keyVersions.GetValueOrDefault(descriptor.Key) == beforeKeyVersion
                        && _inFlight.TryGetValue(descriptor.Key, out var activeFlight)
                        && ReferenceEquals(activeFlight, flight))
                    {
                        _entries[descriptor.Key] = new Entry<T>(descriptor, beforeStamp, beforeReset, value);
                    }
                }

                if (disposed)
                    throw new ObjectDisposedException(nameof(QueryCache));
                if (stale)
                {
                    if (attempt + 1 < MaxStaleRetries)
                        continue;
                    throw new ApiException(new ApiError(
                        DesktopErrorCodes.StateStale,
                        "State changed while the query was loading; retry the request."));
                }
                // A manually invalidated load still answers callers that were already awaiting
                // it, but its result is never installed as a current cache entry.
                flight.Completion.TrySetResult(value);
                return;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            flight.Completion.TrySetCanceled(lifetime);
        }
        catch (Exception exception)
        {
            flight.Completion.TrySetException(exception);
        }
        finally
        {
            lock (_gate)
            {
                if (_inFlight.TryGetValue(descriptor.Key, out var current)
                    && ReferenceEquals(current, flight))
                {
                    _inFlight.Remove(descriptor.Key);
                }
            }
        }
    }

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        lock (_gate)
        {
            if (_observedResetVersion != _state.ResetVersion)
            {
                _observedResetVersion = _state.ResetVersion;
                _entries.Clear();
                return;
            }
            var invalid = _entries
                .Where(pair => pair.Value.Descriptor.Matches(change))
                .Select(pair => pair.Key)
                .ToArray();
            foreach (var key in invalid)
                _entries.Remove(key);
        }
    }

    private void OnFullReset(CatalogChangedEvent _) => ClearEntries();

    private void OnFullReset(ResyncRequiredEvent _) => ClearEntries();

    private void ClearEntries()
    {
        lock (_gate)
            _entries.Clear();
    }

    private void OnStampChanged(StateStamp _)
    {
        var reset = _state.ResetVersion;
        if (reset == _observedResetVersion)
            return;
        lock (_gate)
        {
            if (reset != _observedResetVersion)
            {
                _observedResetVersion = reset;
                _entries.Clear();
            }
        }
    }

    private interface IEntry
    {
        QueryDescriptor Descriptor { get; }
        StateStamp Stamp { get; }
        long ResetVersion { get; }
    }

    private sealed record Entry<T>(
        QueryDescriptor Descriptor,
        StateStamp Stamp,
        long ResetVersion,
        T Value) : IEntry;

    private interface IInFlight;

    private sealed class InFlight<T> : IInFlight
    {
        public TaskCompletionSource<T> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
