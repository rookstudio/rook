using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.Core.Actions;

/// <summary>Shared monotonic state surface for desktop actions. It holds only the explicit phase and
/// presented error, raises change notifications and guarantees that a disposed action ignores
/// late asynchronous completions without cancelling host work.</summary>
public abstract class ActionViewModelBase : ObservableObject, IDisposable
{
    private readonly object _gate = new();
    private DesktopActionPhase _phase = DesktopActionPhase.Idle;
    private PresentedError? _error;
    private bool _disposed;

    /// <summary>Raised after any observable action state changes.</summary>
    public event Action? Changed;

    /// <summary>Current lifecycle phase.</summary>
    public DesktopActionPhase Phase
    {
        get { lock (_gate) return _phase; }
    }

    /// <summary>Current presented, redacted error, or null.</summary>
    public PresentedError? Error
    {
        get { lock (_gate) return _error; }
    }

    /// <summary>Whether an error is currently presented.</summary>
    public bool HasError => Error is not null;

    /// <summary>Whether a plan or mutation request is currently in flight.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate)
                return _phase is DesktopActionPhase.Planning or DesktopActionPhase.Executing;
        }
    }

    /// <summary>Whether the action is blocked and cannot be applied.</summary>
    public bool IsBlocked => Phase == DesktopActionPhase.Blocked;

    /// <summary>Whether explicit consent is required before applying or executing.</summary>
    public bool NeedsConsent => Phase == DesktopActionPhase.NeedsConsent;

    /// <summary>Whether a hosted operation is currently tracked as running.</summary>
    public bool IsOperationRunning => Phase == DesktopActionPhase.Running;

    /// <summary>Whether the reviewed plan is stale and must be planned again.</summary>
    public bool IsStale => Phase == DesktopActionPhase.Stale;

    /// <summary>Whether this view model has been disposed.</summary>
    public bool IsDisposed
    {
        get { lock (_gate) return _disposed; }
    }

    /// <summary>Immutable snapshot of the current phase and error flags.</summary>
    public DesktopActionState State
    {
        get
        {
            lock (_gate)
                return DesktopActionState.From(_phase, _error);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases derived resources; host operations are never cancelled from here.</summary>
    protected virtual void DisposeCore()
    {
    }

    /// <summary>Replaces phase and error atomically and notifies when either changed.</summary>
    protected bool UpdateState(DesktopActionPhase phase, PresentedError? error)
    {
        var changed = false;
        lock (_gate)
        {
            if (_disposed)
                return false;
            if (_phase != phase || !Equals(_error, error))
            {
                _phase = phase;
                _error = error;
                changed = true;
            }
        }
        if (changed)
            NotifyChanged();
        return changed;
    }

    /// <summary>Replaces only the presented error while preserving the current phase.</summary>
    protected bool SetError(PresentedError? error)
    {
        var changed = false;
        lock (_gate)
        {
            if (_disposed)
                return false;
            if (!Equals(_error, error))
            {
                _error = error;
                changed = true;
            }
        }
        if (changed)
            NotifyChanged();
        return changed;
    }

    /// <summary>Raises change notifications for every bindable action property.</summary>
    protected void NotifyChanged()
    {
        if (IsDisposed)
            return;
        OnPropertyChanged(string.Empty);
        Changed?.Invoke();
    }

    /// <summary>Throws when the action was disposed.</summary>
    protected void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(IsDisposed, this);

    /// <summary>Whether a refusal requires explicit re-approval or re-planning rather than a retry.</summary>
    protected static bool IsConsentRefusal(string code) => code is
        ApiErrorCodes.ConsentRequired
        or ApiErrorCodes.ConsentPlanMismatch
        or ApiErrorCodes.PlanNotApplicable;
}
