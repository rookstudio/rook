using System.Collections.Immutable;
using Re.Module.Sdk;

namespace Re.Platform.Local.Sandbox;

/// <summary>Host-owned policy ceiling applied on top of a module's declared sandbox grants. A
/// null ceiling adds no restriction; a non-null ceiling omits nullable sets when unrestricted and
/// denies the flag nouns unless explicitly allowed.</summary>
internal sealed record SandboxGrantCeiling(
    IReadOnlySet<string>? AllowedRootRoles = null,
    IReadOnlySet<string>? AllowedRootNames = null,
    IReadOnlySet<string>? AllowedOriginHosts = null,
    IReadOnlySet<string>? AllowedLaunchableTargets = null,
    IReadOnlySet<string>? AllowedEndpointNames = null,
    bool AllowState = false,
    bool AllowCache = false,
    bool AllowWrite = false,
    bool AllowStage = false);

/// <summary>Production planner seam that turns a module's validated noun-scoped declaration into
/// the host launch request's read-only roots and host-owned writable state/cache roots. State and
/// cache grants map to writable roots under the linux-x64-managed profile; other nouns are refused
/// or skipped when optional. The plan is fail-closed and delegates path validation to
/// <see cref="LinuxSandboxPlanner"/>.</summary>
internal static class SandboxGrantPlanner
{
    internal static SandboxPlanResult Plan(
        SandboxProfile profile,
        SandboxLaunchRequest request,
        ModuleSandboxGrants grants,
        IReadOnlyDictionary<string, string> resolvedRoots,
        SandboxGrantCeiling? ceiling = null,
        LinuxSandboxHostSnapshot? snapshot = null,
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolvedRoots);
        if (grants is null)
        {
            return Refused(new SandboxRefusal(
                SandboxRefusalReason.GrantInvalid,
                "sandbox grants are missing"));
        }

        var profileRefusals = SandboxProfileValidator.Validate(profile);
        if (!profileRefusals.IsEmpty)
            return new SandboxPlanResult(null, profileRefusals);

        var refusals = ImmutableArray.CreateBuilder<SandboxRefusal>();
        var addedRoots = new List<string>();
        var seenRoots = new HashSet<string>(StringComparer.Ordinal);
        if (!request.ReadOnlyRoots.IsDefaultOrEmpty)
        {
            foreach (var root in request.ReadOnlyRoots)
                seenRoots.Add(root);
        }

        var addedWritableRoots = new List<string>();
        var seenWritableRoots = new HashSet<string>(StringComparer.Ordinal);
        if (!request.WritableRoots.IsDefaultOrEmpty)
        {
            foreach (var root in request.WritableRoots)
                seenWritableRoots.Add(root);
        }

        foreach (var grant in grants.State)
        {
            if (ceiling is not null && !ceiling.AllowState)
            {
                AddDenied($"state grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            AddWritableGrant("state", grant.Name);
        }

        foreach (var grant in grants.Cache)
        {
            if (ceiling is not null && !ceiling.AllowCache)
            {
                AddDenied($"cache grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            AddWritableGrant("cache", grant.Name);
        }

        foreach (var grant in grants.Roots)
        {
            if (IsRootDeniedByCeiling(grant, ceiling))
            {
                if (!grant.Optional)
                    AddDenied($"root grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            if (string.Equals(grant.Access, "write", StringComparison.Ordinal))
            {
                if (!string.Equals(
                        profile.Id,
                        SandboxProfiles.LinuxX64ManagedId,
                        StringComparison.Ordinal))
                {
                    if (!grant.Optional)
                    {
                        AddUnsupported(
                            $"root grant '{grant.Name}' with access '{grant.Access}' is not supported by profile '{profile.Id}'");
                    }
                    continue;
                }

                if (!resolvedRoots.TryGetValue(grant.Name, out var resolvedWritablePath))
                {
                    if (!grant.Optional)
                    {
                        AddDenied(
                            $"root grant '{grant.Name}' has no resolved host path");
                    }
                    continue;
                }

                if (seenWritableRoots.Add(resolvedWritablePath))
                    addedWritableRoots.Add(resolvedWritablePath);
                continue;
            }

            if (!string.Equals(grant.Access, "read", StringComparison.Ordinal))
            {
                if (!grant.Optional)
                {
                    AddUnsupported(
                        $"root grant '{grant.Name}' with access '{grant.Access}' is not supported by profile '{profile.Id}'");
                }
                continue;
            }

            if (!resolvedRoots.TryGetValue(grant.Name, out var resolvedPath))
            {
                if (!grant.Optional)
                {
                    AddDenied(
                        $"root grant '{grant.Name}' has no resolved host path");
                }
                continue;
            }

            if (seenRoots.Add(resolvedPath))
                addedRoots.Add(resolvedPath);
        }

        foreach (var grant in grants.Origins)
        {
            if (ceiling?.AllowedOriginHosts is { } hosts && !hosts.Contains(grant.Host))
            {
                if (grant.Optional)
                    continue;
                AddDenied($"origin grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            // Origins add no OS path to the Linux launch plan. The host enforces them on every
            // http.request guest call against the module's declared grants, so a non-optional
            // origin that passed the ceiling remains allowed here.
            _ = grant;
        }

        foreach (var grant in grants.Credentials)
        {
            if (grant.Optional)
                continue;
            AddUnsupported($"credential grant '{grant.Name}' is not supported by profile '{profile.Id}'");
        }

        foreach (var grant in grants.Launchables)
        {
            if (ceiling?.AllowedLaunchableTargets is { } targets
                && !targets.Contains(grant.Target))
            {
                if (grant.Optional)
                    continue;
                AddDenied($"launchable grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            if (grant.Optional)
                continue;
            AddUnsupported($"launchable grant '{grant.Name}' is not supported by profile '{profile.Id}'");
        }

        foreach (var grant in grants.Endpoints)
        {
            if (ceiling?.AllowedEndpointNames is { } names
                && !names.Contains(grant.Name))
            {
                if (grant.Optional)
                    continue;
                AddDenied($"endpoint grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            if (grant.Optional)
                continue;
            AddUnsupported($"endpoint grant '{grant.Name}' is not supported by profile '{profile.Id}'");
        }

        foreach (var grant in grants.Exports)
        {
            if (grant.Optional)
                continue;
            AddUnsupported($"export grant '{grant.Name}' is not supported by profile '{profile.Id}'");
        }

        if (refusals.Count > 0)
            return new SandboxPlanResult(null, refusals.ToImmutable());

        var updatedRoots = addedRoots.Count == 0
            ? request.ReadOnlyRoots
            : request.ReadOnlyRoots.IsDefaultOrEmpty
                ? ImmutableArray.CreateRange(addedRoots)
                : request.ReadOnlyRoots.AddRange(addedRoots);
        var updatedRequest = addedRoots.Count == 0
            ? request
            : request with { ReadOnlyRoots = updatedRoots };
        if (addedWritableRoots.Count > 0)
        {
            var updatedWritableRoots = updatedRequest.WritableRoots.IsDefaultOrEmpty
                ? ImmutableArray.CreateRange(addedWritableRoots)
                : updatedRequest.WritableRoots.AddRange(addedWritableRoots);
            updatedRequest = updatedRequest with { WritableRoots = updatedWritableRoots };
        }

        return snapshot is null
            ? LinuxSandboxPlanner.Plan(profile, updatedRequest)
            : LinuxSandboxPlanner.Plan(profile, updatedRequest, snapshot);

        void AddWritableGrant(string noun, string name)
        {
            if (!string.Equals(
                    profile.Id,
                    SandboxProfiles.LinuxX64ManagedId,
                    StringComparison.Ordinal))
            {
                AddUnsupported(
                    $"{noun} grant '{name}' is not supported by profile '{profile.Id}'");
                return;
            }

            if (resolvedWritableRoots is null ||
                !resolvedWritableRoots.TryGetValue(name, out var resolvedPath))
            {
                AddDenied(
                    $"{noun} grant '{name}' has no resolved writable host path");
                return;
            }

            if (seenWritableRoots.Add(resolvedPath))
                addedWritableRoots.Add(resolvedPath);
        }

        void AddDenied(string detail) =>
            refusals.Add(new SandboxRefusal(SandboxRefusalReason.GrantDenied, detail));

        void AddUnsupported(string detail) =>
            refusals.Add(new SandboxRefusal(SandboxRefusalReason.GrantUnsupported, detail));
    }

    private static bool IsRootDeniedByCeiling(
        SandboxRootGrant grant,
        SandboxGrantCeiling? ceiling)
    {
        if (ceiling is null)
            return false;
        if (ceiling.AllowedRootNames is { } names && !names.Contains(grant.Name))
            return true;
        if (ceiling.AllowedRootRoles is { } roles && !roles.Contains(grant.Role))
            return true;
        if (string.Equals(grant.Access, "write", StringComparison.Ordinal)
            && !ceiling.AllowWrite)
        {
            return true;
        }
        if (string.Equals(grant.Access, "stage", StringComparison.Ordinal)
            && !ceiling.AllowStage)
        {
            return true;
        }
        return false;
    }

    private static SandboxPlanResult Refused(SandboxRefusal refusal) =>
        new(null, ImmutableArray.Create(refusal));
}
