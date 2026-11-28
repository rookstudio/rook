using System.Security.Cryptography;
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

/// <summary>Reads installed manifests and verifies their declared digest/signature without loading
/// module assemblies. This is the safe audit path: the startup loader's own load must run before
/// the plugin host exists, while an audit runs after the host already owns the module services.</summary>
public static class ModuleTrustAudit
{
    /// <summary>Audits every manifest directly below <paramref name="root"/>.</summary>
    public static ModuleTrustAuditResult Inspect(
        string root,
        ModuleTrustPolicy? trustPolicy = null)
    {
        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        var errors = new List<string>();
        var entries = new List<ModuleTrustAuditEntry>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(policy.ConfigurationError))
            errors.Add(policy.ConfigurationError);

        ECDsa? key = null;
        string? keyError = null;
        if (!string.IsNullOrWhiteSpace(policy.PublicKeyPath))
        {
            if (!ModuleTrustVerifier.TryLoadPublicKey(policy.PublicKeyPath, out key, out keyError))
                errors.Add(keyError!);
        }
        else
        {
            keyError = "no module trust public key is configured (RL_MODULE_TRUST_KEY).";
            if (policy.Mode == ModuleTrustMode.Pinned)
                errors.Add("Module trust is pinned but RL_MODULE_TRUST_KEY is not set.");
        }

        using var keyLifetime = key;
        var trustMode = policy.Mode.ToString().ToLowerInvariant();
        if (policy.Mode == ModuleTrustMode.Pinned && key is null)
            return new ModuleTrustAuditResult(trustMode, entries, errors);

        ModuleRevocationList? revocations = null;
        var revocationState = "not-configured";
        if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            revocations = ModuleRevocationList.Load(
                policy.RevocationPath,
                key,
                keyError,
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
                revocationState = revocations!.Stale ? "stale" : "fresh";
                if (revocations.Stale)
                {
                    errors.Add(
                        $"Module revocation list '{policy.RevocationPath}' expired more than "
                        + $"{policy.OfflineGraceDays} days ago.");
                }
            }
        }

        if (!Directory.Exists(root))
            return new ModuleTrustAuditResult(trustMode, entries, errors);

        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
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
            var trust = ModuleTrustVerifier.VerifyManifest(
                manifest.Id,
                manifest.Version,
                manifest.Sha256,
                manifest.Signature,
                manifest.SignatureAlgorithm,
                manifest.MinHostApi,
                permissions,
                assemblyPath,
                policy,
                key,
                keyError,
                revocations);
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
            });
            if (trust.Error is not null)
                errors.Add(trust.Error);
        }

        var signer = ModuleTrustStore.ComputeSigner(policy);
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
