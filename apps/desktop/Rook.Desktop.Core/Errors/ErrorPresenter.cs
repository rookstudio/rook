using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Rook.Desktop.Core.Errors;

/// <summary>Maps host refusals and diagnostics to toolkit-neutral presentation. Decisions use the
/// stable error code, structured details and typed next-action tokens only; human message text is
/// never inspected.</summary>
public static class ErrorPresenter
{
    private static readonly IReadOnlyDictionary<string, string> EmptyDetails =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Presents a typed refusal carried by an <see cref="ApiException"/>.</summary>
    public static PresentedError Present(ApiException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Present(exception.Error);
    }

    /// <summary>Presents an unhandled exception without exposing stack details. Typed API refusals
    /// keep their structured error; cancellation keeps its daemon code.</summary>
    public static PresentedError Present(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception switch
        {
            ApiException api => Present(api),
            OperationCanceledException => new PresentedError(
                DaemonErrorCodes.Cancelled,
                "The request was cancelled.",
                null,
                EmptyDetails,
                [],
                [],
                ApiSeverity.Warning),
            _ => new PresentedError(
                ApiErrorCodes.Failed,
                ApiRedaction.RedactText(exception.Message),
                null,
                EmptyDetails,
                [],
                [],
                ApiSeverity.Error),
        };
    }

    /// <summary>Presents a structured <see cref="ApiError"/>, redacting details and diagnostics.</summary>
    public static PresentedError Present(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var redacted = ApiRedaction.Redact(error);
        var details = redacted.Details ?? EmptyDetails;
        var diagnostics = (redacted.Diagnostics ?? [])
            .Select(PresentDiagnostic)
            .ToArray();
        var hint = diagnostics.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Hint))?.Hint;
        if (hint is null && redacted.Code == ModuleErrorCodes.RegistryUnavailable)
            hint = details.GetValueOrDefault("reason");
        var actions = BuildActions(redacted.Code, details, diagnostics);
        return new PresentedError(
            redacted.Code,
            redacted.Message,
            hint,
            details,
            diagnostics,
            actions,
            SeverityFor(redacted.Code));
    }

    /// <summary>Presents one structured diagnostic with redacted text and typed actions.</summary>
    public static DiagnosticItem PresentDiagnostic(ApiDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var redacted = ApiRedaction.Redact(diagnostic);
        var actions = (redacted.Actions ?? [])
            .Select(action => MapNextAction(action))
            .ToArray();
        return new DiagnosticItem(
            redacted.Code,
            redacted.Severity,
            redacted.Message,
            redacted.Hint,
            redacted.Path,
            redacted.Details ?? EmptyDetails,
            actions);
    }

    private static IReadOnlyList<PresentedAction> BuildActions(
        string code,
        IReadOnlyDictionary<string, string> details,
        IReadOnlyList<DiagnosticItem> diagnostics)
    {
        var operationId = details.TryGetValue("operationId", out var id) && !string.IsNullOrWhiteSpace(id)
            ? id
            : null;
        var promptId = details.TryGetValue("promptId", out var prompt) && !string.IsNullOrWhiteSpace(prompt)
            ? prompt
            : null;
        IReadOnlyDictionary<string, string>? PromptParameters() => promptId is null
            ? null
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["promptId"] = promptId,
            };
        var actions = new List<PresentedAction>();
        switch (code)
        {
            case DaemonErrorCodes.Unavailable:
                actions.Add(new PresentedAction(PresentedActionKinds.Retry));
                actions.Add(new PresentedAction(PresentedActionKinds.StartDaemon));
                break;
            case DaemonErrorCodes.ConnectionClosed:
                actions.Add(new PresentedAction(PresentedActionKinds.Retry));
                break;
            case DaemonErrorCodes.RestartRequired:
            case DaemonErrorCodes.ProtocolMismatch:
            case DaemonErrorCodes.ApiIncompatible:
            case DaemonErrorCodes.CapabilityUnsupported:
            case DaemonErrorCodes.ModuleContractMismatch:
                actions.Add(new PresentedAction(PresentedActionKinds.RestartDaemon));
                actions.Add(new PresentedAction(PresentedActionKinds.OpenStatus));
                break;
            case DaemonErrorCodes.ReloadRequired:
                actions.Add(new PresentedAction(PresentedActionKinds.RefreshState));
                break;
            case ApiErrorCodes.StaleCursor:
            case ApiErrorCodes.InvalidCursor:
                actions.Add(new PresentedAction(PresentedActionKinds.ResetPagination));
                break;
            case ApiErrorCodes.ConsentRequired:
            case ApiErrorCodes.ConsentPlanMismatch:
            case ApiErrorCodes.PlanNotApplicable:
            case Common.DesktopErrorCodes.PlanStale:
                actions.Add(new PresentedAction(PresentedActionKinds.ReviewPlan));
                break;
            case ApiErrorCodes.OperationResyncRequired:
                actions.Add(new PresentedAction(
                    PresentedActionKinds.ReattachOperation,
                    OperationId: operationId));
                break;
            case ApiErrorCodes.PromptStale:
            case ApiErrorCodes.PromptNotFound:
                actions.Add(new PresentedAction(
                    PresentedActionKinds.DismissPrompt,
                    OperationId: operationId,
                    Parameters: PromptParameters()));
                break;
            case ApiErrorCodes.OperationFinished:
                actions.Add(new PresentedAction(
                    PresentedActionKinds.RefreshState,
                    OperationId: operationId));
                if (promptId is not null)
                {
                    actions.Add(new PresentedAction(
                        PresentedActionKinds.DismissPrompt,
                        OperationId: operationId,
                        Parameters: PromptParameters()));
                }
                break;
            case ApiErrorCodes.OperationNotFound:
                actions.Add(new PresentedAction(PresentedActionKinds.RefreshState));
                break;
            case ApiErrorCodes.DaemonBusy:
                actions.Add(new PresentedAction(PresentedActionKinds.WaitForOperations));
                break;
            case ApiErrorCodes.CapabilityUnavailable:
                actions.Add(new PresentedAction(PresentedActionKinds.OpenDiagnostics));
                break;
            case ModuleErrorCodes.CatalogUnavailable:
            case ModuleErrorCodes.RegistryUnavailable:
                actions.Add(new PresentedAction(PresentedActionKinds.Retry));
                break;
            case ModuleErrorCodes.NotFound:
            case ModuleErrorCodes.DuplicateId:
            case Common.DesktopErrorCodes.OperationPendingPromptsTruncated:
                actions.Add(new PresentedAction(PresentedActionKinds.RefreshState));
                break;
            case Common.DesktopErrorCodes.ResyncAcknowledgementFailed:
                actions.Add(new PresentedAction(PresentedActionKinds.Retry));
                break;
            default:
                break;
        }

        foreach (var action in diagnostics.SelectMany(item => item.Actions))
        {
            if (!actions.Any(existing => SameAction(existing, action)))
                actions.Add(action);
        }
        return actions;
    }

    private static PresentedAction MapNextAction(NextAction action)
    {
        var redacted = ApiRedaction.Redact(action);
        return new PresentedAction(
            redacted.Kind,
            redacted.Subject,
            redacted.OperationId,
            redacted.Parameters);
    }

    private static bool SameAction(PresentedAction left, PresentedAction right) =>
        string.Equals(left.Kind, right.Kind, StringComparison.Ordinal)
        && string.Equals(left.Subject, right.Subject, StringComparison.Ordinal)
        && string.Equals(left.OperationId, right.OperationId, StringComparison.Ordinal)
        && SameParameters(left.Parameters, right.Parameters);

    private static bool SameParameters(
        IReadOnlyDictionary<string, string>? left,
        IReadOnlyDictionary<string, string>? right)
    {
        var leftCount = left?.Count ?? 0;
        var rightCount = right?.Count ?? 0;
        if (leftCount != rightCount)
            return false;
        if (leftCount == 0)
            return true;
        foreach (var pair in left!)
        {
            if (!right!.TryGetValue(pair.Key, out var value)
                || !string.Equals(pair.Value, value, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    private static ApiSeverity SeverityFor(string code) => code switch
    {
        ApiErrorCodes.StaleCursor
            or ApiErrorCodes.InvalidCursor
            or ApiErrorCodes.ConsentRequired
            or ApiErrorCodes.ConsentPlanMismatch
            or ApiErrorCodes.PlanNotApplicable
            or ApiErrorCodes.OperationResyncRequired
            or ApiErrorCodes.OperationFinished
            or ApiErrorCodes.PromptStale
            or ApiErrorCodes.PromptNotFound
            or ApiErrorCodes.CapabilityUnavailable
            or DaemonErrorCodes.ReloadRequired
            or Common.DesktopErrorCodes.PlanStale
            or Common.DesktopErrorCodes.OperationPendingPromptsTruncated
            or Common.DesktopErrorCodes.ResyncAcknowledgementFailed
            => ApiSeverity.Warning,
        DaemonErrorCodes.Cancelled => ApiSeverity.Warning,
        _ => ApiSeverity.Error,
    };
}
