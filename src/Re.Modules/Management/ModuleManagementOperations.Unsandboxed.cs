using System.Globalization;
using System.Text;
using Re.Application.Api;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;

namespace Re.Modules.Management;

/// <summary>Deterministic preflight of one unsandboxed grant or revocation mutation. The plan
/// binds the exact admitted package identity, trust evidence, policy, profile scope, platform and
/// current grant-store state; applying requires the same plan fingerprint under the mutation lock.</summary>
internal sealed record ModuleUnsandboxedPlan(
    string Action,
    string ModuleId,
    string Version,
    string CanonicalDescriptorDigest,
    string TreeDigest,
    string PackageSha256,
    string Assembly,
    string Verification,
    string? SignerId,
    string? SignerSha256,
    string PlatformRid,
    string ProfileScope,
    string Policy,
    string Role,
    string Placement,
    string GrantState,
    string? GrantId,
    DateTimeOffset? GrantExpiresAt,
    bool CanApply,
    string? RefusalCode,
    string? RefusalMessage,
    string StoreFingerprint,
    IReadOnlyList<ApiDiagnostic> Diagnostics,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Risks)
{
    internal string Fingerprint => EffectPlanner.Fingerprint(
        "module.unsandboxed.plan",
        Action,
        ModuleId,
        Version,
        CanonicalDescriptorDigest,
        TreeDigest,
        PackageSha256,
        Assembly,
        Verification,
        SignerId ?? string.Empty,
        SignerSha256 ?? string.Empty,
        PlatformRid,
        ProfileScope,
        Policy,
        Role,
        Placement,
        GrantState,
        GrantId ?? string.Empty,
        GrantExpiresAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
        CanApply ? "1" : "0",
        RefusalCode ?? string.Empty,
        StoreFingerprint);
}

internal sealed record ModuleUnsandboxedApplyResult(
    bool Succeeded,
    string? ErrorCode,
    string? ErrorMessage,
    string? GrantId,
    string State,
    bool Changed,
    ModuleUnsandboxedGrantRecord? PreviousRecord,
    ModuleUnsandboxedGrantRecord? CurrentRecord,
    IReadOnlyList<string> Warnings);

internal sealed partial class ModuleManagementOperations
{
    private IModuleUnsandboxedGrantStore? _fallbackUnsandboxedGrantStore;
    private readonly SemaphoreSlim _unsandboxedGrantGate = new(1, 1);

    private IModuleUnsandboxedGrantStore UnsandboxedGrantStore() =>
        services.Find<IModuleUnsandboxedGrantStore>()
        ?? (_fallbackUnsandboxedGrantStore ??= new MemoryModuleUnsandboxedGrantStore());

    private string UnsandboxedGrantScope() =>
        ModuleUnsandboxedGrantIdentity.ScopeFor(services.Find<ProductPaths>());

    private async Task<(ModulePlacementPolicy Policy, string Text)> UnsandboxedPolicyAsync(
        CancellationToken ct)
    {
        if (services.Find<ISettingsService>() is { } settings)
        {
            try
            {
                var setting = await settings
                    .GetAsync(ProductSettingKeys.ModulePlacement, ct)
                    .ConfigureAwait(false);
                var parsed = ModulePlacementPolicyText.Parse(setting.Value);
                return (parsed, setting.Value);
            }
            catch (ProductSettingException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
        var environment = Environment.GetEnvironmentVariable("RL_MODULE_PLACEMENT");
        if (!string.IsNullOrWhiteSpace(environment))
        {
            var value = environment.Trim();
            return (ModulePlacementPolicyText.Parse(value), value);
        }
        return (ModulePlacementPolicy.OfficialGuest, ModulePlacementPolicyText.OfficialGuest);
    }

    private bool ModuleUnsandboxedAuthorityFree() =>
        services.Find<ModuleDevelopmentAdmission>() is not null;

    private static string PlacementText(ModulePlacementDecision decision) =>
        decision.Kind switch
        {
            ModulePlacementDecisionKind.InProcess => "in-process",
            ModulePlacementDecisionKind.Guest => "guest",
            _ => "refused",
        };

    private static string RoleText(ModulePlacementRole role) => role switch
    {
        ModulePlacementRole.HostRelease => "host-release",
        ModulePlacementRole.Bundled => "bundled",
        ModulePlacementRole.OfficialAddon => "official-addon",
        ModulePlacementRole.ExternalGuest => "external-guest",
        ModulePlacementRole.PublisherRegistry => "publisher-registry",
        _ => "unknown",
    };

    private static string GrantsFingerprint(ModuleUnsandboxedGrantRecord? record)
    {
        if (record is null || record.Grants is null)
            return "absent";
        var builder = new StringBuilder();
        builder.Append(record.Scope).Append('\n');
        foreach (var grant in record.Grants
                     .OrderBy(item => item.GrantId, StringComparer.Ordinal))
        {
            builder.Append(grant.GrantId).Append('|')
                .Append(grant.ModuleId).Append('|')
                .Append(grant.Version).Append('|')
                .Append(grant.CanonicalDescriptorDigest).Append('|')
                .Append(grant.TreeDigest).Append('|')
                .Append(grant.PackageSha256).Append('|')
                .Append(grant.Verification).Append('|')
                .Append(grant.SignerId ?? string.Empty).Append('|')
                .Append(grant.SignerSha256 ?? string.Empty).Append('|')
                .Append(grant.PlatformRid).Append('|')
                .Append(grant.ProfileScope).Append('|')
                .Append(grant.GrantedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
                .Append('|')
                .Append(grant.ExpiresAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    ?? string.Empty)
                .Append('|')
                .Append(grant.Actor).Append('|')
                .Append(grant.State).Append('|')
                .Append(grant.RevokedAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                    ?? string.Empty)
                .Append('|')
                .Append(grant.RevokedActor ?? string.Empty).Append('|')
                .Append(grant.RevocationReason ?? string.Empty).Append('\n');
        }
        return EffectPlanner.Fingerprint("module.unsandboxed.store", builder.ToString());
    }

    private IReadOnlyList<(string Directory, ModuleManifest Manifest)> FindUnsandboxedModuleDirectories(
        string moduleId)
    {
        var found = new Dictionary<string, ModuleManifest>(
            ModuleReleaseRefusalSummary.PathComparer);
        foreach (var root in deployment.LoadRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;
            foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                    continue;
                if (!string.Equals(manifest.Id, moduleId, StringComparison.Ordinal))
                    continue;
                found.TryAdd(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), manifest);
            }
        }
        if (deployment.OfficialAddons is { } official)
        {
            foreach (var (_, directory) in official.DiscoverActiveDirectories(out _))
            {
                if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                    continue;
                if (!string.Equals(manifest.Id, moduleId, StringComparison.Ordinal))
                    continue;
                found.TryAdd(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), manifest);
            }
        }
        return found
            .OrderBy(pair => pair.Key, ModuleReleaseRefusalSummary.PathComparer)
            .Select(pair => (pair.Key, pair.Value))
            .ToArray();
    }

    private bool IsBundledModuleDirectory(string directory)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        foreach (var bundled in deployment.BundledRoots ?? [])
        {
            if (string.IsNullOrWhiteSpace(bundled))
                continue;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(bundled));
            if (string.Equals(path, root, ModuleReleaseRefusalSummary.PathComparison)
                || path.StartsWith(
                    root + Path.DirectorySeparatorChar,
                    ModuleReleaseRefusalSummary.PathComparison))
            {
                return true;
            }
        }
        return false;
    }

    private ModuleUnsandboxedPlan RefusedPlan(
        string action,
        string moduleId,
        string version,
        string policyText,
        string role,
        string placement,
        string grantState,
        string refusalCode,
        string refusalMessage,
        string scope = "",
        ModuleUnsandboxedGrantIdentity? identity = null,
        ModuleUnsandboxedGrant? activeGrant = null,
        string storeFingerprint = "absent",
        IReadOnlyList<string>? warnings = null)
    {
        var diagnostics = new List<ApiDiagnostic>
        {
            new(
                ModuleErrorCodes.UnsandboxedRefused,
                ApiSeverity.Error,
                refusalMessage,
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = moduleId,
                    ["code"] = refusalCode,
                }),
        };
        var risks = UnsandboxedRisks(moduleId, canApply: false);
        return new ModuleUnsandboxedPlan(
            action,
            moduleId,
            version,
            identity?.CanonicalDescriptorDigest ?? string.Empty,
            identity?.TreeDigest ?? string.Empty,
            identity?.PackageSha256 ?? string.Empty,
            identity?.Assembly ?? string.Empty,
            identity?.Verification ?? "unknown",
            identity?.SignerId,
            identity?.SignerSha256,
            identity?.PlatformRid ?? ModuleUnsandboxedGrantIdentity.CurrentPlatformRid,
            identity?.ProfileScope ?? (string.IsNullOrEmpty(scope) ? UnsandboxedGrantScope() : scope),
            policyText,
            role,
            placement,
            grantState,
            activeGrant?.GrantId,
            activeGrant?.ExpiresAt,
            false,
            refusalCode,
            refusalMessage,
            storeFingerprint,
            diagnostics,
            warnings ?? [],
            risks);
    }

    private static IReadOnlyList<string> UnsandboxedRisks(string moduleId, bool canApply)
    {
        var risks = new List<string>
        {
            $"Unsandboxed module '{moduleId}' runs as trusted in-process launcher code with the "
            + "launcher user's filesystem, network and process access.",
            "The grant binds the exact module id, version, canonical descriptor digest, file-tree "
            + "digest, package digest, verification/signer evidence, host platform RID and profile "
            + "scope; any change invalidates it and never falls back to in-process.",
            "modules.placement=force-guest ignores every grant and fails closed; a grant cannot "
            + "bypass signature, digest, revocation, ABI, platform or admission checks.",
            "Revocation is durable and audited; a running daemon reloads to drop the in-process "
            + "placement, and a deferred reload requires restart to take effect.",
        };
        if (canApply)
            risks.Insert(1, "Granting unsandboxed execution explicitly overrides guest placement "
                + "for this exact module identity until revoked or invalidated.");
        return risks;
    }

    private async Task<(ModuleTrustCheck Check, string? Error)> VerifyUnsandboxedTrustAsync(
        ModuleManifest manifest,
        string directory,
        ModuleRevocationList? revocations,
        DateTimeOffset now,
        CancellationToken ct)
    {
        _ = ct;
        using var keys = ModuleTrustVerifier.LoadPolicyKeys(deployment.TrustPolicy, out var keyError);
        var check = ModuleTrustVerifier.VerifyManifest(
            manifest.Id,
            manifest.Version,
            manifest.Assembly,
            manifest.Sha256,
            manifest.Signature,
            manifest.SignatureAlgorithm,
            manifest.MinHostApi,
            manifest.Permissions,
            directory,
            deployment.TrustPolicy,
            null,
            keyError,
            manifest.SignatureVersion,
            manifest.Files,
            revocations,
            keys.Keys,
            manifest.SignatureDeclarations(),
            manifest.PackageFormat);
        return (check, check.Error);
    }

    internal async Task<(ModuleUnsandboxedPlan Plan, ModuleUnsandboxedGrantRecord? Record)>
        BuildUnsandboxedPlanCoreAsync(string moduleId, bool revoke, CancellationToken ct)
    {
        var action = revoke ? "revoke" : "grant";
        var id = (moduleId ?? string.Empty).Trim();
        var (policy, policyText) = await UnsandboxedPolicyAsync(ct).ConfigureAwait(false);
        var scope = UnsandboxedGrantScope();
        var store = UnsandboxedGrantStore();
        var read = await store.ReadAsync(scope, ct).ConfigureAwait(false);
        if (read.Error is not null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    string.Empty,
                    policyText,
                    "unknown",
                    "refused",
                    "invalid",
                    ModuleErrorCodes.UnsandboxedStoreInvalid,
                    $"The unsandboxed grant store is invalid and fails closed: {read.Error}",
                    scope),
                null);
        }
        var record = read.Record;
        var storeFingerprint = GrantsFingerprint(record);
        var now = DateTimeOffset.UtcNow;
        if (revoke)
        {
            var activeGrants = (record?.Grants ?? [])
                .Where(grant => string.Equals(grant.ModuleId, id, StringComparison.Ordinal)
                    && grant.IsActiveAt(now))
                .ToArray();
            var matches = FindUnsandboxedModuleDirectories(id);
            var manifest = matches.Count == 1 ? matches[0].Manifest : null;
            var directory = matches.Count == 1 ? matches[0].Directory : null;
            var version = manifest?.Version
                ?? activeGrants.FirstOrDefault()?.Version
                ?? string.Empty;
            if (activeGrants.Length == 0)
            {
                return (
                    RefusedPlan(
                        action,
                        id,
                        version,
                        policyText,
                        "unknown",
                        "refused",
                        record?.StateForModule(id, now) ?? "none",
                        ModuleErrorCodes.UnsandboxedNoGrant,
                        $"Module '{id}' has no active unsandboxed grant to revoke.",
                        scope,
                        storeFingerprint: storeFingerprint),
                    record);
            }
            var grant = activeGrants[0];
            var revokeIdentity = new ModuleUnsandboxedGrantIdentity(
                grant.ModuleId,
                grant.Version,
                grant.CanonicalDescriptorDigest,
                grant.TreeDigest,
                grant.PackageSha256,
                grant.Assembly,
                grant.Verification,
                grant.SignerId,
                grant.SignerSha256,
                grant.PlatformRid,
                grant.ProfileScope);
            var role = "unknown";
            var revokePlacement = "unknown";
            if (directory is not null && manifest is not null)
            {
                var resolvedRole = ResolveUnsandboxedRole(id, directory, manifest, out _);
                role = RoleText(resolvedRole);
                revokePlacement = "in-process";
            }
            var revokeDiagnostics = new List<ApiDiagnostic>
            {
                new(
                    "module.unsandboxed.revoke-ready",
                    ApiSeverity.Info,
                    $"Revoking grant '{grant.GrantId}' for module '{grant.ModuleId}' "
                    + $"{grant.Version} makes the stored grant a durable tombstone.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["moduleId"] = grant.ModuleId,
                        ["grantId"] = grant.GrantId,
                    }),
            };
            return (
                new ModuleUnsandboxedPlan(
                    action,
                    id,
                    version,
                    revokeIdentity.CanonicalDescriptorDigest,
                    revokeIdentity.TreeDigest,
                    revokeIdentity.PackageSha256,
                    revokeIdentity.Assembly,
                    revokeIdentity.Verification,
                    revokeIdentity.SignerId,
                    revokeIdentity.SignerSha256,
                    revokeIdentity.PlatformRid,
                    revokeIdentity.ProfileScope,
                    policyText,
                    role,
                    revokePlacement,
                    ModuleUnsandboxedGrant.ActiveState,
                    grant.GrantId,
                    grant.ExpiresAt,
                    true,
                    null,
                    null,
                    storeFingerprint,
                    revokeDiagnostics,
                    [],
                    UnsandboxedRisks(id, canApply: true)),
                record);
        }

        var found = FindUnsandboxedModuleDirectories(id);
        if (found.Count == 0)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    string.Empty,
                    policyText,
                    "unknown",
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.NotFound,
                    $"No installed module has id '{id}'.",
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        if (found.Count > 1)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    string.Empty,
                    policyText,
                    "unknown",
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.DuplicateId,
                    $"Module '{id}' is installed in more than one root; remove the duplicate first.",
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        var (moduleDirectory, moduleManifest) = found[0];
        var roleDecision = ResolveUnsandboxedRole(id, moduleDirectory, moduleManifest, out var roleRefusal);
        if (roleDecision == ModulePlacementRole.Bundled)
        {
            roleRefusal = $"Module '{id}' is a protected host release/bundled module that always "
                + "runs in-process; an unsandboxed grant is not applicable or needed.";
        }
        var roleName = RoleText(roleDecision);
        var feed = await LoadUnsandboxedRevocationsAsync(ct).ConfigureAwait(false);
        var inspection = ModulePackageInspector.InspectDirectory(
            moduleDirectory,
            verifyTrust: false);
        if (!inspection.Valid || inspection.Tree is null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.UnsandboxedPackageInvalid,
                    $"Module '{id}' package inspection failed: "
                    + (inspection.Error ?? "unknown package error"),
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        var compatibility = ModuleCompatibility.Check(moduleManifest);
        if (compatibility is not null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.PlatformUnsupported,
                    compatibility,
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        var (trust, trustError) = await VerifyUnsandboxedTrustAsync(
            moduleManifest,
            moduleDirectory,
            feed.List,
            now,
            ct).ConfigureAwait(false);
        if (trustError is not null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.PackageUnsigned,
                    trustError,
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        if (!ModuleUnsandboxedGrantIdentity.TryCreate(
                moduleManifest,
                moduleDirectory,
                trust,
                out var builtIdentity,
                out var identityError)
            || builtIdentity is null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.UnsandboxedPackageInvalid,
                    identityError ?? "The module package identity could not be computed.",
                    scope,
                    storeFingerprint: storeFingerprint),
                record);
        }
        var identity = builtIdentity with { ProfileScope = scope };
        if (feed.List?.Match(id, identity.Version, identity.PackageSha256) is { } revoked)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    "refused",
                    record?.StateForModule(id, now) ?? "none",
                    ModuleErrorCodes.Revoked,
                    $"Module '{id}' {identity.Version} {revoked}.",
                    scope,
                    identity,
                    storeFingerprint: storeFingerprint),
                record);
        }
        var active = record?.FindActive(identity, now, includeTrust: true);
        var latest = record?.LatestForModule(id);
        var grantState = active is not null
            ? ModuleUnsandboxedGrant.ActiveState
            : latest is null
                ? "none"
                : latest.IsActiveAt(now)
                    ? "mismatch"
                    : string.Equals(
                        latest.State,
                        ModuleUnsandboxedGrant.RevokedState,
                        StringComparison.Ordinal)
                        ? ModuleUnsandboxedGrant.RevokedState
                        : "expired";
        var hasGrants = File.Exists(
            Path.Combine(moduleDirectory, ModuleSandboxGrantsFile.FileName));
        var placementDecision = ModulePlacementRules.Decide(
            policy,
            roleDecision,
            hasGrants,
            id,
            hasValidUnsandboxedGrant: active is not null,
            grantId: active?.GrantId,
            developmentAuthorityFree: ModuleUnsandboxedAuthorityFree(),
            guestAvailable: ModuleGuestPlacementCapability.IsGuestRuntimeAvailable);
        var placement = PlacementText(placementDecision);
        var warnings = new List<string>();
        if (feed.Warning is not null)
            warnings.Add(feed.Warning);
        if (feed.Error is not null)
            warnings.Add("Revocation feed: " + feed.Error);

        if (roleRefusal is not null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    placement,
                    grantState,
                    ModuleErrorCodes.UnsandboxedUnsupported,
                    roleRefusal,
                    scope,
                    identity,
                    active,
                    storeFingerprint,
                    warnings),
                record);
        }
        if (policy == ModulePlacementPolicy.ForceGuest)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    placement,
                    grantState,
                    ModuleErrorCodes.UnsandboxedForceGuest,
                    $"Module '{id}' is placed under modules.placement='force-guest', which ignores "
                    + "every unsandboxed grant and fails closed; change the placement policy first.",
                    scope,
                    identity,
                    active,
                    storeFingerprint,
                    warnings),
                record);
        }
        if (active is not null)
        {
            return (
                RefusedPlan(
                    action,
                    id,
                    moduleManifest.Version,
                    policyText,
                    roleName,
                    placement,
                    grantState,
                    ModuleErrorCodes.UnsandboxedAlreadyGranted,
                    $"Module '{id}' already has active unsandboxed grant '{active.GrantId}' for "
                    + "this exact identity; revoke it before granting again.",
                    scope,
                    identity,
                    active,
                    storeFingerprint,
                    warnings),
                record);
        }

        var diagnostics = new List<ApiDiagnostic>
        {
            new(
                "module.unsandboxed.grant-ready",
                ApiSeverity.Warning,
                $"Granting unsandboxed execution to module '{id}' {identity.Version} allows it to "
                + "run in-process outside the guest sandbox when modules.placement is not force-guest.",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["moduleId"] = id,
                    ["version"] = identity.Version,
                    ["role"] = roleName,
                    ["placement"] = placement,
                }),
        };
        var plan = new ModuleUnsandboxedPlan(
            action,
            id,
            identity.Version,
            identity.CanonicalDescriptorDigest,
            identity.TreeDigest,
            identity.PackageSha256,
            identity.Assembly,
            identity.Verification,
            identity.SignerId,
            identity.SignerSha256,
            identity.PlatformRid,
            identity.ProfileScope,
            policyText,
            roleName,
            placement,
            grantState,
            null,
            null,
            true,
            null,
            null,
            storeFingerprint,
            diagnostics,
            warnings,
            UnsandboxedRisks(id, canApply: true));
        return (plan, record);
    }

    private ModulePlacementRole ResolveUnsandboxedRole(
        string moduleId,
        string directory,
        ModuleManifest manifest,
        out string? refusal)
    {
        refusal = null;
        if (releaseAuthority?.IsReservedId(moduleId) == true)
        {
            refusal = $"Module '{moduleId}' is reserved by the protected host release inventory; "
                + "an unsandboxed grant cannot replace host release authority.";
            return ModulePlacementRole.HostRelease;
        }
        if (IsBundledModuleDirectory(directory))
            return ModulePlacementRole.Bundled;
        if (deployment.OfficialAddons is { } official && official.IsReservedOfficialId(moduleId))
        {
            if (!official.IsApprovedId(moduleId))
            {
                refusal = $"Module '{moduleId}' is reserved by the official add-on namespace or "
                    + "inventory; an unsandboxed grant does not widen official inventory authority.";
                return ModulePlacementRole.OfficialAddon;
            }
            var match = official.CheckDirectory(
                directory,
                deployment.TrustPolicy,
                DateTimeOffset.UtcNow,
                startupRevocations);
            if (!match.IsAdmitted)
            {
                refusal = match.Error
                    ?? $"Official add-on '{moduleId}' must be admitted from the host-owned "
                    + "official add-on store; an unsandboxed grant does not widen official inventory authority.";
                return ModulePlacementRole.OfficialAddon;
            }
            return ModulePlacementRole.OfficialAddon;
        }
        return manifest.IsRegistryOnly
            ? ModulePlacementRole.PublisherRegistry
            : ModulePlacementRole.ExternalGuest;
    }

    private async Task<ModuleRevocationFeedResult> LoadUnsandboxedRevocationsAsync(CancellationToken ct)
    {
        if (startupRevocations is not null)
        {
            return new ModuleRevocationFeedResult(
                startupRevocations,
                startupRevocations.Stale ? "stale" : "fresh",
                false,
                null,
                null);
        }
        return await RevocationFeedAsync(deployment.TrustPolicy, ct).ConfigureAwait(false);
    }

    internal async Task<ModuleUnsandboxedApplyResult> ApplyUnsandboxedGrantAsync(
        ModuleUnsandboxedPlan expected,
        string actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!string.Equals(expected.Action, "grant", StringComparison.Ordinal))
            throw new ArgumentException("The plan is not an unsandboxed grant plan.", nameof(expected));
        await _unsandboxedGrantGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var replanned = await BuildUnsandboxedPlanCoreAsync(expected.ModuleId, false, ct)
                .ConfigureAwait(false);
            var current = replanned.Plan;
            if (!string.Equals(current.Fingerprint, expected.Fingerprint, StringComparison.Ordinal))
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStale,
                    "The unsandboxed grant plan changed before mutation; re-plan and retry.",
                    null,
                    "none",
                    false,
                    null,
                    null,
                    []);
            }
            if (!current.CanApply)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    current.RefusalCode ?? ModuleErrorCodes.UnsandboxedRefused,
                    current.RefusalMessage ?? "The unsandboxed grant cannot be applied.",
                    current.GrantId,
                    current.GrantState,
                    false,
                    null,
                    null,
                    []);
            }
            var scope = current.ProfileScope;
            var store = UnsandboxedGrantStore();
            var read = await store.ReadAsync(scope, ct).ConfigureAwait(false);
            if (read.Error is not null)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStoreInvalid,
                    read.Error,
                    null,
                    "invalid",
                    false,
                    null,
                    null,
                    []);
            }
            if (!string.Equals(
                    GrantsFingerprint(read.Record),
                    current.StoreFingerprint,
                    StringComparison.Ordinal))
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStale,
                    "The unsandboxed grant store changed before mutation; re-plan and retry.",
                    null,
                    current.GrantState,
                    false,
                    read.Record,
                    null,
                    []);
            }
            var record = read.Record ?? ModuleUnsandboxedGrantRecord.ForScope(scope);
            var grants = (record.Grants ?? []).ToList();
            if (grants.Count >= ModuleUnsandboxedGrantRecord.MaximumGrants)
            {
                var removable = grants
                    .Where(grant => string.Equals(
                        grant.State,
                        ModuleUnsandboxedGrant.RevokedState,
                        StringComparison.Ordinal))
                    .OrderBy(grant => grant.RevokedAt ?? grant.GrantedAt)
                    .ThenBy(grant => grant.GrantId, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (removable is null)
                {
                    return new ModuleUnsandboxedApplyResult(
                        false,
                        ModuleErrorCodes.UnsandboxedStoreInvalid,
                        "The unsandboxed grant store is full of active grants and cannot accept another.",
                        null,
                        current.GrantState,
                        false,
                        null,
                        null,
                        []);
                }
                grants.Remove(removable);
            }
            var now = DateTimeOffset.UtcNow;
            var grantActor = string.IsNullOrWhiteSpace(actor)
                ? ModuleUnsandboxedGrantRecord.Actor("cli")
                : actor;
            for (var index = 0; index < grants.Count; index++)
            {
                var existingGrant = grants[index];
                if (string.Equals(existingGrant.ModuleId, current.ModuleId, StringComparison.Ordinal)
                    && string.Equals(
                        existingGrant.State,
                        ModuleUnsandboxedGrant.ActiveState,
                        StringComparison.Ordinal))
                {
                    grants[index] = existingGrant.Revoke(
                        now,
                        grantActor,
                        "Superseded by a new unsandboxed grant for the same module id.");
                }
            }
            var identity = new ModuleUnsandboxedGrantIdentity(
                current.ModuleId,
                current.Version,
                current.CanonicalDescriptorDigest,
                current.TreeDigest,
                current.PackageSha256,
                current.Assembly,
                current.Verification,
                current.SignerId,
                current.SignerSha256,
                current.PlatformRid,
                current.ProfileScope);
            var grantId = "grant-" + Guid.NewGuid().ToString("N");
            var grant = ModuleUnsandboxedGrant.Create(
                identity,
                grantId,
                now,
                grantActor);
            grants.Add(grant);
            var updated = record with
            {
                DocumentVersion = ModuleUnsandboxedGrantRecord.CurrentDocumentVersion,
                DocumentKind = ModuleUnsandboxedGrantRecord.Kind,
                Scope = scope,
                Grants = grants,
            };
            var write = await store.WriteAsync(updated, ct).ConfigureAwait(false);
            if (write.Error is not null)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStoreInvalid,
                    write.Error,
                    null,
                    current.GrantState,
                    false,
                    record,
                    null,
                    []);
            }
            return new ModuleUnsandboxedApplyResult(
                true,
                null,
                null,
                grantId,
                ModuleUnsandboxedGrant.ActiveState,
                true,
                read.Record,
                updated,
                []);
        }
        finally
        {
            _unsandboxedGrantGate.Release();
        }
    }

    internal async Task<ModuleUnsandboxedApplyResult> ApplyUnsandboxedRevokeAsync(
        ModuleUnsandboxedPlan expected,
        string actor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (!string.Equals(expected.Action, "revoke", StringComparison.Ordinal))
            throw new ArgumentException("The plan is not an unsandboxed revoke plan.", nameof(expected));
        await _unsandboxedGrantGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var replanned = await BuildUnsandboxedPlanCoreAsync(expected.ModuleId, true, ct)
                .ConfigureAwait(false);
            var current = replanned.Plan;
            if (!string.Equals(current.Fingerprint, expected.Fingerprint, StringComparison.Ordinal))
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStale,
                    "The unsandboxed revocation state changed before mutation; re-plan and retry.",
                    null,
                    "none",
                    false,
                    null,
                    null,
                    []);
            }
            if (!current.CanApply)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    current.RefusalCode ?? ModuleErrorCodes.UnsandboxedNoGrant,
                    current.RefusalMessage ?? "There is no active unsandboxed grant to revoke.",
                    current.GrantId,
                    current.GrantState,
                    false,
                    null,
                    null,
                    []);
            }
            var scope = current.ProfileScope;
            var store = UnsandboxedGrantStore();
            var read = await store.ReadAsync(scope, ct).ConfigureAwait(false);
            if (read.Error is not null || read.Record is null)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStoreInvalid,
                    read.Error ?? "The unsandboxed grant store row is missing.",
                    null,
                    "invalid",
                    false,
                    null,
                    null,
                    []);
            }
            if (!string.Equals(
                    GrantsFingerprint(read.Record),
                    current.StoreFingerprint,
                    StringComparison.Ordinal))
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStale,
                    "The unsandboxed grant store changed before revocation; re-plan and retry.",
                    current.GrantId,
                    current.GrantState,
                    false,
                    read.Record,
                    null,
                    []);
            }
            var now = DateTimeOffset.UtcNow;
            var revokedActor = string.IsNullOrWhiteSpace(actor)
                ? ModuleUnsandboxedGrantRecord.Actor("cli")
                : actor;
            var reason = $"Revoked by {revokedActor} at "
                + now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) + ".";
            var changed = 0;
            var grants = new List<ModuleUnsandboxedGrant>(read.Record.Grants ?? []);
            for (var index = 0; index < grants.Count; index++)
            {
                var grant = grants[index];
                if (!string.Equals(grant.ModuleId, current.ModuleId, StringComparison.Ordinal)
                    || !string.Equals(
                        grant.State,
                        ModuleUnsandboxedGrant.ActiveState,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                grants[index] = grant.Revoke(now, revokedActor, reason);
                changed++;
            }
            if (changed == 0)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedNoGrant,
                    $"Module '{current.ModuleId}' has no active unsandboxed grant to revoke.",
                    current.GrantId,
                    current.GrantState,
                    false,
                    read.Record,
                    read.Record,
                    []);
            }
            var updated = read.Record with
            {
                DocumentVersion = ModuleUnsandboxedGrantRecord.CurrentDocumentVersion,
                DocumentKind = ModuleUnsandboxedGrantRecord.Kind,
                Scope = scope,
                Grants = grants,
            };
            var write = await store.WriteAsync(updated, ct).ConfigureAwait(false);
            if (write.Error is not null)
            {
                return new ModuleUnsandboxedApplyResult(
                    false,
                    ModuleErrorCodes.UnsandboxedStoreInvalid,
                    write.Error,
                    null,
                    current.GrantState,
                    false,
                    read.Record,
                    null,
                    []);
            }
            return new ModuleUnsandboxedApplyResult(
                true,
                null,
                null,
                current.GrantId,
                ModuleUnsandboxedGrant.RevokedState,
                true,
                read.Record,
                updated,
                []);
        }
        finally
        {
            _unsandboxedGrantGate.Release();
        }
    }

    internal async Task<string?> RollbackUnsandboxedGrantAsync(
        string scope,
        ModuleUnsandboxedGrantRecord? previous,
        string? addedGrantId,
        CancellationToken ct)
    {
        await _unsandboxedGrantGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var store = UnsandboxedGrantStore();
            var read = await store.ReadAsync(scope, ct).ConfigureAwait(false);
            if (read.Error is not null)
                return $"grant rollback failed: {read.Error}";
            var current = read.Record;
            if (current is null)
                return null;
            var grants = (current.Grants ?? []).Where(grant =>
                string.IsNullOrWhiteSpace(addedGrantId)
                || !string.Equals(grant.GrantId, addedGrantId, StringComparison.Ordinal))
                .ToArray();
            if (string.Equals(GrantsFingerprint(current), GrantsFingerprint(previous), StringComparison.Ordinal))
                return null;
            var restored = previous ?? ModuleUnsandboxedGrantRecord.ForScope(scope, grants);
            if (previous is not null)
            {
                var previousIds = (previous.Grants ?? [])
                    .Select(grant => grant.GrantId)
                    .ToHashSet(StringComparer.Ordinal);
                var withoutAdded = grants
                    .Where(grant => previousIds.Contains(grant.GrantId))
                    .ToArray();
                restored = previous with
                {
                    DocumentVersion = ModuleUnsandboxedGrantRecord.CurrentDocumentVersion,
                    DocumentKind = ModuleUnsandboxedGrantRecord.Kind,
                    Scope = scope,
                    Grants = withoutAdded,
                };
            }
            var write = await store.WriteAsync(restored, ct).ConfigureAwait(false);
            return write.Error is null ? null : $"grant rollback failed: {write.Error}";
        }
        finally
        {
            _unsandboxedGrantGate.Release();
        }
    }

    internal SemaphoreSlim UnsandboxedGrantMutationGate => _unsandboxedGrantGate;

    internal IReadOnlyList<ModuleUnsandboxedGrant> UnsandboxedGrantsForDisplay(
        string? moduleId,
        out string? warning)
    {
        warning = null;
        var scope = UnsandboxedGrantScope();
        var read = UnsandboxedGrantStore()
            .ReadAsync(scope, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        if (read.Error is not null)
        {
            warning = $"Unsandboxed grant store is unreadable and fails closed: {read.Error}";
            return [];
        }
        var grants = read.Record?.Grants ?? [];
        return string.IsNullOrWhiteSpace(moduleId)
            ? grants.OrderBy(grant => grant.ModuleId, StringComparer.Ordinal)
                .ThenBy(grant => grant.GrantId, StringComparer.Ordinal)
                .ToArray()
            : grants.Where(grant => string.Equals(grant.ModuleId, moduleId, StringComparison.Ordinal))
                .OrderByDescending(grant => grant.GrantedAt)
                .ThenBy(grant => grant.GrantId, StringComparer.Ordinal)
                .ToArray();
    }

    internal string? UnsandboxedGrantSummary(string moduleId)
    {
        var grants = UnsandboxedGrantsForDisplay(moduleId, out var warning);
        if (warning is not null)
            return "invalid";
        if (grants.Count == 0)
            return null;
        var now = DateTimeOffset.UtcNow;
        if (grants.Any(grant => grant.IsActiveAt(now)))
            return ModuleUnsandboxedGrant.ActiveState;
        if (grants.Any(grant => string.Equals(
                grant.State,
                ModuleUnsandboxedGrant.RevokedState,
                StringComparison.Ordinal)))
        {
            return ModuleUnsandboxedGrant.RevokedState;
        }
        return "expired";
    }

    internal string? UnsandboxedGrantWarning(string moduleId)
    {
        var state = UnsandboxedGrantSummary(moduleId);
        return state switch
        {
            "invalid" => $"Unsandboxed grant store is unreadable; fail-closed placement applies to '{moduleId}'.",
            ModuleUnsandboxedGrant.ActiveState =>
                $"Module '{moduleId}' holds an active unsandboxed grant; it may run in-process "
                + "outside the guest sandbox when modules.placement is not force-guest.",
            ModuleUnsandboxedGrant.RevokedState =>
                $"Module '{moduleId}' has a revoked unsandboxed grant tombstone; it can never run in-process from that grant.",
            "expired" =>
                $"Module '{moduleId}' has an expired unsandboxed grant; it is not valid.",
            _ => null,
        };
    }
}
