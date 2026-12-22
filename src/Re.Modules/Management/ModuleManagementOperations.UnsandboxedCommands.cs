using System.Globalization;
using Re.Application.Api;
using Re.Modules;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed record ModuleUnsandboxedMutationView(
    string Action,
    string ModuleId,
    string Version,
    bool Granted,
    bool Revoked,
    string? GrantId,
    string State,
    string CanonicalDescriptorDigest,
    string TreeDigest,
    string PackageSha256,
    string Verification,
    string? SignerId,
    string? SignerSha256,
    string PlatformRid,
    string ProfileScope,
    string Policy,
    string Role,
    string Placement,
    string? Daemon,
    IReadOnlyList<string> Warnings);

internal sealed partial class ModuleManagementOperations
{
    private async Task<ProductCommandResult> UnsandboxedPlanAsync(
        ModuleUnsandboxedPlanInput input,
        CancellationToken ct)
    {
        var id = (input.Id ?? string.Empty).Trim();
        if (!IsSafeModuleId(id))
            return ProductCommandResult.Failure($"'{input.Id}' is not a safe module id.");
        var planned = await BuildUnsandboxedPlanCoreAsync(id, false, ct).ConfigureAwait(false);
        var view = ToCommandPlanView(planned.Plan);
        var fields = new List<ResultField>
        {
            new("Action", view.Action),
            new("Module", view.ModuleId),
            new("Version", view.Version),
            new("PlanId", view.PlanId),
            new("PlanHash", view.PlanHash),
            new("CanApply", view.CanApply ? "yes" : "no"),
            new("Policy", view.PlacementPolicy),
            new("Role", view.Role),
            new("Placement", view.Placement),
            new("Grant", view.GrantState),
        };
        if (view.GrantId is not null)
            fields.Add(new ResultField("GrantId", view.GrantId));
        if (view.CanonicalDescriptorDigest.Length > 0)
        {
            fields.Add(new ResultField("DescriptorDigest", view.CanonicalDescriptorDigest));
            fields.Add(new ResultField("TreeDigest", view.TreeDigest));
            fields.Add(new ResultField("PackageDigest", view.PackageSha256));
        }
        fields.Add(new ResultField("Verification", view.Verification));
        if (view.SignerSha256 is not null)
        {
            fields.Add(new ResultField(
                "Signer",
                $"{view.SignerId ?? "(unnamed)"} {view.SignerSha256}"));
        }
        fields.Add(new ResultField("Platform", view.PlatformRid));
        fields.Add(new ResultField("Profile", view.ProfileScope));
        foreach (var risk in view.Risks)
            fields.Add(new ResultField("Risk", risk));
        foreach (var warning in view.Warnings)
            fields.Add(new ResultField("Warning", warning));
        foreach (var diagnostic in view.Diagnostics)
            fields.Add(new ResultField("Diagnostic", diagnostic.Message));
        if (view.RefusalCode is not null)
        {
            fields.Add(new ResultField("Error code", view.RefusalCode));
            fields.Add(new ResultField("Refusal", view.RefusalMessage ?? "The plan cannot be applied."));
        }
        foreach (var effect in view.Effects)
            fields.Add(new ResultField("Effect", $"{effect.Kind.ToString().ToLowerInvariant()} {effect.Scope}"));
        return new ProductCommandResult(true, fields, view);
    }

    private async Task<ProductCommandResult> UnsandboxedGrantAsync(
        ModuleUnsandboxedGrantInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                ModuleErrorCodes.UnsandboxedConfirmRequired,
                "Pass --yes with the exact --plan-hash to grant unsandboxed execution.");
        }
        var id = (input.Id ?? string.Empty).Trim();
        if (!IsSafeModuleId(id))
            return ProductCommandResult.Failure($"'{input.Id}' is not a safe module id.");
        if (string.IsNullOrWhiteSpace(input.PlanHash))
            return ProductCommandResult.Failure("--plan-hash is required.");
        var expectedHash = input.PlanHash.Trim();
        var current = (await BuildUnsandboxedPlanCoreAsync(id, false, ct).ConfigureAwait(false)).Plan;
        var currentView = ToCommandPlanView(current);
        if (!string.Equals(currentView.PlanHash, expectedHash, StringComparison.Ordinal))
        {
            return ProductCommandResult.Failed(new ProductError(
                ModuleErrorCodes.UnsandboxedStale,
                "The supplied --plan-hash does not match the current module identity, policy or "
                + "grant state; re-run 'rl module unsandboxed plan' and retry.",
                Next: $"rl module unsandboxed plan {id}",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = id,
                    ["expectedPlanHash"] = expectedHash,
                    ["currentPlanHash"] = currentView.PlanHash,
                }));
        }
        if (!current.CanApply)
        {
            return UnsandboxedRefusal(current);
        }
        var apply = await ApplyUnsandboxedGrantAsync(
            current,
            ModuleUnsandboxedGrantRecord.Actor("cli"),
            ct).ConfigureAwait(false);
        if (!apply.Succeeded)
        {
            return ProductCommandResult.Failed(new ProductError(
                apply.ErrorCode ?? ModuleErrorCodes.UnsandboxedRefused,
                apply.ErrorMessage ?? "The unsandboxed grant could not be stored.",
                Next: $"rl module unsandboxed plan {id}",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = id,
                }));
        }
        string? daemonMessage = null;
        var warnings = new List<string>(current.Warnings);
        if (services.Find<IDaemonReloadNotifier>() is { } daemon)
        {
            try
            {
                if (await daemon.RequestReloadAsync(ct).ConfigureAwait(false))
                {
                    daemonMessage = "reloading after this command";
                }
                else
                {
                    warnings.Add(
                        "Daemon reload was deferred; the unsandboxed grant is durable and applies "
                        + "on the next daemon start.");
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                var rollbackError = await RollbackUnsandboxedGrantAsync(
                    current.ProfileScope,
                    apply.PreviousRecord,
                    apply.GrantId,
                    CancellationToken.None).ConfigureAwait(false);
                var message = "The daemon reload failed; the new unsandboxed grant was rolled back: "
                    + exception.Message;
                if (rollbackError is not null)
                    message += " (" + rollbackError + ")";
                return ProductCommandResult.Failed(new ProductError(
                    ModuleErrorCodes.UnsandboxedReloadFailed,
                    message,
                    Next: $"rl module unsandboxed plan {id}",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = id,
                        ["rolledBack"] = rollbackError is null ? "true" : "false",
                    }));
            }
        }
        var fields = UnsandboxedMutationFields(
            "grant",
            current,
            apply.GrantId,
            ModuleUnsandboxedGrant.ActiveState,
            daemonMessage,
            warnings);
        var view = new ModuleUnsandboxedMutationView(
            "grant",
            current.ModuleId,
            current.Version,
            Granted: true,
            Revoked: false,
            GrantId: apply.GrantId,
            State: ModuleUnsandboxedGrant.ActiveState,
            current.CanonicalDescriptorDigest,
            current.TreeDigest,
            current.PackageSha256,
            current.Verification,
            current.SignerId,
            current.SignerSha256,
            current.PlatformRid,
            current.ProfileScope,
            current.Policy,
            current.Role,
            "in-process",
            daemonMessage,
            warnings);
        return new ProductCommandResult(true, fields, view);
    }

    private async Task<ProductCommandResult> UnsandboxedRevokeAsync(
        ModuleUnsandboxedRevokeInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                ModuleErrorCodes.UnsandboxedConfirmRequired,
                "Pass --yes to revoke the unsandboxed grant.");
        }
        var id = (input.Id ?? string.Empty).Trim();
        if (!IsSafeModuleId(id))
            return ProductCommandResult.Failure($"'{input.Id}' is not a safe module id.");
        var current = (await BuildUnsandboxedPlanCoreAsync(id, true, ct).ConfigureAwait(false)).Plan;
        if (!current.CanApply)
            return UnsandboxedRefusal(current);
        var apply = await ApplyUnsandboxedRevokeAsync(
            current,
            ModuleUnsandboxedGrantRecord.Actor("cli"),
            ct).ConfigureAwait(false);
        if (!apply.Succeeded)
        {
            return ProductCommandResult.Failed(new ProductError(
                apply.ErrorCode ?? ModuleErrorCodes.UnsandboxedNoGrant,
                apply.ErrorMessage ?? "The unsandboxed grant could not be revoked.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = id,
                }));
        }
        string? daemonMessage = null;
        var warnings = new List<string>(current.Warnings);
        if (services.Find<IDaemonReloadNotifier>() is { } daemon)
        {
            try
            {
                if (await daemon.RequestReloadAsync(ct).ConfigureAwait(false))
                {
                    daemonMessage = "reloading after this command";
                }
                else
                {
                    warnings.Add(
                        "Daemon reload was deferred; the revocation is durable and applies on the "
                        + "next daemon start.");
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Revocation is a durable tombstone; a reload failure never restores the grant.
                daemonMessage = $"reload deferred: {exception.Message}";
                warnings.Add(
                    "The revocation is durable, but the daemon reload was deferred; restart the "
                    + "daemon to drop the in-process placement.");
            }
        }
        var fields = UnsandboxedMutationFields(
            "revoke",
            current,
            current.GrantId,
            ModuleUnsandboxedGrant.RevokedState,
            daemonMessage,
            warnings);
        var view = new ModuleUnsandboxedMutationView(
            "revoke",
            current.ModuleId,
            current.Version,
            Granted: false,
            Revoked: true,
            GrantId: current.GrantId,
            State: ModuleUnsandboxedGrant.RevokedState,
            current.CanonicalDescriptorDigest,
            current.TreeDigest,
            current.PackageSha256,
            current.Verification,
            current.SignerId,
            current.SignerSha256,
            current.PlatformRid,
            current.ProfileScope,
            current.Policy,
            current.Role,
            "revoked",
            daemonMessage,
            warnings);
        return new ProductCommandResult(true, fields, view);
    }

    private static ProductCommandResult UnsandboxedRefusal(ModuleUnsandboxedPlan plan) =>
        ProductCommandResult.Failed(new ProductError(
            plan.RefusalCode ?? ModuleErrorCodes.UnsandboxedRefused,
            plan.RefusalMessage ?? "The unsandboxed operation cannot be applied.",
            Details: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["moduleId"] = plan.ModuleId,
                ["code"] = plan.RefusalCode ?? ModuleErrorCodes.UnsandboxedRefused,
            }));

    private List<ResultField> UnsandboxedMutationFields(
        string action,
        ModuleUnsandboxedPlan plan,
        string? grantId,
        string state,
        string? daemonMessage,
        IReadOnlyList<string> warnings)
    {
        var fields = new List<ResultField>
        {
            new("Action", action),
            new("Module", plan.ModuleId),
            new("Version", plan.Version),
            new("State", state),
        };
        if (!string.IsNullOrWhiteSpace(grantId))
            fields.Add(new ResultField("GrantId", grantId!));
        fields.Add(new ResultField("Policy", plan.Policy));
        fields.Add(new ResultField("Role", plan.Role));
        fields.Add(new ResultField("Platform", plan.PlatformRid));
        fields.Add(new ResultField("Profile", plan.ProfileScope));
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        if (daemonMessage is not null)
            fields.Add(new ResultField("Daemon", daemonMessage));
        return fields;
    }

    private static ModuleUnsandboxedPlanView ToCommandPlanView(ModuleUnsandboxedPlan plan)
    {
        var revoke = string.Equals(plan.Action, "revoke", StringComparison.Ordinal);
        var kind = revoke ? "module.unsandboxed.revoke" : "module.unsandboxed.grant";
        var effects = new List<Effect>
        {
            new(EffectKind.Write, $"module:{plan.ModuleId}/unsandboxed-grant"),
            new(EffectKind.Execute, $"module:{plan.ModuleId}/activation"),
        };
        var required = new[] { EffectKind.Write, EffectKind.Execute };
        var effectPlan = EffectPlanner.Plan(
            kind,
            EffectPlanner.Fingerprint(kind, plan.ModuleId),
            EffectPlanner.Fingerprint(plan.Fingerprint, plan.CanApply ? "1" : "0"),
            plan.CanApply,
            effects,
            required,
            plan.Diagnostics,
            new StateSnapshot("cli", 0, string.Empty, string.Empty));
        return new ModuleUnsandboxedPlanView(
            effectPlan.PlanId,
            effectPlan.PlanHash,
            effectPlan.CanApply,
            effectPlan.Effects,
            effectPlan.RequiredGrants,
            effectPlan.Diagnostics,
            plan.Action,
            plan.ModuleId,
            plan.Version,
            plan.CanonicalDescriptorDigest,
            plan.TreeDigest,
            plan.PackageSha256,
            plan.Assembly,
            plan.Verification,
            plan.SignerId,
            plan.SignerSha256,
            plan.PlatformRid,
            plan.ProfileScope,
            plan.Policy,
            plan.Role,
            plan.Placement,
            plan.GrantState,
            plan.GrantId,
            plan.GrantExpiresAt,
            plan.RefusalCode,
            plan.RefusalMessage,
            plan.Risks,
            plan.Warnings);
    }
}
