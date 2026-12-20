using Re.Application.Launching;

namespace Re.Application.Execution;

/// <summary>Runs production launch workflows through the shared job contract.</summary>
public sealed class LaunchOperationWorkflow
{
    private readonly OperationOrchestrator _orchestrator;
    private readonly ILaunchWorkflow _workflow;

    /// <summary>Creates a GUI-neutral operation decorator over production launch.</summary>
    public LaunchOperationWorkflow(OperationOrchestrator orchestrator, ILaunchWorkflow workflow)
    {
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    }

    /// <summary>Launches one subject through the existing launch workflow and process adapter.</summary>
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        CancellationToken ct = default) => RunAsync(operationId, request, [], ct);

    /// <summary>Launches with provider-owned material projected by the existing launch workflow.</summary>
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        LaunchSecretMaterial secret,
        CancellationToken ct = default) =>
        RunAsync(operationId, request, secret is null ? [] : [secret], ct);

    /// <summary>Launches with several provider-owned materials projected by the launch workflow.</summary>
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct = default) => RunAsync(operationId, request, materials, ct);

    private Task<OperationResult<ApplicationLaunchResult>> RunAsync(
        string operationId,
        ApplicationLaunchRequest request,
        IReadOnlyList<LaunchSecretMaterial> materials,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(materials);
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
                var result = await _workflow.LaunchAsync(request, materials, token)
                    .ConfigureAwait(false);
                execution.Report("launch", 1, currentItem: request.Target.Subject);
                if (!result.Succeeded)
                {
                    execution.AddDiagnostic(new OperationDiagnostic(
                        OperationDiagnosticSeverity.Error,
                        result.Refusal?.Code ?? "launch.failed",
                        result.Refusal?.Message ?? result.Error ?? "The launched process did not complete successfully.",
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
