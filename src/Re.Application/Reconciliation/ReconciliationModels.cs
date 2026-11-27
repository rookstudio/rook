using Re.Abi;
using Re.Kernel;
using Re.Kernel.Contracts;

namespace Re.Application.Reconciliation;

/// <summary>An opaque subject selected for reconciliation.</summary>
public sealed record ReconciliationTarget(string Subject, string? Kind = null);

/// <summary>Source prefixes explicitly approved for one operation.</summary>
public sealed record ReconciliationSourceConsent(
    bool AllDeclared,
    IReadOnlyList<string> Prefixes)
{
    /// <summary>Grants no outside reach.</summary>
    public static ReconciliationSourceConsent None { get; } = new(false, []);

    /// <summary>Grants every prefix declared by the selected ecosystem.</summary>
    public static ReconciliationSourceConsent All { get; } = new(true, []);
}

/// <summary>Input for an effectful reconciliation.</summary>
public sealed record ReconciliationApplyRequest(
    ReconciliationTarget Target,
    ReconciliationSourceConsent Sources,
    IReadOnlyList<int> ApprovedIrreversibleStages);

/// <summary>One outside source declared by the selected ecosystem.</summary>
public sealed record ReconciliationSource(string Kind, string Prefix, string Purpose);

/// <summary>One proposed stage in a reconciliation plan.</summary>
public sealed record ReconciliationStage(
    int Stage,
    int Steps,
    int PayloadBytes,
    bool Irreversible,
    string Consent,
    IReadOnlyList<string> RefusalCodes);

/// <summary>A GUI-neutral dry-run result.</summary>
public sealed record ReconciliationPlan(
    PluginId Source,
    EntityRef Subject,
    IReadOnlyList<ReconciliationStage> Stages,
    bool Reflink,
    IReadOnlyList<ReconciliationSource> Sources,
    long NetworkBytes = 0,
    bool SameVolume = true,
    IReadOnlyList<ReconciliationSource>? ReachedSources = null);

/// <summary>One failed step and its stable diagnostic code.</summary>
public sealed record ReconciliationFailure(StepId Step, string Code);

/// <summary>One interrupted step classified before new effects began.</summary>
public sealed record ReconciliationRecovery(
    StepId Step,
    RecoveryCase Case,
    IReadOnlyList<string> Targets);

/// <summary>The typed result of install or repair.</summary>
public sealed record ReconciliationApplyResult(
    PluginId Source,
    EntityRef Subject,
    OperationStatus Status,
    string Code,
    OutcomeKind Outcome,
    int Applied,
    int Skipped,
    IReadOnlyList<ReconciliationFailure> Failed,
    IReadOnlyList<int> DeclinedStages,
    IReadOnlyList<ReconciliationRecovery> Recovered,
    IReadOnlyList<string> UnconsentedSources)
{
    /// <summary>Whether the requested desired state was fully reached.</summary>
    public bool Succeeded => Status == OperationStatus.Succeeded;
}

/// <summary>Whether the current world satisfies the selected ecosystem's promises.</summary>
public sealed record ReconciliationInspection(
    PluginId Source,
    EntityRef Subject,
    int Planned,
    IReadOnlyList<string> Unsatisfied)
{
    /// <summary>Whether every planned promise is present.</summary>
    public bool IsSatisfied => Unsatisfied.Count == 0;
}
