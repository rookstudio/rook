namespace Re.Application.Doctor;

/// <summary>Kind of safe repair action derived from a doctor finding.</summary>
public enum RepairActionKind
{
    /// <summary>Rebuild or reconcile reconstructible managed state through its normal operation.</summary>
    ReconcileManagedState,
    /// <summary>Ask for an explicit durable recovery decision without replaying an effect.</summary>
    RequestRecoveryDecision,
}

/// <summary>A safe repair proposal referencing only stable diagnostic codes.</summary>
public sealed record RepairAction(
    DoctorArea Area,
    string Probe,
    string FindingCode,
    string Remediation,
    RepairActionKind Kind);

/// <summary>Repair actions plus findings deliberately excluded from automatic repair.</summary>
public sealed record RepairProposal(
    IReadOnlyList<RepairAction> Actions,
    IReadOnlyList<DoctorDiagnostic> Excluded);

/// <summary>Builds repair proposals without replaying process effects or touching user-owned data.</summary>
public static class DoctorRepairPlanner
{
    /// <summary>Separates safe managed-state reconciliation from protected findings.</summary>
    public static RepairProposal Plan(DoctorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var actions = new List<RepairAction>();
        var excluded = new List<DoctorDiagnostic>();

        foreach (var diagnostic in report.Diagnostics)
        {
            if (diagnostic.Remediation is null)
                continue;

            var kind = diagnostic.RepairDisposition switch
            {
                DoctorRepairDisposition.ManagedState => RepairActionKind.ReconcileManagedState,
                DoctorRepairDisposition.ExplicitRecovery => RepairActionKind.RequestRecoveryDecision,
                _ => (RepairActionKind?)null,
            };

            if (kind is null)
            {
                if (diagnostic.RepairDisposition is DoctorRepairDisposition.UserOwnedData
                    or DoctorRepairDisposition.IndeterminateProcess)
                {
                    excluded.Add(diagnostic);
                }
                continue;
            }

            actions.Add(new RepairAction(
                diagnostic.Area,
                diagnostic.Probe,
                diagnostic.Code,
                diagnostic.Remediation,
                kind.Value));
        }

        return new RepairProposal(
            Array.AsReadOnly(actions.ToArray()),
            Array.AsReadOnly(excluded.ToArray()));
    }
}
