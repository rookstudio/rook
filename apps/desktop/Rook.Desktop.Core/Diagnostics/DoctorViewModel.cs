using Re.Application.Doctor;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.Core.Diagnostics;

/// <summary>Toolkit-neutral doctor refresh surface. It performs the read-only product health
/// inspection through <see cref="IOverviewApi.GetDoctorReportAsync"/>, exposes the typed report and
/// grouped redacted diagnostics, and keeps loading/error state explicit for a shell.</summary>
public sealed class DoctorViewModel : ObservableObject, IDisposable
{
    private readonly IApplicationApi _api;
    private readonly object _gate = new();
    private DoctorReport? _report;
    private PresentedError? _error;
    private bool _hasLoaded;
    private bool _isLoading;
    private long _generation;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    /// <summary>Creates the doctor refresh surface over the typed application API.</summary>
    public DoctorViewModel(IApplicationApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <summary>Raised after observable doctor state changes.</summary>
    public event Action? Changed;

    /// <summary>Latest completed report, or null before the first refresh or after a failure.</summary>
    public DoctorReport? Report
    {
        get { lock (_gate) return _report; }
    }

    /// <summary>Whether at least one report was committed.</summary>
    public bool HasLoaded
    {
        get { lock (_gate) return _hasLoaded; }
    }

    /// <summary>Whether a doctor refresh is in flight.</summary>
    public bool IsLoading
    {
        get { lock (_gate) return _isLoading; }
    }

    /// <summary>Whether the last committed report has no error-severity finding.</summary>
    public bool IsHealthy => Report?.IsHealthy ?? false;

    /// <summary>Whether the last report reported truncated diagnostics.</summary>
    public bool Truncated => Report?.Truncated ?? false;

    /// <summary>Last presented doctor refresh error, or null.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Whether an error is currently presented.</summary>
    public bool HasError => Error is not null;

    /// <summary>Grouped redacted diagnostics mapped from the last report.</summary>
    public DiagnosticsViewModel Diagnostics { get; } = new();

    /// <summary>Whether a refresh can be requested now.</summary>
    public bool CanRefresh
    {
        get
        {
            lock (_gate)
                return !_disposed && !_isLoading;
        }
    }

    /// <summary>Runs the read-only product health inspection. A newer refresh supersedes an older
    /// one; the previous report is preserved on failure while the typed error is surfaced.</summary>
    public async Task<DoctorReport?> RefreshAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CancellationTokenSource cts;
        CancellationTokenSource? previous;
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _cts;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _cts = cts;
            _generation++;
            generation = _generation;
            _isLoading = true;
            _error = null;
        }
        previous.CancelSafely();
        RaiseChanged();
        try
        {
            var raw = await _api.GetDoctorReportAsync(cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            var report = SanitizeReport(raw);
            bool current;
            lock (_gate)
            {
                current = !_disposed && generation == _generation;
                if (current)
                {
                    _report = report;
                    _hasLoaded = true;
                    _isLoading = false;
                    _error = null;
                    if (ReferenceEquals(_cts, cts))
                        _cts = null;
                }
            }
            if (!current)
                return null;
            Diagnostics.SetDiagnostics(report.Diagnostics.Select(MapDiagnostic));
            RaiseChanged();
            return report;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FinishCancelled(generation, cts);
            throw;
        }
        catch (OperationCanceledException)
        {
            FinishFailed(generation, cts, new OperationCanceledException());
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            FinishFailed(generation, cts, exception);
            return null;
        }
        finally
        {
            cts.Dispose();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            cts = _cts;
            _cts = null;
            _isLoading = false;
        }
        cts.CancelSafely();
        Diagnostics.Clear();
    }

    private void FinishCancelled(long generation, CancellationTokenSource cts)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed && generation == _generation;
            if (current)
            {
                _isLoading = false;
                if (ReferenceEquals(_cts, cts))
                    _cts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private void FinishFailed(
        long generation,
        CancellationTokenSource cts,
        Exception exception)
    {
        bool current;
        lock (_gate)
        {
            current = !_disposed && generation == _generation;
            if (current)
            {
                _isLoading = false;
                _error = ErrorPresenter.Present(exception);
                if (ReferenceEquals(_cts, cts))
                    _cts = null;
            }
        }
        if (current)
            RaiseChanged();
    }

    private static DoctorReport SanitizeReport(DoctorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report with
        {
            Diagnostics = report.Diagnostics
                .Select(item => item with
                {
                    Probe = ApiRedaction.RedactText(item.Probe),
                    Message = item.Message is null ? null : ApiRedaction.RedactText(item.Message),
                    Remediation = item.Remediation is null
                        ? null
                        : ApiRedaction.RedactText(item.Remediation),
                    Details = item.Details is null
                        ? null
                        : ApiRedaction.Redact(item.Details),
                })
                .ToArray(),
        };
    }

    private static ApiDiagnostic MapDiagnostic(DoctorDiagnostic item) =>
        new(
            item.Code,
            item.Severity switch
            {
                DoctorSeverity.Error => ApiSeverity.Error,
                DoctorSeverity.Warning => ApiSeverity.Warning,
                _ => ApiSeverity.Info,
            },
            ApiRedaction.RedactText(item.Message ?? item.Code),
            item.Remediation is null ? null : ApiRedaction.RedactText(item.Remediation),
            item.Details is null ? null : ApiRedaction.Redact(item.Details));

    private void RaiseChanged()
    {
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }
}
