using Rook.Desktop.Core.Diagnostics;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

/// <summary>UI-thread adapter for the read-only doctor report. There are no repair actions.</summary>
public sealed class DoctorScreenViewModel : ObservableObject
{
    private readonly DoctorViewModel _core;
    private readonly Action _requestRefresh;
    private readonly Func<Exception, Task> _reportError;
    private readonly Func<PresentedError?, ErrorViewModel?> _errorFactory;
    private IReadOnlyList<DiagnosticRowViewModel> _errors = [];
    private IReadOnlyList<DiagnosticRowViewModel> _warnings = [];
    private IReadOnlyList<DiagnosticRowViewModel> _info = [];
    private ErrorViewModel? _error;
    private bool _hasLoaded;
    private bool _isLoading;
    private bool _isHealthy;
    private bool _truncated;
    private bool _canRefresh = true;
    private string _summary = string.Empty;

    /// <summary>Creates the doctor screen adapter.</summary>
    public DoctorScreenViewModel(
        DoctorViewModel core,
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

    /// <summary>Error-severity diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Errors
    {
        get => _errors;
        private set => SetProperty(ref _errors, value);
    }

    /// <summary>Warning-severity diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Warnings
    {
        get => _warnings;
        private set => SetProperty(ref _warnings, value);
    }

    /// <summary>Informational diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Info
    {
        get => _info;
        private set => SetProperty(ref _info, value);
    }

    /// <summary>Last refresh error.</summary>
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

    /// <summary>Whether a report loaded.</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set => SetProperty(ref _hasLoaded, value);
    }

    /// <summary>Whether a refresh is in flight.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Whether the last report has no errors.</summary>
    public bool IsHealthy
    {
        get => _isHealthy;
        private set => SetProperty(ref _isHealthy, value);
    }

    /// <summary>Whether the report was truncated.</summary>
    public bool Truncated
    {
        get => _truncated;
        private set => SetProperty(ref _truncated, value);
    }

    /// <summary>Whether refresh can be requested.</summary>
    public bool CanRefresh
    {
        get => _canRefresh;
        private set => SetProperty(ref _canRefresh, value);
    }

    /// <summary>Human-readable summary.</summary>
    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    /// <summary>Refresh command.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Runs the read-only doctor inspection.</summary>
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
        Errors = _core.Diagnostics.Errors.Select(item => new DiagnosticRowViewModel(item)).ToArray();
        Warnings = _core.Diagnostics.Warnings.Select(item => new DiagnosticRowViewModel(item)).ToArray();
        Info = _core.Diagnostics.Info.Select(item => new DiagnosticRowViewModel(item)).ToArray();
        Error = _errorFactory(_core.Error);
        HasLoaded = _core.HasLoaded;
        IsLoading = _core.IsLoading;
        IsHealthy = _core.IsHealthy;
        Truncated = _core.Truncated;
        CanRefresh = _core.CanRefresh;
        Summary = _core.HasLoaded
            ? (_core.IsHealthy ? "No blocking findings" : "Blocking findings found")
                + (_core.Truncated ? " · diagnostics truncated" : string.Empty)
            : "Not inspected yet";
    }
}
