using System.Globalization;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>One outside source shown in the import review.</summary>
public sealed record ShareReviewSourceRow(string Kind, string Prefix, string Purpose)
{
    /// <summary>Single display line: prefix with its stated purpose.</summary>
    public string Line => SharingFormatting.SourceLine(new ShareSourceData(Kind, Prefix, Purpose));
}

/// <summary>One per-file change row in the import review.</summary>
public sealed record ShareReviewFileRow(
    string Id,
    string Change,
    string Name,
    string? Version,
    long Size,
    bool Required,
    bool Trusted,
    string? Reason)
{
    /// <summary>Human change verb: Add, Update, Remove or Keep.</summary>
    public string ChangeLabel => SharingFormatting.ChangeVerb(Change);

    /// <summary>Formatted size, or empty when unknown.</summary>
    public string SizeText => Size > 0 ? SharingFormatting.Bytes(Size) : string.Empty;

    /// <summary>Whether a version is present.</summary>
    public bool HasVersion => !string.IsNullOrWhiteSpace(Version);

    /// <summary>Whether a reason is present.</summary>
    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);

    /// <summary>Stable change-kind booleans for styling.</summary>
    public bool IsAdd => string.Equals(Change, "add", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc cref="IsAdd" />
    public bool IsUpdate => string.Equals(Change, "update", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc cref="IsAdd" />
    public bool IsRemove => string.Equals(Change, "remove", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc cref="IsAdd" />
    public bool IsKeep => string.Equals(Change, "keep", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Host-supplied actions for one review instance. The same review view model serves
/// normal inline sharing and the Netplay party consent flow.</summary>
internal sealed record ShareReviewCallbacks(
    Func<ShareReviewViewModel, CancellationToken, Task> ImportAsync,
    Action Dismissed,
    Action? OpenModules);

/// <summary>Reviewed import decision: exact preview plan, sources, optional follow/auto and
/// explicit local user-data consent. Nothing is written until the user activates Import.</summary>
public sealed class ShareReviewViewModel : ObservableObject, IDisposable
{
    private ShareReviewCallbacks? _callbacks;
    private CancellationTokenSource? _importCts;
    private bool _disposed;
    private bool _canApply;
    private bool _isBlocked;
    private bool _manageModules;
    private bool _canFollow;
    private bool _follow;
    private bool _autoApply;
    private bool _canIncludeUserData;
    private bool _includeUserData;
    private bool _canPreserveLocalAdditions;
    private bool _preserveLocalAdditions;
    private bool _isImporting;
    private string? _errorMessage;
    private readonly AsyncRelayCommand _importCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _openModulesCommand;

    private ShareReviewViewModel(
        SharePreviewData? preview,
        ShareReviewCallbacks callbacks,
        bool canApply,
        bool isBlocked,
        bool manageModules,
        string? errorMessage)
    {
        _callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
        _canApply = canApply;
        _isBlocked = isBlocked;
        _manageModules = manageModules;
        _errorMessage = string.IsNullOrWhiteSpace(errorMessage)
            ? null
            : SharingErrors.Sanitize(errorMessage);

        if (preview is not null)
        {
            ProfileName = SharingFormatting.CleanName(
                string.IsNullOrWhiteSpace(preview.ProfileName) ? preview.Name : preview.ProfileName,
                "Shared profile");
            Name = SharingFormatting.CleanName(preview.Name, ProfileName);
            GameId = SharingErrors.Sanitize(preview.GameId);
            GameName = SharingFormatting.CleanName(preview.GameName, "Game");
            Author = SharingErrors.Sanitize(preview.Author);
            Description = SharingErrors.Sanitize(preview.Description);
            RevisionNumber = preview.RevisionNumber;
            RevisionText = preview.RevisionNumber > 0
                ? string.Format(CultureInfo.InvariantCulture, "Revision {0}", preview.RevisionNumber)
                : "Revision unknown";
            RevisionId = SharingErrors.Sanitize(preview.RevisionId);
            RevisionIdShort = ShortRevisionId(RevisionId);
            PlanId = SharingErrors.Sanitize(preview.PlanId);
            SourceKind = SharingErrors.Sanitize(preview.SourceKind);
            SourceLabel = SourceKind.ToLowerInvariant() switch
            {
                "code" => "Share code",
                "file" => "File",
                "url" => "Link",
                var other when other.Length > 0 => other,
                _ => "Share",
            };
            CodeSizeText = SharingFormatting.CodeCharacters(preview.CodeLength);
            DownloadSizeText = preview.DownloadBytes > 0
                ? SharingFormatting.Bytes(preview.DownloadBytes) + " download"
                : string.Empty;
            var sizeParts = new List<string>(3);
            if (preview.ApproximateBytes > 0)
                sizeParts.Add(SharingFormatting.Bytes(preview.ApproximateBytes) + " profile");
            if (preview.CodeLength > 0)
                sizeParts.Add(CodeSizeText);
            if (preview.DownloadBytes > 0)
                sizeParts.Add(DownloadSizeText);
            SizeText = string.Join(" \u00b7 ", sizeParts);

            SourceRows = preview.Sources
                .Where(source => source is not null)
                .Select(source => new ShareReviewSourceRow(
                    SharingErrors.Sanitize(source.Kind),
                    SharingErrors.Sanitize(source.Prefix),
                    SharingErrors.Sanitize(source.Purpose)))
                .Where(row => row.Prefix.Length > 0 || row.Purpose.Length > 0)
                .ToArray();
            Sources = SourceRows.Select(row => row.Line).Where(line => line.Length > 0).ToArray();
            FileRows = preview.Files
                .Where(file => file is not null)
                .Select(file => new ShareReviewFileRow(
                    SharingErrors.Sanitize(file.Id),
                    SharingErrors.Sanitize(file.Change),
                    SharingFormatting.CleanName(file.Name, "File"),
                    string.IsNullOrWhiteSpace(file.Version) ? null : SharingErrors.Sanitize(file.Version),
                    file.Size,
                    file.Required,
                    file.Trusted,
                    string.IsNullOrWhiteSpace(file.Reason) ? null : SharingErrors.Sanitize(file.Reason)))
                .ToArray();
            Steps = preview.Steps
                .Select(SharingErrors.Sanitize)
                .Where(line => line.Length > 0)
                .ToArray();
            Conflicts = preview.Conflicts
                .Select(SharingErrors.Sanitize)
                .Where(line => line.Length > 0)
                .ToArray();
            var warnings = new List<string>(Conflicts.Count + preview.Warnings.Count);
            warnings.AddRange(Conflicts);
            foreach (var warning in preview.Warnings.Select(SharingErrors.Sanitize))
                if (warning.Length > 0 && !warnings.Contains(warning, StringComparer.Ordinal))
                    warnings.Add(warning);
            Warnings = warnings;

            Summary = SharingErrors.Sanitize(preview.Summary);
            if (ChangesFromFilesOrSteps(preview) is { Count: > 0 } changes)
                Changes = changes;
            else
                Changes = Steps;

            RequiredGameId = SharingErrors.Sanitize(preview.RequiredGameId);
            RequiredProviders = preview.RequiredProviders
                .Select(SharingErrors.Sanitize)
                .Where(provider => provider.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            RequiredProvidersText = string.Join(", ", RequiredProviders);
            GameInstalled = preview.GameInstalled;

            _canApply = canApply && !isBlocked;
            _isBlocked = isBlocked || !_canApply;
            _canFollow = !_isBlocked && IsFollowable(preview);
            _canIncludeUserData = preview.NeedsUserData;
            _canPreserveLocalAdditions = preview.PreserveLocalAdditionsSupported;
            RefusalCode = preview.RefusalCode.Length == 0 ? null : preview.RefusalCode;
            BlockedText = string.Empty;
            BlockedDetail = string.Empty;

            if (_isBlocked)
            {
                BlockedText = Conflicts.FirstOrDefault()
                    ?? (Summary.Length > 0
                        ? Summary
                        : "This profile cannot be imported into the current setup.");
                BlockedDetail = Conflicts.Count > 1
                    ? string.Join(" ", Conflicts.Skip(1))
                    : string.Empty;
            }
            SourcePrefixes = SourceRows
                .Select(row => row.Prefix)
                .Where(prefix => prefix.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        else
        {
            ProfileName = "Shared profile";
            Name = "Shared profile";
            GameId = string.Empty;
            GameName = "Game";
            Author = string.Empty;
            Description = string.Empty;
            RevisionNumber = 0;
            RevisionText = string.Empty;
            RevisionId = string.Empty;
            RevisionIdShort = string.Empty;
            PlanId = string.Empty;
            SourceKind = string.Empty;
            SourceLabel = string.Empty;
            CodeSizeText = string.Empty;
            DownloadSizeText = string.Empty;
            SizeText = string.Empty;
            SourceRows = [];
            Sources = [];
            FileRows = [];
            Steps = [];
            Conflicts = [];
            Warnings = [];
            Changes = [];
            Summary = string.Empty;
            RequiredGameId = string.Empty;
            RequiredProviders = [];
            RequiredProvidersText = string.Empty;
            GameInstalled = false;
            BlockedText = _isBlocked ? (_errorMessage ?? "This profile cannot be imported.") : string.Empty;
            BlockedDetail = string.Empty;
            SourcePrefixes = [];
            _canApply = false;
            _canFollow = false;
            _canIncludeUserData = false;
            _canPreserveLocalAdditions = false;
            RefusalCode = null;
        }

        _importCommand = new AsyncRelayCommand(ExecuteImportAsync, () => CanImport);
        _cancelCommand = new RelayCommand(Cancel);
        _openModulesCommand = new RelayCommand(
            () => _callbacks?.OpenModules?.Invoke(),
            () => CanOpenModules);
    }

    private static IReadOnlyList<string> ChangesFromFilesOrSteps(SharePreviewData preview)
    {
        if (preview.Files.Count > 0)
        {
            var lines = new List<string>(preview.Files.Count);
            foreach (var file in preview.Files)
                if (file is not null)
                    lines.Add(SharingFormatting.FileLine(file));
            return lines;
        }
        return [];
    }

    private static bool IsFollowable(SharePreviewData preview)
    {
        var kind = (preview.SourceKind ?? string.Empty).Trim().ToLowerInvariant();
        if (kind is "file" or "url")
            return true;
        if (kind == "code")
            return false;
        return !string.IsNullOrWhiteSpace(preview.FeedLabel);
    }

    private static string ShortRevisionId(string revisionId) =>
        revisionId.Length <= 19 ? revisionId : revisionId[..19] + "\u2026";

    /// <summary>Builds a review from a provider preview. Follow and user-data consent start off.</summary>
    internal static ShareReviewViewModel FromPreview(
        SharePreviewData preview, ShareReviewCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentNullException.ThrowIfNull(callbacks);
        var blocked = preview.Blocked || !preview.CanApply;
        return new ShareReviewViewModel(
            preview,
            callbacks,
            canApply: preview.CanApply && !preview.Blocked,
            isBlocked: blocked,
            manageModules: preview.ManageModules,
            errorMessage: null);
    }

    /// <summary>Builds a blocked review when a preview refusal needs an explicit missing-adapter
    /// explanation with Manage modules.</summary>
    internal static ShareReviewViewModel CreateBlocked(
        string? gameName, string message, ShareReviewCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(callbacks);
        return new ShareReviewViewModel(
            preview: null,
            callbacks,
            canApply: false,
            isBlocked: true,
            manageModules: true,
            errorMessage: null)
        {
            GameName = SharingFormatting.CleanName(gameName, "Game"),
            BlockedText = SharingErrors.Sanitize(message) is { Length: > 0 } clean
                ? clean
                : "This profile cannot be imported into the current setup.",
        };
    }

    /// <summary>Builds an error review for a party/transport refusal so the same review view can
    /// render the failure and let the user return.</summary>
    internal static ShareReviewViewModel CreateError(
        string? gameName, string message, bool manageModules, ShareReviewCallbacks callbacks)
    {
        ArgumentNullException.ThrowIfNull(callbacks);
        var review = new ShareReviewViewModel(
            preview: null,
            callbacks,
            canApply: false,
            isBlocked: true,
            manageModules: manageModules,
            errorMessage: message)
        {
            GameName = SharingFormatting.CleanName(gameName, "Game"),
        };
        review.BlockedText = string.Empty;
        return review;
    }

    /// <summary>Display name of the shared profile.</summary>
    public string Name { get; }

    /// <summary>Published name of the shared profile.</summary>
    public string ProfileName { get; }

    /// <summary>Owning game id.</summary>
    public string GameId { get; }

    /// <summary>Game display name.</summary>
    public string GameName { get; private set; }

    /// <summary>Optional author.</summary>
    public string Author { get; }

    /// <summary>Whether an author is present.</summary>
    public bool HasAuthor => Author.Length > 0;

    /// <summary>Optional profile description.</summary>
    public string Description { get; }

    /// <summary>Whether a description is present.</summary>
    public bool HasDescription => Description.Length > 0;

    /// <summary>Document revision number.</summary>
    public int RevisionNumber { get; }

    /// <summary>Human revision label, e.g. <c>Revision 3</c>.</summary>
    public string RevisionText { get; }

    /// <summary>Full canonical revision id.</summary>
    public string RevisionId { get; }

    /// <summary>Short revision id for dense display.</summary>
    public string RevisionIdShort { get; }

    /// <summary>Preview summary from the game adapter.</summary>
    public string Summary { get; private set; }

    /// <summary>Combined size line: profile size, code length and download bytes.</summary>
    public string SizeText { get; }

    /// <summary>Formatted code length.</summary>
    public string CodeSizeText { get; }

    /// <summary>Formatted download size, or empty when nothing downloads.</summary>
    public string DownloadSizeText { get; }

    /// <summary>Kind token for the reviewed source: code, file or url.</summary>
    public string SourceKind { get; }

    /// <summary>Readable source kind label.</summary>
    public string SourceLabel { get; }

    /// <summary>Declared outside sources as display lines.</summary>
    public IReadOnlyList<string> Sources { get; }

    /// <summary>Whether any outside source is declared.</summary>
    public bool HasSources => Sources.Count > 0;

    /// <summary>Rich source rows.</summary>
    public IReadOnlyList<ShareReviewSourceRow> SourceRows { get; }

    /// <summary>What the import would change: per-file rows when a manifest exists, else steps.</summary>
    public IReadOnlyList<string> Changes { get; }

    /// <summary>Whether change rows are present.</summary>
    public bool HasChanges => Changes.Count > 0;

    /// <summary>Adapter preview steps.</summary>
    public IReadOnlyList<string> Steps { get; }

    /// <summary>Whether adapter steps are present.</summary>
    public bool HasSteps => Steps.Count > 0;

    /// <summary>Preview conflicts, when any.</summary>
    public IReadOnlyList<string> Conflicts { get; }

    /// <summary>Whether conflicts blocked the import.</summary>
    public bool HasConflicts => Conflicts.Count > 0;

    /// <summary>Warnings; conflicts are listed first.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Whether warnings are present.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Optional rich file rows.</summary>
    public IReadOnlyList<ShareReviewFileRow> FileRows { get; }

    /// <summary>Whether a per-file manifest was provided.</summary>
    public bool HasFiles => FileRows.Count > 0;

    /// <summary>Provider plan identity binding this exact preview to the import.</summary>
    public string PlanId { get; }

    internal IReadOnlyList<string> SourcePrefixes { get; }

    /// <summary>Game id the adapter declared as required, when the game is missing.</summary>
    public string RequiredGameId { get; }

    /// <summary>Provider identifiers the missing game adapter requires, where known.</summary>
    public IReadOnlyList<string> RequiredProviders { get; }

    /// <summary>Whether any required provider identifier is known.</summary>
    public bool HasRequiredProviders => RequiredProviders.Count > 0;

    /// <summary>Required provider identifiers as one line.</summary>
    public string RequiredProvidersText { get; }

    /// <summary>Whether the profile's game adapter was installed when previewed.</summary>
    public bool GameInstalled { get; }

    /// <summary>Whether the reviewed profile can be applied without conflicts.</summary>
    public bool CanApply => _canApply && !IsBlocked;

    /// <summary>Whether the import is blocked (conflicts or missing game adapter).</summary>
    public bool IsBlocked => _isBlocked;

    /// <summary>Why the import is blocked, or empty when applicable.</summary>
    public string BlockedText { get; private set; }

    /// <summary>Stable preview refusal code, when the provider supplied one.</summary>
    public string? RefusalCode { get; private set; }

    /// <summary>Additional conflict lines beyond the first.</summary>
    public string BlockedDetail { get; }

    /// <summary>Whether additional blocked detail exists.</summary>
    public bool HasBlockedDetail => BlockedDetail.Length > 0;

    /// <summary>Whether the profile carries user-owned config files that may be imported.</summary>
    public bool CanIncludeUserData => _canIncludeUserData && !IsBlocked;

    /// <summary>Explicit user-owned config consent; off by default.</summary>
    public bool IncludeUserData
    {
        get => _includeUserData && CanIncludeUserData;
        set
        {
            var next = value && CanIncludeUserData;
            if (_includeUserData == next)
                return;
            _includeUserData = next;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the preview supports preserving local extra packages.</summary>
    public bool CanPreserveLocalAdditions => _canPreserveLocalAdditions && !IsBlocked;

    /// <summary>Explicit choice to preserve local extra packages on import; off by default.</summary>
    public bool PreserveLocalAdditions
    {
        get => _preserveLocalAdditions && CanPreserveLocalAdditions;
        set
        {
            var next = value && CanPreserveLocalAdditions;
            if (_preserveLocalAdditions == next)
                return;
            _preserveLocalAdditions = next;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the reviewed source is a file or URL that can be followed.</summary>
    public bool CanFollow => _canFollow && !IsBlocked;

    /// <summary>Whether to follow the reviewed feed. Off by default; one-shot codes refuse it.</summary>
    public bool Follow
    {
        get => _follow && CanFollow;
        set
        {
            var next = value && CanFollow;
            if (_follow == next)
                return;
            _follow = next;
            OnPropertyChanged();
            if (!_follow && _autoApply)
            {
                _autoApply = false;
                OnPropertyChanged(nameof(AutoApply));
            }
            OnPropertyChanged(nameof(CanAutoApply));
            RaiseCommandStates();
        }
    }

    /// <summary>Whether auto-apply may be enabled (follow on and a feed exists).</summary>
    public bool CanAutoApply => CanFollow && _follow;

    /// <summary>Background auto-apply choice for a followed profile. Off by default.</summary>
    public bool AutoApply
    {
        get => _autoApply && CanAutoApply;
        set
        {
            var next = value && CanAutoApply;
            if (_autoApply == next)
                return;
            _autoApply = next;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether an import is currently in flight.</summary>
    public bool IsImporting
    {
        get => _isImporting;
        private set
        {
            if (_isImporting == value)
                return;
            _isImporting = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPending));
            OnPropertyChanged(nameof(PendingText));
            OnPropertyChanged(nameof(CanImport));
            RaiseCommandStates();
        }
    }

    /// <summary>Whether a pending operation is shown for this review.</summary>
    public bool IsPending => IsImporting;

    /// <summary>Pending text while importing.</summary>
    public string PendingText => IsImporting ? "Importing profile\u2026" : string.Empty;

    /// <summary>Whether the import command may run.</summary>
    public bool CanImport => !_disposed && CanApply && !IsImporting && !HasError;

    /// <summary>Whether the review has a blocking or import error to show.</summary>
    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Alias of <see cref="HasError"/> for bindings.</summary>
    public bool IsError => HasError;

    /// <summary>Last import or party preview error, or null.</summary>
    public string? ErrorMessage => _errorMessage;

    /// <summary>Whether the host supplied a Manage modules action.</summary>
    public bool CanOpenModules => !_disposed && _callbacks?.OpenModules is not null;

    /// <summary>Whether to show Manage modules when the provider requested it.</summary>
    public bool ShowManageModules => CanOpenModules && _manageModules;

    /// <summary>Imports the reviewed profile.</summary>
    public System.Windows.Input.ICommand ImportCommand => _importCommand;

    /// <summary>Cancels an in-flight import, or closes the review otherwise.</summary>
    public System.Windows.Input.ICommand CancelCommand => _cancelCommand;

    /// <summary>Opens the host Modules screen when available.</summary>
    public System.Windows.Input.ICommand OpenModulesCommand => _openModulesCommand;

    private async Task ExecuteImportAsync()
    {
        if (_disposed || !CanImport)
            return;
        ClearError();
        if (_disposed)
            return;
        _importCts?.Dispose();
        var cts = new CancellationTokenSource();
        _importCts = cts;
        IsImporting = true;
        try
        {
            var callbacks = _callbacks;
            if (callbacks is null)
                return;
            await callbacks.ImportAsync(this, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // User cancellation or a declined host consent prompt is not an import failure.
        }
        catch (ShareExchangeException exception) when (!_disposed)
        {
            if (exception.ManageModules || ShareExchangeException.IsMissingModule(exception.Code))
                _manageModules = true;
            SetError(SharingErrors.Friendly(exception, "The profile could not be imported."));
            OnPropertyChanged(nameof(ShowManageModules));
        }
        catch (Exception exception) when (!_disposed && exception is not OutOfMemoryException)
        {
            SetError(SharingErrors.Friendly(exception, "The profile could not be imported."));
        }
        finally
        {
            if (!_disposed)
            {
                IsImporting = false;
                RaiseCommandStates();
            }
        }
    }

    private void Cancel()
    {
        if (_disposed)
            return;
        if (IsImporting)
        {
            try
            {
                _importCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            return;
        }
        Dismiss();
    }

    /// <summary>Closes the review without importing.</summary>
    internal void Dismiss()
    {
        if (_disposed || IsImporting)
            return;
        var callbacks = _callbacks;
        callbacks?.Dismissed();
    }

    /// <summary>Cancels an in-flight import and closes the review.</summary>
    internal void CancelForHost()
    {
        if (_disposed)
            return;
        try
        {
            _importCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void SetError(string? message)
    {
        var clean = SharingErrors.Sanitize(message);
        var next = clean.Length == 0 ? null : clean;
        if (string.Equals(_errorMessage, next, StringComparison.Ordinal))
            return;
        _errorMessage = next;
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsError));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(ShowManageModules));
        RaiseCommandStates();
    }

    private void ClearError() => SetError(null);

    private void RaiseCommandStates()
    {
        _importCommand.RaiseCanExecuteChanged();
        _openModulesCommand.RaiseCanExecuteChanged();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try
        {
            _importCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        _importCts?.Dispose();
        _importCts = null;
        _callbacks = null;
        _importCommand.RaiseCanExecuteChanged();
        _openModulesCommand.RaiseCanExecuteChanged();
    }
}
