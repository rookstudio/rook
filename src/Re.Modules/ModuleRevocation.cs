using System.Globalization;
using Re.GameKit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Modules;

/// <summary>One revoked module identity. An entry may revoke every version of an id, one version,
/// one assembly digest, or an exact version-plus-digest pair. Reason is required so a refusal tells
/// the operator why the package was withdrawn.</summary>
public sealed record ModuleRevocationEntry(
    string Id,
    string? Version = null,
    string? Sha256 = null,
    string? Reason = null);

/// <summary>The on-disk signed per-domain revocation document. The canonical unsigned JSON body
/// matches <see cref="ModuleRevocationV2"/> and the ECDSA signature covers the
/// <c>rook.module.revocation.v2\n</c> domain prefix plus that body. Schema-1 line text is refused.</summary>
public sealed record ModuleRevocationDocument(
    int SchemaVersion = ModuleRevocationList.CurrentSchemaVersion,
    string Kind = ModuleRevocationList.Kind,
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleRevocationEntry>? Revoked = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null,
    string Domain = "rook",
    long Sequence = 1,
    string Signer = "")
{
    /// <summary>The exact unsigned canonical schema-2 JSON body the signature covers after the
    /// domain prefix.</summary>
    public string Canonical() =>
        Encoding.UTF8.GetString(ModuleRevocationV2.CanonicalUnsignedBytes(ToV2Document()));

    /// <summary>The canonical UTF-8 unsigned body bytes.</summary>
    public byte[] CanonicalBytes() => ModuleRevocationV2.CanonicalUnsignedBytes(ToV2Document());

    /// <summary>Returns a copy carrying this document's canonical signed bytes.</summary>
    public byte[] SignedBytes() => ModuleRevocationV2.CanonicalDocumentBytes(ToV2Document());

    /// <summary>The exact canonical signed JSON text on disk.</summary>
    public string ToSignedJson() => Encoding.UTF8.GetString(SignedBytes());

    /// <summary>Computes the signer fingerprint and signature over the canonical v6-style
    /// domain-separated revocation body. A schema-2 revocation document is always signed.</summary>
    public ModuleRevocationDocument Sign(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var signed = this with { Signer = ModuleTrustVerifier.ComputeSignerHash(key) };
        var document = signed.ToV2Document();
        var input = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(document));
        return signed with
        {
            Signature = Convert.ToBase64String(
                key.SignData(
                    input,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    internal ModuleRevocationV2Document ToV2Document() => new(
        ModuleRevocationV2.RevocationSchemaVersion,
        Kind,
        Domain,
        Sequence,
        IssuedAt,
        ExpiresAt,
        Signer,
        (Revoked ?? [])
            .Select(entry => new ModuleRevocationV2Entry(
                entry.Id,
                entry.Version,
                entry.Sha256,
                entry.Reason))
            .OrderBy(entry => entry.Id, StringComparer.Ordinal)
            .ThenBy(entry => entry.Version ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(entry => entry.Sha256 ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(entry => entry.Reason ?? string.Empty, StringComparer.Ordinal)
            .ToArray(),
        SignatureAlgorithm,
        Signature);
}

/// <summary>A loaded revocation list and the freshness evidence the audit and loader report.</summary>
public sealed record ModuleRevocationList(
    ModuleRevocationDocument Document,
    string Source,
    bool Stale)
{
    /// <summary>The on-disk kind marker, so a revocation file cannot be confused with another
    /// signed document.</summary>
    public const string Kind = "re.module-revocations";

    /// <summary>The newest schema this host understands. The Stage 3 cut accepts exact schema 2;
    /// schema-1 line-oriented lists are refused without a migration shim.</summary>
    public const int CurrentSchemaVersion = ModuleRevocationV2.RevocationSchemaVersion;

    /// <summary>Reads and verifies a revocation document from disk. A configured path is required
    /// to exist: a missing or unreadable revocation file is a configuration failure, not "nothing
    /// revoked". Returns null with a diagnostic on failure.</summary>
    public static ModuleRevocationList? Load(
        string path,
        ECDsa? key,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        if (!TryReadDocument(path, out var json, out error))
            return null;

        return LoadFromJson(json, path, key, keyError, offlineGrace, now, out error);
    }

    /// <summary>Reads and verifies a revocation document against an ordered key set, for example
    /// the current revocation anchor followed by the previous one kept for a rotation window. The
    /// first key whose signature matches accepts the list; a document signed by no configured key
    /// fails.</summary>
    public static ModuleRevocationList? LoadWithKeys(
        string path,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(keys);
        if (!TryReadDocument(path, out var json, out error))
            return null;

        return LoadFromJsonWithKeys(
            json,
            path,
            keys,
            keyError,
            offlineGrace,
            now,
            out error);
    }

    /// <summary>Reads a revocation document, or reports why it could not be read.</summary>
    private static bool TryReadDocument(string path, out string json, out string? error)
    {
        json = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No module revocation path is configured.";
            return false;
        }

        try
        {
            json = RegularFile.ReadAllText(path);
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"Module revocation list '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    /// <summary>Verifies a revocation document already read from a file, URL or cache. The source
    /// only labels diagnostics and does not affect verification.</summary>
    public static ModuleRevocationList? LoadFromJson(
        string json,
        string source,
        ECDsa? key,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error) =>
        LoadFromJsonCore(
            json,
            source,
            SingleKey(key),
            keyError,
            offlineGrace,
            now,
            out error);

    /// <summary>The one entry a single-key call verifies against.</summary>
    private static IReadOnlyList<(string? Id, ECDsa Key)> SingleKey(ECDsa? key)
    {
        if (key is null)
            return [];
        return [(null, key)];
    }

    /// <summary>Verifies a revocation document against an ordered key set. A signature from any
    /// configured key accepts the list; freshness and grace still apply unchanged.</summary>
    public static ModuleRevocationList? LoadFromJsonWithKeys(
        string json,
        string source,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(keys);
        IReadOnlyList<(string? Id, ECDsa Key)> resolved =
            [.. keys.Select(material => ((string?)material.Id, material.Key))];
        return LoadFromJsonCore(
            json,
            source,
            resolved,
            keyError,
            offlineGrace,
            now,
            out error);
    }

    private static ModuleRevocationList? LoadFromJsonCore(
        string json,
        string source,
        IReadOnlyList<(string? Id, ECDsa Key)> keys,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = $"Module revocation list '{source}' is empty.";
            return null;
        }

        int? schemaVersion = null;
        try
        {
            using var probe = JsonDocument.Parse(json);
            if (probe.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = $"Module revocation list '{source}' root must be a JSON object.";
                return null;
            }
            if (probe.RootElement.TryGetProperty("schemaVersion", out var schemaElement)
                && schemaElement.TryGetInt32(out var parsedSchema))
            {
                schemaVersion = parsedSchema;
            }
            if (probe.RootElement.TryGetProperty("SchemaVersion", out schemaElement)
                && schemaElement.TryGetInt32(out parsedSchema))
            {
                schemaVersion = parsedSchema;
            }
        }
        catch (JsonException exception)
        {
            error = $"Module revocation list '{source}' could not be read: {exception.Message}";
            return null;
        }

        if (schemaVersion != CurrentSchemaVersion)
        {
            error = $"Module revocation list '{source}' declares schema {schemaVersion?.ToString() ?? "missing"}; "
                + $"this host requires schema {CurrentSchemaVersion} exactly (legacy revocation lists are refused).";
            return null;
        }

        var v2 = ModuleRevocationV2.LoadDocument(json, out var parseError);
        if (v2 is null)
        {
            error = $"Module revocation list '{source}' is invalid: {parseError}";
            return null;
        }

        if (keys.Count == 0)
        {
            error = $"Module revocation list '{source}' cannot be verified: "
                + (keyError ?? "no module trust public key is configured.");
            return null;
        }

        var canonical = ModuleRevocationV2.CanonicalUnsignedBytes(v2);
        var signatureInput = ModuleRevocationV2.SignatureInputBytes(canonical);
        string? signatureError = null;
        foreach (var (_, key) in keys)
        {
            if (!string.Equals(
                    ModuleTrustVerifier.ComputeSignerHash(key),
                    v2.Signer,
                    StringComparison.Ordinal))
            {
                signatureError = $"signer '{v2.Signer}' does not match the configured public key";
                continue;
            }

            signatureError = ModuleTrustVerifier.VerifySignature(
                key,
                signatureInput,
                v2.Signature);
            if (signatureError is null)
                break;
        }

        if (signatureError is not null)
        {
            var detail = keys.Count == 1
                ? signatureError
                : $"does not match any of the {keys.Count} configured trust keys: {signatureError}";
            error = $"Module revocation list '{source}' signature is invalid: {detail}";
            return null;
        }

        var entries = v2.Revoked
            .Select(entry => new ModuleRevocationEntry(
                entry.Id,
                entry.Version,
                entry.Sha256,
                entry.Reason))
            .ToArray();
        var document = new ModuleRevocationDocument(
            SchemaVersion: CurrentSchemaVersion,
            Kind: v2.Kind,
            IssuedAt: v2.IssuedAt,
            ExpiresAt: v2.ExpiresAt,
            Revoked: entries,
            SignatureAlgorithm: v2.SignatureAlgorithm,
            Signature: v2.Signature,
            Domain: v2.Domain,
            Sequence: v2.Sequence,
            Signer: v2.Signer);

        if (offlineGrace < TimeSpan.Zero)
        {
            error = $"Module revocation list '{source}' has a negative offline grace period.";
            return null;
        }

        var stale = document.ExpiresAt + offlineGrace < now;
        return new ModuleRevocationList(document, source, stale);
    }

    /// <summary>Returns the matching revocation reason, or null when the module is not revoked. An
    /// id-only entry revokes every version; an optional version and digest narrow the selector. A
    /// digest selector is checked against both the manifest's declared digest and the actual entry
    /// assembly bytes.</summary>
    public string? Match(string id, string version, string? sha256)
    {
        foreach (var entry in Document.Revoked ?? [])
        {
            if (!string.Equals(entry.Id, id, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(entry.Version)
                && !string.Equals(entry.Version, version, StringComparison.Ordinal))
                continue;
            if (!string.IsNullOrWhiteSpace(entry.Sha256)
                && !string.Equals(
                    entry.Sha256,
                    sha256,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            var reason = string.IsNullOrWhiteSpace(entry.Reason)
                ? "the publisher withdrew this package"
                : entry.Reason.Trim();
            return $"is revoked by metadata issued "
                + $"{Document.IssuedAt.ToUniversalTime():yyyy-MM-dd}: {reason}";
        }

        return null;
    }
}

/// <summary>A revocation feed attempt: the verified list when one was available, the state a
/// surface reports, and the warning or refusal reason. <see cref="Error"/> is set for a document
/// whose signature failed, for a configured local list that cannot be read, and for an expired
/// list; a 404 or unreachable host is only a warning under permissive trust.</summary>
public sealed record ModuleRevocationFeedResult(
    ModuleRevocationList? List,
    string State,
    bool FromCache,
    string? Warning,
    string? Error);

/// <summary>Fetches the official signed revocation list through the same transport rules as the
/// module registry: https-only, bounded bytes, manual redirects with a scheme re-check, and cache
/// fallback while offline. The feed is never used during module load or startup; audit, verify and
/// registry install call it explicitly.</summary>
public static class ModuleRevocationFeed
{
    /// <summary>The official document on the registry branch.</summary>
    public const string DefaultUrl =
        "https://raw.githubusercontent.com/rookstudio/rook-registry/registry/revocations.json";

    /// <summary>The mirror tried when the raw host fails.</summary>
    public const string MirrorUrl =
        "https://cdn.jsdelivr.net/gh/rookstudio/rook-registry@registry/revocations.json";

    /// <summary>The environment variable that replaces the default URL.</summary>
    public const string UrlVariable = "RL_MODULE_REVOCATIONS_URL";

    /// <summary>The environment variable that supplies a local signed document and still wins.</summary>
    public const string PathVariable = "RL_MODULE_REVOCATIONS";

    /// <summary>The cache file name below the product cache root.</summary>
    public const string CacheFileName = "revocations.json";

    /// <summary>The highest issued-at timestamp this cache has accepted. Kept beside the cache so
    /// replacing or replaying an older signed list cannot silently roll revocation forward.</summary>
    internal const string WatermarkFileName = "revocations.watermark";

    /// <summary>How long a cached document is used without a network request.</summary>
    public static TimeSpan FreshCache => TimeSpan.FromMinutes(15);

    private const int MaximumBytes = 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(15);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    });

    /// <summary>Loads the feed selected by the policy: a local <c>RL_MODULE_REVOCATIONS</c> path
    /// wins, then <c>RL_MODULE_REVOCATIONS_URL</c>, then the official primary and mirror. The cache
    /// lives at <c>&lt;cacheRoot&gt;/revocations.json</c>.</summary>
    public static Task<ModuleRevocationFeedResult> LoadAsync(
        ModuleTrustPolicy policy,
        ECDsa? key,
        string? keyError,
        string cacheRoot,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        return LoadAsync(policy, key, keyError, cacheRoot, now, SharedHttp, ct);
    }

    /// <summary>Test seam: fetch through a caller-supplied client instead of the shared one.</summary>
    internal static Task<ModuleRevocationFeedResult> LoadAsync(
        ModuleTrustPolicy policy,
        ECDsa? key,
        string? keyError,
        string cacheRoot,
        DateTimeOffset now,
        HttpClient http,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        return LoadCoreAsync(policy, key, null, keyError, cacheRoot, now, http, ct);
    }

    /// <summary>Loads and verifies the feed against an ordered key set. A document signed by any
    /// configured key is accepted; the first matching key ends verification.</summary>
    public static Task<ModuleRevocationFeedResult> LoadWithKeysAsync(
        ModuleTrustPolicy policy,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? keyError,
        string cacheRoot,
        DateTimeOffset now,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        return LoadCoreAsync(policy, null, keys, keyError, cacheRoot, now, SharedHttp, ct);
    }

    /// <summary>Test seam for the multi-key path: fetch through a caller-supplied client.</summary>
    internal static Task<ModuleRevocationFeedResult> LoadWithKeysAsync(
        ModuleTrustPolicy policy,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? keyError,
        string cacheRoot,
        DateTimeOffset now,
        HttpClient http,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheRoot);
        return LoadCoreAsync(policy, null, keys, keyError, cacheRoot, now, http, ct);
    }

    private static async Task<ModuleRevocationFeedResult> LoadCoreAsync(
        ModuleTrustPolicy policy,
        ECDsa? key,
        IReadOnlyList<ModuleTrustKeyMaterial>? keys,
        string? keyError,
        string cacheRoot,
        DateTimeOffset now,
        HttpClient http,
        CancellationToken ct)
    {
        var grace = TimeSpan.FromDays(policy.OfflineGraceDays);
        var hasKeys = keys is { Count: > 0 };
        ModuleRevocationList? LoadLocal(string path, out string? loadError) =>
            hasKeys
                ? ModuleRevocationList.LoadWithKeys(
                    path,
                    keys!,
                    keyError,
                    grace,
                    now,
                    out loadError)
                : ModuleRevocationList.Load(
                    path,
                    key,
                    keyError,
                    grace,
                    now,
                    out loadError);
        ModuleRevocationList? LoadDocument(string json, string source, out string? loadError) =>
            hasKeys
                ? ModuleRevocationList.LoadFromJsonWithKeys(
                    json,
                    source,
                    keys!,
                    keyError,
                    grace,
                    now,
                    out loadError)
                : ModuleRevocationList.LoadFromJson(
                    json,
                    source,
                    key,
                    keyError,
                    grace,
                    now,
                    out loadError);

        var cacheFile = Path.Combine(cacheRoot, CacheFileName);
        var watermarkFile = Path.Combine(cacheRoot, WatermarkFileName);
        if (!ModuleRevocationWatermark.TryRead(watermarkFile, out var watermark, out var watermarkError))
        {
            return new ModuleRevocationFeedResult(
                null,
                "unusable",
                false,
                watermarkError,
                watermarkError);
        }

        if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            var local = LoadLocal(policy.RevocationPath, out var localError);
            if (local is null)
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    localError,
                    localError);
            }
            var localWatermark = ModuleRevocationWatermark.FromDocument(local.Document);
            if (!ModuleRevocationWatermark.TryAdvance(
                    localWatermark,
                    watermark,
                    out _,
                    out var localOrderError))
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    localOrderError,
                    localOrderError);
            }
            if (!ModuleRevocationWatermark.Matches(watermark, localWatermark)
                && !ModuleRevocationWatermark.TryWrite(
                    watermarkFile,
                    localWatermark,
                    out var localWatermarkError))
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    localWatermarkError,
                    localWatermarkError);
            }
            return Accept(local, fromCache: false, warning: null, policy.OfflineGraceDays);
        }

        var explicitUrl = policy.RevocationsUrl?.Trim();
        // RequireRevocation is a composition-level promise that a verified revocation list exists.
        // It must not depend on the trust mode or on an explicit feed URL: once a cache has existed,
        // an offline install otherwise proceeds without revocation evidence and the next startup
        // refuses every module instead of the one that should have been refused.
        var required = policy.RequireRevocation
            || (policy.Mode == ModuleTrustMode.Pinned
                && !string.IsNullOrWhiteSpace(explicitUrl));
        var hasSeparateRevocationAnchor = policy.HasSeparateRevocationAnchor;
        var moduleAnchorIsFile =
            !string.IsNullOrWhiteSpace(policy.PublicKeyPath)
            && string.IsNullOrWhiteSpace(policy.PublicKeyPem);
        if (string.IsNullOrWhiteSpace(explicitUrl)
            && !hasSeparateRevocationAnchor
            && moduleAnchorIsFile)
        {
            // Without a revocation-specific anchor, verification falls back to the module keys.
            // A deployment that replaced the module anchor with a file must opt in with an
            // explicit RL_MODULE_REVOCATIONS_URL; the official feed is signed by another key.
            // An embedded official revocation anchor is independent and may still be used.
            var message =
                "The official revocation feed is skipped because the module anchor is a file; "
                + "set RL_MODULE_REVOCATIONS_URL for a deployment feed.";
            return new ModuleRevocationFeedResult(
                null,
                "not-configured",
                false,
                required ? null : message,
                required ? message : null);
        }

        if (!hasKeys && key is null)
        {
            var message = "The module revocation feed cannot be verified: "
                + (keyError ?? "no module trust public key is configured.");
            return required
                ? new ModuleRevocationFeedResult(null, "unusable", false, message, message)
                : new ModuleRevocationFeedResult(null, "not-configured", false, message, null);
        }

        var cachedJson = TryReadCache(cacheFile);
        ModuleRevocationList? cachedVerified = null;
        string? cacheRejection = null;
        if (cachedJson is not null)
        {
            var loaded = LoadDocument(cachedJson, cacheFile, out _);
            if (loaded is not null)
            {
                var candidate = ModuleRevocationWatermark.FromDocument(loaded.Document);
                if (!ModuleRevocationWatermark.TryAdvance(
                        candidate,
                        watermark,
                        out _,
                        out var cacheOrderError))
                {
                    cacheRejection =
                        $"Cached revocation list '{cacheFile}' is refused by the recorded revocation "
                        + $"watermark: {cacheOrderError}";
                }
                else
                {
                    cachedVerified = loaded;
                }
            }
        }
        if (cachedVerified is not null && CacheIsFresh(cacheFile, now))
        {
            var cachedWatermark = ModuleRevocationWatermark.FromDocument(cachedVerified.Document);
            if (!ModuleRevocationWatermark.Matches(watermark, cachedWatermark)
                && !ModuleRevocationWatermark.TryWrite(
                    watermarkFile,
                    cachedWatermark,
                    out var cachedWatermarkError))
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    cachedWatermarkError,
                    cachedWatermarkError);
            }
            return Accept(cachedVerified, fromCache: true, warning: null, policy.OfflineGraceDays);
        }

        var urls = string.IsNullOrWhiteSpace(explicitUrl)
            ? new[] { DefaultUrl, MirrorUrl }
            : [explicitUrl];
        var failures = new List<string>();
        foreach (var url in urls)
        {
            var (json, fetchError) = await FetchAsync(http, url, ct).ConfigureAwait(false);
            if (json is null)
            {
                failures.Add(fetchError ?? $"Module revocation feed '{url}' could not be fetched.");
                continue;
            }

            var verified = LoadDocument(json, url, out var verificationError);
            if (verified is null)
            {
                // A signed document that fails verification is not a transient outage: never fall
                // back to an older cache for it. Permissive trust already admits unsigned local
                // modules, so an unusable optional feed is a warning there rather than a hard
                // block; pinned trust still refuses.
                var permissive = policy.Mode == ModuleTrustMode.Permissive;
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    permissive ? verificationError : null,
                    permissive ? null : verificationError);
            }

            var acceptedFloor = watermark
                ?? (cachedVerified is null
                    ? null
                    : ModuleRevocationWatermark.FromDocument(cachedVerified.Document));
            var fetchedWatermark = ModuleRevocationWatermark.FromDocument(verified.Document);
            if (!ModuleRevocationWatermark.TryAdvance(
                    fetchedWatermark,
                    acceptedFloor,
                    out var conflict,
                    out var orderError))
            {
                if (!conflict && cachedVerified is not null)
                {
                    var cachedWatermark = ModuleRevocationWatermark.FromDocument(cachedVerified.Document);
                    if (!ModuleRevocationWatermark.Matches(watermark, cachedWatermark)
                        && !ModuleRevocationWatermark.TryWrite(
                            watermarkFile,
                            cachedWatermark,
                            out var cachedWatermarkError))
                    {
                        return new ModuleRevocationFeedResult(
                            null,
                            "unusable",
                            false,
                            cachedWatermarkError,
                            cachedWatermarkError);
                    }
                    var staleWarning =
                        $"Module revocation feed '{url}' is older than the newest verified list "
                        + $"({orderError}); keeping the cached list.";
                    return Accept(
                        cachedVerified,
                        fromCache: true,
                        warning: staleWarning,
                        policy.OfflineGraceDays);
                }

                var rollback =
                    $"Module revocation feed '{url}' was refused by the recorded revocation "
                    + $"watermark: {orderError}";
                var permissive = policy.Mode == ModuleTrustMode.Permissive && !conflict;
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    permissive ? rollback : null,
                    permissive ? null : rollback);
            }

            if (!TryWriteCache(cacheFile, json, out var cacheWriteError))
            {
                // Persist the cache before advancing the watermark. A failed cache write leaves
                // the existing cache/watermark pair consistent; the verified list is still usable
                // for this call but no durable replay floor moves ahead of the cache.
                return Accept(
                    verified,
                    fromCache: false,
                    warning: $"Revocation cache could not be persisted: {cacheWriteError}",
                    policy.OfflineGraceDays);
            }
            if (!ModuleRevocationWatermark.Matches(watermark, fetchedWatermark)
                && !ModuleRevocationWatermark.TryWrite(
                    watermarkFile,
                    fetchedWatermark,
                    out var watermarkWriteError))
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    watermarkWriteError,
                    watermarkWriteError);
            }
            return Accept(verified, fromCache: false, warning: null, policy.OfflineGraceDays);
        }

        if (cachedVerified is not null)
        {
            var warning = string.Join(" ", failures)
                + " Using the cached revocation list.";
            var offlineWatermark = ModuleRevocationWatermark.FromDocument(cachedVerified.Document);
            if (!ModuleRevocationWatermark.Matches(watermark, offlineWatermark)
                && !ModuleRevocationWatermark.TryWrite(
                    watermarkFile,
                    offlineWatermark,
                    out var cachedWatermarkError))
            {
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    cachedWatermarkError,
                    cachedWatermarkError);
            }
            return Accept(cachedVerified, fromCache: true, warning, policy.OfflineGraceDays);
        }
        if (cacheRejection is not null)
            failures.Add(cacheRejection);

        var failure = string.Join(" ", failures);
        return required
            ? new ModuleRevocationFeedResult(null, "unavailable", false, failure, failure)
            : new ModuleRevocationFeedResult(null, "unavailable", false, failure, null);
    }

    private static ModuleRevocationFeedResult Accept(
        ModuleRevocationList list,
        bool fromCache,
        string? warning,
        int graceDays)
    {
        if (!list.Stale)
            return new ModuleRevocationFeedResult(list, "fresh", fromCache, warning, null);

        return new ModuleRevocationFeedResult(
            list,
            "stale",
            fromCache,
            warning,
            $"Module revocation list '{list.Source}' expired more than {graceDays} days ago; "
            + "refresh it before trusting revocation.");
    }

    private static async Task<(string? Json, string? Error)> FetchAsync(
        HttpClient http,
        string source,
        CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(FetchTimeout);
            var (response, redirectError) = await SendWithRedirectsAsync(
                http,
                source,
                timeout.Token).ConfigureAwait(false);
            if (response is null)
                return (null, redirectError);

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    return (null,
                        $"Module revocation feed '{source}' returned HTTP "
                        + $"{(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength is > MaximumBytes)
                {
                    return (null,
                        $"Module revocation feed '{source}' is larger than {MaximumBytes} bytes.");
                }

                await using var stream = await response.Content
                    .ReadAsStreamAsync(timeout.Token)
                    .ConfigureAwait(false);
                return (await ReadLimitedAsync(stream, timeout.Token).ConfigureAwait(false), null);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or IOException
            or InvalidOperationException)
        {
            return (null, $"Module revocation feed '{source}' could not be fetched: {exception.Message}");
        }
    }

    private static async Task<(HttpResponseMessage? Response, string? Error)> SendWithRedirectsAsync(
        HttpClient http,
        string source,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var current)
            || current.Scheme != Uri.UriSchemeHttps)
        {
            return (null, $"Module revocation feed '{source}' must use https.");
        }

        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);

            if (!IsRedirect(response.StatusCode))
                return (response, null);

            var location = response.Headers.Location;
            var status = (int)response.StatusCode;
            response.Dispose();
            if (location is null)
            {
                return (null,
                    $"Redirect from '{current}' returned HTTP {status} without a Location.");
            }

            if (redirects >= MaximumRedirects)
            {
                return (null,
                    $"Module revocation feed '{source}' exceeded {MaximumRedirects} redirects.");
            }

            current = new Uri(current, location);
            if (current.Scheme != Uri.UriSchemeHttps)
            {
                return (null,
                    $"Redirect from a revocation feed points to insecure '{current}'; "
                    + "revocation transport requires https.");
            }
        }
    }

    private static bool IsRedirect(System.Net.HttpStatusCode status) =>
        status is System.Net.HttpStatusCode.MovedPermanently
            or System.Net.HttpStatusCode.Redirect
            or System.Net.HttpStatusCode.RedirectMethod
            or System.Net.HttpStatusCode.TemporaryRedirect
            or System.Net.HttpStatusCode.PermanentRedirect;

    private static async Task<string> ReadLimitedAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumBytes)
            {
                throw new InvalidOperationException(
                    $"revocation document is larger than {MaximumBytes} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string? TryReadCache(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > MaximumBytes)
                return null;
            return RegularFile.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool CacheIsFresh(string path, DateTimeOffset now)
    {
        try
        {
            var age = now.UtcDateTime - File.GetLastWriteTimeUtc(path);
            return age < FreshCache;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool TryWriteCache(string path, string json, out string? error)
    {
        error = null;
        string? temporary = null;
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            error = $"{path}: {exception.Message}";
            try
            {
                if (temporary is not null && File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
            return false;
        }
    }}
