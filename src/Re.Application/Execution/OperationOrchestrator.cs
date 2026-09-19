using Re.Abi;

namespace Re.Application.Execution;

/// <summary>Adapts value-returning application work to the shared operation and job contract.</summary>
public sealed class OperationOrchestrator
{
    private readonly OperationRunner _runner;

    /// <summary>Creates an orchestrator backed by the supplied job service.</summary>
    public OperationOrchestrator(
        IJobs jobs,
        int diagnosticLimit = 64,
        IProgress<OperationProgress>? progress = null)
    {
        _runner = new OperationRunner(jobs, diagnosticLimit, progress);
    }

    /// <summary>Runs existing value-returning work as a typed application operation.</summary>
    public Task<OperationResult<T>> RunAsync<T>(
        OperationPlan plan,
        string title,
        Func<OperationExecutionContext, CancellationToken, Task<T>> work,
        Func<OperationExecutionContext, CancellationToken, Task>? cleanup = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);

        return _runner.RunAsync(
            plan,
            title,
            async (execution, token) => OperationWorkResult<T>.Success(
                await work(execution, token).ConfigureAwait(false)),
            cleanup,
            ct);
    }

    /// <summary>Runs work that selects its typed terminal operation state.</summary>
    public Task<OperationResult<T>> RunResultAsync<T>(
        OperationPlan plan,
        string title,
        Func<OperationExecutionContext, CancellationToken, Task<OperationWorkResult<T>>> work,
        Func<OperationExecutionContext, CancellationToken, Task>? cleanup = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return _runner.RunAsync(plan, title, work, cleanup, ct);
    }
}
