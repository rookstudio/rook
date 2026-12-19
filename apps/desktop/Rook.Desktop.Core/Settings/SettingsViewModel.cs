using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Settings;

/// <summary>Toolkit-neutral read-only settings and local identity surface over the typed settings
/// API. It loads the effective settings snapshot and local identity, preserves the last committed
/// pair across refresh failure, exposes individual setting lookup, and invalidates/reloads on
/// matching domain, catalog, resync and daemon epoch changes. Writes stay in the consent-gated
/// action surface.</summary>
public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly IReadOnlyList<string> SettingsDomains = ["settings", "identity"];

    private readonly IApplicationApi _api;
    private readonly ApplicationStateCoordinator? _state;
    private readonly object _gate = new();
    private SettingsSnapshot? _snapshot;
    private StateStamp? _stamp;
    private LocalIdentity? _identity;
    private readonly Dictionary<string, SettingView> _settingOverrides = new(StringComparer.Ordinal);
    private PresentedError? _error;
    private long _generation;
    private long _snapshotVersion;
    private long _lastResetVersion;
    private CancellationTokenSource? _loadCts;
    private TaskCompletionSource? _loadCompletion;
    private Task _activeLoad = Task.CompletedTask;
    private bool _isLoading;
    private bool _hasLoaded;
    private bool _disposed;

    /// <summary>Creates the settings read surface over the typed application API. Supplying a state
    /// coordinator binds invalidation to matching settings/identity domain events, catalog and
    /// resync resets, and daemon epoch changes.</summary>
    public SettingsViewModel(
        IApplicationApi api,
        ApplicationStateCoordinator? state = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        _state = state;
        _lastResetVersion = state?.ResetVersion ?? -1;
        if (state is not null)
        {
            state.DomainInvalidated += OnDomainInvalidated;
            state.CatalogChanged += OnCatalogChanged;
            state.ResyncRequired += OnResyncRequired;
            state.StampChanged += OnStampChanged;
        }
    }

    /// <summary>Raised after any observable settings or identity surface state changes.</summary>
    public event Action? Changed;

    /// <summary>Last committed host settings snapshot, or null before load or after invalidation.</summary>
    public SettingsSnapshot? Snapshot
    {
        get { lock (_gate) return _snapshot; }
    }

    /// <summary>Committed effective settings in host order, with single-setting refreshes applied.</summary>
    public IReadOnlyList<SettingView> Settings
    {
        get
        {
            lock (_gate)
            {
                if (_snapshot is null)
                    return [];
                if (_settingOverrides.Count == 0)
                    return _snapshot.Settings;
                var merged = new List<SettingView>(_snapshot.Settings.Count + _settingOverrides.Count);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var setting in _snapshot.Settings)
                {
                    seen.Add(setting.Key);
                    merged.Add(_settingOverrides.TryGetValue(setting.Key, out var updated)
                        ? updated
                        : setting);
                }
                foreach (var (key, setting) in _settingOverrides)
                {
                    if (seen.Add(key))
                        merged.Add(setting);
                }
                return merged.ToArray();
            }
        }
    }

    /// <summary>Committed local identity, or null before first use or before load.</summary>
    public LocalIdentity? Identity
    {
        get { lock (_gate) return _identity; }
    }

    /// <summary>Last presented load or single-setting refresh error, cleared by a new refresh.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Whether the settings snapshot and identity read have completed for the current stamp.</summary>
    public bool HasLoaded
    {
        get { lock (_gate) return _hasLoaded; }
    }

    /// <summary>Whether a settings/identity load is currently in flight.</summary>
    public bool IsLoading
    {
        get { lock (_gate) return _isLoading; }
    }

    /// <summary>Whether a loaded snapshot is being refreshed.</summary>
    public bool IsRefreshing => HasLoaded && IsLoading;

    /// <summary>Whether a committed snapshot has no settings, error or in-flight load.</summary>
    public bool IsEmpty =>
        HasLoaded
        && Settings.Count == 0
        && Error is null
        && !IsLoading;

    /// <summary>Catalog generation carried by the committed settings snapshot.</summary>
    public string? CatalogGeneration
    {
        get { lock (_gate) return _snapshot?.CatalogGeneration; }
    }

    /// <summary>State revision carried by the committed settings snapshot.</summary>
    public long? StateRevision
    {
        get { lock (_gate) return _snapshot?.StateRevision; }
    }

    /// <summary>Daemon boot epoch carried by the committed settings snapshot.</summary>
    public string? DaemonEpoch
    {
        get { lock (_gate) return _snapshot?.DaemonEpoch; }
    }

    /// <summary>Finds a committed effective setting by key, or null when absent.</summary>
    public SettingView? FindSetting(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            if (_snapshot is null)
                return null;
            if (_settingOverrides.TryGetValue(key, out var updated))
                return updated;
            return _snapshot.Settings.FirstOrDefault(setting =>
                string.Equals(setting.Key, key, StringComparison.Ordinal));
        }
    }

    /// <summary>Loads the settings snapshot and local identity once. Concurrent callers join the
    /// active load; a previous failure is retried; an already committed pair is not re-read.</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task loadTask;
        PendingLoad? started = null;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_hasLoaded)
                return;
            if (_loadCompletion is { Task.IsCompleted: false })
            {
                loadTask = _activeLoad;
            }
            else
            {
                started = PrepareLoadLocked(ct);
                loadTask = started.Value.Completion.Task;
            }
        }
        if (started is { } pending)
            Launch(pending);
        await loadTask.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Forces a fresh settings snapshot and identity read, replacing any in-flight load.
    /// A failure preserves the last committed pair and exposes the presented error.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        PendingLoad pending;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            pending = PrepareLoadLocked(ct);
        }
        Launch(pending);
        await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads one setting by key through the typed single-setting query and merges it into
    /// the committed snapshot when loaded. A refusal is presented in <see cref="Error"/>.</summary>
    public async Task<SettingView?> RefreshSettingAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ct.ThrowIfCancellationRequested();
        long generation;
        long snapshotVersion;
        StateStamp? snapshotStamp;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            generation = _generation;
            snapshotVersion = _snapshotVersion;
            snapshotStamp = _stamp;
        }
        try
        {
            var setting = await _api.GetSettingAsync(key, ct).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed
                    || generation != _generation
                    || snapshotVersion != _snapshotVersion
                    || snapshotStamp != _stamp)
                {
                    return null;
                }
                var changed = _error is not null
                    || (_hasLoaded && _snapshot is not null && _stamp is not null);
                _error = null;
                if (_hasLoaded && _snapshot is not null && _stamp is not null)
                    _settingOverrides[key] = setting;
                if (!changed)
                    return setting;
            }
            RaiseChanged();
            return setting;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            bool changed = false;
            lock (_gate)
            {
                if (!_disposed
                    && generation == _generation
                    && snapshotVersion == _snapshotVersion
                    && snapshotStamp == _stamp)
                {
                    _error = ErrorPresenter.Present(exception);
                    changed = true;
                }
            }
            if (changed)
                RaiseChanged();
            return null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        TaskCompletionSource? completion;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _generation++;
            cts = _loadCts;
            completion = _loadCompletion;
            _loadCts = null;
            _loadCompletion = null;
            _activeLoad = Task.CompletedTask;
            _isLoading = false;
            _hasLoaded = false;
            _snapshot = null;
            _stamp = null;
            _identity = null;
            _settingOverrides.Clear();
            _error = null;
        }
        if (_state is not null)
        {
            _state.DomainInvalidated -= OnDomainInvalidated;
            _state.CatalogChanged -= OnCatalogChanged;
            _state.ResyncRequired -= OnResyncRequired;
            _state.StampChanged -= OnStampChanged;
        }
        cts.CancelSafely();
        completion?.TrySetResult();
    }

    private PendingLoad PrepareLoadLocked(CancellationToken ct)
    {
        _loadCts.CancelSafely();
        _loadCts?.Dispose();
        _generation++;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loadCts = cts;
        _loadCompletion = completion;
        _activeLoad = completion.Task;
        _isLoading = true;
        _error = null;
        return new PendingLoad(
            _generation,
            cts,
            completion,
            _state?.ResetVersion ?? 0);
    }

    private void Launch(PendingLoad pending)
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
        _ = ExecuteLoadAsync(pending);
    }

    private async Task ExecuteLoadAsync(PendingLoad pending)
    {
        var token = pending.Cts.Token;
        var canceled = false;
        Exception? failure = null;
        try
        {
            var resetVersion = pending.ResetVersion;
            for (var attempt = 0; ; attempt++)
            {
                var loaded = await LoadCoreAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var outcome = Commit(
                    pending.Generation,
                    resetVersion,
                    loaded.Snapshot,
                    loaded.Identity);
                if (outcome != CommitOutcome.StaleReset)
                    break;
                if (attempt >= 2)
                {
                    throw new ApiException(new ApiError(
                        DesktopErrorCodes.StateStale,
                        "Settings state changed while loading; retry the request."));
                }
                resetVersion = _state?.ResetVersion ?? resetVersion;
                token.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        var current = CompleteLoad(pending, failure, canceled);
        pending.Cts.Dispose();
        if (canceled)
        {
            if (current)
                pending.Completion.TrySetCanceled(CancellationToken.None);
            else
                pending.Completion.TrySetResult();
        }
        else
        {
            pending.Completion.TrySetResult();
        }
    }

    private async Task<(SettingsSnapshot Snapshot, LocalIdentity? Identity)> LoadCoreAsync(
        CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var snapshot = await _api.GetSettingsAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                ValidateSnapshotStamp(snapshot);
                var identity = await _api.GetLocalIdentityAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                ValidateSnapshotStamp(snapshot);
                return (snapshot, identity);
            }
            catch (ApiException exception) when (
                exception.Error.Code == ApiErrorCodes.StaleCursor
                && attempt < 2)
            {
            }
        }
    }

    private void ValidateSnapshotStamp(SettingsSnapshot snapshot)
    {
        if (_state?.CurrentStamp is not { } current)
            return;
        var stamp = new StateStamp(
            snapshot.CatalogGeneration,
            snapshot.StateRevision,
            snapshot.DaemonEpoch);
        if (!stamp.SameEpoch(current) || stamp.Revision < current.Revision)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.StaleCursor,
                "The settings snapshot belongs to a stale catalog generation, daemon epoch or state revision."));
        }
    }

    private CommitOutcome Commit(
        long generation,
        long resetVersion,
        SettingsSnapshot snapshot,
        LocalIdentity? identity)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_disposed || generation != _generation)
                return CommitOutcome.Superseded;
            if (_state is not null && resetVersion != _state.ResetVersion)
                return CommitOutcome.StaleReset;
            _snapshot = snapshot;
            _stamp = new StateStamp(
                snapshot.CatalogGeneration,
                snapshot.StateRevision,
                snapshot.DaemonEpoch);
            _identity = identity;
            _settingOverrides.Clear();
            _hasLoaded = true;
            _isLoading = false;
            _error = null;
            _lastResetVersion = _state?.ResetVersion ?? _lastResetVersion;
            _snapshotVersion++;
            changed = true;
        }
        if (changed)
            RaiseChanged();
        return CommitOutcome.Committed;
    }

    private bool CompleteLoad(PendingLoad pending, Exception? failure, bool canceled)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed
                && pending.Generation == _generation
                && ReferenceEquals(_loadCompletion, pending.Completion);
            if (current)
            {
                if (failure is not null)
                {
                    _error = ErrorPresenter.Present(failure);
                    _isLoading = false;
                }
                else if (canceled)
                {
                    _isLoading = false;
                }
                _loadCts = null;
                _loadCompletion = null;
                _activeLoad = Task.CompletedTask;
            }
        }
        if (current && (failure is not null || canceled))
            RaiseChanged();
        return current;
    }

    private void OnDomainInvalidated(DomainChangedEvent change)
    {
        if (SettingsDomains.Any(domain => string.Equals(domain, change.Domain, StringComparison.Ordinal)))
            InvalidateFromState(dedupeReset: false);
    }

    private void OnCatalogChanged(CatalogChangedEvent _) => InvalidateFromState(dedupeReset: true);

    private void OnResyncRequired(ResyncRequiredEvent _) => InvalidateFromState(dedupeReset: true);

    private void OnStampChanged(StateStamp stamp)
    {
        bool resetChanged;
        bool epochMismatch;
        bool loaded;
        lock (_gate)
        {
            if (_disposed)
                return;
            resetChanged = _state is not null && _state.ResetVersion != _lastResetVersion;
            epochMismatch = _stamp is { } loadedStamp && !loadedStamp.SameEpoch(stamp);
            loaded = _hasLoaded;
        }
        if (resetChanged)
            InvalidateFromState(dedupeReset: true);
        else if (epochMismatch)
            InvalidateFromState(dedupeReset: false);
        else if (loaded)
            RaiseChanged();
    }

    private void InvalidateFromState(bool dedupeReset)
    {
        PendingLoad? reload = null;
        bool changed = false;
        lock (_gate)
        {
            if (_disposed)
                return;
            if (dedupeReset && _state is not null)
            {
                var resetVersion = _state.ResetVersion;
                if (_lastResetVersion == resetVersion)
                    return;
                _lastResetVersion = resetVersion;
            }
            _snapshotVersion++;
            if (_hasLoaded
                || _snapshot is not null
                || _loadCompletion is { Task.IsCompleted: false }
                || _isLoading
                || _loadCts is not null)
            {
                _loadCts.CancelSafely();
                _loadCts?.Dispose();
                _snapshot = null;
                _stamp = null;
                _identity = null;
                _settingOverrides.Clear();
                _hasLoaded = false;
                _isLoading = false;
                _error = null;
                _loadCts = null;
                _loadCompletion = null;
                _activeLoad = Task.CompletedTask;
                changed = true;
                reload = PrepareLoadLocked(CancellationToken.None);
                _snapshotVersion++;
            }
            else if (_error is not null)
            {
                _error = null;
                changed = true;
                reload = PrepareLoadLocked(CancellationToken.None);
                _snapshotVersion++;
            }
        }
        if (changed)
            RaiseChanged();
        if (reload is { } pending)
            Launch(pending);
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    private enum CommitOutcome
    {
        Committed,
        StaleReset,
        Superseded,
    }

    private readonly record struct PendingLoad(
        long Generation,
        CancellationTokenSource Cts,
        TaskCompletionSource Completion,
        long ResetVersion);
}
