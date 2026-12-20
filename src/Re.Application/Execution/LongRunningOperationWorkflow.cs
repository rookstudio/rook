using Re.Application.Reconciliation;
using Re.Kernel;

namespace Re.Application.Execution;

/// <summary>Runs production reconciliation workflows through the shared job contract.</summary>
public sealed class ReconciliationOperationWorkflow
{
    private readonly OperationOrchestrator _orchestrator;
    private readonly IReconciliationWorkflow _workflow;

    /// <summary>Creates a GUI-neutral operation decorator over production reconciliation.</summary>
    public ReconciliationOperationWorkflow(
        OperationOrchestrator orchestrator,
        IReconciliationWorkflow workflow)
    {
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
    }

    /// <summary>Installs one subject using a caller-stable operation id.</summary>
    public Task<OperationResult<ReconciliationApplyResult>> InstallAsync(
        string operationId,
        ReconciliationApplyRequest request,
        CancellationToken ct = default) => RunAsync(operationId, request, repair: false, ct);

    /// <summary>Repairs one subject using a caller-stable operation id.</summary>
    public Task<OperationResult<ReconciliationApplyResult>> RepairAsync(
        string operationId,
        ReconciliationApplyRequest request,
        CancellationToken ct = default) => RunAsync(operationId, request, repair: true, ct);

    private async Task<OperationResult<ReconciliationApplyResult>> RunAsync(
        string operationId,
        ReconciliationApplyRequest request,
        bool repair,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var described = await _workflow.PlanAsync(request.Target, ct).ConfigureAwait(false);
        var totalFiles = described.Stages.Sum(stage => (long)stage.Steps);
        var totalBytes = described.Stages.Sum(stage => (long)stage.PayloadBytes);
        var plan = new OperationPlan(operationId,
        [
            new OperationStage("prepare", "Prepare reconciliation", 1, 0, 0),
            new OperationStage(
                "reconcile",
                repair ? "Repair managed state" : "Install managed state",
                8,
                totalFiles,
                totalBytes),
            new OperationStage("finalize", "Finalize reconciliation", 1, 0, 0),
        ]);
        return await _orchestrator.RunResultAsync(
            plan,
            repair ? "Repair" : "Install",
            async (execution, token) =>
            {
                token.ThrowIfCancellationRequested();
                execution.Report("prepare", currentItem: request.Target.Subject);
                token.ThrowIfCancellationRequested();
                // Each settled step streams into the reconcile stage, so the caller sees files and
                // bytes advance as work lands rather than a single jump at the end.
                var streamed = new Progress<ReconcileProgress>(report => execution.Report(
                    "reconcile",
                    Math.Min(totalFiles, report.CompletedSteps),
                    Math.Min(totalBytes, report.CompletedBytes),
                    report.CurrentStep ?? request.Target.Subject));
                var result = repair
                    ? await _workflow.RepairAsync(request, token, streamed).ConfigureAwait(false)
                    : await _workflow.InstallAsync(request, token, streamed).ConfigureAwait(false);
                var completedFiles = Math.Min(totalFiles, result.Applied + result.Skipped);
                var completedBytes = result.Succeeded ? totalBytes : 0;
                var currentItem = result.Failed.FirstOrDefault()?.Step.Value ?? request.Target.Subject;
                execution.Report("reconcile", completedFiles, completedBytes, currentItem);
                AddDiagnostics(execution, result);
                token.ThrowIfCancellationRequested();
                execution.Report("finalize", currentItem: request.Target.Subject);
                // The detailed apply result travels with every terminal status, so a failed or
                // recovery-required reconciliation still exposes its applied/skipped/failed detail.
                return result.Status switch
                {
                    OperationStatus.Succeeded => OperationWorkResult<ReconciliationApplyResult>.Success(result),
                    OperationStatus.RecoveryRequired => OperationWorkResult<ReconciliationApplyResult>.RecoveryRequired(result),
                    _ => OperationWorkResult<ReconciliationApplyResult>.Failure(result),
                };
            },
            ct: ct).ConfigureAwait(false);
    }

    private static void AddDiagnostics(
        OperationExecutionContext execution,
        ReconciliationApplyResult result)
    {
        foreach (var failure in result.Failed)
        {
            execution.AddDiagnostic(new OperationDiagnostic(
                OperationDiagnosticSeverity.Error,
                failure.Code,
                "A reconciliation step did not complete.",
                failure.Step.Value));
        }
        if (result.DeclinedStages.Count > 0)
        {
            execution.AddDiagnostic(new OperationDiagnostic(
                OperationDiagnosticSeverity.Warning,
                "reconciliation.approval-required",
                "One or more reconciliation stages require approval."));
        }
        if (result.UnconsentedSources.Count > 0)
        {
            execution.AddDiagnostic(new OperationDiagnostic(
                OperationDiagnosticSeverity.Warning,
                "reconciliation.source-consent-required",
                "One or more declared sources require consent."));
        }
    }
}
