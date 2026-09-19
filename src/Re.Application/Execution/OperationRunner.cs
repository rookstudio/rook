using Re.Abi;

namespace Re.Application.Execution;

/// <summary>Runs one planned application operation through the shared job service.</summary>
public sealed class OperationRunner
{
    private readonly IJobs _jobs;
    private readonly int _diagnosticLimit;
    private readonly IProgress<OperationProgress>? _progress;

    /// <summary>Creates an operation runner with bounded diagnostics.</summary>
    public OperationRunner(
        IJobs jobs,
        int diagnosticLimit = 64,
        IProgress<OperationProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentOutOfRangeException.ThrowIfLessThan(diagnosticLimit, 1);
        _jobs = jobs;
        _diagnosticLimit = diagnosticLimit;
        _progress = progress;
    }

    /// <summary>Runs planned work and optional cancellation or failure cleanup.</summary>
    public async Task<OperationResult<T>> RunAsync<T>(
        OperationPlan plan,
        string title,
        Func<OperationExecutionContext, CancellationToken, Task<OperationWorkResult<T>>> work,
        Func<OperationExecutionContext, CancellationToken, Task>? cleanup = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(work);

        OperationExecutionContext? execution = null;
        try
        {
            var completion = await _jobs.RunAsync(
                title,
                async (job, jobToken) =>
                {
                    execution = new OperationExecutionContext(
                        plan,
                        job,
                        _diagnosticLimit,
                        _progress);
                    return await work(execution, jobToken).ConfigureAwait(false);
                },
                ct).ConfigureAwait(false);

            var context = execution
                ?? throw new InvalidOperationException("The job service did not execute the operation delegate.");
            return Finish(plan.OperationId, context, completion);
        }
        catch (OperationCanceledException)
        {
            var context = execution;
            if (context is null)
                return OperationResult<T>.Canceled(plan.OperationId);

            context.PublishTerminal(OperationStatus.Canceled);
            var cleanupFailed = await CleanupAsync(context, cleanup).ConfigureAwait(false);
            return cleanupFailed
                ? OperationResult<T>.Failure(
                    plan.OperationId,
                    context.Diagnostics,
                    recoveryRequired: true)
                : OperationResult<T>.Canceled(plan.OperationId, context.Diagnostics);
        }
        catch (Exception exception)
        {
            var context = execution ?? OperationExecutionContext.Detached(
                plan,
                _diagnosticLimit,
                _progress);
            context.AddDiagnostic(new OperationDiagnostic(
                OperationDiagnosticSeverity.Error,
                "operation.failed",
                "The operation failed before it could complete.",
                exception.GetType().FullName));
            var cleanupFailed = await CleanupAsync(context, cleanup).ConfigureAwait(false);
            context.PublishTerminal(
                cleanupFailed ? OperationStatus.RecoveryRequired : OperationStatus.Failed);
            return OperationResult<T>.Failure(
                plan.OperationId,
                context.Diagnostics,
                recoveryRequired: cleanupFailed);
        }
    }

    private static OperationResult<T> Finish<T>(
        string operationId,
        OperationExecutionContext context,
        OperationWorkResult<T> completion)
    {
        context.PublishTerminal(completion.Status);
        return completion.Status switch
        {
            OperationStatus.Succeeded when completion.Value is not null =>
                OperationResult<T>.Success(operationId, completion.Value, context.Diagnostics),
            OperationStatus.Failed =>
                OperationResult<T>.Failure(operationId, completion.Value, context.Diagnostics),
            OperationStatus.RecoveryRequired =>
                OperationResult<T>.Failure(
                    operationId, completion.Value, context.Diagnostics, recoveryRequired: true),
            _ => throw new InvalidOperationException(
                $"Operation work returned unsupported status '{completion.Status}'."),
        };
    }

    private static async Task<bool> CleanupAsync(
        OperationExecutionContext context,
        Func<OperationExecutionContext, CancellationToken, Task>? cleanup)
    {
        if (cleanup is null)
            return false;
        try
        {
            await cleanup(context, CancellationToken.None).ConfigureAwait(false);
            return false;
        }
        catch (Exception exception)
        {
            context.AddDiagnostic(new OperationDiagnostic(
                OperationDiagnosticSeverity.Error,
                "cleanup.failed",
                "Cleanup did not complete; explicit recovery is required.",
                exception.GetType().FullName,
                Recoverable: true));
            return true;
        }
    }
}

/// <summary>The typed completion selected by operation work.</summary>
public sealed record OperationWorkResult<T>
{
    private OperationWorkResult(OperationStatus status, T? value)
    {
        Status = status;
        Value = value;
    }

    /// <summary>The requested terminal state.</summary>
    public OperationStatus Status { get; }

    /// <summary>The domain result, when work reached a reportable outcome.</summary>
    public T? Value { get; }

    /// <summary>Completes successfully.</summary>
    public static OperationWorkResult<T> Success(T value) =>
        new(OperationStatus.Succeeded, value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Completes with a typed failure already recorded in the execution context.</summary>
    public static OperationWorkResult<T> Failure() => new(OperationStatus.Failed, default);

    /// <summary>Completes unsuccessfully while preserving the typed domain outcome.</summary>
    public static OperationWorkResult<T> Failure(T value) =>
        new(OperationStatus.Failed, value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>Completes with durable state requiring an explicit recovery decision.</summary>
    public static OperationWorkResult<T> RecoveryRequired() =>
        new(OperationStatus.RecoveryRequired, default);

    /// <summary>Preserves the domain outcome that requires an explicit recovery decision.</summary>
    public static OperationWorkResult<T> RecoveryRequired(T value) =>
        new(OperationStatus.RecoveryRequired, value ?? throw new ArgumentNullException(nameof(value)));
}
