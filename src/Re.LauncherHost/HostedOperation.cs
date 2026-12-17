using Re.Application;
using Re.Product;
using Re.Product.Api;

namespace Re.LauncherHost;

/// <summary>The execution context handed to work started through a generation's trusted
/// in-process operation dispatcher. It exposes the coordinator's progress, log, prompt and
/// cancellation semantics without leaking presentation or transport types.</summary>
internal sealed record HostedOperationContext(
    string OperationId,
    CancellationToken CancellationToken,
    Action<OperationProgress> ReportProgress,
    Action<string, string> Log,
    Func<OperationPrompt, CancellationToken, Task<PromptAnswer>> PromptAsync);

/// <summary>The typed outcome a hosted operation work callback returns. The production wrapper
/// maps it to the coordinator's typed result contract once; callers never serialize JSON.</summary>
internal sealed record HostedOperationOutcome<T>(
    OperationStatus Status,
    T? Value,
    ApiError? Error,
    IReadOnlyList<ApiDiagnostic> Diagnostics)
{
    internal bool Succeeded => Status == OperationStatus.Succeeded;

    internal static HostedOperationOutcome<T> Success(
        T value, IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.Succeeded, value, null, diagnostics ?? []);

    internal static HostedOperationOutcome<T> Failure(
        ApiError error, T? value = default, IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(OperationStatus.Failed, value, error, diagnostics ?? error.Diagnostics ?? []);

    internal static HostedOperationOutcome<T> RecoveryRequired(
        ApiError error, T? value = default, IReadOnlyList<ApiDiagnostic>? diagnostics = null) =>
        new(
            OperationStatus.RecoveryRequired,
            value,
            error,
            diagnostics ?? error.Diagnostics ?? []);
}

/// <summary>One trusted in-process operation body hosted by a generation's coordinator.</summary>
internal delegate Task<HostedOperationOutcome<T>> HostedOperationWork<T>(
    HostedOperationContext context,
    CancellationToken ct);
