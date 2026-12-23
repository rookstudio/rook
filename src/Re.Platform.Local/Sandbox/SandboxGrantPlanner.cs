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
    bool AllowStage = false)
{
    /// <summary>Optional credential grant name allowlist; null adds no ceiling. Optional denied
    /// credentials are skipped, required ones are refused.</summary>
    public IReadOnlySet<string>? AllowedCredentialNames { get; init; }
}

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
        IReadOnlyDictionary<string, string>? resolvedWritableRoots = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? resolvedAdditionalRoots = null,
        IReadOnlySet<string>? declaredSettings = null)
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
                seenRoots.Add(RootDedupKey(root));
        }

        var addedWritableRoots = new List<string>();
        var seenWritableRoots = new HashSet<string>(StringComparer.Ordinal);
        if (!request.WritableRoots.IsDefaultOrEmpty)
        {
            foreach (var root in request.WritableRoots)
                seenWritableRoots.Add(RootDedupKey(root));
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

                if (!TryGetResolvedPaths(grant.Name, out var resolvedWritablePaths))
                {
                    if (!grant.Optional)
                    {
                        AddDenied(
                            $"root grant '{grant.Name}' has no resolved host path");
                    }
                    continue;
                }

                foreach (var resolvedWritablePath in resolvedWritablePaths)
                {
                    if (seenWritableRoots.Add(RootDedupKey(resolvedWritablePath)))
                        addedWritableRoots.Add(resolvedWritablePath);
                }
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

            if (!TryGetResolvedPaths(grant.Name, out var resolvedPaths))
            {
                if (!grant.Optional)
                {
                    AddDenied(
                        $"root grant '{grant.Name}' has no resolved host path");
                }
                continue;
            }

            foreach (var resolvedPath in resolvedPaths)
            {
                if (seenRoots.Add(RootDedupKey(resolvedPath)))
                    addedRoots.Add(resolvedPath);
            }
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

        var credentialPlaceholders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in grants.Credentials)
        {
            if (ceiling?.AllowedCredentialNames is { } names && !names.Contains(grant.Name))
            {
                if (grant.Optional)
                    continue;
                AddDenied($"credential grant '{grant.Name}' is denied by the sandbox grant ceiling");
                continue;
            }

            var credentialProblem = CredentialProblem(grant, grants.Origins);
            if (credentialProblem is not null)
            {
                AddUnsupported($"credential grant '{grant.Name}' {credentialProblem}");
                continue;
            }

            if (declaredSettings is not null
                && (grant.Setting is null || !declaredSettings.Contains(grant.Setting)))
            {
                AddUnsupported(
                    $"credential grant '{grant.Name}' references a host setting its manifest does not declare");
                continue;
            }

            if (string.Equals(grant.Usage, "http", StringComparison.Ordinal))
            {
                // HTTP credential bindings add no OS path to the launch plan. The host resolves
                // the declared setting from its own configuration and injects the value only at
                // send time for matching origins; the bearer value never enters the guest.
                continue;
            }

            if (!credentialPlaceholders.Add(grant.Placeholder!))
            {
                AddUnsupported($"credential grant '{grant.Name}' repeats a launch placeholder");
                continue;
            }

            // Launch and tool credential bindings add no OS path to the launch plan. The host
            // resolves the declared setting once at session creation, withholds the value from
            // guest configuration and substitutes it only at an approved process boundary.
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

            if (LaunchableProblem(grant) is { } launchableProblem)
            {
                // A malformed declaration is refused even when marked optional: validation is
                // about the declaration shape, not feature availability.
                AddUnsupported($"launchable grant '{grant.Name}' {launchableProblem}");
            }

            // Valid launchable grants add no OS path to the Linux launch plan. The host enforces
            // them on every external handoff call against the module's declared grants, so a
            // non-optional launchable that passed the ceiling remains allowed here.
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

        bool TryGetResolvedPaths(string name, out List<string> paths)
        {
            paths = [];
            if (!resolvedRoots.TryGetValue(name, out var primary))
                return false;
            paths.Add(primary);
            if (resolvedAdditionalRoots is not null
                && resolvedAdditionalRoots.TryGetValue(name, out var additional)
                && additional is not null)
            {
                foreach (var path in additional)
                    paths.Add(path);
            }
            return true;
        }

        static string RootDedupKey(string? path) =>
            LinuxSandboxPlanner.TryNormalizeAbsolute(path, out var normalized)
                ? normalized
                : path ?? string.Empty;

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

    private static readonly HashSet<string> SupportedLaunchableTargets = new(StringComparer.Ordinal)
    {
        "game", "tool", "store-app", "external-uri",
    };

    private static readonly HashSet<string> BlockedLaunchableSchemes = new(StringComparer.Ordinal)
    {
        "file", "http", "https", "javascript", "data", "smb", "ftp", "ws", "wss", "mailto",
    };

    private static string? CredentialProblem(
        SandboxCredentialGrant grant,
        IReadOnlyList<SandboxOriginGrant> origins)
    {
        if (string.IsNullOrWhiteSpace(grant.Name))
            return "has no declared name";
        if (grant.Origins is null || grant.Origins.Count is < 1 or > 8)
            return "must declare 1 to 8 origins";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var origin in grant.Origins)
        {
            if (string.IsNullOrWhiteSpace(origin) || !seen.Add(origin))
                return "contains an empty or repeated origin name";
            if (!origins.Any(candidate =>
                    string.Equals(candidate.Name, origin, StringComparison.Ordinal)))
            {
                return "references an unknown origin";
            }
        }

        if (string.Equals(grant.Usage, "http", StringComparison.Ordinal))
        {
            if (grant.Placeholder is not null)
                return "with usage 'http' cannot declare a launch placeholder";
            if (string.IsNullOrWhiteSpace(grant.Header)
                || grant.Header.Length > 128
                || !IsCredentialHeaderToken(grant.Header))
            {
                return "with usage 'http' must declare a valid header";
            }
            if (!SandboxCredentialGrant.IsValidSettingName(grant.Setting))
            {
                return "with usage 'http' must declare a valid host setting";
            }
            if (grant.Prefix is { Length: > 128 }
                || grant.Prefix is not null
                    && grant.Prefix.Any(character => character is < ' ' or > '~'))
            {
                return "with usage 'http' has an invalid header prefix";
            }
            return null;
        }

        if (grant.Header is not null || grant.Prefix is not null)
            return $"with usage '{grant.Usage}' cannot declare an HTTP credential binding";
        if (!string.Equals(grant.Usage, "launch", StringComparison.Ordinal)
            && !string.Equals(grant.Usage, "tool", StringComparison.Ordinal))
        {
            return $"has an unsupported usage '{grant.Usage}'";
        }
        if (!SandboxCredentialGrant.IsValidSettingName(grant.Setting))
            return $"with usage '{grant.Usage}' must declare a valid host setting";
        if (!SandboxCredentialGrant.IsSecretSettingName(grant.Setting))
            return $"with usage '{grant.Usage}' must bind a secret-looking host setting";
        if (!SandboxCredentialGrant.IsValidPlaceholder(grant.Placeholder))
            return $"with usage '{grant.Usage}' must declare a valid launch placeholder";
        return null;
    }

    private static bool IsCredentialHeaderToken(string header)
    {
        if (header.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var forbidden in CredentialForbiddenHeaders)
        {
            if (string.Equals(header, forbidden, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        foreach (var character in header)
        {
            if (char.IsAsciiLetterOrDigit(character)
                || character is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+'
                    or '-' or '.' or '^' or '_' or '`' or '|' or '~')
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private static readonly string[] CredentialForbiddenHeaders =
    [
        "Host", "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Trailer",
        "TE", "Expect", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "Proxy-Connection", "Accept-Encoding",
    ];

    private static string? LaunchableProblem(SandboxLaunchableGrant grant)
    {
        if (string.IsNullOrWhiteSpace(grant.Name))
            return "has no declared name";
        if (string.IsNullOrWhiteSpace(grant.Target)
            || !SupportedLaunchableTargets.Contains(grant.Target))
        {
            return "has an unsupported target";
        }
        if (!string.Equals(grant.Target, "external-uri", StringComparison.Ordinal))
        {
            return grant.Schemes is { Count: > 0 }
                ? "declares schemes for a non-external-uri target"
                : null;
        }
        if (grant.Schemes is null || grant.Schemes.Count is < 1 or > 8)
            return "must declare 1 to 8 schemes for target 'external-uri'";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scheme in grant.Schemes)
        {
            if (!IsValidLaunchableScheme(scheme))
                return "contains a blocked or invalid scheme";
            if (!seen.Add(scheme))
                return "repeats a scheme";
        }
        return null;
    }

    private static bool IsValidLaunchableScheme(string? scheme)
    {
        if (string.IsNullOrEmpty(scheme) || scheme.Length is < 1 or > 32)
            return false;
        if (scheme[0] is < 'a' or > 'z')
            return false;
        foreach (var character in scheme)
        {
            if (!((character is >= 'a' and <= 'z')
                || (character is >= '0' and <= '9')
                || character is '+' or '.' or '-'))
            {
                return false;
            }
        }
        return !BlockedLaunchableSchemes.Contains(scheme);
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
