using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows.Input;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>Presentation state for the bundled Sharing management route. Received holds
/// followed profiles plus the quiet paste/browse preview and in-context review; Published holds
/// owned profiles with copy/publish/open/remove. There is no profile creation here and nothing
/// starts automatically: every write follows an explicit user action and host consent.</summary>
public sealed class SharingViewModel : ObservableObject, IDesktopNavigationStatus, IDisposable
{
    private readonly DesktopSurfaceContext _context;
    private readonly IShareGateway _gateway;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, string> _gameItems = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _normalizedGameItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _snapshotItemIds = new(StringComparer.Ordinal);
    private readonly AsyncRelayCommand _refreshCommand;
    private readonly AsyncRelayCommand _previewCommand;
    private readonly AsyncRelayCommand _browseCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _openLibraryCommand;
    private readonly RelayCommand _showReceivedCommand;
    private readonly RelayCommand _showPublishedCommand;
    private readonly RelayCommand _dismissErrorCommand;
    private readonly RelayCommand _dismissNoticeCommand;
    private CancellationTokenSource? _operationCts;
    private bool _disposed;
    private bool _busy;
    private bool _pendingExplicit;
    private string _pendingText = string.Empty;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isPreviewing;
    private string? _loadError;
    private string? _listWarning;
    private bool _selectedPublished;
    private bool _tabInitialized;
    private IReadOnlyList<ShareProfileRow> _received = [];
    private IReadOnlyList<ShareProfileRow> _published = [];
    private ShareProfileRow[] _rows = [];
    private ShareReviewViewModel? _review;
    private string _receivedInput = string.Empty;
    private string? _inputError;
    private string? _errorMessage;
    private string? _noticeMessage;
    private Func<Task<string?>>? _pickOpenFile;
    private Func<string, Task<string?>>? _pickSaveFile;
    private Func<string, Task<bool>>? _copyText;

    internal SharingViewModel(DesktopSurfaceContext context, IShareGateway gateway)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        Title = string.IsNullOrWhiteSpace(context.Surface.Title)
            ? "Sharing"
            : SharingFormatting.CleanName(context.Surface.Title, "Sharing");
        IndexSnapshotItems();

        _refreshCommand = new AsyncRelayCommand(RefreshAsync, () => !_disposed && !IsBusy);
        _previewCommand = new AsyncRelayCommand(PreviewAsync, () => CanPreview);
        _browseCommand = new AsyncRelayCommand(BrowseFileAsync, () => CanBrowse);
        _cancelCommand = new RelayCommand(Cancel, () => !_disposed && CanCancel);
        _openLibraryCommand = new RelayCommand(
            () => _context.OpenLibrary?.Invoke(),
            () => !_disposed && _context.OpenLibrary is not null);
        _showReceivedCommand = new RelayCommand(() => SelectTab(published: false));
        _showPublishedCommand = new RelayCommand(() => SelectTab(published: true));
        _dismissErrorCommand = new RelayCommand(() => ErrorMessage = null, () => HasError);
        _dismissNoticeCommand = new RelayCommand(() => NoticeMessage = null, () => HasNotice);

        _ = LoadInitialAsync();
    }

    /// <summary>Surface title supplied by the module.</summary>
    public string Title { get; }

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <summary>Whether the Received tab is selected.</summary>
    public bool IsReceived => !_selectedPublished;

    /// <summary>Whether the Published ("My shares") tab is selected.</summary>
    public bool IsPublished => _selectedPublished;

    /// <summary>Received tab count text.</summary>
    public string ReceivedCount => _received.Count == 0
        ? string.Empty
        : _received.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Published tab count text.</summary>
    public string PublishedCount => _published.Count == 0
        ? string.Empty
        : _published.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Followed profiles for the Received tab.</summary>
    public IReadOnlyList<ShareProfileRow> ReceivedProfiles => _received;

    /// <summary>Owned profiles for the Published tab.</summary>
    public IReadOnlyList<ShareProfileRow> PublishedProfiles => _published;

    /// <summary>Whether any received profiles are listed.</summary>
    public bool HasReceivedProfiles => _received.Count > 0;

    /// <summary>Whether any published profiles are listed.</summary>
    public bool HasPublishedProfiles => _published.Count > 0;

    /// <summary>Whether the Received empty state should be shown; stays steady while loading
    /// or refreshing so empty hints do not jump when a snapshot settles.</summary>
    public bool ShowReceivedEmpty => !HasLoadError && !HasReceivedProfiles;

    /// <summary>Whether the Published empty state should be shown; stays steady while loading
    /// or refreshing so empty hints do not jump when a snapshot settles.</summary>
    public bool ShowPublishedEmpty => !HasLoadError && !HasPublishedProfiles;

    /// <summary>Sidebar badge with the number of shared profiles, or null when none exist.</summary>
    public object? Badge
    {
        get
        {
            var count = _received.Count + _published.Count;
            return count > 0 ? count.ToString(CultureInfo.InvariantCulture) : null;
        }
    }

    /// <summary>Whether the initial list is loading.</summary>
    public bool IsLoading => _isLoading;

    /// <summary>Whether the list is refreshing.</summary>
    public bool IsRefreshing => _isRefreshing;

    /// <summary>List load failure, or null.</summary>
    public string? LoadError => _loadError;

    /// <summary>Whether the list failed to load.</summary>
    public bool HasLoadError => !string.IsNullOrEmpty(_loadError);

    /// <summary>Non-blocking list warning (partial adapters or records), or null.</summary>
    public string? ListWarning => _listWarning;

    /// <summary>Whether a non-blocking list warning exists.</summary>
    public bool HasListWarning => !string.IsNullOrEmpty(_listWarning);

    /// <summary>Received paste input, two-way bound to the text box.</summary>
    public string ReceivedInput
    {
        get => _receivedInput;
        set
        {
            var incoming = value ?? string.Empty;
            if (incoming.Length > SharingLimits.MaxPastedReference
                || Encoding.UTF8.GetByteCount(incoming) > SharingLimits.MaxPastedBytes)
            {
                // Refuse, never truncate: reset the bound text and explain the file alternative.
                _receivedInput = string.Empty;
                OnPropertyChanged(nameof(ReceivedInput));
                OnPropertyChanged(nameof(HasReceivedInput));
                OnPropertyChanged(nameof(CanPreview));
                SetInputError(OversizedPasteMessage);
                UpdateCommands();
                return;
            }
            if (string.Equals(_receivedInput, incoming, StringComparison.Ordinal))
                return;
            _receivedInput = incoming;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasReceivedInput));
            OnPropertyChanged(nameof(CanPreview));
            if (HasInputError)
                SetInputError(null);
            UpdateCommands();
        }
    }

    /// <summary>Whether the paste field currently has content.</summary>
    public bool HasReceivedInput => !string.IsNullOrWhiteSpace(_receivedInput);

    /// <summary>Whether the Preview action can run.</summary>
    public bool CanPreview => !_disposed && !IsBusy && HasReceivedInput;

    /// <summary>Whether the Browse file action can run.</summary>
    public bool CanBrowse => !_disposed && !IsBusy && _pickOpenFile is not null;

    /// <summary>Inline paste/input error, or null.</summary>
    public string? InputError => _inputError;

    /// <summary>Whether an inline paste/input error is shown.</summary>
    public bool HasInputError => !string.IsNullOrEmpty(_inputError);

    /// <summary>Whether a preview is currently being prepared.</summary>
    public bool IsPreviewing
    {
        get => _isPreviewing;
        private set
        {
            if (_isPreviewing == value)
                return;
            _isPreviewing = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether any own long operation or review import is pending.</summary>
    public bool IsPending => IsBusy;

    /// <summary>Whether the page-level pending row should show for an explicit user action.
    /// Passive initial loading and refresh never show it, and review imports keep their own
    /// pending controls inside the review.</summary>
    public bool ShowPendingAction => !_disposed && _busy && _pendingExplicit;

    /// <summary>Whether a long operation is pending.</summary>
    public bool IsBusy => _busy || (_review?.IsPending ?? false);

    /// <summary>Pending text for the current operation.</summary>
    public string PendingText => _review?.IsPending == true ? _review.PendingText : _pendingText;

    /// <summary>Whether the current pending operation can be cancelled.</summary>
    public bool CanCancel => !_disposed && (_operationCts is not null || _review?.IsPending == true);

    /// <summary>Whether row/input actions may begin now.</summary>
    public bool CanAct => !_disposed && !IsBusy;

    /// <summary>Current in-context or party review, or null.</summary>
    public ShareReviewViewModel? Review => _review;

    /// <summary>Whether a review is shown.</summary>
    public bool ShowReview => _review is not null;

    /// <summary>Last action error, or null.</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            var clean = SharingErrors.Sanitize(value);
            var next = clean.Length == 0 ? null : clean;
            if (string.Equals(_errorMessage, next, StringComparison.Ordinal))
                return;
            _errorMessage = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasError));
            _dismissErrorCommand?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether an action error banner is shown.</summary>
    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Last action notice, or null.</summary>
    public string? NoticeMessage
    {
        get => _noticeMessage;
        private set
        {
            var clean = SharingErrors.Sanitize(value);
            var next = clean.Length == 0 ? null : clean;
            if (string.Equals(_noticeMessage, next, StringComparison.Ordinal))
                return;
            _noticeMessage = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasNotice));
            _dismissNoticeCommand?.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Whether a notice banner is shown.</summary>
    public bool HasNotice => !string.IsNullOrEmpty(_noticeMessage);

    /// <summary>Reloads the profile list from the provider.</summary>
    public ICommand RefreshCommand => _refreshCommand;

    /// <summary>Previews the pasted code or link (never a pasted file path).</summary>
    public ICommand PreviewCommand => _previewCommand;

    /// <summary>Opens the file picker for a .rlshare profile and previews it.</summary>
    public ICommand BrowseFileCommand => _browseCommand;

    /// <summary>Cancels the current pending operation or review import.</summary>
    public ICommand CancelCommand => _cancelCommand;

    /// <summary>Switches to Received.</summary>
    public ICommand ShowReceivedCommand => _showReceivedCommand;

    /// <summary>Switches to Published ("My shares").</summary>
    public ICommand ShowPublishedCommand => _showPublishedCommand;

    /// <summary>Opens the host Library for the Published empty-state call to action.</summary>
    public ICommand OpenLibraryCommand => _openLibraryCommand;

    /// <summary>Dismisses the error banner.</summary>
    public ICommand DismissErrorCommand => _dismissErrorCommand;

    /// <summary>Dismisses the notice banner.</summary>
    public ICommand DismissNoticeCommand => _dismissNoticeCommand;

    private static string OversizedPasteMessage =>
        "This code is too long to paste here. Save it as a .rlshare file and use Browse file.";

    internal void AttachView(
        Func<Task<string?>> pickOpenFile,
        Func<string, Task<string?>> pickSaveFile,
        Func<string, Task<bool>> copyText)
    {
        if (_disposed)
            return;
        _pickOpenFile = pickOpenFile;
        _pickSaveFile = pickSaveFile;
        _copyText = copyText;
        OnPropertyChanged(nameof(CanBrowse));
        UpdateCommands();
    }

    internal void DetachView()
    {
        _pickOpenFile = null;
        _pickSaveFile = null;
        _copyText = null;
        if (_disposed)
            return;
        OnPropertyChanged(nameof(CanBrowse));
        UpdateCommands();
    }

    internal static string NormalizeGameId(string? gameId)
    {
        var value = (gameId ?? string.Empty).Trim();
        return value.StartsWith("eco:", StringComparison.OrdinalIgnoreCase)
            ? value[4..].Trim()
            : value;
    }

    internal void OpenGame(string itemId, string? targetId = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(itemId))
            return;
        if (!string.IsNullOrWhiteSpace(targetId) && _context.OpenGameAtTarget is { } openAtTarget)
        {
            openAtTarget(itemId, targetId);
            return;
        }
        if (_context.OpenGame is { } open)
        {
            open(itemId);
            return;
        }
        _context.OpenGameAtTarget?.Invoke(itemId, targetId);
    }

    private void IndexSnapshotItems()
    {
        foreach (var section in _context.Surface.Sections)
        {
            foreach (var item in section.Items)
            {
                if (string.IsNullOrWhiteSpace(item.Id))
                    continue;
                _snapshotItemIds.Add(item.Id);
                if (string.IsNullOrWhiteSpace(item.GameId))
                    continue;
                var isGameItem = item.Id.StartsWith("sharing.game.", StringComparison.Ordinal);
                if (isGameItem || !_gameItems.ContainsKey(item.GameId))
                    _gameItems[item.GameId] = item.Id;
                var normalized = NormalizeGameId(item.GameId);
                if (normalized.Length > 0 && (isGameItem || !_normalizedGameItems.ContainsKey(normalized)))
                    _normalizedGameItems[normalized] = item.Id;
            }
        }
    }

    private string? ResolveOpenItemId(ShareProfileData profile)
    {
        if (_context.OpenGame is null && _context.OpenGameAtTarget is null)
            return null;
        if (!string.IsNullOrWhiteSpace(profile.OpenItemId)
            && _snapshotItemIds.Contains(profile.OpenItemId))
        {
            return profile.OpenItemId;
        }
        if (string.IsNullOrWhiteSpace(profile.GameId))
            return null;
        if (_gameItems.TryGetValue(profile.GameId, out var exact))
            return exact;
        var normalized = NormalizeGameId(profile.GameId);
        return normalized.Length > 0 && _normalizedGameItems.TryGetValue(normalized, out var equivalent)
            ? equivalent
            : null;
    }

    private async Task LoadInitialAsync()
    {
        if (_disposed)
            return;
        _isLoading = true;
        OnPropertyChanged(nameof(IsLoading));
        NotifyEmptyStates();
        var cts = BeginOperation(string.Empty, explicitAction: false);
        if (cts is null)
        {
            _isLoading = false;
            OnPropertyChanged(nameof(IsLoading));
            NotifyEmptyStates();
            return;
        }
        try
        {
            await LoadCoreAsync(initial: true, cts.Token).ConfigureAwait(true);
        }
        finally
        {
            if (!_disposed)
            {
                _isLoading = false;
                OnPropertyChanged(nameof(IsLoading));
                NotifyEmptyStates();
            }
            EndOperation();
        }
    }

    private async Task RefreshAsync()
    {
        if (_disposed || IsBusy)
            return;
        ClearFeedback();
        var cts = BeginOperation(string.Empty, explicitAction: false);
        if (cts is null)
            return;
        try
        {
            await LoadCoreAsync(initial: false, cts.Token).ConfigureAwait(true);
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task<bool> LoadCoreAsync(bool initial, CancellationToken ct)
    {
        if (!initial)
        {
            _isRefreshing = true;
            OnPropertyChanged(nameof(IsRefreshing));
        }
        try
        {
            var data = await _gateway.ListAsync(ct).ConfigureAwait(true);
            if (_disposed)
                return false;
            ApplyList(data);
            SetLoadError(null);
            SetListWarning(BuildListWarning(data));
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (ShareExchangeException exception)
        {
            if (!_disposed)
                SetLoadError(SharingErrors.Friendly(exception, "Shared profiles could not be loaded."));
            return false;
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            SetLoadError(SharingErrors.Friendly(exception, "Shared profiles could not be loaded."));
            return false;
        }
        finally
        {
            if (!_disposed)
            {
                if (!initial)
                {
                    _isRefreshing = false;
                    OnPropertyChanged(nameof(IsRefreshing));
                }
                NotifyEmptyStates();
                UpdateCommands();
            }
        }
    }

    private static string? BuildListWarning(ShareListData data)
    {
        var parts = new List<string>(3);
        if (data.RecordReadFailed)
            parts.Add("Some shared profile records could not be read.");
        if (data.TargetReadFailed || data.AdapterErrorCount > 0)
            parts.Add(data.AdapterErrorCount > 0
                ? $"{data.AdapterErrorCount} game adapter(s) could not be read; their targets are omitted."
                : "Some game adapters could not be read.");
        if (data.ProfileCount > data.Profiles.Count)
        {
            if (data.Profiles.Count == 0)
            {
                parts.Add(data.ProfileCount == 1
                    ? "1 shared profile exists, but its details are too large to list here. "
                        + "Run rl share list in a terminal to view it."
                    : $"{data.ProfileCount} shared profiles exist, but their details are too large "
                        + "to list here. Run rl share list in a terminal to view them.");
            }
            else
            {
                parts.Add($"Showing {data.Profiles.Count} of {data.ProfileCount} shared profiles; "
                    + "the rest are too large to list here.");
            }
        }
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private void ApplyList(ShareListData data)
    {
        var received = new List<ShareProfileRow>();
        var published = new List<ShareProfileRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in data.Profiles)
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.Id))
                continue;
            if (!seen.Add(profile.Id))
                continue;
            var row = new ShareProfileRow(this, profile, ResolveOpenItemId(profile));
            if (profile.IsOwned)
                published.Add(row);
            else
                received.Add(row);
        }
        _received = received;
        _published = published;
        _rows = [.. received, .. published];

        if (!_tabInitialized)
        {
            _tabInitialized = true;
            _selectedPublished = published.Count > 0 && received.Count == 0;
        }

        OnPropertyChanged(nameof(ReceivedProfiles));
        OnPropertyChanged(nameof(PublishedProfiles));
        OnPropertyChanged(nameof(HasReceivedProfiles));
        OnPropertyChanged(nameof(HasPublishedProfiles));
        OnPropertyChanged(nameof(ReceivedCount));
        OnPropertyChanged(nameof(PublishedCount));
        OnPropertyChanged(nameof(Badge));
        Changed?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(IsReceived));
        OnPropertyChanged(nameof(IsPublished));
        NotifyEmptyStates();
        UpdateCommands();
        foreach (var row in _rows)
            row.RaiseCommandStates();
    }

    private void SelectTab(bool published)
    {
        if (_disposed)
            return;
        _tabInitialized = true;
        if (_selectedPublished == published)
            return;
        _selectedPublished = published;
        OnPropertyChanged(nameof(IsReceived));
        OnPropertyChanged(nameof(IsPublished));
    }

    private string? ValidatePastedInput()
    {
        var text = (_receivedInput ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            SetInputError("Enter a share code or link, or browse for a file.");
            return null;
        }
        if (text.Length > SharingLimits.MaxPastedReference
            || Encoding.UTF8.GetByteCount(text) > SharingLimits.MaxPastedBytes)
        {
            SetInputError(OversizedPasteMessage);
            return null;
        }
        if (text.StartsWith("RLSHARE1:", StringComparison.Ordinal))
            return text;
        if (IsHttpUrl(text))
            return text;
        SetInputError(
            "Enter a share code that starts with RLSHARE1:, or an http(s) link. "
            + "To open a .rlshare file, use Browse file.");
        return null;
    }

    private static bool IsHttpUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private async Task PreviewAsync()
    {
        if (_disposed || IsBusy)
            return;
        ClearFeedback();
        var reference = ValidatePastedInput();
        if (reference is null)
            return;
        var feed = IsHttpUrl(reference);
        await RunPreviewAsync(reference, fromFile: false, feed, clearPasteOnSuccess: true)
            .ConfigureAwait(true);
    }

    private async Task BrowseFileAsync()
    {
        if (_disposed || IsBusy)
            return;
        ClearFeedback();
        var pick = _pickOpenFile;
        if (pick is null)
            return;
        string? path;
        try
        {
            path = await pick().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!_disposed)
                SetInputError("The file picker could not be opened.");
            return;
        }
        if (_disposed || string.IsNullOrWhiteSpace(path))
            return;
        SetInputError(null);
        await RunPreviewAsync(path!, fromFile: true, feed: false, clearPasteOnSuccess: false)
            .ConfigureAwait(true);
    }

    private async Task RunPreviewAsync(
        string reference, bool fromFile, bool feed, bool clearPasteOnSuccess)
    {
        if (_disposed || IsBusy)
            return;
        var pending = fromFile
            ? "Checking file\u2026"
            : feed ? "Checking link\u2026" : "Checking code\u2026";
        var cts = BeginOperation(pending);
        if (cts is null)
            return;
        IsPreviewing = true;
        SetInputError(null);
        SetReview(null);
        try
        {
            var preview = await _gateway.PreviewAsync(reference, fromFile, feed, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            var callbacks = CreateReviewCallbacks(reference, fromFile);
            SetReview(ShareReviewViewModel.FromPreview(preview, callbacks));
            if (clearPasteOnSuccess && _receivedInput.Length > 0)
                ReceivedInput = string.Empty;
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user or declined in a host consent prompt; no error banner.
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            if (ShareExchangeException.IsMissingModule(exception.Code) || exception.ManageModules)
            {
                var callbacks = CreateReviewCallbacks(reference, fromFile);
                SetReview(ShareReviewViewModel.CreateBlocked(
                    exception.GameName,
                    SharingErrors.Friendly(exception, "This profile needs a game module that is not installed."),
                    callbacks));
            }
            else
            {
                SetInputError(SharingErrors.Friendly(exception, "The profile could not be previewed."));
            }
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            SetInputError(SharingErrors.Friendly(exception, "The profile could not be previewed."));
        }
        finally
        {
            if (!_disposed)
                IsPreviewing = false;
            EndOperation();
        }
    }

    private ShareReviewCallbacks CreateReviewCallbacks(string reference, bool fromFile) =>
        new(
            ImportAsync: (review, ct) => ImportFromReviewAsync(reference, fromFile, review, ct),
            Dismissed: () => SetReview(null),
            OpenModules: _context.OpenModules);

    private async Task ImportFromReviewAsync(
        string reference, bool fromFile, ShareReviewViewModel review, CancellationToken ct)
    {
        var request = new ShareImportRequest(
            Reference: reference,
            FromFile: fromFile,
            PlanId: review.PlanId,
            RevisionId: review.RevisionId,
            Follow: review.Follow && review.CanFollow,
            AutoApply: review.AutoApply && review.Follow && review.CanFollow,
            IncludeUserData: review.CanIncludeUserData && review.IncludeUserData,
            // No import control exposes preserve-local-additions yet; omitting follows the
            // stored choice and keeps preview/import plans identical. Card toggles use
            // setKeepLocalExtras explicitly.
            PreserveLocalAdditions: null,
            SourcePrefixes: review.SourcePrefixes);
        ShareImportData result;
        try
        {
            result = await _gateway.ImportAsync(request, ct).ConfigureAwait(true);
        }
        catch (ShareExchangeException exception) when (exception.Code == "surface.stale-revision")
        {
            await ReloadAfterStaleAsync().ConfigureAwait(true);
            throw;
        }
        if (_disposed)
            return;
        await FinishImportAsync(result).ConfigureAwait(true);
    }

    private async Task FinishImportAsync(ShareImportData result)
    {
        var importedName = result.Profile is { Name.Length: > 0 } imported
            ? imported.Name
            : null;
        var name = SharingFormatting.CleanName(importedName, "profile");
        var revision = result.Profile?.RevisionNumber ?? 0;
        var notice = new StringBuilder();
        if (result.Updated)
        {
            notice.Append("Updated \"").Append(name).Append('"');
            notice.Append(revision > 0
                ? $" to revision {revision}."
                : ".");
        }
        else
        {
            notice.Append("Imported \"").Append(name).Append('"');
            notice.Append(revision > 0
                ? $" (revision {revision})."
                : ".");
        }
        foreach (var warning in result.Warnings)
        {
            var clean = SharingErrors.Sanitize(warning);
            if (clean.Length > 0)
                notice.Append(' ').Append(clean);
        }
        var summary = notice.ToString();
        await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
        if (_disposed)
            return;
        SetReview(null);
        ClearInputError();
        ErrorMessage = null;
        NoticeMessage = summary;
    }

    internal async Task SyncAsync(ShareProfileRow row)
    {
        if (_disposed || !CanAct)
            return;
        ClearFeedback();
        var cts = BeginOperation(StatusLabel("Syncing", row.Name));
        if (cts is null)
            return;
        try
        {
            var sync = await _gateway.SyncAsync(row.ItemId, row.ProfileId, row.WriteRevision, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            if (IsStale(sync.ErrorCode))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
            else
                await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
            if (_disposed)
                return;
            var failure = DescribeSyncFailure(row.Name, sync);
            if (failure is not null)
                ErrorMessage = failure;
            else
                NoticeMessage = DescribeSyncSuccess(row.Name, sync);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user or declined in a host consent prompt; no error banner.
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            ErrorMessage = SharingErrors.Friendly(exception, "The profile could not be synced.");
            if (IsStale(exception.Code))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            ErrorMessage = SharingErrors.Friendly(exception, "The profile could not be synced.");
        }
        finally
        {
            EndOperation();
        }
    }

    internal async Task CopyCodeAsync(ShareProfileRow row)
    {
        if (_disposed || !CanAct || !row.IsOwned)
            return;
        ClearFeedback();
        var cts = BeginOperation("Preparing share code\u2026");
        if (cts is null)
            return;
        string? code = null;
        try
        {
            code = await _gateway.CodeAsync(row.ItemId, row.ProfileId, cts.Token).ConfigureAwait(true);
            if (_disposed)
                return;
            if (string.IsNullOrEmpty(code))
            {
                ErrorMessage = "No share code was returned for this profile.";
                return;
            }
            var copy = _copyText;
            if (copy is null)
            {
                ErrorMessage = "Copy is not available in this view.";
                return;
            }
            bool copied;
            try
            {
                copied = await copy(code).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                copied = false;
            }
            code = null;
            if (_disposed)
                return;
            if (!copied)
            {
                ErrorMessage = "The share code could not be copied to the clipboard.";
                return;
            }
            NoticeMessage = "Share code copied to the clipboard.";
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user or declined in a host consent prompt; no error banner.
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            ErrorMessage = SharingErrors.Friendly(exception, "The share code could not be prepared.");
            if (exception.Code is "surface.stale-revision" or "surface.item-not-found")
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            ErrorMessage = SharingErrors.Friendly(exception, "The share code could not be prepared.");
        }
        finally
        {
            code = null;
            EndOperation();
        }
    }

    internal async Task PublishAsync(ShareProfileRow row)
    {
        if (_disposed || !CanAct || !row.IsOwned)
            return;
        ClearFeedback();
        var update = row.CanPublishAgain;
        string? destination = null;
        if (!update)
        {
            var pick = _pickSaveFile;
            if (pick is null)
            {
                ErrorMessage = "Publishing to a file is not available in this view.";
                return;
            }
            string? picked;
            try
            {
                picked = await pick(SharingFormatting.SuggestFileName(row.Name))
                    .ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (!_disposed)
                    ErrorMessage = "The save dialog could not be opened.";
                return;
            }
            if (_disposed || string.IsNullOrWhiteSpace(picked))
                return;
            destination = picked;
            if (string.IsNullOrEmpty(Path.GetExtension(destination)))
                destination += ".rlshare";
        }
        if (_disposed || IsBusy)
            return;
        var cts = BeginOperation(update ? "Updating published profile\u2026" : "Publishing profile\u2026");
        if (cts is null)
            return;
        try
        {
            var result = await _gateway.PublishAsync(
                row.ItemId, row.ProfileId, row.WriteRevision, update, destination, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
            if (_disposed)
                return;
            var path = string.IsNullOrWhiteSpace(result.Path)
                ? destination ?? string.Empty
                : SharingErrors.Sanitize(result.Path);
            var verb = update ? "updated" : "published";
            var prefix = result.Refreshed ? "Captured current local changes and " : string.Empty;
            NoticeMessage = path.Length > 0
                ? $"{prefix}{verb} \"{row.Name}\" as {path}."
                : $"{prefix}{verb} \"{row.Name}\".";
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user or declined in a host consent prompt; no error banner.
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            ErrorMessage = SharingErrors.Friendly(exception, "The profile could not be published.");
            if (IsStale(exception.Code))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            ErrorMessage = SharingErrors.Friendly(exception, "The profile could not be published.");
        }
        finally
        {
            EndOperation();
        }
    }

    internal async Task RemoveAsync(ShareProfileRow row)
    {
        if (_disposed || !CanAct || !row.CanRemove)
            return;
        ClearFeedback();
        var cts = BeginOperation(StatusLabel("Removing", row.Name));
        if (cts is null)
            return;
        try
        {
            await _gateway.RemoveAsync(row.ItemId, row.ProfileId, row.WriteRevision, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
            if (_disposed)
                return;
            NoticeMessage = $"Removed \"{row.Name}\". The local game target was left untouched.";
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user or declined in a host consent prompt; no error banner.
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            ErrorMessage = SharingErrors.Friendly(exception, "The shared profile could not be removed.");
            if (IsStale(exception.Code))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            ErrorMessage = SharingErrors.Friendly(exception, "The shared profile could not be removed.");
        }
        finally
        {
            EndOperation();
        }
    }

    internal async Task SetAutoApplyAsync(ShareProfileRow row, bool enabled)
    {
        if (_disposed)
            return;
        if (!CanAct || !row.IsTracked)
        {
            row.RevertAutoApply(!enabled);
            return;
        }
        ClearFeedback();
        var cts = BeginOperation(enabled
            ? $"Enabling auto-apply for \"{row.Name}\"\u2026"
            : $"Disabling auto-apply for \"{row.Name}\"\u2026");
        if (cts is null)
        {
            row.RevertAutoApply(!enabled);
            return;
        }
        try
        {
            await _gateway.SetAutoApplyAsync(
                    row.ItemId, row.ProfileId, row.WriteRevision, enabled, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
            if (_disposed)
                return;
            NoticeMessage = enabled
                ? $"Auto-apply is on for \"{row.Name}\"."
                : $"Auto-apply is off for \"{row.Name}\".";
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
                row.RevertAutoApply(!enabled);
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            row.RevertAutoApply(!enabled);
            ErrorMessage = SharingErrors.Friendly(exception, "Auto-apply could not be changed.");
            if (IsStale(exception.Code))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            row.RevertAutoApply(!enabled);
            ErrorMessage = SharingErrors.Friendly(exception, "Auto-apply could not be changed.");
        }
        finally
        {
            EndOperation();
        }
    }

    internal async Task SetKeepLocalExtrasAsync(ShareProfileRow row, bool enabled)
    {
        if (_disposed)
            return;
        if (!CanAct || !row.SupportsLocalExtras)
        {
            row.RevertKeepLocalExtras(!enabled);
            return;
        }
        ClearFeedback();
        var cts = BeginOperation(enabled
            ? $"Keeping local extras for \"{row.Name}\"\u2026"
            : $"Stopping local extras for \"{row.Name}\"\u2026");
        if (cts is null)
        {
            row.RevertKeepLocalExtras(!enabled);
            return;
        }
        try
        {
            await _gateway.SetKeepLocalExtrasAsync(
                    row.ItemId, row.ProfileId, row.WriteRevision, enabled, cts.Token)
                .ConfigureAwait(true);
            if (_disposed)
                return;
            await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
            if (_disposed)
                return;
            NoticeMessage = enabled
                ? $"Local extras are preserved for \"{row.Name}\"."
                : $"Local extras are no longer preserved for \"{row.Name}\".";
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
                row.RevertKeepLocalExtras(!enabled);
        }
        catch (ShareExchangeException exception)
        {
            if (_disposed)
                return;
            row.RevertKeepLocalExtras(!enabled);
            ErrorMessage = SharingErrors.Friendly(exception, "Keep local extras could not be changed.");
            if (IsStale(exception.Code))
                await ReloadAfterStaleAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            row.RevertKeepLocalExtras(!enabled);
            ErrorMessage = SharingErrors.Friendly(exception, "Keep local extras could not be changed.");
        }
        finally
        {
            EndOperation();
        }
    }

    private static string StatusLabel(string verb, string name) => $"{verb} \"{name}\"\u2026";

    private static bool IsStale(string? code) => code == "surface.stale-revision";

    private async Task ReloadAfterStaleAsync()
    {
        if (_disposed)
            return;
        try
        {
            await LoadCoreAsync(initial: false, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    private static string? DescribeSyncFailure(string name, ShareSyncData sync)
    {
        var status = (sync.Status ?? string.Empty).Trim().ToLowerInvariant();
        var failed = sync.ErrorCode is { Length: > 0 }
            || sync.Blocked
            || status is "failed" or "local-changes" or "consent-required" or "feed-older"
                or "revision-conflict" or "update-available" or "check-only";
        if (!failed)
            return null;
        var detail = SharingErrors.Sanitize(sync.Detail);
        if (detail.Length > 0)
            return detail;
        if (sync.ErrorCode is { Length: > 0 } code)
            return ShareExchangeException.DefaultMessage(code);
        return status switch
        {
            "local-changes" => ShareExchangeException.DefaultMessage("share.local-changes"),
            "consent-required" =>
                "The newer revision declares new sources. Preview the profile again to review them.",
            "feed-older" => ShareExchangeException.DefaultMessage("share.feed-older"),
            "revision-conflict" => ShareExchangeException.DefaultMessage("share.revision-conflict"),
            "update-available" =>
                $"A newer revision is available for \"{name}\". Sync it to apply.",
            "check-only" => $"A newer revision is available for \"{name}\".",
            _ => "The profile could not be synced. The previous state was kept.",
        };
    }

    private static string DescribeSyncSuccess(string name, ShareSyncData sync)
    {
        var status = (sync.Status ?? string.Empty).Trim().ToLowerInvariant();
        var revision = sync.Profile?.RevisionNumber ?? 0;
        return status switch
        {
            "updated" => revision > 0
                ? $"Synced \"{name}\" to revision {revision}."
                : $"Synced \"{name}\".",
            "current" => $"\"{name}\" is already up to date.",
            "pinned" => $"\"{name}\" is a pinned snapshot; there is no feed to sync.",
            _ => SharingErrors.Sanitize(sync.Detail) is { Length: > 0 } detail
                ? detail
                : $"Synced \"{name}\".",
        };
    }

    private CancellationTokenSource? BeginOperation(string pendingText, bool explicitAction = true)
    {
        if (_disposed || _busy)
            return null;
        _busy = true;
        _pendingExplicit = explicitAction;
        _pendingText = explicitAction ? pendingText : string.Empty;
        _operationCts?.Dispose();
        _operationCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        NotifyBusyChanged();
        return _operationCts;
    }

    private void EndOperation()
    {
        if (!_busy)
            return;
        _busy = false;
        _pendingExplicit = false;
        _pendingText = string.Empty;
        _operationCts?.Dispose();
        _operationCts = null;
        if (!_disposed)
            NotifyBusyChanged();
    }

    private void NotifyBusyChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(ShowPendingAction));
        OnPropertyChanged(nameof(PendingText));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanAct));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanBrowse));
        UpdateCommands();
        foreach (var row in _rows)
            row.NotifyAvailabilityChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateCommands()
    {
        _refreshCommand.RaiseCanExecuteChanged();
        _previewCommand.RaiseCanExecuteChanged();
        _browseCommand.RaiseCanExecuteChanged();
        _cancelCommand.RaiseCanExecuteChanged();
        _openLibraryCommand.RaiseCanExecuteChanged();
        _dismissErrorCommand?.RaiseCanExecuteChanged();
        _dismissNoticeCommand?.RaiseCanExecuteChanged();
    }

    private void Cancel()
    {
        if (_disposed)
            return;
        if (_review?.IsPending == true)
        {
            _review.CancelForHost();
            return;
        }
        try
        {
            _operationCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void SetReview(ShareReviewViewModel? review)
    {
        if (ReferenceEquals(_review, review))
            return;
        var previous = _review;
        if (previous is not null)
        {
            previous.PropertyChanged -= OnReviewPropertyChanged;
            previous.CancelForHost();
            previous.Dispose();
        }
        _review = review;
        if (review is not null)
            review.PropertyChanged += OnReviewPropertyChanged;
        OnPropertyChanged(nameof(Review));
        OnPropertyChanged(nameof(ShowReview));
        NotifyBusyChanged();
    }

    private void OnReviewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _review))
            return;
        if (e.PropertyName is nameof(ShareReviewViewModel.IsPending)
            or nameof(ShareReviewViewModel.PendingText)
            or nameof(ShareReviewViewModel.IsImporting)
            or nameof(ShareReviewViewModel.CanImport))
        {
            NotifyBusyChanged();
        }
    }

    private void SetInputError(string? message)
    {
        var clean = SharingErrors.Sanitize(message);
        var next = clean.Length == 0 ? null : clean;
        if (string.Equals(_inputError, next, StringComparison.Ordinal))
            return;
        _inputError = next;
        OnPropertyChanged(nameof(InputError));
        OnPropertyChanged(nameof(HasInputError));
    }

    private void ClearInputError() => SetInputError(null);

    private void ClearFeedback()
    {
        ErrorMessage = null;
        NoticeMessage = null;
    }

    private void SetLoadError(string? message)
    {
        var clean = SharingErrors.Sanitize(message);
        var next = clean.Length == 0 ? null : clean;
        if (string.Equals(_loadError, next, StringComparison.Ordinal))
            return;
        _loadError = next;
        OnPropertyChanged(nameof(LoadError));
        OnPropertyChanged(nameof(HasLoadError));
        NotifyEmptyStates();
    }

    private void SetListWarning(string? message)
    {
        var clean = SharingErrors.Sanitize(message);
        var next = clean.Length == 0 ? null : clean;
        if (string.Equals(_listWarning, next, StringComparison.Ordinal))
            return;
        _listWarning = next;
        OnPropertyChanged(nameof(ListWarning));
        OnPropertyChanged(nameof(HasListWarning));
    }

    private void NotifyEmptyStates()
    {
        OnPropertyChanged(nameof(ShowReceivedEmpty));
        OnPropertyChanged(nameof(ShowPublishedEmpty));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            if (!_lifetime.IsCancellationRequested)
                _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        var review = _review;
        _review = null;
        if (review is not null)
        {
            review.PropertyChanged -= OnReviewPropertyChanged;
            review.CancelForHost();
            review.Dispose();
        }
        _operationCts?.Cancel();
        _pickOpenFile = null;
        _pickSaveFile = null;
        _copyText = null;
        _received = [];
        _published = [];
        _rows = [];
        _lifetime.Dispose();
    }
}
