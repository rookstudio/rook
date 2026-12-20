using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful module journeys over the application API. Every factory captures one
/// concrete install request and returns a plan-first action; the consent grant is constructed only
/// from the reviewed plan's approved effects, so a surface can never smuggle an arbitrary grant.
/// When the host API does not provide the module mutation capability, planning fails closed with
/// the API's typed <c>api.capability-unavailable</c> refusal captured on the action.</summary>
public sealed class ModuleActionsViewModel
{
    private readonly IApplicationApi _api;
    private readonly PlanConsentCoordinator _consent;
    private readonly OperationBoard _board;

    /// <summary>Creates the module action surface over the shared API, consent coordinator and
    /// operation board.</summary>
    public ModuleActionsViewModel(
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

    /// <summary>Creates a plan-first module install action. Planning calls the read-only
    /// <see cref="IModulesApi.PlanModuleInstallAsync"/> preflight over the signed registry,
    /// verified official-addon authority and current installation state; apply calls
    /// <see cref="IModulesApi.InstallModuleAsync"/> with the reviewed consent grant and this
    /// action's stable idempotency key.</summary>
    public PlannedActionViewModel<ModuleInstallPlanView, ModuleInstallOutcome> CreateInstall(
        ModuleInstallRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new PlannedActionViewModel<ModuleInstallPlanView, ModuleInstallOutcome>(
            _consent,
            _board,
            ct => _api.PlanModuleInstallAsync(request, ct),
            (_, grant, key, ct) => _api.InstallModuleAsync(request, grant, key, ct));
    }
}
