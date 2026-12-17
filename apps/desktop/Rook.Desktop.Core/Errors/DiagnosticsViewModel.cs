using Re.Product.Api;
using Rook.Desktop.Core.Common;

namespace Rook.Desktop.Core.Errors;

/// <summary>Groups structured diagnostics by severity for overview/doctor/operation surfaces.</summary>
public sealed class DiagnosticsViewModel : ObservableObject
{
    private readonly object _gate = new();
    private readonly List<DiagnosticItem> _items = [];
    private readonly List<DiagnosticItem> _errors = [];
    private readonly List<DiagnosticItem> _warnings = [];
    private readonly List<DiagnosticItem> _info = [];

    /// <summary>Raised after the diagnostic set changes.</summary>
    public event Action? Changed;

    /// <summary>All diagnostics in insertion order.</summary>
    public IReadOnlyList<DiagnosticItem> Items
    {
        get { lock (_gate) return _items.ToArray(); }
    }

    /// <summary>Error-severity diagnostics.</summary>
    public IReadOnlyList<DiagnosticItem> Errors
    {
        get { lock (_gate) return _errors.ToArray(); }
    }

    /// <summary>Warning-severity diagnostics.</summary>
    public IReadOnlyList<DiagnosticItem> Warnings
    {
        get { lock (_gate) return _warnings.ToArray(); }
    }

    /// <summary>Info-severity diagnostics.</summary>
    public IReadOnlyList<DiagnosticItem> Info
    {
        get { lock (_gate) return _info.ToArray(); }
    }

    /// <summary>Whether no diagnostics are currently shown.</summary>
    public bool IsEmpty
    {
        get { lock (_gate) return _items.Count == 0; }
    }

    /// <summary>Whether any warning or error diagnostic is present.</summary>
    public bool HasIssues
    {
        get { lock (_gate) return _errors.Count > 0 || _warnings.Count > 0; }
    }

    /// <summary>Replaces the current set with the supplied structured diagnostics.</summary>
    public void SetDiagnostics(IEnumerable<ApiDiagnostic>? diagnostics)
    {
        var mapped = diagnostics is null
            ? Array.Empty<DiagnosticItem>()
            : diagnostics.Select(ErrorPresenter.PresentDiagnostic).ToArray();
        Replace(mapped);
    }

    /// <summary>Replaces the current set from a presented error, including its own error entry
    /// when the error carries no diagnostics.</summary>
    public void SetError(PresentedError? error)
    {
        if (error is null)
        {
            Replace([]);
            return;
        }
        var mapped = error.Diagnostics.Count > 0
            ? error.Diagnostics
            : [new DiagnosticItem(
                error.Code,
                error.Severity,
                error.Message,
                error.Hint,
                null,
                error.Details,
                error.SuggestedActions)];
        Replace(mapped.ToArray());
    }

    /// <summary>Clears the diagnostic set.</summary>
    public void Clear() => Replace([]);

    private void Replace(IReadOnlyList<DiagnosticItem> mapped)
    {
        lock (_gate)
        {
            _items.Clear();
            _errors.Clear();
            _warnings.Clear();
            _info.Clear();
            foreach (var item in mapped)
            {
                _items.Add(item);
                switch (item.Severity)
                {
                    case ApiSeverity.Error:
                        _errors.Add(item);
                        break;
                    case ApiSeverity.Warning:
                        _warnings.Add(item);
                        break;
                    default:
                        _info.Add(item);
                        break;
                }
            }
        }
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }
}
