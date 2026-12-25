using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful game journeys over the application API. Every factory captures one
/// concrete logical action and returns its action view model; commands containing a consent field
/// are never accepted from the caller, so no surface can smuggle an arbitrary grant.</summary>
public sealed class GameActionsViewModel
{
    private readonly IApplicationApi _api;
    private readonly PlanConsentCoordinator _consent;
    private readonly OperationBoard _board;

    /// <summary>Creates the game action surface over the shared API, consent coordinator and
    /// operation board.</summary>
    public GameActionsViewModel(
        IApplicationApi api,
        PlanConsentCoordinator consent,
        OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(board);
        _api = api;
        _consent = consent;
        _board = board;
    }

    /// <summary>Reads launch choices without activating or changing the game workspace.</summary>
    public PagedFeed<GameTarget> LaunchTargets(string gameId) => new(
        (page, ct) => _api.QueryTargetsAsync(new TargetsQuery(GameId: gameId, Page: page), ct),
        target => target.Id);

    /// <summary>Creates a plan-first launch action. Planning calls the read-only launch preview
    /// and apply calls <c>LaunchAsync</c> with the reviewed grant.</summary>
    public PlannedActionViewModel<LaunchPlanView, LaunchOutcome> CreateLaunch(LaunchCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new PlannedActionViewModel<LaunchPlanView, LaunchOutcome>(
            _consent,
            _board,
            ct => _api.PreviewLaunchAsync(command, ct),
            (_, grant, key, ct) => _api.LaunchAsync(command, grant, key, ct));
    }

    /// <summary>Creates a plan-first target selection action.</summary>
    public PlannedActionViewModel<EffectPlanView, GameTarget> CreateTargetSelect(
        string gameId,
        string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        return new PlannedActionViewModel<EffectPlanView, GameTarget>(
            _consent,
            _board,
            ct => _api.PlanTargetSwitchAsync(gameId, targetId, ct),
            (_, grant, key, ct) => _api.SelectTargetAsync(
                new TargetSelectCommand(gameId, targetId, grant),
                key,
                ct));
    }

    /// <summary>Creates a single-step target creation action with a write consent requirement.
    /// Supplying an exact selected archive path creates an import action with no custom options;
    /// <paramref name="allowDownload"/> additionally requires and grants the network effect, which
    /// the host honors only when the game's declared import format supports downloads.</summary>
    public SingleStepOperationActionViewModel<GameTarget> CreateTargetCreate(
        string gameId,
        string name,
        GameTargetKind kind = GameTargetKind.Profile,
        IReadOnlyDictionary<string, string>? options = null,
        string? importPath = null,
        bool allowDownload = false,
        GameTargetSource? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (importPath is not null)
        {
            ValidateImportPath(importPath);
            if (options is { Count: > 0 })
            {
                throw new ArgumentException(
                    "Archive import does not accept custom creation options.",
                    nameof(options));
            }
        }
        else if (allowDownload)
        {
            throw new ArgumentException(
                "Download consent requires a local archive import path.",
                nameof(allowDownload));
        }
        var capturedOptions = importPath is not null || options is null
            ? null
            : new Dictionary<string, string>(options, StringComparer.Ordinal);
        EffectKind[] requiredGrants = allowDownload
            ? [EffectKind.Write, EffectKind.Network]
            : [EffectKind.Write];
        return new SingleStepOperationActionViewModel<GameTarget>(
            _board,
            requiredGrants,
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.CreateTargetAsync(
                new GameTargetCreateCommand(gameId, name, kind, capturedOptions, grant)
                {
                    ImportPath = importPath,
                    Source = source,
                },
                key,
                ct));
    }

    private static void ValidateImportPath(string importPath)
    {
        if (string.IsNullOrWhiteSpace(importPath)
            || importPath.Length > 4096
            || importPath.Any(char.IsControl)
            || !Path.IsPathFullyQualified(importPath))
        {
            throw new ArgumentException(
                "The selected archive path must be an exact absolute local file path.",
                nameof(importPath));
        }
    }

    /// <summary>Creates a single-step target deletion action with a delete consent requirement.</summary>
    public SingleStepOperationActionViewModel<GameTarget> CreateTargetDelete(
        string gameId,
        string targetId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        return new SingleStepOperationActionViewModel<GameTarget>(
            _board,
            [EffectKind.Delete],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.DeleteTargetAsync(
                new GameTargetDeleteCommand(gameId, targetId, grant),
                key,
                ct));
    }

    /// <summary>Creates a single-step checkpoint creation action with a write consent requirement.</summary>
    public SingleStepOperationActionViewModel<GameTargetCheckpoint> CreateCheckpointCreate(
        string gameId,
        string targetId,
        string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new SingleStepOperationActionViewModel<GameTargetCheckpoint>(
            _board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.CreateCheckpointAsync(
                new CheckpointCreateCommand(gameId, targetId, reason, grant),
                key,
                ct));
    }

    /// <summary>Creates a single-step checkpoint restore action with a write consent requirement.</summary>
    public SingleStepOperationActionViewModel<GameTargetCheckpointRestore> CreateCheckpointRestore(
        string checkpointId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointId);
        return new SingleStepOperationActionViewModel<GameTargetCheckpointRestore>(
            _board,
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.RestoreCheckpointAsync(
                new CheckpointRestoreCommand(checkpointId, grant),
                key,
                ct));
    }
}
