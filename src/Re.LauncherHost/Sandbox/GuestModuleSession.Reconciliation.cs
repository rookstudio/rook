using Re.Abi;
using Re.Kernel.Contracts;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.LauncherHost;

internal sealed partial class GuestModuleSession
{
    internal bool IsGrantedSource(GuestSourceContribution source) =>
        source.Kind == "net" && Uri.TryCreate(source.Prefix, UriKind.Absolute, out var uri)
        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && _hostServices.IsOriginGranted(uri);

    // The kernel resolves relative targets against World, never against the worker's cwd.
    // Only translate for grant checks: rewriting the plan would change its journal keys.
    private string? GrantedPath(string target, bool write = false)
    {
        if (Path.IsPathFullyQualified(target))
            return target;
        if (!IsWorldTarget(target) || !Launch.ResolvedRoots.TryGetValue("kernel-world", out var world)
            || FindLaunchGrant("kernel-world") is not { Access: "read" or "write" } grant
            || (write && grant.Access != "write"))
            return null;
        return Path.Combine(world, target);
    }

    private static bool IsWorldTarget(string target) =>
        GuestPluginExportValidation.IsSafeTargetPrefix(target) && !Path.IsPathRooted(target)
        && !target.Contains('\\') && !target.Contains(':') && !target.Contains("//", StringComparison.Ordinal);

    internal async Task<IReadOnlyList<PlannedStep>> PlanAsync(
        string pluginId, EntityRef subject, CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        var reply = await InvokePluginExportAsync(new GuestPluginExportInvocation(
            pluginId, GuestPluginExportNames.Reconcilable, "plan", subject), ct).ConfigureAwait(false);
        var plan = DeserializeStrict<GuestReconciliationPlan>(reply.Value, "installation plan");
        if (plan.Steps is not { Count: <= GuestReconciliationPlan.MaxSteps })
            throw Invalid("Invalid installation plan size.");
        if (plan.Steps.Count == 0)
            return plan.Steps;
        if (FindLaunchGrant("kernel-world") is not { Access: "write" }
            || !Launch.ResolvedRoots.ContainsKey("kernel-world"))
            throw Invalid("Installation requires a writable kernel world.");

        // The kernel enforces the subject's storage declaration and seals. Independently
        // constrain the planner to its signed grants, including every external read.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            if (item?.Step is not { Root: null, Effects.Count: > 0 and <= 4096 } step
                || item.Expected is not { Count: 1 } || !Enum.IsDefined(step.Reversibility)
                || string.IsNullOrWhiteSpace(step.Id.Value) || step.Id.Value.Length > 4096
                || GuestJson.HasControl(step.Id.Value) || !ids.Add(step.Id.Value)
                || !step.Body.Bytes.IsEmpty || string.IsNullOrWhiteSpace(step.Body.SchemaId))
                throw Invalid("Invalid or duplicated installation step.");
            var writes = 0;
            foreach (var effect in step.Effects)
            {
                if (string.IsNullOrWhiteSpace(effect.Target) || effect.Target.Length > 4096
                    || GuestJson.HasControl(effect.Target))
                    throw Invalid("Invalid installation target.");
                if (effect.Kind == EffectKinds.FileSystem && IsWorldTarget(effect.Target))
                {
                    if (effect.Write && (++writes > 1 || !item.Expected.TryGetValue(effect.Target, out var promise)
                        || string.IsNullOrWhiteSpace(promise)))
                        throw Invalid("An installation step must promise its exact write target.");
                    continue;
                }
                if (!effect.Write && effect.ExactBytes is >= 0)
                {
                    if (effect.Kind == "net" && Uri.TryCreate(effect.Target, UriKind.Absolute, out var uri)
                        && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && _hostServices.IsOriginGranted(uri))
                        continue;
                    if (effect.Kind == "store" && Launch.ResolvedRoots.ContainsKey("kernel-store")
                        && FindLaunchGrant("kernel-store") is { Access: "read" or "write" })
                        continue;
                }
                throw Invalid("An installation effect is outside the module's granted paths or origins.");
            }
            if (writes != 1)
                throw Invalid("An installation step must contain one filesystem write.");
        }
        return plan.Steps;

        static GuestModuleFailure Invalid(string message) => new("guest.invalid-result", message);
    }
}
