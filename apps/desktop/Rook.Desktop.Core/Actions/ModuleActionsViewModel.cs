using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful module journeys over the application API. Every factory captures one
/// concrete request or module id and returns a plan-first action; the consent grant is constructed
/// only from the reviewed plan's approved effects, so a surface can never smuggle an arbitrary
/// grant. Unsandboxed grant/revoke additionally require explicit plan-hash acknowledgement plus
/// the host-required Write and Execute effects. When the host API does not provide the module
/// mutation or unsandboxed capability, planning fails closed with the API's typed
/// <c>api.capability-unavailable</c> refusal captured on the action.</summary>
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
            async ct =>
            {
                var plan = await _api.PlanModuleInstallAsync(request, ct).ConfigureAwait(false);
                // Older hosts ignore unknown request fields and would plan an install instead.
                if (plan.Action != request.Action)
                    throw new ApiException(new ApiError(ApiErrorCodes.CapabilityUnavailable,
                        "Update the Rook host before changing this package."));
                return plan;
            },
            (_, grant, key, ct) => _api.InstallModuleAsync(request, grant, key, ct));
    }

    /// <summary>Creates a plan-first per-module unsandboxed grant action. Planning calls the
    /// read-only <see cref="IModulesApi.PlanModuleUnsandboxedGrantAsync"/> preflight for the exact
    /// module id; apply calls <see cref="IModulesApi.GrantModuleUnsandboxedAsync"/> with the
    /// reviewed plan's exact id/hash and Write/Execute grant. Core additionally requires explicit
    /// acknowledgement of the exact plan hash before apply.</summary>
    public PlannedActionViewModel<ModuleUnsandboxedPlanView, ModuleUnsandboxedOutcome>
        CreateUnsandboxedGrant(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return new PlannedActionViewModel<ModuleUnsandboxedPlanView, ModuleUnsandboxedOutcome>(
            _consent,
            _board,
            ct => _api.PlanModuleUnsandboxedGrantAsync(moduleId, ct),
            (_, grant, key, ct) => _api.GrantModuleUnsandboxedAsync(moduleId, grant, key, ct),
            requirePlanHashAcknowledgement: true);
    }

    /// <summary>Creates a plan-first per-module unsandboxed revocation action. Planning calls the
    /// read-only <see cref="IModulesApi.PlanModuleUnsandboxedRevokeAsync"/> preflight for the
    /// exact module id; apply calls <see cref="IModulesApi.RevokeModuleUnsandboxedAsync"/> with
    /// the reviewed plan's exact id/hash and Write/Execute grant. A durable revocation remains
    /// truthful in the terminal outcome even when the daemon reload fails.</summary>
    public PlannedActionViewModel<ModuleUnsandboxedPlanView, ModuleUnsandboxedOutcome>
        CreateUnsandboxedRevoke(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        return new PlannedActionViewModel<ModuleUnsandboxedPlanView, ModuleUnsandboxedOutcome>(
            _consent,
            _board,
            ct => _api.PlanModuleUnsandboxedRevokeAsync(moduleId, ct),
            (_, grant, key, ct) => _api.RevokeModuleUnsandboxedAsync(moduleId, grant, key, ct),
            requirePlanHashAcknowledgement: true);
    }
}
