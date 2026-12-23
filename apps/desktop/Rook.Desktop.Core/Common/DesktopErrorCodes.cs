namespace Rook.Desktop.Core.Common;

/// <summary>Stable error codes produced by the desktop core itself. Host and domain refusals keep
/// their own codes and are never translated into these.</summary>
public static class DesktopErrorCodes
{
    /// <summary>A query result was superseded by a generation, epoch or state revocation while it
    /// was loading; the caller can retry the request.</summary>
    public const string StateStale = "state.stale";

    /// <summary>No initial state cursor is available to start watching host state.</summary>
    public const string StateUnavailable = "state.unavailable";

    /// <summary>The requested number of simultaneously watched live operations is already tracked.</summary>
    public const string OperationTrackLimit = "operation.track-limit";

    /// <summary>Operation event history was trimmed before this client attached, so earlier logs
    /// and prompts could not be replayed.</summary>
    public const string OperationHistoryTruncated = "operation.history-truncated";

    /// <summary>Host summary bounds clipped or omitted pending prompt descriptors; the current
    /// prompt list is incomplete until a complete summary is read.</summary>
    public const string OperationPendingPromptsTruncated = "operation.pending-prompts-truncated";

    /// <summary>The daemon did not accept a resync acknowledgement; cached state remains resynced
    /// and the acknowledgement stays retryable.</summary>
    public const string ResyncAcknowledgementFailed = "resync.acknowledgement-failed";

    /// <summary>A completed operation's typed outcome could not be read; the terminal status and
    /// error from the stream remain authoritative.</summary>
    public const string OperationOutcomeUnavailable = "operation.outcome-unavailable";

    /// <summary>The operation watch failed after its bounded reconnect attempts.</summary>
    public const string OperationWatchFaulted = "operation.watch-faulted";

    /// <summary>A reviewed plan was invalidated by a state or catalog change.</summary>
    public const string PlanStale = "plan.stale";

    /// <summary>The reviewed plan was already handed to an apply call.</summary>
    public const string PlanAlreadyApplied = "plan.already-applied";

    /// <summary>The current route references a game that no longer exists.</summary>
    public const string RouteGameMissing = "route.game-missing";

    /// <summary>A persisted route token could not be understood and was replaced by Overview.</summary>
    public const string RouteInvalid = "route.invalid";

    /// <summary>The current route references a module surface that is no longer present.</summary>
    public const string RouteSurfaceMissing = "route.surface-missing";

    /// <summary>The current route references a module surface version or role the host cannot show.</summary>
    public const string RouteSurfaceUnsupported = "route.surface-unsupported";

    /// <summary>A launch preview was requested without an active target selection.</summary>
    public const string LaunchTargetRequired = "launch.target-required";

    /// <summary>A single-step action was asked to run outside its awaiting-consent state.</summary>
    public const string ActionNotReady = "action.not-ready";

    /// <summary>An operation started on the host but could not be attached to the desktop board;
    /// the operation id stays exposed so a surface can reconcile or cancel it.</summary>
    public const string ActionTrackingFailed = "action.tracking-failed";
}
