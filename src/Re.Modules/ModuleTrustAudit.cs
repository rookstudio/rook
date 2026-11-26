using System.Security.Cryptography;
using System.Text.Json;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>One installed manifest after a trust-only audit. The audit never loads the assembly or
/// calls <c>Register</c>, so it is safe to run inside the already-composed host.</summary>
public sealed record ModuleTrustAuditEntry(
    string Id,
    string Version,
    string Assembly,
    IReadOnlyList<string> Permissions,
    ModuleVerification Verification);

/// <summary>The result of auditing installed manifests without executing module code.</summary>
public sealed record ModuleTrustAuditResult(
    string TrustMode,
    IReadOnlyList<ModuleTrustAuditEntry> Modules,
    IReadOnlyList<string> Errors)
{
    /// <summary>True when every installed manifest passed the configured policy.</summary>
    public bool Healthy => Errors.Count == 0;
}

/// <summary>Reads installed manifests and verifies their declared digest/signature without loading
/// module assemblies. This is the safe audit path: the startup loader's own load must run before
/// the plugin host exists, while an audit runs after the host already owns the module services.</summary>
public static class ModuleTrustAudit
{
    private const string ManifestName = "module.json";
    private const int ManifestSchemaVersion = 1;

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

            var manifestPath = Path.Combine(directory, ManifestName);
            if (!File.Exists(manifestPath))
                continue;

            ModuleAuditManifest? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<ModuleAuditManifest>(
                    File.ReadAllText(manifestPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                errors.Add($"Module manifest '{manifestPath}' could not be read: {exception.Message}");
                continue;
            }

            if (manifest is null
                || string.IsNullOrWhiteSpace(manifest.Id)
                || string.IsNullOrWhiteSpace(manifest.Assembly)
                || string.IsNullOrWhiteSpace(manifest.Entry))
            {
                errors.Add($"Module manifest '{manifestPath}' is incomplete.");
                continue;
            }

            if (manifest.SchemaVersion != ManifestSchemaVersion)
            {
                errors.Add(
                    $"Module '{manifest.Id}' declares manifest schema {manifest.SchemaVersion}; "
                    + $"this host understands schema {ManifestSchemaVersion}.");
                continue;
            }

            if (manifest.MinHostApi > ModuleContract.Version)
            {
                errors.Add(
                    $"Module '{manifest.Id}' requires host API {manifest.MinHostApi}; "
                    + $"this host provides API {ModuleContract.Version}.");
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
                keyError);
            entries.Add(new ModuleTrustAuditEntry(
                manifest.Id,
                manifest.Version,
                manifest.Assembly,
                permissions,
                trust.Verification));
            if (trust.Error is not null)
                errors.Add(trust.Error);
        }

        return new ModuleTrustAuditResult(trustMode, entries, errors);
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

    private sealed class ModuleAuditManifest
    {
        public string Id { get; init; } = string.Empty;

        public string Assembly { get; init; } = string.Empty;

        public string Entry { get; init; } = string.Empty;

        public int SchemaVersion { get; init; } = 1;

        public string Version { get; init; } = "0.0.0";

        public int MinHostApi { get; init; } = 1;

        public IReadOnlyList<string>? Permissions { get; init; }

        public string? Sha256 { get; init; }

        public string? Signature { get; init; }

        public string? SignatureAlgorithm { get; init; }
    }
}
