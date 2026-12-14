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

/// <summary>The on-disk signed revocation list. The signature covers the canonical text of the
/// schema, timestamps and every entry; the JSON framing is not trusted.</summary>
public sealed record ModuleRevocationDocument(
    int SchemaVersion = 1,
    string Kind = ModuleRevocationList.Kind,
    DateTimeOffset IssuedAt = default,
    DateTimeOffset ExpiresAt = default,
    IReadOnlyList<ModuleRevocationEntry>? Revoked = null,
    string SignatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
    string? Signature = null)
{
    /// <summary>The exact text a revocation signature covers.</summary>
    public string Canonical()
    {
        var builder = new StringBuilder();
        builder.Append(Kind).Append('\n')
            .Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append(IssuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n')
            .Append(ExpiresAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture))
            .Append('\n');
        foreach (var entry in (Revoked ?? [])
                     .OrderBy(entry => entry.Id, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Version ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Sha256 ?? string.Empty, StringComparer.Ordinal)
                     .ThenBy(entry => entry.Reason ?? string.Empty, StringComparer.Ordinal))
        {
            builder.Append(entry.Id).Append('\t')
                .Append(entry.Version ?? string.Empty).Append('\t')
                .Append(entry.Sha256 ?? string.Empty).Append('\t')
                .Append(entry.Reason ?? string.Empty).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>The canonical UTF-8 bytes.</summary>
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());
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

    /// <summary>The newest schema this host understands.</summary>
    public const int CurrentSchemaVersion = 1;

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
        ModuleRevocationDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ModuleRevocationDocument>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
                });
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            error = $"Module revocation list '{source}' could not be read: {exception.Message}";
            return null;
        }

        if (document is null)
        {
            error = $"Module revocation list '{source}' is empty.";
            return null;
        }

        if (!string.Equals(document.Kind, Kind, StringComparison.Ordinal)
            || document.SchemaVersion != CurrentSchemaVersion)
        {
            error = $"Module revocation list '{source}' declares kind '{document.Kind}' schema "
                + $"{document.SchemaVersion}; this host speaks '{Kind}' schema "
                + $"{CurrentSchemaVersion}.";
            return null;
        }

        if (document.IssuedAt == default || document.ExpiresAt == default)
        {
            error = $"Module revocation list '{source}' must carry issuedAt and expiresAt.";
            return null;
        }

        if (document.ExpiresAt <= document.IssuedAt)
        {
            error = $"Module revocation list '{source}' expires before it was issued.";
            return null;
        }

        if (!string.Equals(
                document.SignatureAlgorithm,
                ModuleTrustVerifier.SignatureAlgorithm,
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"Module revocation list '{source}' uses signature algorithm "
                + $"'{document.SignatureAlgorithm}'; this host speaks "
                + $"'{ModuleTrustVerifier.SignatureAlgorithm}'.";
            return null;
        }

        if (keys.Count == 0)
        {
            error = $"Module revocation list '{source}' cannot be verified: "
                + (keyError ?? "no module trust public key is configured.");
            return null;
        }

        var canonical = document.CanonicalBytes();
        string? signatureError = null;
        foreach (var (_, key) in keys)
        {
            signatureError = ModuleTrustVerifier.VerifySignature(
                key,
                canonical,
                document.Signature);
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

        var entries = document.Revoked ?? [];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                error = $"Module revocation list '{source}' entry {index} needs an id.";
                return null;
            }

            if (!string.IsNullOrWhiteSpace(entry.Sha256)
                && (entry.Sha256.Length != 64
                    || !entry.Sha256.All(char.IsAsciiHexDigit)))
            {
                error = $"Module revocation list '{source}' entry {index} has an invalid sha256.";
                return null;
            }
        }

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

        if (!string.IsNullOrWhiteSpace(policy.RevocationPath))
        {
            var local = LoadLocal(policy.RevocationPath, out var localError);
            return local is null
                ? new ModuleRevocationFeedResult(null, "unusable", false, null, localError)
                : Accept(local, fromCache: false, warning: null, policy.OfflineGraceDays);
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

        var cacheFile = Path.Combine(cacheRoot, CacheFileName);
        var watermarkFile = Path.Combine(cacheRoot, WatermarkFileName);
        var watermark = TryReadWatermark(watermarkFile);
        var cachedJson = TryReadCache(cacheFile);
        ModuleRevocationList? cachedVerified = null;
        string? cacheRejection = null;
        if (cachedJson is not null)
        {
            var loaded = LoadDocument(cachedJson, cacheFile, out _);
            if (loaded is not null && watermark is { } floor
                && loaded.Document.IssuedAt < floor)
            {
                cacheRejection =
                    $"Cached revocation list '{cacheFile}' predates the recorded revocation "
                    + $"watermark {floor.ToUniversalTime():O}; refusing the rolled-back cache.";
            }
            else if (loaded is not null)
            {
                cachedVerified = loaded;
            }
        }
        if (cachedVerified is not null && CacheIsFresh(cacheFile, now))
        {
            TryWriteWatermark(watermarkFile, cachedVerified.Document.IssuedAt);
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

            var acceptedFloor = watermark ?? cachedVerified?.Document.IssuedAt;
            if (acceptedFloor is { } high && verified.Document.IssuedAt < high)
            {
                if (cachedVerified is not null)
                {
                    TryWriteWatermark(watermarkFile, cachedVerified.Document.IssuedAt);
                    var staleWarning =
                        $"Module revocation feed '{url}' is older than the newest verified list "
                        + $"{high.ToUniversalTime():O}; keeping the cached list.";
                    return Accept(
                        cachedVerified,
                        fromCache: true,
                        warning: staleWarning,
                        policy.OfflineGraceDays);
                }

                var rollback =
                    $"Module revocation feed '{url}' was issued {verified.Document.IssuedAt:O}, "
                    + $"older than the recorded watermark {high.ToUniversalTime():O}; refusing "
                    + "the replayed list.";
                var permissive = policy.Mode == ModuleTrustMode.Permissive;
                return new ModuleRevocationFeedResult(
                    null,
                    "unusable",
                    false,
                    permissive ? rollback : null,
                    permissive ? null : rollback);
            }

            TryWriteCache(cacheFile, json);
            TryWriteWatermark(watermarkFile, verified.Document.IssuedAt);
            return Accept(verified, fromCache: false, warning: null, policy.OfflineGraceDays);
        }

        if (cachedVerified is not null)
        {
            var warning = string.Join(" ", failures)
                + " Using the cached revocation list.";
            TryWriteWatermark(watermarkFile, cachedVerified.Document.IssuedAt);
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

    private static void TryWriteCache(string path, string json)
    {
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            // A cache write must not turn a verified online list into a failure.
        }
    }

    private static DateTimeOffset? TryReadWatermark(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 1024)
                return null;
            var text = File.ReadAllText(path).Trim();
            return DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var value)
                ? value.ToUniversalTime()
                : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryWriteWatermark(string path, DateTimeOffset issuedAt)
    {
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            AtomicFile.Write(
                path,
                Encoding.UTF8.GetBytes(
                    issuedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or PathSafetyException)
        {
            // A watermark write failure is not allowed to discard a verified list; the authenticated
            // cache still carries the newest document it could persist.
        }
    }
}
