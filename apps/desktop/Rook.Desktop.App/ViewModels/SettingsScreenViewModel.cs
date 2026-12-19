using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Settings;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One effective setting row.</summary>
public sealed class SettingRowViewModel
{
    /// <summary>Creates a setting row.</summary>
    public SettingRowViewModel(SettingView setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        Key = setting.Key;
        Value = setting.Value;
        Source = setting.Source;
        Default = setting.Default;
        Description = setting.Description ?? string.Empty;
        ValueKind = setting.ValueKind;
        Allowed = string.Join(", ", setting.Allowed);
    }

    /// <summary>Setting key.</summary>
    public string Key { get; }

    /// <summary>Effective value.</summary>
    public string Value { get; }

    /// <summary>Value source.</summary>
    public string Source { get; }

    /// <summary>Default value.</summary>
    public string Default { get; }

    /// <summary>Description.</summary>
    public string Description { get; }

    /// <summary>Value kind.</summary>
    public string ValueKind { get; }

    /// <summary>Allowed values text.</summary>
    public string Allowed { get; }
}

/// <summary>UI-thread adapter for the read-only settings and local identity surface.</summary>
public sealed class SettingsScreenViewModel : ObservableObject
{
    private readonly SettingsViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<SettingRowViewModel> _settings = [];
    private ErrorViewModel? _error;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isRefreshing;
    private bool _isEmpty;
    private bool _hasIdentity;
    private string _identityId = string.Empty;
    private string _identityDisplayName = string.Empty;
    private string _catalogGeneration = string.Empty;
    private string _stateRevision = string.Empty;
    private string _daemonEpoch = string.Empty;

    /// <summary>Creates the settings screen adapter.</summary>
    public SettingsScreenViewModel(
        SettingsViewModel core,
        Action requestRefresh,
        Func<Exception, Task> reportError,
        Func<PresentedError?, ErrorViewModel?> errorFactory)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(requestRefresh);
        ArgumentNullException.ThrowIfNull(reportError);
        ArgumentNullException.ThrowIfNull(errorFactory);
        _core = core;
        _requestRefresh = requestRefresh;
        _reportError = reportError;
        _errorFactory = errorFactory;
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        Refresh();
    }

    /// <summary>Effective settings rows.</summary>
    public IReadOnlyList<SettingRowViewModel> Settings
    {
        get => _settings;
        private set => SetProperty(ref _settings, value);
    }

    /// <summary>Last load error.</summary>
    public ErrorViewModel? Error
    {
        get => _error;
        private set
        {
            if (SetProperty(ref _error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    /// <summary>Whether an error is present.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether a snapshot has loaded.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether loading is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether a loaded snapshot is refreshing.</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>Whether the loaded snapshot is empty.</summary>
    public bool IsEmpty
    {
        get => _isEmpty;
        private set => SetProperty(ref _isEmpty, value);
    }

    /// <summary>Whether a local identity exists.</summary>
    public bool HasIdentity
    {
        get => _hasIdentity;
        private set => SetProperty(ref _hasIdentity, value);
    }

    /// <summary>Local identity stable id.</summary>
    public string IdentityId
    {
        get => _identityId;
        private set => SetProperty(ref _identityId, value);
    }

    /// <summary>Local identity display name.</summary>
    public string IdentityDisplayName
    {
        get => _identityDisplayName;
        private set => SetProperty(ref _identityDisplayName, value);
    }

    /// <summary>Catalog generation text.</summary>
    public string CatalogGeneration
    {
        get => _catalogGeneration;
        private set => SetProperty(ref _catalogGeneration, value);
    }

    /// <summary>State revision text.</summary>
    public string StateRevision
    {
        get => _stateRevision;
        private set => SetProperty(ref _stateRevision, value);
    }

    /// <summary>Daemon epoch text.</summary>
    public string DaemonEpoch
    {
        get => _daemonEpoch;
        private set => SetProperty(ref _daemonEpoch, value);
    }

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Refreshes the settings snapshot and identity.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await _core.RefreshAsync().ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            await _reportError(exception).ConfigureAwait(true);
        }
        _requestRefresh();
    }

    /// <summary>Copies current Core state into App properties. Always called on the UI thread.</summary>
    public void Refresh()
    {
        Settings = _core.Settings
            .Select(setting => new SettingRowViewModel(setting))
            .ToArray();
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsRefreshing = _core.IsRefreshing;
        IsEmpty = _core.IsEmpty;
        var identity = _core.Identity;
        HasIdentity = identity is not null;
        IdentityId = identity?.Id ?? string.Empty;
        IdentityDisplayName = identity?.DisplayName ?? string.Empty;
        CatalogGeneration = _core.CatalogGeneration ?? string.Empty;
        StateRevision = _core.StateRevision?.ToString(
            System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        DaemonEpoch = _core.DaemonEpoch ?? string.Empty;
    }
}
