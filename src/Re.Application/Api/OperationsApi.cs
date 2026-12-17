using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<Page<OperationSummary>> QueryOperationsAsync(
        OperationsQuery query, CancellationToken ct = default) =>
        _operations.QueryOperationsAsync(query, ct);

    /// <inheritdoc />
    public Task<OperationSummary?> GetOperationAsync(
        string operationId, CancellationToken ct = default) =>
        _operations.GetOperationAsync(operationId, ct);

    /// <inheritdoc />
    public IAsyncEnumerable<OperationEvent> WatchOperationAsync(
        string operationId, long afterSequence, CancellationToken ct = default) =>
        _operations.WatchOperationAsync(operationId, afterSequence, ct);

    /// <inheritdoc />
    public Task<CancelResult> CancelOperationAsync(
        string operationId, CancellationToken ct = default) =>
        _operations.CancelOperationAsync(operationId, ct);

    /// <inheritdoc />
    public Task<PromptAnswerResult> AnswerPromptAsync(
        string operationId, PromptAnswer answer, CancellationToken ct = default) =>
        _operations.AnswerPromptAsync(operationId, answer, ct);

    /// <inheritdoc />
    public Task<OperationOutcome<T>?> GetOperationOutcomeAsync<T>(
        string operationId, CancellationToken ct = default) =>
        _operations.GetOperationOutcomeAsync<T>(operationId, ct);
}
