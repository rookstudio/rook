using Re.Application.Launching;
using Re.Host;

namespace Re.Application.Execution;

/// <summary>Runs production launch workflows through the shared job contract.</summary>
public sealed class LaunchOperationWorkflow
{
    private readonly OperationOrchestrator _orchestrator;
    private readonly LaunchWorkflow _workflow;

    /// <summary>Creates a GUI-neutral operation decorator over production launch.</summary>
    public LaunchOperationWorkflow(OperationOrchestrator orchestrator, LaunchWorkflow workflow)
    {
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    }

    /// <summary>Launches one subject through the existing launch workflow and process adapter.</summary>
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        CancellationToken ct = default) => RunAsync(operationId, request, null, ct);

    /// <summary>Launches with provider-owned material projected by the existing launch workflow.</summary>
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        LaunchSecretMaterial secret,
        CancellationToken ct = default) => RunAsync(operationId, request, secret, ct);

    private Task<OperationResult<ApplicationLaunchResult>> RunAsync(
        string operationId,
        ApplicationLaunchRequest request,
        LaunchSecretMaterial? secret,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = new OperationPlan(operationId,
        [
            new OperationStage("prepare", "Prepare launch", 1, 1, 0),
            new OperationStage("launch", "Run supervised process", 8, 1, 0),
            new OperationStage("finalize", "Finalize launch", 1, 1, 0),
        ]);
        return _orchestrator.RunResultAsync(
            plan,
            "Launch",
            async (execution, token) =>
            {
                token.ThrowIfCancellationRequested();
                execution.Report("prepare", 1, currentItem: request.Target.Subject);
                token.ThrowIfCancellationRequested();
                var result = secret is null
                    ? await _workflow.LaunchAsync(request, token).ConfigureAwait(false)
                    : await _workflow.LaunchAsync(request, secret, token).ConfigureAwait(false);
                execution.Report("launch", 1, currentItem: request.Target.Subject);
                if (!result.Succeeded)
                {
                    execution.AddDiagnostic(new OperationDiagnostic(
                        OperationDiagnosticSeverity.Error,
                        result.Refusal is not null ? "launch.refused" : "launch.failed",
                        result.Refusal ?? result.Error ?? "The launched process did not complete successfully.",
                        Recoverable: result.RecoveryRequired));
                }
                token.ThrowIfCancellationRequested();
                execution.Report("finalize", 1, currentItem: request.Target.Subject);
                // A declined dry run is a success (nothing was proposed); a refused or failed launch
                // keeps its domain result while reporting the truthful terminal status, and a launch
                // blocked on recovery surfaces the decision the operator still owes.
                return result.Succeeded
                    ? OperationWorkResult<ApplicationLaunchResult>.Success(result)
                    : result.RecoveryRequired
                        ? OperationWorkResult<ApplicationLaunchResult>.RecoveryRequired(result)
                        : OperationWorkResult<ApplicationLaunchResult>.Failure(result);
            },
            ct: ct);
    }
}
