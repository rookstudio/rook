using System.Windows.Input;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One diagnostic row projected from a Core diagnostic item for display.</summary>
public sealed class DiagnosticRowViewModel
{
    /// <summary>Creates an immutable diagnostic row.</summary>
    public DiagnosticRowViewModel(DiagnosticItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Code = item.Code;
        Message = item.Message;
        Hint = item.Hint;
        Path = item.Path;
        Tone = Presentation.Tone(StatusPresentation.FromSeverity(item.Severity));
        Severity = Presentation.SeverityToken(item.Severity);
        DetailsText = Presentation.FormatDetails(item.Details);
    }

    /// <summary>Stable diagnostic code.</summary>
    public string Code { get; }

    /// <summary>Redacted message.</summary>
    public string Message { get; }

    /// <summary>Optional remediation hint.</summary>
    public string? Hint { get; }

    /// <summary>Optional affected path.</summary>
    public string? Path { get; }

    /// <summary>Semantic tone token.</summary>
    public string Tone { get; }

    /// <summary>Lowercase severity token.</summary>
    public string Severity { get; }

    /// <summary>Formatted details pairs.</summary>
    public string DetailsText { get; }

    /// <summary>Whether a hint is present.</summary>
    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    /// <summary>Whether a path is present.</summary>
    public bool HasPath => !string.IsNullOrWhiteSpace(Path);

    /// <summary>Whether structured details are present.</summary>
    public bool HasDetails => !string.IsNullOrEmpty(DetailsText);
}

/// <summary>One suggested semantic action attached to an error banner or dialog.</summary>
public sealed class ErrorActionViewModel
{
    /// <summary>Creates an action projection.</summary>
    public ErrorActionViewModel(PresentedAction action, ICommand? command)
    {
        ArgumentNullException.ThrowIfNull(action);
        Kind = action.Kind;
        Subject = action.Subject;
        OperationId = action.OperationId;
        Parameters = action.Parameters ?? new Dictionary<string, string>(StringComparer.Ordinal);
        Command = command;
        Label = LabelFor(action.Kind);
    }

    /// <summary>Semantic kind token; UI branching never inspects message text.</summary>
    public string Kind { get; }

    /// <summary>Optional subject reference.</summary>
    public string? Subject { get; }

    /// <summary>Optional operation reference.</summary>
    public string? OperationId { get; }

    /// <summary>Optional structured parameters.</summary>
    public IReadOnlyDictionary<string, string> Parameters { get; }

    /// <summary>Display label derived from the closed action kind.</summary>
    public string Label { get; }

    /// <summary>Command executing the action, when the host supplied one.</summary>
    public ICommand? Command { get; }

    /// <summary>Whether the action has an executable command.</summary>
    public bool CanExecute => Command is not null && Command.CanExecute(null);

    private static string LabelFor(string kind) => kind switch
    {
        PresentedActionKinds.Retry => "Retry",
        PresentedActionKinds.StartDaemon => "Start daemon",
        PresentedActionKinds.RestartDaemon => "Restart daemon",
        PresentedActionKinds.RefreshState => "Refresh",
        PresentedActionKinds.ResetPagination => "Reload",
        PresentedActionKinds.ReviewPlan => "Review plan",
        PresentedActionKinds.ReattachOperation => "Reattach operation",
        PresentedActionKinds.DismissPrompt => "Dismiss prompt",
        PresentedActionKinds.WaitForOperations => "Wait for operations",
        PresentedActionKinds.OpenStatus => "Open status",
        PresentedActionKinds.OpenDiagnostics => "Open diagnostics",
        _ => kind,
    };
}

/// <summary>Projected presented error with redacted diagnostics and typed action commands.</summary>
public sealed class ErrorViewModel
{
    private ErrorViewModel(
        string code,
        string message,
        string? hint,
        string tone,
        string severity,
        IReadOnlyList<DiagnosticRowViewModel> diagnostics,
        IReadOnlyList<ErrorActionViewModel> actions)
    {
        Code = code;
        Message = message;
        Hint = hint;
        Tone = tone;
        Severity = severity;
        Diagnostics = diagnostics;
        Actions = actions;
    }

    /// <summary>Stable error code.</summary>
    public string Code { get; }

    /// <summary>Redacted human-readable message.</summary>
    public string Message { get; }

    /// <summary>Optional hint derived from structured diagnostics.</summary>
    public string? Hint { get; }

    /// <summary>Semantic tone token.</summary>
    public string Tone { get; }

    /// <summary>Lowercase severity token.</summary>
    public string Severity { get; }

    /// <summary>Projected diagnostics.</summary>
    public IReadOnlyList<DiagnosticRowViewModel> Diagnostics { get; }

    /// <summary>Suggested semantic actions and their commands.</summary>
    public IReadOnlyList<ErrorActionViewModel> Actions { get; }

    /// <summary>Whether a hint is present.</summary>
    public bool HasHint => !string.IsNullOrWhiteSpace(Hint);

    /// <summary>Whether diagnostics are present.</summary>
    public bool HasDiagnostics => Diagnostics.Count > 0;

    /// <summary>Whether actions are present.</summary>
    public bool HasActions => Actions.Count > 0;

    /// <summary>Projects a presented error. The action factory decides which typed actions are
    /// executable in the current surface; unknown kinds receive no command rather than being
    /// interpreted from prose.</summary>
    public static ErrorViewModel? From(
        PresentedError? error,
        Func<PresentedAction, ICommand?>? actionFactory = null)
    {
        if (error is null)
            return null;
        var diagnostics = error.Diagnostics
            .Select(item => new DiagnosticRowViewModel(item))
            .ToArray();
        var actions = error.SuggestedActions
            .Select(action => new ErrorActionViewModel(action, actionFactory?.Invoke(action)))
            .ToArray();
        return new ErrorViewModel(
            error.Code,
            error.Message,
            error.Hint,
            Presentation.Tone(StatusPresentation.FromSeverity(error.Severity)),
            Presentation.SeverityToken(error.Severity),
            diagnostics,
            actions);
    }
}
