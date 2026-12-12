using System.Text.Json;
using Re.GameKit;
using System.Text.Json.Serialization;

namespace Re.Modules;

/// <summary>One accepted package in the local trust history. The record is evidence, not an
/// authorization gate: the pinned key and manifest signature still decide what the loader executes.
/// Storing the digest and signer lets `module audit` notice a hand-copied or key-changed install.</summary>
public sealed record ModuleTrustRecord(
    string Id,
    string Version,
    string Sha256,
    string Verification,
    string Signer,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    string Source);

/// <summary>The JSON shape under <c>&lt;module-root&gt;/.trust/modules.json</c>.</summary>
public sealed record ModuleTrustStoreDocument(
    int SchemaVersion = 1,
    string Kind = ModuleTrustStore.Kind,
    IReadOnlyList<ModuleTrustRecord>? Records = null);

/// <summary>The local trust history and its audit findings.</summary>
public sealed record ModuleTrustStoreAudit(
    string Path,
    string State,
    int Records,
    IReadOnlyList<string> Findings);

/// <summary>Reads and appends the local trust history. The loader never consults this file: it is
/// deliberately audit evidence so a corrupt history cannot prevent an otherwise valid module from
/// starting, and editing it cannot grant execution.</summary>
public static class ModuleTrustStore
{
    /// <summary>The document kind marker.</summary>
    public const string Kind = "re.module-trust-store";

    /// <summary>The newest schema this host writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The hidden directory name; it contains no module manifest and is skipped by scans.</summary>
    public const string DirectoryName = ".trust";

    /// <summary>The store path below a module root.</summary>
    public static string PathFor(string root) =>
        Path.Combine(root, DirectoryName, "modules.json");

    /// <summary>Records one successfully installed package. Best-effort: an unwritable history must
    /// not turn a completed install into a failed one. Returns a warning or null.</summary>
    public static string? Record(
        string root,
        string id,
        string version,
        string sha256,
        ModuleVerification verification,
        string? signer,
        string source,
        DateTimeOffset? now = null)
    {
        var path = PathFor(root);
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            using var gate = new FileStream(
                path + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            var document = Load(path, out var loadError);
            if (document is null && loadError is not null)
                return loadError;
            document ??= new ModuleTrustStoreDocument();

            var records = (document.Records ?? []).ToList();
            var timestamp = now ?? DateTimeOffset.UtcNow;
            var existing = records.FindIndex(record =>
                string.Equals(record.Id, id, StringComparison.Ordinal)
                && string.Equals(record.Sha256, sha256, StringComparison.OrdinalIgnoreCase));
            var record = new ModuleTrustRecord(
                id,
                version,
                sha256,
                VerificationText(verification),
                signer ?? string.Empty,
                existing >= 0 ? records[existing].FirstSeen : timestamp,
                timestamp,
                source);
            if (existing >= 0)
                records[existing] = record;
            else
                records.Add(record);

            var updated = document with { Records = records };
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(
                temporary,
                JsonSerializer.Serialize(updated, new JsonSerializerOptions
                {
                    WriteIndented = true,
                }));
            File.Move(temporary, path, overwrite: true);
            return null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return $"trust store '{path}' could not be written: {exception.Message}";
        }
    }

    /// <summary>Audits installed modules against the history. A matching digest under the same id
    /// is accepted; an unrecorded or signer-changed digest is a finding, never a load refusal.</summary>
    public static ModuleTrustStoreAudit Inspect(
        string root,
        IReadOnlyList<ModuleTrustAuditEntry> modules,
        string? currentSigner)
    {
        var path = PathFor(root);
        var document = Load(path, out var error);
        if (document is null)
        {
            return new ModuleTrustStoreAudit(
                path,
                error is null ? "absent" : "unreadable",
                0,
                error is null ? [] : [error]);
        }

        var records = document.Records ?? [];
        var findings = new List<string>();
        foreach (var module in modules)
        {
            if (string.IsNullOrWhiteSpace(module.Sha256))
                continue;

            var matches = records.Where(record =>
                    string.Equals(record.Id, module.Id, StringComparison.Ordinal)
                    && string.Equals(record.Sha256, module.Sha256, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length == 0)
            {
                findings.Add(
                    $"Module '{module.Id}' digest is not in the local trust history; it was copied "
                    + "outside `module install` or the history was changed.");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(currentSigner)
                && matches.Any(match => !string.IsNullOrWhiteSpace(match.Signer)
                    && !string.Equals(
                        match.Signer,
                        currentSigner,
                        StringComparison.OrdinalIgnoreCase)))
            {
                findings.Add(
                    $"Module '{module.Id}' was previous accepted under a different signer; "
                    + "verify the key rotation before trusting this update.");
            }
        }

        return new ModuleTrustStoreAudit(path, "present", records.Count, findings);
    }

    private static ModuleTrustStoreDocument? Load(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path))
            return null;

        try
        {
            var document = JsonSerializer.Deserialize<ModuleTrustStoreDocument>(
                RegularFile.ReadAllText(path),
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
            if (document is null)
            {
                error = $"Trust store '{path}' is empty.";
                return null;
            }

            if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
                || document.SchemaVersion != CurrentSchemaVersion)
            {
                error = $"Trust store '{path}' declares kind '{document.Kind}' schema "
                    + $"{document.SchemaVersion}; this host speaks '{Kind}' schema "
                    + $"{CurrentSchemaVersion}.";
                return null;
            }

            if ((document.Records ?? []).Any(record =>
                    string.IsNullOrWhiteSpace(record.Id)
                    || string.IsNullOrWhiteSpace(record.Sha256)))
            {
                error = $"Trust store '{path}' contains a record without id or sha256.";
                return null;
            }

            return document;
        }
        catch (Exception exception) when (exception is IOException
            or JsonException
            or UnauthorizedAccessException)
        {
            error = $"Trust store '{path}' could not be read: {exception.Message}";
            return null;
        }
    }

    private static string VerificationText(ModuleVerification verification) => verification switch
    {
        ModuleVerification.Signed => "signed",
        ModuleVerification.SignedEntryOnly => "signed-entry-only",
        ModuleVerification.DigestOnly => "digest-only",
        ModuleVerification.Revoked => "revoked",
        _ => "unsigned",
    };

    /// <summary>The lowercase SHA-256 of a public key's SubjectPublicKeyInfo, suitable for a trust
    /// history. Null when no key is configured. With an ordered key set the value is every signer
    /// fingerprint, deduplicated and sorted ordinally, joined by commas; a single key is unchanged.</summary>
    public static string? ComputeSigner(ModuleTrustPolicy policy)
    {
        var signers = ComputeSigners(policy);
        return signers.Count == 0 ? null : string.Join(",", signers);
    }

    /// <summary>Every configured signer fingerprint, deduplicated and sorted ordinally. The stable
    /// order makes a multi-key policy produce the same identity across key-set reordering.</summary>
    public static IReadOnlyList<string> ComputeSigners(ModuleTrustPolicy policy)
    {
        using var keys = ModuleTrustVerifier.LoadPolicyKeys(policy, out _);
        return keys.Keys
            .Select(key => key.Sha256)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
