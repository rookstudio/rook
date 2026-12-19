using Re.Product.Api;

namespace Rook.Desktop.Core.Errors;

/// <summary>Stable semantic action tokens a surface can bind without parsing message text or
/// assembling command-line arguments.</summary>
public static class PresentedActionKinds
{
    /// <summary>Retry the refused read or operation start.</summary>
    public const string Retry = "retry";

    /// <summary>Start the daemon through the configured launcher.</summary>
    public const string StartDaemon = "daemon.start";

    /// <summary>Explicitly restart an incompatible daemon through
    /// <c>DaemonSessionCoordinator.RestartAsync</c>; Core never restarts implicitly.</summary>
    public const string RestartDaemon = "daemon.restart";

    /// <summary>Refresh state snapshots after a reload-required or resync signal.</summary>
    public const string RefreshState = "state.refresh";

    /// <summary>Reset paged feed cursors and reload the first page.</summary>
    public const string ResetPagination = "pagination.reset";

    /// <summary>Review or re-plan the effectful action.</summary>
    public const string ReviewPlan = "plan.review";

    /// <summary>Reattach the operation watch from its retained history.</summary>
    public const string ReattachOperation = "operation.reattach";

    /// <summary>Dismiss a prompt that is no longer pending.</summary>
    public const string DismissPrompt = "prompt.dismiss";

    /// <summary>Wait for active operations or a daemon drain to finish.</summary>
    public const string WaitForOperations = "operations.wait";

    /// <summary>Open the daemon status surface.</summary>
    public const string OpenStatus = "daemon.status";

    /// <summary>Open the diagnostics surface.</summary>
    public const string OpenDiagnostics = "diagnostics.open";
}

/// <summary>One semantic action a presented error recommends. It carries a closed token and
/// structured references, never prose or an argument vector.</summary>
public sealed record PresentedAction(
    string Kind,
    string? Subject = null,
    string? OperationId = null,
    IReadOnlyDictionary<string, string>? Parameters = null);

/// <summary>One redacted, structured diagnostic mapped for display.</summary>
public sealed record DiagnosticItem(
    string Code,
    ApiSeverity Severity,
    string Message,
    string? Hint,
    string? Path,
    IReadOnlyDictionary<string, string> Details,
    IReadOnlyList<PresentedAction> Actions);

/// <summary>A typed error mapped to presentation: redacted message/details, diagnostics grouped as
/// items, and semantic suggested actions chosen by code and typed next-action tokens.</summary>
public sealed record PresentedError(
    string Code,
    string Message,
    string? Hint,
    IReadOnlyDictionary<string, string> Details,
    IReadOnlyList<DiagnosticItem> Diagnostics,
    IReadOnlyList<PresentedAction> SuggestedActions,
    ApiSeverity Severity);
