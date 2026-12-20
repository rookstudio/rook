using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Application.Reconciliation;

/// <summary>The reconciliation boundary consumed by modules and surfaces. Host composition owns
/// the implementation; a sandboxed module receives a host-call proxy implementing this contract
/// so kernel journaling and file effects stay in the host process.</summary>
public interface IReconciliationWorkflow
{
    /// <summary>Builds and validates a plan without applying an effect.</summary>
    Task<ReconciliationPlan> PlanAsync(
        ReconciliationTarget target,
        CancellationToken ct = default);

    /// <summary>Installs the selected subject from its desired state.</summary>
    Task<ReconciliationApplyResult> InstallAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null);

    /// <summary>Reconciles managed state while preserving declared seals.</summary>
    Task<ReconciliationApplyResult> RepairAsync(
        ReconciliationApplyRequest request,
        CancellationToken ct = default,
        IProgress<ReconcileProgress>? progress = null);

    /// <summary>Admits prepared override steps from a local archive into an instance.</summary>
    Task<ReconciliationApplyResult> StageOverridesAsync(
        ReconciliationTarget target,
        string archivePath,
        IReadOnlyList<PlannedStep> steps,
        CancellationToken ct = default);

    /// <summary>Checks the same promises install and repair apply.</summary>
    Task<ReconciliationInspection> InspectAsync(
        ReconciliationTarget target,
        CancellationToken ct = default);
}
