using System.Text.Json.Serialization;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Product.Api;

/// <summary>Query for the single home-screen snapshot.</summary>
public sealed record OverviewQuery(bool IncludeAccounts = true, bool IncludeStats = true)
{
    /// <summary>When true, includes module-supplied presentation surfaces from the owning
    /// providers. Defaults to false so existing callers keep the compact snapshot.</summary>
    public bool IncludeSurfaces { get; init; }
}

/// <summary>Non-secret account metadata safe for every surface.</summary>
public sealed record AccountSummary(
    string Id,
    string Provider,
    string Username,
    string? ProfileId,
    IReadOnlyDictionary<string, string>? Profiles,
    bool Offline,
    bool Selected,
    DateTimeOffset? ExpiresAt,
    AccountHealth? Health = null);

/// <summary>One readiness step with its display label and an optional typed action. It never
/// carries an argv command line.</summary>
public sealed record GameReadinessStep(string Label, bool Done, NextAction? Action = null);

/// <summary>One installed game as the typed application API reads it. Layout, drawing commands
/// and CLI commands are deliberately absent.</summary>
public sealed record GameCard(
    string GameId,
    string DisplayName,
    bool Ready,
    string? Summary,
    string InstallState,
    string? InstallDetail,
    LauncherGameInstallEvidence? InstallEvidence,
    GameCapabilities? Capabilities,
    ImageRef? Image,
    string? SelectedInstanceId,
    string? SelectedAccountId,
    LauncherIdentityView? SelectedIdentity,
    GameSubjectRef? SelectedSubject,
    IReadOnlyList<GameReadinessStep> Steps,
    IReadOnlyList<LauncherInstanceView> Instances,
    IReadOnlyDictionary<string, string> Facts,
    LauncherPlayGameStatsView? Stats,
    string? OwningStore,
    string? Source,
    string? Kind,
    GameExternalIdentity? ExternalIdentity,
    NextAction? NextAction,
    ApiDiagnostic? UnavailableReason)
{
    /// <summary>The game's optional title and scene assets, separate from the card image.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GameBranding? Branding { get; init; }

    /// <summary>The catalog generation this card was read from.</summary>
    public string CatalogGeneration { get; init; } = string.Empty;

    /// <summary>The state revision this card was read from.</summary>
    public long StateRevision { get; init; }

    /// <summary>The daemon boot epoch this card was read from; a change invalidates cursors and
    /// cached state even when the generation and revision happen to match.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;
}

/// <summary>The typed home snapshot with the generation, revision and daemon epoch it was read
/// from.</summary>
public sealed record OverviewSnapshot(
    IReadOnlyList<GameCard> Games,
    IReadOnlyList<AccountSummary>? Accounts,
    string? SelectedAccountId,
    string CatalogGeneration,
    long StateRevision,
    DateTimeOffset ObservedAt,
    IReadOnlyList<ApiDiagnostic> Diagnostics)
{
    /// <summary>The daemon boot epoch this snapshot was read from.</summary>
    public string DaemonEpoch { get; init; } = string.Empty;

    /// <summary>Authoritative module-supplied surfaces, in host-supplied order. Empty when the
    /// query did not request surfaces or no provider contributed one.</summary>
    public IReadOnlyList<ModuleSurface> Surfaces
    {
        get => _surfaces;
        init => _surfaces = value ?? [];
    }

    private readonly IReadOnlyList<ModuleSurface> _surfaces = [];
}

/// <summary>Optional surface editing capability; a caller checks <c>api is ISurfaceApi</c>
/// rather than assuming every application API implementation supports provider edits.</summary>
public interface ISurfaceApi
{
    /// <summary>Routes one typed surface edit to the provider owning the surface and returns the
    /// provider's authoritative updated surface. Unknown, ambiguous or unsupported edits fail
    /// with a typed <see cref="ApiException"/> and leave no state changed.</summary>
    Task<ModuleSurface> EditSurfaceAsync(SurfaceEdit edit, CancellationToken ct = default);
}

/// <summary>Read-only overview, single-game and doctor queries.</summary>
public interface IOverviewApi
{
    /// <summary>Reads every installed game plus, when requested, non-secret account metadata.</summary>
    Task<OverviewSnapshot> GetOverviewAsync(
        OverviewQuery? query = null, CancellationToken ct = default);

    /// <summary>Reads one installed game's typed card.</summary>
    Task<GameCard> GetGameAsync(string gameId, CancellationToken ct = default);

    /// <summary>Runs the product health inspection without performing repair.</summary>
    Task<DoctorReport> GetDoctorReportAsync(CancellationToken ct = default);
}

/// <summary>Query for the platform's canonical game targets.</summary>
public sealed record TargetsQuery(
    string? GameId = null,
    GameTargetKind? Kind = null,
    string? Capability = null,
    PageRequest? Page = null);

/// <summary>Request to activate one target after a reviewed plan.</summary>
public sealed record TargetSelectCommand(
    string GameId,
    string TargetId,
    ConsentGrant Consent);

/// <summary>Request to create a game-owned target. <see cref="ImportPath"/> names the exact
/// user-selected local archive to import; the host derives download permission from the game's
/// declared import format and the matching <see cref="EffectKind.Network"/> consent grant.</summary>
public sealed record GameTargetCreateCommand(
    string GameId,
    string Name,
    GameTargetKind Kind = GameTargetKind.Profile,
    IReadOnlyDictionary<string, string>? Options = null,
    ConsentGrant? Consent = null)
{
    /// <summary>Exact absolute path of a selected local archive when importing, or null.</summary>
    public string? ImportPath { get; init; }

    /// <summary>Exact target and named operation; mutually exclusive with import and options.</summary>
    public GameTargetSource? Source { get; init; }
}

/// <summary>Request to delete a game-owned target.</summary>
public sealed record GameTargetDeleteCommand(
    string GameId,
    string TargetId,
    ConsentGrant Consent);

/// <summary>Query for local target checkpoints.</summary>
public sealed record CheckpointQuery(
    string? GameId = null,
    string? TargetId = null,
    PageRequest? Page = null);

/// <summary>Request to capture one target checkpoint.</summary>
public sealed record CheckpointCreateCommand(
    string GameId,
    string TargetId,
    string Reason,
    ConsentGrant Consent);

/// <summary>Request to restore one checkpoint.</summary>
public sealed record CheckpointRestoreCommand(
    string CheckpointId,
    ConsentGrant Consent);

/// <summary>Typed launch request for one game target.</summary>
public sealed record LaunchCommand(
    string GameId,
    string TargetId,
    string? IdentityId = null,
    string? Executable = null,
    bool Offline = false,
    string? ServerAddress = null,
    ushort? ServerPort = null,
    string? SubjectKind = null,
    bool Detach = false);

/// <summary>The read-only preflight of one launch.</summary>
public sealed record LaunchPlanView(
    string PlanId,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<Effect> Effects,
    IReadOnlyList<EffectKind> RequiredGrants,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string SourcePlugin,
    string SubjectKind,
    string SubjectId,
    string? Consent,
    string? Caveat)
    : EffectPlanView(PlanId, PlanHash, CanApply, Effects, RequiredGrants, Diagnostics);

/// <summary>Typed refusal detail of a launch result.</summary>
public sealed record LaunchRefusalView(string Code, string Message);

/// <summary>Typed outcome of one launch operation, with no argv or credential material. Launch
/// identity stays on <see cref="LaunchPlanView"/>; this record carries only the outcome.</summary>
public sealed record LaunchOutcome(
    bool Approved,
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    string? Consent,
    string? Caveat,
    IReadOnlyList<string> Recovered,
    LaunchRefusalView? Refusal,
    bool RecoveryRequired,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    string? SessionId,
    bool Detached);

/// <summary>Target, checkpoint and launch operations for installed games.</summary>
public interface IGamesApi
{
    /// <summary>Lists canonical game targets with bounded paging.</summary>
    Task<Page<GameTarget>> QueryTargetsAsync(
        TargetsQuery query, CancellationToken ct = default);

    /// <summary>Reads one target or throws a typed <c>target.not-found</c> refusal.</summary>
    Task<GameTarget> GetTargetAsync(
        string gameId, string targetId, CancellationToken ct = default);

    /// <summary>Reads the effect plan for switching one target.</summary>
    Task<EffectPlanView> PlanTargetSwitchAsync(
        string gameId, string targetId, CancellationToken ct = default);

    /// <summary>Switches the active target after validating a matching consent grant.</summary>
    Task<OperationHandle<GameTarget>> SelectTargetAsync(
        TargetSelectCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Creates one target through the game's lifecycle contribution.</summary>
    Task<OperationHandle<GameTarget>> CreateTargetAsync(
        GameTargetCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Deletes one target after explicit delete consent.</summary>
    Task<OperationHandle<GameTarget>> DeleteTargetAsync(
        GameTargetDeleteCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Lists local checkpoints with bounded paging.</summary>
    Task<Page<GameTargetCheckpoint>> QueryCheckpointsAsync(
        CheckpointQuery query, CancellationToken ct = default);

    /// <summary>Captures one target checkpoint.</summary>
    Task<OperationHandle<GameTargetCheckpoint>> CreateCheckpointAsync(
        CheckpointCreateCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Restores one checkpoint.</summary>
    Task<OperationHandle<GameTargetCheckpointRestore>> RestoreCheckpointAsync(
        CheckpointRestoreCommand command, string? idempotencyKey = null, CancellationToken ct = default);

    /// <summary>Describes the launch without starting any process.</summary>
    Task<LaunchPlanView> PreviewLaunchAsync(
        LaunchCommand command, CancellationToken ct = default);

    /// <summary>Starts the launch after validating a matching consent grant under lock.</summary>
    Task<OperationHandle<LaunchOutcome>> LaunchAsync(
        LaunchCommand command, ConsentGrant consent, string? idempotencyKey = null, CancellationToken ct = default);
}
