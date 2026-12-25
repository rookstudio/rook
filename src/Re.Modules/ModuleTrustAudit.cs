using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One installed manifest after a trust-only audit. The audit never loads the assembly or
/// calls <c>Register</c>, so it is safe to run inside the already-composed host.</summary>
public sealed record ModuleTrustAuditEntry(
    string Id,
    string Version,
    string Entry,
    string Assembly,
    string Directory,
    IReadOnlyList<string> Permissions,
    ModuleVerification Verification)
{
    /// <summary>Deployment setting names the manifest allows. Empty means the module sees none.</summary>
    public IReadOnlyList<string> Settings { get; init; } = [];

    /// <summary>Descriptive capability names the manifest declared.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The actual assembly digest, recorded for trust-history comparison.</summary>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>What the manifest declares the module is: <c>game</c> or <c>extension</c>. A
    /// missing kind reads as an extension, matching the loader.</summary>
    public string Kind { get; init; } = ModuleKinds.Extension;

    /// <summary>How the module ships: <c>bundled</c> or <c>registry</c>.</summary>
    public string Distribution { get; init; } = ModuleDistributions.Bundled;

    /// <summary>How the module executes: <c>in-process</c> or <c>isolated</c>. The latter runs its
    /// commands in a worker process; registration still happens in the host.</summary>
    public string Execution { get; init; } = ModuleExecution.InProcess;

    /// <summary>The verifier's refusal, if any. A catalog entry with an error is discovery
    /// evidence only and must not be served as a loadable module.</summary>
    public string? Error { get; init; }

    /// <summary>Games the manifest declares without loading the assembly. Empty when the
    /// manifest has no schema-3 catalog.</summary>
    public IReadOnlyList<ModuleGameContribution> Games { get; init; } = [];

    /// <summary>CLI command roots this module participates in for lazy composition.</summary>
    public IReadOnlyList<string> CommandRoots { get; init; } = [];

    internal IReadOnlyList<ModuleRequirement> Requirements { get; init; } = [];
}

/// <summary>The result of auditing installed manifests without executing module code.</summary>
public sealed record ModuleTrustAuditResult(
    string TrustMode,
    IReadOnlyList<ModuleTrustAuditEntry> Modules,
    IReadOnlyList<string> Errors)
{
    /// <summary>True when every installed manifest passed the configured policy.</summary>
    public bool Healthy => Errors.Count == 0;

    /// <summary>Freshness of the configured revocation list: <c>not-configured</c>, <c>fresh</c>,
    /// <c>stale</c>, or <c>unusable</c>.</summary>
    public string Revocation { get; init; } = "not-configured";

    /// <summary>The local trust-history state: <c>absent</c>, <c>present</c>, or <c>unreadable</c>.</summary>
    public string TrustStore { get; init; } = "absent";

    /// <summary>The trust-history path, for diagnostics.</summary>
    public string TrustStorePath { get; init; } = string.Empty;

    /// <summary>The number of accepted package records in the history.</summary>
    public int TrustRecords { get; init; }
}

/// <summary>The trust-only outcome for one unpacked package directory. Manifest schema, host API,
/// assembly digest, signature, trust policy and declared dependencies were checked; no assembly
/// was loaded and no module code ran.</summary>
public sealed record ModulePackageVerification(
    bool Valid,
    string? Error,
    string Id,
    string Version,
    string Entry,
    string Assembly,
    string Directory,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<string> Dependencies,
    ModuleVerification Verification,
    string Sha256,
    string TrustMode)
{
    /// <summary>The configured key id whose signature matched, or null when unsigned/digest-only.</summary>
    public string? SignerId { get; init; }

    /// <summary>The matching key's SubjectPublicKeyInfo SHA-256, or null when unsigned/digest-only.</summary>
    public string? SignerSha256 { get; init; }
}

/// <summary>Reads installed manifests and verifies their declared digest/signature without loading
/// module assemblies. This is the safe audit path: the startup loader's own load must run before
/// the plugin host exists, while an audit runs after the host already owns the module services.</summary>
public static class ModuleTrustAudit
{
    /// <summary>Audits every manifest directly below <paramref name="root"/>.</summary>
    public static ModuleTrustAuditResult Inspect(
        string root,
        ModuleTrustPolicy? trustPolicy = null,
        ModuleRevocationList? revocations = null) =>
        Inspect(root, trustPolicy, revocations, null);

    internal static ModuleTrustAuditResult Inspect(
        string root,
        ModuleTrustPolicy? trustPolicy,
        ModuleRevocationList? revocations,
        IReadOnlySet<string>? ignoredDirectories)
    {
        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        var errors = new List<string>();
        var entries = new List<ModuleTrustAuditEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            errors.Add(policy.ConfigurationError);

        using var lazyKeys = new LazyPolicyKeys(policy, errors);
        var keyConfigured = policy.HasConfiguredKey;
        if (policy.Mode == ModuleTrustMode.Pinned && !keyConfigured)
            errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");

        var trustMode = policy.Mode.ToString().ToLowerInvariant();
        if (policy.Mode == ModuleTrustMode.Pinned)
        {
            var pinnedKeys = lazyKeys.Get(out _);
            if (pinnedKeys.Keys.Count == 0)
                return new ModuleTrustAuditResult(trustMode, entries, errors);
        }

        ModuleRevocationList? revocationList = null;
        var revocationState = "not-configured";
        if (revocations is not null)
        {
            revocationList = revocations;
            revocationState = revocationList.Stale ? "stale" : "fresh";
        }
        else if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            ModuleTrustKeySet? revocationKeys = null;
            string? revocationAnchorError = null;
            if (policy.HasSeparateRevocationAnchor)
            {
                revocationKeys = ModuleTrustVerifier.LoadRevocationKeys(
                    policy,
                    out revocationAnchorError);
            }

            using var ownedRevocationKeys = revocationKeys;
            string? policyKeyError = null;
            var verificationKeys = revocationKeys?.Keys
                ?? lazyKeys.Get(out policyKeyError).Keys;
            revocationList = ModuleRevocationList.LoadWithKeys(
                policy.RevocationPath,
                verificationKeys,
                revocationKeys is null ? policyKeyError : revocationAnchorError,
                TimeSpan.FromDays(policy.OfflineGraceDays),
                DateTimeOffset.UtcNow,
                out var revocationError);
            if (revocationError is not null)
            {
                errors.Add(revocationError);
                revocationState = "unusable";
            }
            else
            {
                revocationState = revocationList!.Stale ? "stale" : "fresh";
                if (revocationList.Stale)
                {
                    errors.Add(
                        $"Module revocation list '{policy.RevocationPath}' expired more than "
                        + $"{policy.OfflineGraceDays} days ago.");
                    if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                        return new ModuleTrustAuditResult(trustMode, entries, errors);
                }
            }
        }
        else if (policy.RequireRevocation)
        {
            errors.Add(
                "Module revocation is required but no verified revocation list is available.");
            // Keep auditing: a list command must still show installed manifests, with the
            // missing revocation evidence reported as an error. Only the package verifier is
            // fail-closed.
        }

        if (!Directory.Exists(root))
            return new ModuleTrustAuditResult(trustMode, entries, errors);

        var activeAddons = OfficialAddonStore.ActiveDirectories(root, out var activeErrors);
        errors.AddRange(activeErrors);
        var auditDirectories = Directory.EnumerateDirectories(root)
            .Order(StringComparer.Ordinal)
            .Concat(activeAddons.Select(item => item.Directory))
            .ToArray();
        foreach (var directory in auditDirectories)
        {
            if (ignoredDirectories is not null
                && ignoredDirectories.Contains(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))))
            {
                continue;
            }

            if (string.Equals(
                    Path.GetFileName(directory),
                    ".staging",
                    StringComparison.Ordinal))
            {
                continue;
            }

            var manifestPath = Path.Combine(directory, ModuleManifest.FileName);
            if (!File.Exists(manifestPath))
                continue;

            if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
            {
                errors.Add(manifestError);
                continue;
            }

            if (!seenIds.Add(manifest.Id))
            {
                errors.Add($"Module '{manifest.Id}' is installed twice; the first manifest stays.");
                continue;
            }

            var assemblyPath = ResolveAssembly(directory, manifest.Assembly);
            if (assemblyPath is null)
            {
                errors.Add(
                    $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its module directory.");
                continue;
            }

            if (!File.Exists(assemblyPath))
            {
                errors.Add($"Module '{manifest.Id}' assembly '{assemblyPath}' is missing.");
                continue;
            }

            var permissions = manifest.Permissions ?? [];
            ModuleTrustKeyMaterial[]? verificationKeys = null;
            string? keyError = null;
            if (!string.IsNullOrWhiteSpace(manifest.Signature))
                verificationKeys = lazyKeys.Get(out keyError).Keys.ToArray();
            var trust = ModuleTrustVerifier.VerifyManifest(
                manifest.Id,
                manifest.Version,
                manifest.Assembly,
                manifest.Sha256,
                manifest.Signature,
                manifest.SignatureAlgorithm,
                manifest.MinHostApi,
                permissions,
                directory,
                policy,
                null,
                keyError,
                manifest.SignatureVersion,
                manifest.Files,
                revocationList,
                verificationKeys,
                manifest.SignatureDeclarations(),
                manifest.PackageFormat);
            entries.Add(new ModuleTrustAuditEntry(
                manifest.Id,
                manifest.Version,
                manifest.Entry,
                manifest.Assembly,
                directory,
                permissions,
                trust.Verification)
            {
                Settings = manifest.Settings?.ToArray() ?? [],
                Capabilities = manifest.Capabilities?.ToArray() ?? [],
                Sha256 = ModuleTrustVerifier.ComputeSha256(assemblyPath),
                Kind = manifest.IsGame ? ModuleKinds.Game : ModuleKinds.Extension,
                Distribution = manifest.IsRegistryOnly
                    ? ModuleDistributions.Registry
                    : ModuleDistributions.Bundled,
                Execution = ModuleExecution.Normalize(manifest.Execution),
                Games = manifest.Contributes?.Games?.ToArray() ?? [],
                CommandRoots = manifest.Contributes?.CommandRoots?.ToArray() ?? [],
                Requirements = manifest.Requirements(),
                Error = trust.Error,
            });
            if (trust.Error is not null)
                errors.Add(trust.Error);
        }

        var signer = File.Exists(ModuleTrustStore.PathFor(root))
            ? ModuleTrustStore.ComputeSigner(policy)
            : null;
        var trustStore = ModuleTrustStore.Inspect(root, entries, signer);
        errors.AddRange(trustStore.Findings);
        return new ModuleTrustAuditResult(trustMode, entries, errors)
        {
            Revocation = revocationState,
            TrustStore = trustStore.State,
            TrustStorePath = trustStore.Path,
            TrustRecords = trustStore.Records,
        };
    }

    private sealed class LazyPolicyKeys(
        ModuleTrustPolicy policy,
        List<string> errors) : IDisposable
    {
        private ModuleTrustKeySet? _keys;
        private string? _error;
        private bool _attempted;

        internal ModuleTrustKeySet Get(out string? error)
        {
            if (!_attempted)
            {
                _attempted = true;
                _keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out _error);
                if (_error is not null && policy.HasConfiguredKey)
                    errors.Add(_error);
            }

            error = _error;
            return _keys!;
        }

        public void Dispose() => _keys?.Dispose();
    }

    /// <summary>Verifies one unpacked package directory without executing any of its code. The
    /// checks are the admission checks that do not need an assembly load: manifest schema and host
    /// API, assembly presence, digest, signature, trust policy, revocation and <c>after</c>
    /// dependencies. Loadability of the entry type is deliberately not checked here.</summary>
    public static ModulePackageVerification VerifyPackage(
        string directory,
        ModuleTrustPolicy? trustPolicy = null,
        IReadOnlySet<string>? availableModuleIds = null,
        DateTimeOffset? now = null,
        ModuleRevocationList? revocations = null)
    {
        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        var trustMode = policy.Mode.ToString().ToLowerInvariant();
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            errors.Add(policy.ConfigurationError);

        using var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out var keyError);
        var keyConfigured = policy.HasConfiguredKey;
        if (keyError is not null && keyConfigured)
            errors.Add(keyError);
        if (policy.Mode == ModuleTrustMode.Pinned && !keyConfigured)
            errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");

        if (policy.Mode == ModuleTrustMode.Pinned && keys.Keys.Count == 0)
            return Failure(errors, trustMode);

        ModuleRevocationList? revocationList = revocations;
        if (revocations is null && !string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            ModuleTrustKeySet? revocationKeys = null;
            string? revocationAnchorError = null;
            if (policy.HasSeparateRevocationAnchor)
            {
                revocationKeys = ModuleTrustVerifier.LoadRevocationKeys(
                    policy,
                    out revocationAnchorError);
            }

            using var ownedRevocationKeys = revocationKeys;
            revocationList = ModuleRevocationList.LoadWithKeys(
                policy.RevocationPath,
                revocationKeys?.Keys ?? keys.Keys,
                revocationKeys is null ? keyError : revocationAnchorError,
                TimeSpan.FromDays(policy.OfflineGraceDays),
                now ?? DateTimeOffset.UtcNow,
                out var revocationError);
            if (revocationError is not null)
            {
                errors.Add(revocationError);
            }
            else if (revocationList!.Stale)
            {
                errors.Add(
                    $"Module revocation list '{policy.RevocationPath}' expired more than "
                    + $"{policy.OfflineGraceDays} days ago.");
                if (policy.Mode == ModuleTrustMode.Pinned || policy.RequireRevocation)
                    return Failure(errors, trustMode);
            }
        }

        if (revocationList is null && policy.RequireRevocation)
        {
            if (string.IsNullOrWhiteSpace(policy.RevocationPath))
                errors.Add(
                    "Module revocation is required but no verified revocation list is available.");
            return Failure(errors, trustMode);
        }

        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
            return Failure([.. errors, manifestError], trustMode);

        var assemblyPath = ResolveAssembly(directory, manifest.Assembly);
        if (assemblyPath is null)
        {
            errors.Add(
                $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its module directory.");
            return Failure(errors, trustMode, manifest);
        }

        if (!File.Exists(assemblyPath))
        {
            errors.Add($"Module '{manifest.Id}' assembly '{assemblyPath}' is missing.");
            return Failure(errors, trustMode, manifest);
        }

        var permissions = manifest.Permissions ?? [];
        var dependencies = manifest.Requirements()
            .Where(requirement => !requirement.Optional)
            .Select(requirement => requirement.Id)
            .ToArray();
        var trust = ModuleTrustVerifier.VerifyManifest(
            manifest.Id,
            manifest.Version,
            manifest.Assembly,
            manifest.Sha256,
            manifest.Signature,
            manifest.SignatureAlgorithm,
            manifest.MinHostApi,
            permissions,
            directory,
            policy,
            null,
            keyError,
            manifest.SignatureVersion,
            manifest.Files,
            revocationList,
            keys.Keys,
            manifest.SignatureDeclarations(),
            manifest.PackageFormat);
        if (trust.Error is not null)
            errors.Add(trust.Error);

        foreach (var dependency in dependencies)
        {
            if (availableModuleIds?.Contains(dependency) == true)
                continue;
            errors.Add(
                $"Module '{manifest.Id}' requires '{dependency}', which is not installed.");
        }

        string sha256;
        try
        {
            sha256 = ModuleTrustVerifier.ComputeSha256(assemblyPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add($"Module '{manifest.Id}' could not be read: {exception.Message}");
            sha256 = string.Empty;
        }

        return new ModulePackageVerification(
            errors.Count == 0,
            errors.Count == 0 ? null : string.Join(Environment.NewLine, errors),
            manifest.Id,
            manifest.Version,
            manifest.Entry,
            manifest.Assembly,
            directory,
            permissions,
            manifest.Capabilities?.ToArray() ?? [],
            dependencies,
            trust.Verification,
            sha256,
            trustMode)
        {
            SignerId = trust.SignerId,
            SignerSha256 = trust.SignerSha256,
        };

        static ModulePackageVerification Failure(
            IEnumerable<string> errors,
            string trustMode,
            ModuleManifest? manifest = null)
        {
            var messages = errors.ToArray();
            return new ModulePackageVerification(
                false,
                messages.Length == 0 ? null : string.Join(Environment.NewLine, messages),
                manifest?.Id ?? string.Empty,
                manifest?.Version ?? string.Empty,
                manifest?.Entry ?? string.Empty,
                manifest?.Assembly ?? string.Empty,
                manifest?.Directory ?? string.Empty,
                manifest?.Permissions?.ToArray() ?? [],
                manifest?.Capabilities?.ToArray() ?? [],
                manifest?.Requirements()
                    .Where(requirement => !requirement.Optional)
                    .Select(requirement => requirement.Id)
                    .ToArray() ?? [],
                ModuleVerification.Unsigned,
                string.Empty,
                trustMode);
        }
    }

    /// <summary>Ids of installed modules whose manifest lists <paramref name="moduleId"/> as a
    /// required dependency, read from every supplied root. Used to refuse removing a module that
    /// another installed module still declares as a prerequisite.</summary>
    public static IReadOnlyList<string> Dependents(
        string moduleId,
        IReadOnlyList<string> roots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(roots);

        var dependents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                if (string.Equals(
                        Path.GetFileName(directory),
                        ".staging",
                        StringComparison.Ordinal))
                {
                    continue;
                }

                if (!ModuleManifestReader.TryRead(directory, out var manifest, out _))
                    continue;

                if (string.Equals(manifest.Id, moduleId, StringComparison.Ordinal))
                    continue;

                if (manifest.Requirements().Any(requirement =>
                        !requirement.Optional
                        && string.Equals(requirement.Id, moduleId, StringComparison.Ordinal)))
                {
                    dependents.Add(manifest.Id);
                }
            }
        }

        return dependents.Order(StringComparer.Ordinal).ToArray();
    }

    private static string? ResolveAssembly(string directory, string assembly)
    {
        var fullDirectory = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(fullDirectory, assembly));
        var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal) ? path : null;
    }
}
