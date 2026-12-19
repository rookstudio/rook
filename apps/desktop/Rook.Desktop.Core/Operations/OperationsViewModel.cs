using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Operations;

/// <summary>Toolkit-neutral operations surface over the paged operation query and the shared
/// operation board. It pages and refreshes retained operation summaries, attaches committed
/// pages to the board without implicit cancellation, and relays the board's live session
/// prompts/terminal/fault events. Cancellation is forwarded only when explicitly requested.</summary>
public sealed class OperationsViewModel : ObservableObject, IDisposable
{
    private readonly IApplicationApi _api;
    private readonly OperationBoard _board;
    private readonly ApplicationStateCoordinator? _state;
    private readonly OperationsQuery _query;
    private readonly PagedFeed<OperationSummary> _feed;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private Task _inFlightFirst = Task.CompletedTask;
    private object? _appliedPageTag;
    private object? _attachingPageTag;
    private PresentedError? _attachError;
    private long _lastStateReset;
    private bool _hasRequestedLoad;
    private bool _disposed;

    /// <summary>Creates the operations surface over the typed application API and the shared board.
    /// When a state coordinator is supplied, catalog, resync and epoch resets refresh an already
    /// requested list; ordinary revisions are handled by the host cursor and stale-cursor reload.</summary>
    public OperationsViewModel(
        IApplicationApi api,
        OperationBoard board,
        ApplicationStateCoordinator? state = null,
        OperationsQuery? query = null,
        int pageSize = 50)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(board);
        if (pageSize < 1)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        _api = api;
        _board = board;
        _state = state;
        _query = query ?? new OperationsQuery();
        _lastStateReset = state?.ResetVersion ?? 0;
        _feed = new PagedFeed<OperationSummary>(
            LoadPageAsync,
            static summary => summary.OperationId,
            pageSize);
        _feed.Changed += OnFeedChanged;
        _feed.Invalidated += OnFeedInvalidated;
        _board.SessionChanged += OnBoardSessionChanged;
        _board.PromptAvailable += OnBoardPromptAvailable;
        _board.PromptResolved += OnBoardPromptResolved;
        _board.Terminal += OnBoardTerminal;
        _board.Faulted += OnBoardFaulted;
        if (_state is not null)
        {
            _state.CatalogChanged += OnStateCatalogChanged;
            _state.ResyncRequired += OnStateResyncRequired;
            _state.StampChanged += OnStateStampChanged;
        }
    }

    /// <summary>Raised after any observable operations list or board projection state changes.</summary>
    public event Action? Changed;

    /// <summary>Relays a tracked session state change from the shared board.</summary>
    public event Action<OperationSession>? SessionChanged;

    /// <summary>Relays a pending prompt from the shared board.</summary>
    public event Action<OperationSession, PendingPrompt>? PromptAvailable;

    /// <summary>Relays a resolved prompt from the shared board.</summary>
    public event Action<string, string>? PromptResolved;

    /// <summary>Relays a terminal session event from the shared board.</summary>
    public event Action<OperationSession>? Terminal;

    /// <summary>Relays a faulted session event from the shared board.</summary>
    public event Action<OperationSession>? Faulted;

    /// <summary>Shared board whose live sessions this surface exposes.</summary>
    public OperationBoard Board => _board;

    /// <summary>Retained operation summaries from committed query pages, in page order.</summary>
    public IReadOnlyList<OperationSummary> Operations => _feed.Items;

    /// <summary>All sessions retained by the shared board, live and recently terminal.</summary>
    public IReadOnlyList<OperationSession> Sessions => _board.Sessions;

    /// <summary>Sessions currently occupying live watch slots.</summary>
    public IReadOnlyList<OperationSession> ActiveSessions => _board.ActiveSessions;

    /// <summary>Number of occupied live watch slots plus in-flight starts.</summary>
    public int LiveCount => _board.LiveCount;

    /// <summary>Global prompt queue across tracked operations.</summary>
    public PromptQueueViewModel PromptQueue => _board.PromptQueue;

    /// <summary>Whether a first page has been committed for the current page sequence.</summary>
    public bool HasLoaded => _feed.Stamp is not null;

    /// <summary>Whether the first page is currently loading.</summary>
    public bool IsLoading => _feed.IsLoading;

    /// <summary>Whether an additional page is currently loading.</summary>
    public bool IsLoadingMore => _feed.IsLoadingMore;

    /// <summary>Whether a loaded first page is being replaced by a first-page refresh.</summary>
    public bool IsRefreshing => HasLoaded && _feed.IsLoading;

    /// <summary>Whether another page can be requested; false before the first page loads.</summary>
    public bool HasMore => HasLoaded && _feed.HasMore;

    /// <summary>Whether a committed page sequence is loaded with no items, error or loading.</summary>
    public bool IsEmpty =>
        HasLoaded
        && _feed.Items.Count == 0
        && Error is null
        && !_feed.IsLoading
        && !_feed.IsLoadingMore;

    /// <summary>Opaque cursor for the next page, or null when no more pages are known.</summary>
    public string? NextCursor => _feed.NextCursor;

    /// <summary>Stamp of the committed operation page, or null before load/invalidation.</summary>
    public StateStamp? Stamp => _feed.Stamp;

    /// <summary>Last presented query or attach refusal, cleared by a successful reload.</summary>
    public PresentedError? Error => _feed.Error ?? AttachError;

    /// <summary>Last presented refusal while attaching a committed page to the board.</summary>
    public PresentedError? AttachError
    {
        get { lock (_gate) return _attachError; }
    }

    /// <summary>Latest page-attach task started for a committed query page.</summary>
    public Task LastAttach
    {
        get { lock (_gate) return _lastAttach; }
    }

    private Task _lastAttach = Task.CompletedTask;

    /// <summary>Ensures the first page has loaded once. Concurrent callers join the active load;
    /// a previously failed load is retried; an already committed page is not re-read.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task loadTask;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_feed.Stamp is not null)
                return;
            if (_inFlightFirst is { IsCompleted: false })
            {
                loadTask = _inFlightFirst;
            }
            else
            {
                _hasRequestedLoad = true;
                loadTask = BeginFirstLoadLocked(ct);
            }
        }
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forces a fresh first page, replacing any in-flight first-page load. The previous
    /// committed page stays visible until the new page commits; a refusal is exposed in
    /// <see cref="Error"/>. Never cancels host operations.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task loadTask;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _hasRequestedLoad = true;
            loadTask = BeginFirstLoadLocked(ct);
        }
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Loads the next page when one is known. A stale or invalid cursor clears the page
    /// sequence and reloads from the first page instead of surfacing a fatal error.</summary>
    public async Task LoadMoreAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        await _feed.LoadMoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Explicitly forwards cooperative cancellation for a tracked operation to the shared
    /// board. Nothing in this surface or its disposal implicitly cancels operations.</summary>
    public Task<CancelResult> CancelAsync(string operationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            ObjectDisposedException.ThrowIf(_disposed, this);
        return _board.CancelAsync(operationId, ct);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _appliedPageTag = null;
            _attachingPageTag = null;
        }
        _feed.Changed -= OnFeedChanged;
        _feed.Invalidated -= OnFeedInvalidated;
        _board.SessionChanged -= OnBoardSessionChanged;
        _board.PromptAvailable -= OnBoardPromptAvailable;
        _board.PromptResolved -= OnBoardPromptResolved;
        _board.Terminal -= OnBoardTerminal;
        _board.Faulted -= OnBoardFaulted;
        if (_state is not null)
        {
            _state.CatalogChanged -= OnStateCatalogChanged;
            _state.ResyncRequired -= OnStateResyncRequired;
            _state.StampChanged -= OnStateStampChanged;
        }
        _lifetime.CancelSafely();
        _feed.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _lifetime.Dispose();
    }

    private Task<PagedPage<OperationSummary>> LoadPageAsync(
        PageRequest request,
        CancellationToken ct) =>
        LoadPageCoreAsync(request, ct);

    private async Task<PagedPage<OperationSummary>> LoadPageCoreAsync(
        PageRequest request,
        CancellationToken ct)
    {
        var page = await _api.QueryOperationsAsync(_query with { Page = request }, ct)
            .ConfigureAwait(false);
        return new PagedPage<OperationSummary>(page, new CommittedPage(page));
    }

    private Task BeginFirstLoadLocked(CancellationToken ct)
    {
        var placeholder = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inFlightFirst = placeholder.Task;
        _ = CompleteFirstLoadAsync(placeholder, ct);
        return placeholder.Task;
    }

    private async Task CompleteFirstLoadAsync(TaskCompletionSource placeholder, CancellationToken ct)
    {
        try
        {
            await _feed.LoadFirstAsync(ct).ConfigureAwait(false);
            placeholder.TrySetResult();
        }
        catch (OperationCanceledException exception)
        {
            placeholder.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            placeholder.TrySetException(exception);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlightFirst, placeholder.Task))
                    _inFlightFirst = Task.CompletedTask;
            }
        }
    }

    private void OnFeedChanged()
    {
        CommittedPage? attach = null;
        lock (_gate)
        {
            if (_disposed)
                return;
            var tag = _feed.CommittedTag as CommittedPage;
            if (_feed.Stamp is null)
            {
                _appliedPageTag = null;
                _attachingPageTag = null;
            }
            else if (tag is not null
                && !ReferenceEquals(tag, _appliedPageTag)
                && !ReferenceEquals(tag, _attachingPageTag))
            {
                _attachingPageTag = tag;
                attach = tag;
            }
        }
        if (attach is not null)
        {
            var task = AttachCommittedPageAsync(attach, _lifetime.Token);
            lock (_gate)
                _lastAttach = task;
        }
        RaiseChanged();
    }

    private void OnFeedInvalidated()
    {
        lock (_gate)
        {
            _appliedPageTag = null;
            _attachingPageTag = null;
        }
        RaiseChanged();
    }

    private async Task AttachCommittedPageAsync(
        CommittedPage committed,
        CancellationToken ct)
    {
        try
        {
            await _board.AttachExistingAsync(committed.Page, ct).ConfigureAwait(false);
            bool changed = false;
            lock (_gate)
            {
                if (!_disposed && ReferenceEquals(_feed.CommittedTag, committed))
                {
                    _appliedPageTag = committed;
                    _attachError = null;
                    changed = true;
                }
            }
            if (changed)
                RaiseChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            bool changed = false;
            lock (_gate)
            {
                if (!_disposed && ReferenceEquals(_feed.CommittedTag, committed))
                {
                    _attachError = ErrorPresenter.Present(exception);
                    changed = true;
                }
            }
            if (changed)
                RaiseChanged();
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_attachingPageTag, committed))
                    _attachingPageTag = null;
            }
        }
    }

    private void OnStateCatalogChanged(CatalogChangedEvent _) => RefreshForStateReset();

    private void OnStateResyncRequired(ResyncRequiredEvent _) => RefreshForStateReset();

    private void OnStateStampChanged(StateStamp stamp)
    {
        bool refresh;
        lock (_gate)
        {
            if (_disposed || _state is null)
                return;
            refresh = _state.ResetVersion != _lastStateReset
                || (_feed.Stamp is { } loaded && !loaded.SameEpoch(stamp));
        }
        if (refresh)
            RefreshForStateReset();
    }

    private void RefreshForStateReset()
    {
        Task loadTask;
        lock (_gate)
        {
            if (_disposed || _state is null)
                return;
            var reset = _state.ResetVersion;
            if (reset == _lastStateReset)
                return;
            _lastStateReset = reset;
            if (!_hasRequestedLoad)
                return;
            loadTask = BeginFirstLoadLocked(CancellationToken.None);
        }
        _ = ObserveBackgroundLoadAsync(loadTask);
    }

    private static async Task ObserveBackgroundLoadAsync(Task loadTask)
    {
        try
        {
            await loadTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception)
        {
        }
    }

    private void OnBoardSessionChanged(OperationSession session)
    {
        if (IsDisposed())
            return;
        SessionChanged?.Invoke(session);
        RaiseChanged();
    }

    private void OnBoardPromptAvailable(OperationSession session, PendingPrompt prompt)
    {
        if (IsDisposed())
            return;
        PromptAvailable?.Invoke(session, prompt);
        RaiseChanged();
    }

    private void OnBoardPromptResolved(string operationId, string promptId)
    {
        if (IsDisposed())
            return;
        PromptResolved?.Invoke(operationId, promptId);
        RaiseChanged();
    }

    private void OnBoardTerminal(OperationSession session)
    {
        if (IsDisposed())
            return;
        Terminal?.Invoke(session);
        RaiseChanged();
    }

    private void OnBoardFaulted(OperationSession session)
    {
        if (IsDisposed())
            return;
        Faulted?.Invoke(session);
        RaiseChanged();
    }

    private bool IsDisposed()
    {
        lock (_gate)
            return _disposed;
    }

    private void RaiseChanged()
    {
        if (IsDisposed())
            return;
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private sealed class CommittedPage(Page<OperationSummary> page)
    {
        public Page<OperationSummary> Page { get; } = page;
    }
}
