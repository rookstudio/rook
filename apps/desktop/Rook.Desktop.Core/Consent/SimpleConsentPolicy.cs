using Re.Product.Api;

namespace Rook.Desktop.Core.Consent;

/// <summary>Ordinary-mode consent rules: decides whether an explicit user gesture may apply a
/// disclosed plan directly without elevating destructive or trust-changing actions, and builds
/// plain-language permission and unsandboxed explanations. Every direct apply still submits the
/// exact reviewed plan id, hash and required grants through <see cref="PlanConsentCoordinator"/>;
/// this policy never invents grants, suppresses exceptions or acknowledges an unsandboxed plan
/// without a deliberate person confirmation.</summary>
public static class SimpleConsentPolicy
{
    private static readonly IReadOnlyDictionary<EffectKind, string> PermissionText =
        new Dictionary<EffectKind, string>
        {
            [EffectKind.Read] = "read your data",
            [EffectKind.Write] = "change files and saved data",
            [EffectKind.Delete] = "delete files and saved data",
            [EffectKind.Network] = "use the network",
            [EffectKind.Process] = "start or watch a program",
            [EffectKind.Secret] = "use saved credentials",
            [EffectKind.Prompt] = "ask you for input",
            [EffectKind.Execute] = "run its code",
        };

    /// <summary>Whether a direct gesture may auto-apply a reviewed plan. It requires an
    /// applicable plan, no non-informational diagnostics, no unsandboxed plan or plan-hash
    /// acknowledgement, and every required kind explicitly allowed by the caller. Destructive,
    /// credential, prompt and trust-elevating effects are never direct; Execute is direct only
    /// for an explicitly allowed signed module install.</summary>
    public static bool CanApplyDirectly(
        EffectPlanView plan,
        IReadOnlyCollection<EffectKind> allowedKinds,
        bool requiresPlanHashAcknowledgement)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(allowedKinds);
        if (!plan.CanApply
            || requiresPlanHashAcknowledgement
            || plan is ModuleUnsandboxedPlanView
            || plan.Diagnostics.Any(diagnostic => diagnostic.Severity != ApiSeverity.Info))
        {
            return false;
        }
        return CanApplyDirectly(
            plan.RequiredGrants,
            allowedKinds,
            allowExecute: plan is ModuleInstallPlanView);
    }

    /// <summary>Whether the required kinds of a planless or reviewed action are a nonempty subset
    /// of the explicitly allowed kinds and contain no destructive or trust-changing default.
    /// <paramref name="allowExecute"/> is true only for a known signed module install.</summary>
    public static bool CanApplyDirectly(
        IReadOnlyCollection<EffectKind> requiredGrants,
        IReadOnlyCollection<EffectKind> allowedKinds,
        bool allowExecute = false)
    {
        ArgumentNullException.ThrowIfNull(requiredGrants);
        ArgumentNullException.ThrowIfNull(allowedKinds);
        var required = requiredGrants.Distinct().ToArray();
        if (required.Length == 0)
            return false;
        var allowed = allowedKinds.Distinct().ToHashSet();
        if (allowed.Count == 0)
            return false;
        return required.All(kind => allowed.Contains(kind) && IsOrdinaryDirectKind(kind, allowExecute));
    }

    /// <summary>Whether the effect kind may ever be authorized by an ordinary direct gesture.</summary>
    public static bool IsOrdinaryDirectKind(EffectKind kind, bool allowExecute = false) =>
        kind is EffectKind.Read or EffectKind.Write or EffectKind.Network or EffectKind.Process
        || (kind == EffectKind.Execute && allowExecute);

    /// <summary>Builds the exact approval for a direct planned apply: every required kind and the
    /// exact reviewed plan hash. The coordinator still revalidates freshness and enforces the
    /// host's plan-hash requirement.</summary>
    public static PlanApproval DirectApproval(
        EffectPlanView plan,
        IReadOnlyCollection<EffectKind> allowedKinds,
        bool requiresPlanHashAcknowledgement)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!CanApplyDirectly(plan, allowedKinds, requiresPlanHashAcknowledgement))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "This action needs explicit confirmation."));
        }
        return new PlanApproval(
            true,
            plan.RequiredGrants.Distinct().OrderBy(kind => kind).ToArray(),
            plan.PlanHash);
    }

    /// <summary>Plain-language description of what the listed effect kinds allow.</summary>
    public static string DescribePermissions(IEnumerable<EffectKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        var labels = kinds
            .Distinct()
            .OrderBy(kind => kind)
            .Select(kind => PermissionText.TryGetValue(kind, out var text) ? text : "make changes")
            .ToArray();
        return labels.Length switch
        {
            0 => "continue",
            1 => labels[0],
            _ => string.Join(", ", labels.Take(labels.Length - 1)) + " and " + labels[^1],
        };
    }

    /// <summary>Plain-language confirmation for granting an unsandboxed module plan. It names
    /// the module, the actual permissions and the declared risk; a person must explicitly confirm
    /// it and the exact plan hash is submitted only by that deliberate gesture.</summary>
    public static string UnsandboxedGrantMessage(ModuleUnsandboxedPlanView plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var module = DisplayModule(plan.ModuleId);
        var permissions = DescribePermissions(plan.RequiredGrants);
        var risks = plan.Risks
            .Where(risk => !string.IsNullOrWhiteSpace(risk))
            .Select(risk => risk.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var riskText = risks.Length > 0
            ? string.Join(" ", risks)
            : $"It would leave Rook’s safety sandbox and be able to do anything you can do on this computer.";
        return $"{module} is asking for full access outside Rook’s safety sandbox. "
            + $"It would be allowed to {permissions}. {riskText} "
            + $"Only allow this if you trust {module}.";
    }

    /// <summary>Plain-language confirmation for removing an unsandboxed module grant.</summary>
    public static string UnsandboxedRevokeMessage(ModuleUnsandboxedPlanView plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var module = DisplayModule(plan.ModuleId);
        var permissions = DescribePermissions(plan.RequiredGrants);
        return $"Remove full access from {module}? It will no longer be able to {permissions} "
            + "outside Rook’s safety sandbox. The module stays installed and returns to the sandbox.";
    }

    /// <summary>Builds the plain-language message and action label appropriate to an unsandboxed
    /// plan's declared action.</summary>
    public static (string Message, string ActionLabel) UnsandboxedPrompt(
        ModuleUnsandboxedPlanView plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return string.Equals(plan.Action, "revoke", StringComparison.OrdinalIgnoreCase)
            ? (UnsandboxedRevokeMessage(plan), "Remove full access")
            : (UnsandboxedGrantMessage(plan), "Allow full access");
    }

    private static string DisplayModule(string? moduleId) =>
        string.IsNullOrWhiteSpace(moduleId) ? "This module" : moduleId.Trim();
}
