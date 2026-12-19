using Re.Application;
using Re.Product;

namespace Re.Product.Api;

/// <summary>Query for installed content profiles.</summary>
public sealed record ContentProfilesQuery(
    string? GameId = null,
    string? InstanceId = null,
    string? Kind = null,
    bool IncludeDisabled = true,
    PageRequest? Page = null);

/// <summary>Bounded content catalog search query; paging and page size come only from
/// <see cref="Page"/>.</summary>
public sealed record ContentSearchQuery(
    string Query,
    string? GameId = null,
    string? InstanceId = null,
    string? Kind = null,
    string? Source = null,
    PageRequest? Page = null);

/// <summary>Typed content installation plan command.</summary>
public sealed record ContentPlanCommand(
    string InstanceId,
    IReadOnlyList<ContentSelection> Selections,
    string? GameId = null,
    string Policy = ContentVersionPolicies.LatestCompatible);

/// <summary>Resolved content plan with typed effects and no next-argv prose.</summary>
public sealed record ContentPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string GameId,
    string InstanceId,
    string? DisplayName,
    IReadOnlyList<ContentPackage> Packages,
    IReadOnlyList<ContentConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<ContentSource> Sources)
    : EffectPlanView(PlanId, PlanHash, CanApply, Effects, RequiredGrants, Diagnostics);

/// <summary>Apply command binding selections to a reviewed plan and consent grant.</summary>
public sealed record ContentApplyCommand(
    string InstanceId,
    IReadOnlyList<ContentSelection> Selections,
    ConsentGrant Consent,
    string? GameId = null,
    string Policy = ContentVersionPolicies.LatestCompatible);

/// <summary>Typed content apply outcome without next-command argv fields.</summary>
public sealed record ContentApplyOutcome(
    bool Applied,
    string GameId,
    string InstanceId,
    IReadOnlyList<ContentPackage> Packages,
    IReadOnlyList<string> Warnings);

/// <summary>Enable or disable exact content entries.</summary>
public sealed record ContentToggleCommand(
    string InstanceId,
    IReadOnlyList<string> EntryIds,
    bool Enabled,
    ConsentGrant Consent,
    string? GameId = null);

/// <summary>Replace the active content order.</summary>
public sealed record ContentOrderCommand(
    string InstanceId,
    IReadOnlyList<string> EntryIds,
    ConsentGrant Consent,
    string? GameId = null);

/// <summary>Ask the game to compute and write its own order.</summary>
public sealed record ContentSortCommand(
    string InstanceId,
    ConsentGrant Consent,
    string? GameId = null,
    bool Force = false);

/// <summary>Identifies one instance's deployment state.</summary>
public sealed record DeploymentQuery(
    string InstanceId,
    string? GameId = null,
    string Method = ContentDeploymentMethods.Auto);

/// <summary>Read-only deployment plan with typed effects.</summary>
public sealed record ContentDeploymentPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string GameId,
    string InstanceId,
    string Method,
    IReadOnlyList<ContentOperation> Operations,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings)
    : EffectPlanView(PlanId, PlanHash, CanApply, Effects, RequiredGrants, Diagnostics);

/// <summary>Apply a reviewed deployment plan.</summary>
public sealed record DeploymentApplyCommand(
    string InstanceId,
    ConsentGrant Consent,
    string? GameId = null,
    string Method = ContentDeploymentMethods.Auto);

/// <summary>Adopt existing files into the deployment ownership record.</summary>
public sealed record DeploymentIngestCommand(
    string InstanceId,
    ConsentGrant Consent,
    string? GameId = null,
    IReadOnlyList<ContentDeploymentIngestTarget>? Targets = null);

/// <summary>Read-only preflight query for purging one deployment; <see cref="Force"/> is bound
/// into the plan hash and effect declaration so a grant for one mode cannot authorize another.</summary>
public sealed record DeploymentPurgePlanQuery(
    string InstanceId,
    string? GameId = null,
    bool Force = false);

/// <summary>Purge a deployment's files after a reviewed plan.</summary>
public sealed record DeploymentPurgeCommand(
    string InstanceId,
    ConsentGrant Consent,
    string? GameId = null,
    bool Force = false);

/// <summary>Query recorded content pack generations.</summary>
public sealed record PackQuery(
    string? GameId = null,
    string? InstanceId = null,
    PageRequest? Page = null);

/// <summary>Check whether a pack can move to another generation.</summary>
public sealed record PackCheckQuery(
    string? GameId,
    string? InstanceId,
    string PackId);

/// <summary>Review a pack apply before granting consent.</summary>
public sealed record PackApplyPlanQuery(
    string? GameId,
    string? InstanceId,
    string PackId,
    string? Generation = null,
    bool AllowNetwork = true);

/// <summary>Bind a pack pin mutation.</summary>
public sealed record PackPinCommand(
    string? GameId,
    string? InstanceId,
    string PackId,
    bool Pinned,
    ConsentGrant Consent);

/// <summary>Apply a pack generation with a reviewed plan and consent grant.</summary>
public sealed record PackApplyCommand(
    string? GameId,
    string? InstanceId,
    string PackId,
    ConsentGrant Consent,
    string? Generation = null,
    bool AllowNetwork = true);

/// <summary>Review a pack rollback before granting consent.</summary>
public sealed record PackRollbackPlanQuery(
    string? GameId,
    string? InstanceId,
    string PackId,
    string? Generation = null);

/// <summary>Roll a pack back with a reviewed plan and consent grant.</summary>
public sealed record PackRollbackCommand(
    string? GameId,
    string? InstanceId,
    string PackId,
    ConsentGrant Consent,
    string? Generation = null);

/// <summary>Query managed content updates from durable policy and cached checks only; it never
/// queries a game provider or writes the cache.</summary>
public sealed record ContentUpdatesQuery(
    string? GameId = null,
    string? InstanceId = null,
    PageRequest? Page = null);

/// <summary>Read-only preflight query for an explicit provider check of one game's updates.</summary>
public sealed record ContentUpdateCheckQuery(
    string GameId,
    string? InstanceId = null);

/// <summary>Run an explicit provider update check after granting its network and cache effects.</summary>
public sealed record ContentUpdateCheckCommand(
    string GameId,
    string? InstanceId,
    ConsentGrant Consent);

/// <summary>Typed result of one explicit provider update check.</summary>
public sealed record ContentUpdateCheckOutcome(
    IReadOnlyList<ContentUpdateStatus> Updates,
    string CatalogGeneration,
    long StateRevision)
{
    /// <summary>The daemon boot epoch the check was read under.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;
}

/// <summary>Set one game's durable content-update policy after explicit single-step write
/// consent.</summary>
public sealed record ContentUpdatePolicyCommand(
    string GameId,
    ContentUpdatePolicy Policy,
    ConsentGrant Consent);

/// <summary>Review one game's content update before applying. The game's update adapter may
/// contact its update source, so the plan always declares and requires a network grant; the
/// adapter contract has no network-denial mode.</summary>
public sealed record ContentUpdatePlanQuery(
    string GameId,
    string? InstanceId = null);

/// <summary>Apply one game's managed content update after a reviewed plan and its write plus
/// network grants.</summary>
public sealed record ContentUpdateApplyCommand(
    string GameId,
    string? InstanceId,
    ConsentGrant Consent);

/// <summary>Typed content profiles, catalog, deployment, pack and update operations.</summary>
public interface IContentApi
{
    /// <summary>Lists installed content profiles with bounded paging.</summary>
    Task<Page<ContentProfile>> QueryContentProfilesAsync(
        ContentProfilesQuery query, CancellationToken ct = default);

    /// <summary>Reads one instance's content profile.</summary>
    Task<ContentProfile> GetContentProfileAsync(
        string gameId, string instanceId, CancellationToken ct = default);

    /// <summary>Searches the game's content catalog.</summary>
    Task<Page<ContentPackage>> SearchContentAsync(
        ContentSearchQuery query, CancellationToken ct = default);

    /// <summary>Resolves desired content into a typed plan without writing.</summary>
    Task<ContentPlanView> PlanContentAsync(
        ContentPlanCommand command, CancellationToken ct = default);

    /// <summary>Applies resolved content after validating a matching plan and grants.</summary>
    Task<OperationHandle<ContentApplyOutcome>> ApplyContentAsync(
        ContentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Enables or disables exact entries with a single-step write grant.</summary>
    Task<ContentProfile> SetContentEnabledAsync(
        ContentToggleCommand command, CancellationToken ct = default);

    /// <summary>Writes a new active order with a single-step write grant.</summary>
    Task<ContentProfile> ReorderContentAsync(
        ContentOrderCommand command, CancellationToken ct = default);

    /// <summary>Computes and writes the game's order with a single-step write grant.</summary>
    Task<ContentProfile> SortContentAsync(
        ContentSortCommand command, CancellationToken ct = default);

    /// <summary>Reads one instance's deployment state.</summary>
    Task<ContentDeploymentState> GetDeploymentStateAsync(
        DeploymentQuery query, CancellationToken ct = default);

    /// <summary>Reads one instance's deployment plan.</summary>
    Task<ContentDeploymentPlanView> PlanDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default);

    /// <summary>Applies a reviewed deployment plan.</summary>
    Task<OperationHandle<ContentDeploymentResult>> ApplyDeploymentAsync(
        DeploymentApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Deep-verifies one deployment without writing.</summary>
    Task<LauncherContentDeploymentVerification> VerifyDeploymentAsync(
        DeploymentQuery query, CancellationToken ct = default);

    /// <summary>Adopts external files with a single-step write grant.</summary>
    Task<OperationHandle<ContentDeploymentIngestResult>> IngestDeploymentAsync(
        DeploymentIngestCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Reads the preflight for purging one deployment, including its force mode.</summary>
    Task<EffectPlanView> PlanDeploymentPurgeAsync(
        DeploymentPurgePlanQuery query, CancellationToken ct = default);

    /// <summary>Purges a deployment after a reviewed plan and delete grant.</summary>
    Task<OperationHandle<ContentDeploymentResult>> PurgeDeploymentAsync(
        DeploymentPurgeCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Lists recorded pack generations with bounded paging.</summary>
    Task<Page<ContentPackGeneration>> QueryPackGenerationsAsync(
        PackQuery query, CancellationToken ct = default);

    /// <summary>Checks whether one pack could move.</summary>
    Task<ContentPackCheck> CheckPackAsync(
        PackCheckQuery query, CancellationToken ct = default);

    /// <summary>Reads the preflight for applying a pack generation.</summary>
    Task<EffectPlanView> PlanPackApplyAsync(
        PackApplyPlanQuery query, CancellationToken ct = default);

    /// <summary>Applies a pack generation after a reviewed plan.</summary>
    Task<OperationHandle<ContentPackResult>> ApplyPackAsync(
        PackApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Pins or unpins one pack with a single-step write grant.</summary>
    Task<OperationHandle<ContentPackResult>> PinPackAsync(
        PackPinCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Reads the preflight for rolling back a pack.</summary>
    Task<EffectPlanView> PlanPackRollbackAsync(
        PackRollbackPlanQuery query, CancellationToken ct = default);

    /// <summary>Rolls a pack back after a reviewed plan.</summary>
    Task<OperationHandle<ContentPackResult>> RollbackPackAsync(
        PackRollbackCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Lists managed content-update status from policy and cached checks only.</summary>
    Task<Page<ContentUpdateStatus>> QueryContentUpdatesAsync(
        ContentUpdatesQuery query, CancellationToken ct = default);

    /// <summary>Reads the preflight for an explicit provider update check.</summary>
    Task<EffectPlanView> PlanContentUpdateCheckAsync(
        ContentUpdateCheckQuery query, CancellationToken ct = default);

    /// <summary>Runs an explicit provider update check with network and cache consent.</summary>
    Task<OperationHandle<ContentUpdateCheckOutcome>> CheckContentUpdateAsync(
        ContentUpdateCheckCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Stores one game's content-update policy with a single-step write grant.</summary>
    Task<ContentUpdatePolicy> SetContentUpdatePolicyAsync(
        ContentUpdatePolicyCommand command, CancellationToken ct = default);

    /// <summary>Reads the preflight for one content update.</summary>
    Task<EffectPlanView> PlanContentUpdateAsync(
        ContentUpdatePlanQuery query, CancellationToken ct = default);

    /// <summary>Applies a content update after a reviewed plan.</summary>
    Task<OperationHandle<ContentUpdateResult>> ApplyContentUpdateAsync(
        ContentUpdateApplyCommand command, string? idempotencyKey = null, CancellationToken ct = default);
}
