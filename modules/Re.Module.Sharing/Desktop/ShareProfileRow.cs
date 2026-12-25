using System.Globalization;
using System.Windows.Input;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Sdk;

namespace Re.Module.Sharing.Desktop;

/// <summary>One shared profile card for the Received (followed) or Published (owned) tab.
/// Every action is provider-driven; toggles call the owner and revert on refusal. Commands
/// check the owner's busy state so one card cannot start a competing write.</summary>
public sealed class ShareProfileRow : ObservableObject
{
    private readonly SharingViewModel _owner;
    private readonly ShareProfileData _data;
    private readonly string? _openItemId;
    private readonly RelayCommand _openCommand;
    private readonly AsyncRelayCommand _syncCommand;
    private readonly AsyncRelayCommand _copyCodeCommand;
    private readonly AsyncRelayCommand _publishCommand;
    private readonly AsyncRelayCommand _removeCommand;
    private bool _autoApply;
    private bool _keepLocalExtras;
    private bool _isAdvancedExpanded;
    private bool _suppress;

    internal ShareProfileRow(SharingViewModel owner, ShareProfileData data, string? openItemId)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _openItemId = string.IsNullOrWhiteSpace(openItemId) ? null : openItemId;
        _autoApply = data.AutoApply;
        _keepLocalExtras = data.KeepLocalExtras;

        Id = SharingErrors.Sanitize(data.Id);
        Name = SharingFormatting.CleanName(data.Name, "Shared profile");
        ProfileName = SharingFormatting.CleanName(data.ProfileName, Name);
        GameId = SharingErrors.Sanitize(data.GameId);
        GameName = SharingFormatting.CleanName(data.GameName, "Game");
        Role = _data.IsOwned ? "owned" : "followed";
        Description = data.Description is null ? string.Empty : SharingErrors.Sanitize(data.Description);
        Author = data.Author is null ? string.Empty : SharingErrors.Sanitize(data.Author);
        Revision = Math.Max(0, data.RevisionNumber);
        RevisionId = SharingErrors.Sanitize(data.RevisionId);
        RevisionText = Revision > 0
            ? string.Format(CultureInfo.InvariantCulture, "Revision {0}", Revision)
            : "Revision unknown";
        RevisionIdShort = RevisionId.Length <= 19 ? RevisionId : RevisionId[..19] + "\u2026";
        LocalTargetName = string.IsNullOrWhiteSpace(data.LocalTargetName)
            ? null
            : SharingErrors.Sanitize(data.LocalTargetName);
        LocalTarget = string.IsNullOrWhiteSpace(data.LocalTarget)
            ? null
            : SharingErrors.Sanitize(data.LocalTarget);
        FeedLabel = string.IsNullOrWhiteSpace(data.FeedLabel)
            ? null
            : SharingErrors.Sanitize(data.FeedLabel);
        ErrorText = string.IsNullOrWhiteSpace(data.LastError)
            ? null
            : SharingErrors.Sanitize(data.LastError);
        CaptureWarning = string.IsNullOrWhiteSpace(data.CaptureWarning)
            ? null
            : SharingErrors.Sanitize(data.CaptureWarning);
        PublishedName = string.IsNullOrWhiteSpace(data.PublishedName)
            ? null
            : SharingErrors.Sanitize(data.PublishedName);
        UpdatedText = FormatStamp("Updated", data.UpdatedAt);
        LastCheckedText = FormatStamp("Checked", data.LastCheckedAt);

        CanSync = _data.IsFollowed && _data.CanSync;
        CanPublish = _data.IsOwned && _data.CanPublish;
        CanPublishAgain = _data.IsOwned && _data.CanPublishAgain;
        CanCopyCode = _data.IsOwned;
        CanRemove = _data.CanRemove;
        IsTracked = _data.IsTracked;
        SupportsLocalExtras = _data.CanKeepLocalExtras || _data.KeepLocalExtras;
        HasPublishedDestination = _data.HasPublishedDestination;
        IsPublishedCurrent = _data.Published;
        CanOpenGame = _openItemId is not null;

        _openCommand = new RelayCommand(OpenGame, () => CanOpenGame && _owner.CanAct);
        _syncCommand = new AsyncRelayCommand(() => _owner.SyncAsync(this), () => CanSync && _owner.CanAct);
        _copyCodeCommand = new AsyncRelayCommand(
            () => _owner.CopyCodeAsync(this), () => CanCopyCode && _owner.CanAct);
        _publishCommand = new AsyncRelayCommand(
            () => _owner.PublishAsync(this), () => CanPublish && _owner.CanAct);
        _removeCommand = new AsyncRelayCommand(
            () => _owner.RemoveAsync(this), () => CanRemove && _owner.CanAct);
    }

    internal string ProfileId => _data.Id;

    internal string ItemId => _data.ItemId;

    internal string WriteRevision => _data.Revision;

    internal string? OpenItemId => _openItemId;

    /// <summary>Durable profile id.</summary>
    public string Id { get; }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>Published document name.</summary>
    public string ProfileName { get; }

    /// <summary>Owning game id.</summary>
    public string GameId { get; }

    /// <summary>Game display name.</summary>
    public string GameName { get; }

    /// <summary><c>owned</c> or <c>followed</c>.</summary>
    public string Role { get; }

    /// <summary>Whether this machine publishes the profile.</summary>
    public bool IsOwned => _data.IsOwned;

    /// <summary>Whether this machine follows the profile.</summary>
    public bool IsFollowed => _data.IsFollowed;

    /// <summary>Optional description.</summary>
    public string Description { get; }

    /// <summary>Whether a description is present.</summary>
    public bool HasDescription => Description.Length > 0;

    /// <summary>Optional author.</summary>
    public string Author { get; }

    /// <summary>Whether an author is present.</summary>
    public bool HasAuthor => Author.Length > 0;

    /// <summary>Document revision number.</summary>
    public int Revision { get; }

    /// <summary>Human revision label.</summary>
    public string RevisionText { get; }

    /// <summary>Canonical revision id.</summary>
    public string RevisionId { get; }

    /// <summary>Short revision id.</summary>
    public string RevisionIdShort { get; }

    /// <summary>Local target display name, when materialized.</summary>
    public string? LocalTargetName { get; }

    /// <summary>Local target id, when materialized.</summary>
    public string? LocalTarget { get; }

    /// <summary>Whether a feed location is recorded.</summary>
    public bool HasFeed => _data.HasFeed;

    /// <summary>Redacted feed label (file name or origin), never a raw private path.</summary>
    public string? FeedLabel { get; }

    /// <summary>Compatibility alias for <see cref="FeedLabel"/>.</summary>
    public string? Feed => FeedLabel;

    /// <summary>Whether the profile follows a tracked feed.</summary>
    public bool IsTracked { get; }

    /// <summary>Whether the profile is a pinned one-shot snapshot.</summary>
    public bool IsPinned => IsFollowed && !IsTracked;

    /// <summary>Whether local extra packages can be preserved for this profile.</summary>
    public bool SupportsLocalExtras { get; }

    /// <summary>Whether advanced options (auto-apply / local extras / remove) apply.</summary>
    public bool HasAdvanced => IsFollowed && (IsTracked || SupportsLocalExtras);

    /// <summary>Whether advanced options are disclosed.</summary>
    public bool IsAdvancedExpanded
    {
        get => _isAdvancedExpanded;
        set => SetProperty(ref _isAdvancedExpanded, value);
    }

    /// <summary>Whether the current revision is published to the recorded destination.</summary>
    public bool IsPublishedCurrent { get; }

    /// <summary>Short owned-profile publish status.</summary>
    public string PublishStatus => IsPublishedCurrent
        ? "Published"
        : HasPublishedDestination ? "Unpublished changes" : "Not published";

    /// <summary>Whether a publish destination is already recorded.</summary>
    public bool HasPublishedDestination { get; }

    /// <summary>Redacted published file label.</summary>
    public string? PublishedName { get; }

    /// <summary>Redacted published file label, bound by the card's advanced detail.</summary>
    public string? PublishedPath => PublishedName;

    /// <summary>Whether a redacted published file label is available.</summary>
    public bool HasPublishedPath => !string.IsNullOrEmpty(PublishedName);

    /// <summary>Whether this profile can be published (owned).</summary>
    public bool CanPublish { get; }

    /// <summary>Whether "Update" can republish to the recorded destination without a picker.</summary>
    public bool CanPublishAgain { get; }

    /// <summary>Button copy for publish vs update.</summary>
    public string PublishLabel => CanPublishAgain ? "Update" : "Publish to file";

    /// <summary>Whether an explicit sync is available (followed tracked feed).</summary>
    public bool CanSync { get; }

    /// <summary>Whether this profile's share code can be copied (owned only).</summary>
    public bool CanCopyCode { get; }

    /// <summary>Whether the record can be removed (local target is never deleted).</summary>
    public bool CanRemove { get; }

    /// <summary>Whether the game workspace can be opened for this profile.</summary>
    public bool CanOpenGame { get; }

    /// <summary>Last provider error text, sanitized, or null.</summary>
    public string? ErrorText { get; }

    /// <summary>Whether a last error is shown.</summary>
    public bool HasErrorText => ErrorText is not null;

    /// <summary>Capture warning from the last capture, sanitized, or null.</summary>
    public string? CaptureWarning { get; }

    /// <summary>Whether a capture warning is shown.</summary>
    public bool HasCaptureWarning => CaptureWarning is not null;

    /// <summary>Short status line for the card.</summary>
    public string StatusText
    {
        get
        {
            if (IsOwned)
                return PublishStatus;
            if (HasErrorText)
                return "Last update failed";
            if (IsTracked)
                return AutoApply ? "Auto-apply on" : "Auto-apply off";
            return "Pinned snapshot";
        }
    }

    /// <summary>Last updated stamp line.</summary>
    public string UpdatedText { get; }

    /// <summary>Last checked stamp line.</summary>
    public string LastCheckedText { get; }

    /// <summary>Whether auto-apply is enabled. Two-way; invokes the provider and reverts on refusal.</summary>
    public bool AutoApply
    {
        get => _autoApply && IsTracked;
        set
        {
            var next = value && IsTracked;
            if (_autoApply == next)
                return;
            var previous = _autoApply;
            _autoApply = next;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
            if (_suppress)
                return;
            if (!CanAutoApply)
            {
                RevertAutoApply(previous);
                return;
            }
            _ = _owner.SetAutoApplyAsync(this, next);
        }
    }

    /// <summary>Whether the auto-apply checkbox is available now.</summary>
    public bool CanAutoApply => IsTracked && _data.CanToggleAutoApply && _owner.CanAct;

    /// <summary>Whether local extra packages are preserved. Two-way; explicit override.</summary>
    public bool KeepLocalExtras
    {
        get => _keepLocalExtras && SupportsLocalExtras;
        set
        {
            var next = value && SupportsLocalExtras;
            if (_keepLocalExtras == next)
                return;
            var previous = _keepLocalExtras;
            _keepLocalExtras = next;
            OnPropertyChanged();
            if (_suppress)
                return;
            if (!CanKeepLocalExtras)
            {
                RevertKeepLocalExtras(previous);
                return;
            }
            _ = _owner.SetKeepLocalExtrasAsync(this, next);
        }
    }

    /// <summary>Whether the keep-local-extras checkbox is available now.</summary>
    public bool CanKeepLocalExtras => SupportsLocalExtras && _owner.CanAct;

    /// <summary>Opens this profile's game workspace.</summary>
    public ICommand OpenCommand => _openCommand;

    /// <summary>Explicit sync/update now from the tracked feed.</summary>
    public ICommand SyncCommand => _syncCommand;

    /// <summary>Copies the self-contained share code to the clipboard (owned only).</summary>
    public ICommand CopyCodeCommand => _copyCodeCommand;

    /// <summary>Publishes to a picked file, or updates the recorded destination.</summary>
    public ICommand PublishCommand => _publishCommand;

    /// <summary>Removes the record; the local game target is left untouched.</summary>
    public ICommand RemoveCommand => _removeCommand;

    internal void RevertAutoApply(bool previous)
    {
        _suppress = true;
        try
        {
            _autoApply = previous;
            OnPropertyChanged(nameof(AutoApply));
            OnPropertyChanged(nameof(StatusText));
        }
        finally
        {
            _suppress = false;
        }
    }

    internal void RevertKeepLocalExtras(bool previous)
    {
        _suppress = true;
        try
        {
            _keepLocalExtras = previous;
            OnPropertyChanged(nameof(KeepLocalExtras));
        }
        finally
        {
            _suppress = false;
        }
    }

    internal void NotifyAvailabilityChanged()
    {
        OnPropertyChanged(nameof(CanAutoApply));
        OnPropertyChanged(nameof(CanKeepLocalExtras));
        RaiseCommandStates();
    }

    internal void RaiseCommandStates()
    {
        _openCommand.RaiseCanExecuteChanged();
        _syncCommand.RaiseCanExecuteChanged();
        _copyCodeCommand.RaiseCanExecuteChanged();
        _publishCommand.RaiseCanExecuteChanged();
        _removeCommand.RaiseCanExecuteChanged();
    }

    private void OpenGame()
    {
        if (_openItemId is not null)
            _owner.OpenGame(_openItemId, LocalTarget);
    }

    private static string FormatStamp(string prefix, DateTimeOffset? stamp)
    {
        var time = SharingFormatting.LocalTime(stamp);
        return time.Length == 0 ? string.Empty : prefix + " " + time;
    }
}
