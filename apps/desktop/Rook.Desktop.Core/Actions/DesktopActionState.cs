using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.Core.Actions;

/// <summary>Explicit lifecycle phase of a toolkit-neutral desktop action. Surfaces bind these
/// phases and flags instead of inferring product decisions from prose or command state.</summary>
public enum DesktopActionPhase
{
    /// <summary>No plan, approval or operation has started.</summary>
    Idle,

    /// <summary>The read-only plan request is in flight.</summary>
    Planning,

    /// <summary>A reviewed plan or single-step action is waiting for explicit consent.</summary>
    NeedsConsent,

    /// <summary>The plan cannot be applied or the action's prerequisite is unavailable.</summary>
    Blocked,

    /// <summary>The apply or single-step call is in flight before an operation handle is tracked.</summary>
    Executing,

    /// <summary>A hosted operation is tracked and running on the operation board.</summary>
    Running,

    /// <summary>The action or its tracked operation succeeded.</summary>
    Succeeded,

    /// <summary>The action or its tracked operation failed with a typed refusal.</summary>
    Failed,

    /// <summary>The plan was invalidated by state, catalog, resync or a consent refusal and must
    /// be planned again.</summary>
    Stale,

    /// <summary>A tracked operation reached the canceled terminal state.</summary>
    Canceled,
}

/// <summary>Immutable snapshot of an action view-model's state. Busy, blocked, consent, operation
/// running and error are explicit flags so a shell never derives product behaviour from prose.</summary>
public sealed record DesktopActionState(
    DesktopActionPhase Phase,
    bool IsBusy,
    bool IsBlocked,
    bool NeedsConsent,
    bool IsOperationRunning,
    bool IsStale,
    bool HasError,
    PresentedError? Error)
{
    /// <summary>Builds a state snapshot from a phase and an already presented, redacted error.</summary>
    public static DesktopActionState From(DesktopActionPhase phase, PresentedError? error) =>
        new(
            phase,
            phase is DesktopActionPhase.Planning or DesktopActionPhase.Executing,
            phase == DesktopActionPhase.Blocked,
            phase == DesktopActionPhase.NeedsConsent,
            phase == DesktopActionPhase.Running,
            phase == DesktopActionPhase.Stale,
            error is not null,
            error);
}
