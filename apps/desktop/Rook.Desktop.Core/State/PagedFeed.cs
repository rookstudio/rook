using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.Core.State;

/// <summary>One page returned by a paged feed loader with an opaque caller tag. The tag is
/// exposed through <see cref="PagedFeed{T}.CommittedTag"/> only when this exact page commits;
/// a rejected, invalidated or superseded load never publishes its tag.</summary>
public sealed record PagedPage<T>(Page<T> Page, object? Tag = null);

/// <summary>Bounded paged feed over a host list query. It tracks the stamp of the loaded page,
/// reloads from the first page when its cursor is invalidated (state event or stale cursor),
/// deduplicates items by key and cancels the previous load when a new load starts.</summary>
public sealed class PagedFeed<T> : ObservableObject, IAsyncDisposable
{
    private readonly Func<PageRequest, CancellationToken, Task<PagedPage<T>>> _loadPage;
    private readonly Func<T, string>? _keySelector;
    private readonly int _pageSize;
    private readonly ApplicationStateCoordinator? _state;
    private readonly QueryDescriptor? _descriptor;
    private readonly object _gate = new();
    private readonly List<T> _items = [];
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private string? _nextCursor;
    private StateStamp? _stamp;
    private object? _committedTag;
    private long _resetVersion;
    private PresentedError? _error;
    private bool _isLoading;
    private bool _isLoadingMore;
    private bool _invalidated;
    private bool _stale;
    private bool _hasLoaded;
    private bool _disposed;

    /// <summary>Creates a paged feed. When a descriptor and state coordinator are supplied, matching
    /// domain changes and catalog/resync resets invalidate the feed and trigger a first-page reload;
    /// operation lists deliberately leave them null and rely on stale-cursor handling. Keep
    /// committed rows visible while refreshing the same scope. Explicit invalidation,
    /// catalog resets and epoch changes discard the previous scope.</summary>
    public PagedFeed(
        Func<PageRequest, CancellationToken, Task<Page<T>>> loadPage,
        Func<T, string>? keySelector = null,
        int pageSize = 50,
        ApplicationStateCoordinator? state = null,
        QueryDescriptor? descriptor = null)
        : this(
            Wrap(loadPage),
            keySelector,
            pageSize,
            state,
            descriptor)
    {
    }

    /// <summary>Creates a paged feed whose loader attaches an opaque tag to each loaded page. The
    /// tag becomes visible through <see cref="CommittedTag"/> only when that exact page commits.</summary>
    public PagedFeed(
        Func<PageRequest, CancellationToken, Task<PagedPage<T>>> loadPage,
        Func<T, string>? keySelector = null,
        int pageSize = 50,
        ApplicationStateCoordinator? state = null,
        QueryDescriptor? descriptor = null)
    {
        ArgumentNullException.ThrowIfNull(loadPage);
        if (pageSize < 1)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        _loadPage = loadPage;
        _keySelector = keySelector;
        _pageSize = pageSize;
        _state = state;
        _descriptor = descriptor;
        if (state is not null && descriptor is not null)
        {
            state.DomainInvalidated += OnDomainInvalidated;
            state.CatalogChanged += OnFullReset;
            state.ResyncRequired += OnFullReset;
            state.StampChanged += OnStampChanged;
        }
    }

    /// <summary>Raised after any observable feed state changes.</summary>
    public event Action? Changed;

    /// <summary>Raised when a state event marks this feed stale and clears accumulated items.</summary>
    public event Action? Invalidated;

    /// <summary>Accumulated deduplicated items, in page order.</summary>
    public IReadOnlyList<T> Items
    {
        get { lock (_gate) return _items.ToArray(); }
    }

    /// <summary>Cursor for the next page, or null when no more pages are known.</summary>
    public string? NextCursor
    {
        get { lock (_gate) return _nextCursor; }
    }

    /// <summary>Stamp of the loaded page, or null before first load/invalidation.</summary>
    public StateStamp? Stamp
    {
        get { lock (_gate) return _stamp; }
    }

    /// <summary>Opaque tag attached to the page that most recently committed, or null before a
    /// commit or after invalidation. Rejected, canceled or superseded pages never publish a tag.</summary>
    public object? CommittedTag
    {
        get { lock (_gate) return _committedTag; }
    }

    /// <summary>Whether a retained committed snapshot is being refreshed or no longer matches
    /// the current state stamp. False before the first commit or when no snapshot is visible.</summary>
    public bool IsSnapshotStale
    {
        get
        {
            lock (_gate)
            {
                if (_disposed || _stamp is null)
                    return false;
                return _stale
                    || _isLoading
                    || _error is not null
                    || _state is not null && _resetVersion != _state.ResetVersion
                    || _state?.CurrentStamp is { } current && !_stamp.Value.SameEpoch(current);
            }
        }
    }

    /// <summary>The last presented load error, cleared by a new load.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Whether the first page is currently loading.</summary>
    public bool IsLoading
    {
        get { lock (_gate) return _isLoading; }
    }

    /// <summary>Whether an additional page is currently loading.</summary>
    public bool IsLoadingMore
    {
        get { lock (_gate) return _isLoadingMore; }
    }

    /// <summary>Whether more pages can be requested.</summary>
    public bool HasMore
    {
        get { lock (_gate) return _nextCursor is not null; }
    }

    /// <summary>Loads the first page, cancelling any previous load. A stale cursor is reset rather
    /// than presented as fatal; other typed refusals are captured in <see cref="Error"/>.</summary>
    public async Task LoadFirstAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        int generation;
        CancellationToken token;
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            _generation++;
            generation = _generation;
            previous = ReplaceLoadStateLocked(ct);
            token = _loadCts!.Token;
            _isLoading = true;
            _isLoadingMore = false;
            _error = null;
            _invalidated = false;
        }
        CancelLoad(previous);
        RaiseChanged();
        await LoadFirstCoreAsync(generation, token).ConfigureAwait(false);
    }

    /// <summary>Loads the next page when the loaded stamp still matches the current state. If the
    /// stamp moved, the feed clears accumulated items and reloads the first page. A
    /// <c>query.stale-cursor</c> or <c>query.invalid-cursor</c> refusal does the same instead of
    /// surfacing as a fatal error.</summary>
    public async Task LoadMoreAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        bool reloadFirst;
        int generation;
        string cursor;
        CancellationToken token;
        CancellationTokenSource? previous = null;
        lock (_gate)
        {
            if (_disposed || _isLoading || _isLoadingMore)
                return;
            if (_nextCursor is null)
                return;
            reloadFirst = _invalidated || _stale || IsStampStaleLocked();
            if (reloadFirst)
            {
                generation = 0;
                cursor = string.Empty;
                token = default;
            }
            else
            {
                previous = ReplaceLoadStateLocked(ct);
                generation = _generation;
                cursor = _nextCursor;
                token = _loadCts!.Token;
                _isLoadingMore = true;
                _error = null;
            }
        }

        if (reloadFirst)
        {
            await LoadFirstAsync(ct).ConfigureAwait(false);
            return;
        }

        CancelLoad(previous);
        RaiseChanged();
        await LoadMoreCoreAsync(generation, cursor, token).ConfigureAwait(false);
    }

    /// <summary>Clears accumulated items and reloads a previously loaded feed.</summary>
    public void Invalidate() => InvalidateFromState(dedupeReset: false, clearSnapshot: true);

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed)
                return ValueTask.CompletedTask;
            _disposed = true;
            _committedTag = null;
            _stale = false;
            previous = _loadCts;
            _loadCts = null;
        }
        CancelLoad(previous);
        if (_state is not null && _descriptor is not null)
        {
            _state.DomainInvalidated -= OnDomainInvalidated;
            _state.CatalogChanged -= OnFullReset;
            _state.ResyncRequired -= OnFullReset;
            _state.StampChanged -= OnStampChanged;
        }
        return ValueTask.CompletedTask;
    }

    private async Task LoadFirstCoreAsync(int generation, CancellationToken token)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            StateStamp? beforeStamp;
            long beforeReset;
            lock (_gate)
            {
                beforeStamp = _state?.CurrentStamp;
                beforeReset = _state?.ResetVersion ?? 0;
            }
            PagedPage<T> loaded;
            try
            {
                loaded = await _loadPage(new PageRequest(_pageSize, null), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!HandleCancellation(generation))
                    return;
                throw;
            }
            catch (ApiException exception)
            {
                ApplyError(generation, exception.Error);
                return;
            }

            var page = loaded.Page;
            var pageStamp = StateStamp.From(page);
            var committed = false;
            var retry = false;
            lock (_gate)
            {
                if (generation != _generation || _disposed)
                    return;
                var currentStamp = _state?.CurrentStamp;
                var currentReset = _state?.ResetVersion ?? 0;
                if (currentStamp is not null)
                {
                    var stampMoved = beforeStamp is not null && beforeStamp.Value != currentStamp.Value;
                    if (stampMoved
                        || currentReset != beforeReset
                        || !pageStamp.SameEpoch(currentStamp.Value))
                    {
                        retry = true;
                    }
                }
                if (!retry)
                {
                    _items.Clear();
                    AppendDeduplicatedLocked(page.Items);
                    _nextCursor = page.NextCursor;
                    _stamp = pageStamp;
                    _committedTag = loaded.Tag;
                    _resetVersion = currentStamp is not null ? currentReset : beforeReset;
                    _isLoading = false;
                    _isLoadingMore = false;
                    _error = null;
                    _invalidated = false;
                    _stale = false;
                    _hasLoaded = true;
                    committed = true;
                }
            }
            if (retry)
            {
                if (attempt + 1 < 3)
                    continue;
                ApplyError(
                    generation,
                    new ApiError(
                        DesktopErrorCodes.StateStale,
                        "State changed while the first page was loading; retry the request."));
                return;
            }
            if (committed)
                RaiseChanged();
            return;
        }
    }

    private async Task LoadMoreCoreAsync(int generation, string cursor, CancellationToken token)
    {
        PagedPage<T> loaded;
        try
        {
            lock (_gate)
            {
                if (generation != _generation || _disposed)
                    return;
            }
            loaded = await _loadPage(new PageRequest(_pageSize, cursor), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!HandleCancellation(generation))
                return;
            throw;
        }
        catch (ApiException exception)
        {
            if (IsStaleCursor(exception.Error.Code))
            {
                var reload = false;
                lock (_gate)
                {
                    if (generation == _generation && !_disposed)
                    {
                        ResetPageForStaleReloadLocked();
                        reload = true;
                    }
                }
                if (reload)
                    await LoadFirstAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }
            ApplyError(generation, exception.Error);
            return;
        }

        var page = loaded.Page;
        var pageStamp = StateStamp.From(page);
        var reloadFirst = false;
        var committed = false;
        lock (_gate)
        {
            if (generation != _generation || _disposed)
                return;
            if (_stamp is not { } stamp
                || !pageStamp.SameEpoch(stamp)
                || _state is not null
                    && (_state.CurrentStamp is not { } current
                        || !stamp.SameEpoch(current)
                        || stamp.Revision != current.Revision
                        || _resetVersion != _state.ResetVersion))
            {
                ResetPageForStaleReloadLocked();
                reloadFirst = true;
            }
            else
            {
                AppendDeduplicatedLocked(page.Items);
                _nextCursor = page.NextCursor;
                _stamp = pageStamp;
                _committedTag = loaded.Tag;
                _isLoadingMore = false;
                _error = null;
                committed = true;
            }
        }

        if (reloadFirst)
        {
            RaiseChanged();
            await LoadFirstAsync(CancellationToken.None).ConfigureAwait(false);
            return;
        }
        if (committed)
            RaiseChanged();
    }

    private void ResetPageForStaleReloadLocked()
    {
        _isLoadingMore = false;
        _stale = _stamp is not null;
        _invalidated = true;
    }

    private void AppendDeduplicatedLocked(IReadOnlyList<T> pageItems)
    {
        if (_keySelector is null)
        {
            _items.AddRange(pageItems);
            return;
        }
        var seen = new HashSet<string>(
            _items.Select(_keySelector),
            StringComparer.Ordinal);
        foreach (var item in pageItems)
        {
            if (seen.Add(_keySelector(item)))
                _items.Add(item);
        }
    }

    private bool IsStampStaleLocked()
    {
        if (_state is null || _stamp is null)
            return false;
        var current = _state.CurrentStamp;
        if (current is null)
            return false;
        return !_stamp.Value.SameEpoch(current.Value)
            || _stamp.Value.Revision != current.Value.Revision
            || _resetVersion != _state.ResetVersion;
    }

    private CancellationTokenSource? ReplaceLoadStateLocked(CancellationToken ct)
    {
        var previous = _loadCts;
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        return previous;
    }

    // Cancel can run page continuations and their view-model observers inline. Detach the
    // old request and publish the new generation under the lock, then cancel outside it.
    private static void CancelLoad(CancellationTokenSource? previous)
    {
        using (previous)
            previous?.Cancel();
    }

    private bool HandleCancellation(int generation)
    {
        lock (_gate)
        {
            if (_disposed || generation != _generation)
                return false;
            _isLoading = false;
            _isLoadingMore = false;
        }
        RaiseChanged();
        return true;
    }

    private void ApplyError(int generation, ApiError error)
    {
        var presented = ErrorPresenter.Present(error);
        var changed = false;
        lock (_gate)
        {
            if (_disposed || generation != _generation)
                return;
            _error = presented;
            _isLoading = false;
            _isLoadingMore = false;
            changed = true;
        }
        if (changed)
            RaiseChanged();
    }

    private bool ClearForInvalidationLocked(bool clearSnapshot)
    {
        _generation++;
        var hadLoaded = _hasLoaded || _isLoading;
        if (!clearSnapshot)
        {
            _stale = _stamp is not null;
            _resetVersion = _state?.ResetVersion ?? 0;
            _error = null;
            _isLoading = false;
            _isLoadingMore = false;
            _invalidated = true;
            return hadLoaded || _stamp is not null;
        }
        _items.Clear();
        _nextCursor = null;
        _stamp = null;
        _committedTag = null;
        _stale = false;
        _resetVersion = _state?.ResetVersion ?? 0;
        _error = null;
        _isLoading = false;
        _isLoadingMore = false;
        _invalidated = true;
        return hadLoaded;
    }

    private async Task ReloadAfterInvalidationAsync()
    {
        try
        {
            await LoadFirstAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            var presented = ErrorPresenter.Present(exception);
            lock (_gate)
            {
                if (!_disposed)
                    _error = presented;
            }
            RaiseChanged();
        }
    }

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        if (_descriptor is not null && _descriptor.Matches(change))
            InvalidateFromState(dedupeReset: false);
    }

    private void OnFullReset(CatalogChangedEvent _) => InvalidateFromState(dedupeReset: true, clearSnapshot: true);

    private void OnFullReset(ResyncRequiredEvent _) => InvalidateFromState(dedupeReset: true);

    private void OnStampChanged(StateStamp stamp)
    {
        var invalidate = false;
        lock (_gate)
        {
            if (_disposed || _state is null)
                return;
            invalidate = _stamp is { } loaded
                && (!loaded.SameEpoch(stamp) || _resetVersion != _state.ResetVersion);
        }
        if (invalidate)
            InvalidateFromState(dedupeReset: true);
    }

    private void InvalidateFromState(bool dedupeReset, bool clearSnapshot = false)
    {
        bool hadLoaded;
        CancellationTokenSource? previous;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (dedupeReset && _state is not null)
            {
                var resetVersion = _state.ResetVersion;
                if (_resetVersion == resetVersion)
                    return;
            }
            previous = _loadCts;
            _loadCts = null;
            // A missed event invalidates the cursor, not the identity of the visible rows.
            // Never retain data across a catalog or daemon boundary.
            var identityChanged = dedupeReset && (_stamp is not { } stamp
                || _state?.CurrentStamp is not { } current || !stamp.SameEpoch(current));
            hadLoaded = ClearForInvalidationLocked(clearSnapshot || identityChanged);
        }
        CancelLoad(previous);
        RaiseInvalidated();
        if (hadLoaded)
            _ = ReloadAfterInvalidationAsync();
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private void RaiseInvalidated()
    {
        RaiseChanged();
        Invalidated?.Invoke();
    }

    private static bool IsStaleCursor(string code) =>
        code is ApiErrorCodes.StaleCursor or ApiErrorCodes.InvalidCursor;

    private static Func<PageRequest, CancellationToken, Task<PagedPage<T>>> Wrap(
        Func<PageRequest, CancellationToken, Task<Page<T>>> loadPage)
    {
        ArgumentNullException.ThrowIfNull(loadPage);
        return async (request, ct) =>
            new PagedPage<T>(await loadPage(request, ct).ConfigureAwait(false));
    }
}
