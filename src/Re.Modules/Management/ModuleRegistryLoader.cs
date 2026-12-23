using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Modules.Management;

/// <summary>The loaded registry, the source it came from, and any offline/unsigned warning that a
/// surface should show before the user trusts the list.</summary>
internal sealed record ModuleRegistryLoad(
    ModuleRegistry? Registry,
    string Source,
    string? Warning,
    string? Error,
    bool Signed = false);

/// <summary>A verified package archive on disk, or the reason it could not be obtained.</summary>
internal sealed record ModulePackageDownload(string? Path, string? Error);

/// <summary>One registry/index document read from a file or HTTP cache. <see cref="Commit"/>
/// persists a freshly fetched document; the caller invokes it only after the document has passed
/// the same signature/parse verification it applies to a loaded registry, so an invalid fetch can
/// never displace the last known-good cache.</summary>
internal sealed record DocumentRead(
    string? Json,
    string? Error,
    bool FromCache,
    Action? Commit = null);

/// <summary>Fetches a signed registry from a file or HTTP(S), caches the last successful document,
/// and falls back to that cache when the network is unavailable. Verification uses the deployment
/// trust key; an unsigned registry is accepted only when trust is permissive.</summary>
internal sealed class ModuleRegistryLoader
{
    private readonly ModuleDeployment deployment;
    private readonly ModuleServices services;
    private readonly HttpClient http;

    public ModuleRegistryLoader(ModuleDeployment deployment, ModuleServices services)
        : this(deployment, services, RegistryHttp)
    {
    }

    /// <summary>Test seam: substitutes the registry transport so a suite can exercise the real
    /// fetch, parse, signature and cache pipeline over scripted responses without a network.</summary>
    internal ModuleRegistryLoader(
        ModuleDeployment deployment,
        ModuleServices services,
        HttpClient http)
    {
        this.deployment = deployment;
        this.services = services;
        this.http = http;
    }

    /// <summary>The canonical official registry location. Both hosts serve static files without
    /// the GitHub REST API, so a fresh installation never spends an API request or hits an API
    /// rate limit. A deployment overrides the list with RL_REGISTRY or --registry.</summary>
    internal const string DefaultSource =
        "https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json";

    /// <summary>Ordered fallbacks for the official registry. The second host is a CDN mirror of
    /// the same release branch, used only when the canonical raw host fails.</summary>
    internal static readonly IReadOnlyList<string> DefaultSources =
    [
        DefaultSource,
        "https://cdn.jsdelivr.net/gh/rookstudio/rook-registry@registry/index.json",
    ];

    private const int MaximumRegistryBytes = 4 * 1024 * 1024;
    private const long MaximumPackageBytes = 256L * 1024 * 1024;
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan FreshCache = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CacheMaintenanceInterval = TimeSpan.FromHours(1);

    private DateTime _lastCacheMaintenanceUtc;
    private bool _cacheMaintenanceAttempted;

    // Module services expose one HttpClient that trusted modules may configure during
    // registration. Registry transport must not borrow it: a module may add default headers, and
    // HttpClient forbids that after its first request, which would break an install that already
    // fetched the index. Redirects are followed manually so every hop can be re-checked for https.
    private static readonly HttpClient RegistryHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    });

    public async Task<ModuleRegistryLoad> LoadAsync(
        string? explicitSource,
        bool refresh,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var configured = FirstNonEmpty(
            explicitSource,
            deployment.RegistrySource,
            Environment.GetEnvironmentVariable("RL_REGISTRY"));
        if (configured is not null)
            return await LoadSourceAsync(configured, refresh, ct).ConfigureAwait(false);

        var failures = new List<string>();
        foreach (var source in DefaultSources)
        {
            var load = await LoadSourceAsync(source, refresh, ct).ConfigureAwait(false);
            if (load.Registry is not null)
                return load;
            failures.Add(load.Error ?? $"Module registry '{source}' could not be loaded.");
        }

        return new ModuleRegistryLoad(null, DefaultSource, null, string.Join(" ", failures));
    }

    private async Task<ModuleRegistryLoad> LoadSourceAsync(
        string source,
        bool refresh,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var read = await ReadDocumentAsync(source, refresh, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (read.Json is null)
            return new ModuleRegistryLoad(null, source, null, read.Error);

        var kind = PeekKind(read.Json);
        if (string.Equals(kind, ModuleRegistryIndex.Kind, StringComparison.Ordinal))
        {
            var indexLoad = await LoadIndexAsync(source, read, refresh, ct).ConfigureAwait(false);
            if (indexLoad.Registry is not null)
                MaintainCache();
            return indexLoad;
        }

        var registry = LoadRegistryJson(read.Json, source, out var registryError);
        if (registry is null)
            return new ModuleRegistryLoad(null, source, null, registryError);

        // Only a document that passed the caller's signature/parse verification may replace the
        // last known-good cache; a rejected fetch leaves the offline fallback intact.
        read.Commit?.Invoke();
        MaintainCache();
        var warning = read.FromCache && read.Error is not null
            ? $"{read.Error} Using the cached registry."
            : UnsignedWarning(registry);
        return new ModuleRegistryLoad(registry, source, warning, null, registry.Signed);
    }

    private async Task<ModuleRegistryLoad> LoadIndexAsync(
        string source,
        DocumentRead read,
        bool refresh,
        CancellationToken ct)
    {
        using var keys = TrustKeys();
        var index = ModuleRegistryIndex.Load(
            read.Json!,
            source,
            keys.Keys,
            AllowUnsigned(),
            deployment.TrustPolicy.OfflineGraceDays,
            DateTimeOffset.UtcNow,
            out var indexError);
        if (index is null)
            return new ModuleRegistryLoad(null, source, null, indexError);
        read.Commit?.Invoke();

        var registries = new List<ModuleRegistry>();
        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in index.Document.Registries ?? [])
        {
            var registryUrl = index.ResolveRegistryUrl(entry);
            if (!seen.Add(registryUrl))
                continue;

            if (IsRemoteLocation(source) && IsLocalLocation(registryUrl))
            {
                warnings.Add(
                    $"Registry '{entry.DisplayName}' was skipped: a remote index cannot "
                    + "reference a local file or path.");
                continue;
            }

            var registryRead = await ReadDocumentAsync(registryUrl, refresh, ct).ConfigureAwait(false);
            if (registryRead.Json is null)
            {
                warnings.Add($"Registry '{entry.DisplayName}' was skipped: {registryRead.Error}");
                continue;
            }

            if (entry.Sha256 is { Length: 64 }
                && !MatchesIndexDigest(registryRead.Json, entry.Sha256))
            {
                // A cache written before the index was updated can be fresh but stale. Refetch the
                // child once so a valid index update does not turn into an install failure; the
                // refetched document is still checked against the signed digest before use.
                var refetched = await ReadDocumentAsync(registryUrl, refresh: true, ct)
                    .ConfigureAwait(false);
                if (refetched.Json is { } refetchedJson
                    && MatchesIndexDigest(refetchedJson, entry.Sha256))
                {
                    registryRead = refetched;
                }
                else
                {
                    warnings.Add(
                        $"Registry '{entry.DisplayName}' was skipped: its document sha256 does "
                        + "not match the signed index.");
                    continue;
                }
            }

            var registry = LoadRegistryJson(
                registryRead.Json,
                registryUrl,
                keys.Keys,
                out var registryError);
            if (registry is null)
            {
                warnings.Add(
                    $"Registry '{entry.DisplayName}' was skipped: {registryError}");
                continue;
            }

            // The child document is only cached after both the signed digest and its own
            // signature/parse verification have accepted it.
            registryRead.Commit?.Invoke();

            registries.Add(registry);
            if (string.IsNullOrWhiteSpace(registry.Document.Signature))
            {
                warnings.Add(
                    $"Registry '{entry.DisplayName}' is unsigned and was accepted only because "
                    + "module trust is permissive.");
            }
        }

        var combined = ModuleRegistry.Combine(registries, source, out var combineError);
        if (combined is null)
        {
            var detail = string.Join(" ", warnings);
            return new ModuleRegistryLoad(
                null,
                source,
                null,
                (combineError ?? "The registry index has no readable registries.")
                + (detail.Length == 0 ? string.Empty : " " + detail));
        }

        if (string.IsNullOrWhiteSpace(index.Document.Signature))
        {
            warnings.Insert(
                0,
                "The registry index is unsigned and was accepted only because module trust is "
                + "permissive.");
        }

        var warning = warnings.Count == 0 ? null : string.Join(" ", warnings);
        return new ModuleRegistryLoad(combined, source, warning, null, combined.Signed);
    }

    /// <summary>Downloads one registry package, verifying its whole-archive digest before returning
    /// a path. HTTP artifacts are cached by digest; local relative artifacts are used in place.</summary>
    public async Task<ModulePackageDownload> DownloadAsync(
        ModuleRegistry registry,
        ModuleRegistryEntry entry,
        CancellationToken ct)
    {
        string location;
        try
        {
            location = registry.ResolvePackageUrl(entry);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or InvalidOperationException)
        {
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' has an unusable URL: {exception.Message}");
        }

        var origin = entry.Origin ?? registry.Source;
        var remoteOrigin = IsRemoteLocation(origin);
        if (remoteOrigin && IsLocalLocation(location))
        {
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' resolves to a local file or path, but its registry "
                + $"source '{origin}' is remote; a remote registry may only deliver packages "
                + "over https.");
        }

        if (TryAbsoluteUri(location)?.Scheme == Uri.UriSchemeHttp)
        {
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' is served over insecure http; package transport "
                + "requires https.");
        }

        if (File.Exists(location))
            return VerifyDownloaded(location, entry);

        if (Uri.TryCreate(location, UriKind.Absolute, out var localUri)
            && localUri.IsFile)
        {
            return File.Exists(localUri.LocalPath)
                ? VerifyDownloaded(localUri.LocalPath, entry)
                : new ModulePackageDownload(
                    null,
                    $"Package for '{entry.Id}' was not found at '{localUri.LocalPath}'.");
        }

        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps)
        {
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' was not found at '{location}'.");
        }

        var packageRoot = Path.Combine(CacheRoot(), "packages");
        var cached = Path.Combine(packageRoot, entry.Package.Sha256.ToLowerInvariant() + ".pkg");
        if (File.Exists(cached))
        {
            var existing = VerifyDownloaded(cached, entry);
            if (existing.Error is null)
                return existing;

            TryDelete(cached);
        }

        Directory.CreateDirectory(packageRoot);
        var temporary = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // A launcher package can be 256 MiB; a two-minute wall clock failed ordinary slow
            // links. The cap is a stalled-transfer backstop, not a bandwidth requirement.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(30));
            var (response, redirectError) = await SendWithRedirectsAsync(
                uri.ToString(),
                timeout.Token).ConfigureAwait(false);
            if (response is null)
            {
                return new ModulePackageDownload(
                    null,
                    $"Package for '{entry.Id}' could not be downloaded: {redirectError}");
            }

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    return new ModulePackageDownload(
                        null,
                        $"Package for '{entry.Id}' returned HTTP {(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength is > MaximumPackageBytes)
                {
                    return new ModulePackageDownload(
                        null,
                        $"Package for '{entry.Id}' is larger than {MaximumPackageBytes / (1024 * 1024)} MiB.");
                }

                await using (var input = await response.Content
                                 .ReadAsStreamAsync(timeout.Token)
                                 .ConfigureAwait(false))
                await using (var output = new FileStream(
                                 temporary,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > MaximumPackageBytes)
                        {
                            TryDelete(temporary);
                            return new ModulePackageDownload(
                                null,
                                $"Package for '{entry.Id}' exceeds "
                                + $"{MaximumPackageBytes / (1024 * 1024)} MiB.");
                        }

                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token)
                            .ConfigureAwait(false);
                    }
                }
            }

            var verified = VerifyDownloaded(temporary, entry);
            if (verified.Error is not null)
            {
                TryDelete(temporary);
                return verified;
            }

            File.Move(temporary, cached, overwrite: true);
            return new ModulePackageDownload(cached, null);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            TryDelete(temporary);
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' could not be downloaded: {exception.Message}");
        }
    }

    private ModuleRegistry? LoadRegistryJson(string json, string source, out string? error)
    {
        using var keys = TrustKeys();
        return LoadRegistryJson(json, source, keys.Keys, out error);
    }

    private ModuleRegistry? LoadRegistryJson(
        string json,
        string source,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        out string? error) =>
        ModuleRegistry.Load(
            json,
            source,
            keys,
            AllowUnsigned(),
            deployment.TrustPolicy.OfflineGraceDays,
            DateTimeOffset.UtcNow,
            out error);

    /// <summary>Reads a registry or index document from HTTP or disk. HTTP documents are cached by
    /// URL after the caller verifies them through <see cref="DocumentRead.Commit"/>; a failed
    /// refresh falls back to the cached document with a warning.</summary>
    private async Task<DocumentRead> ReadDocumentAsync(
        string source,
        bool refresh,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sourceUri = TryAbsoluteUri(source);
        if (sourceUri?.Scheme == Uri.UriSchemeHttp)
        {
            return new DocumentRead(
                null,
                $"Registry source '{source}' uses insecure http; remote registry transport "
                + "requires https.",
                false);
        }

        if (sourceUri is not null
            && sourceUri.Scheme is not ("https" or "file"))
        {
            return new DocumentRead(
                null,
                $"Registry source '{source}' uses unsupported scheme '{sourceUri.Scheme}'.",
                false);
        }

        var isHttp = sourceUri?.Scheme == Uri.UriSchemeHttps;
        if (!isHttp)
        {
            var path = sourceUri?.IsFile == true ? sourceUri.LocalPath : source;
            try
            {
                return new DocumentRead(RegularFile.ReadAllText(path), null, false);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                return new DocumentRead(
                    null,
                    $"Registry document '{source}' could not be read: {exception.Message}",
                    false);
            }
        }

        var cacheFile = Path.Combine(CacheRoot(), CacheKey(source) + ".json");
        if (!refresh && CacheIsFresh(cacheFile) && TryReadText(cacheFile) is { } fresh)
            return new DocumentRead(fresh, null, false);

        var fetched = await FetchAsync(source, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (fetched.Error is not null)
        {
            return TryReadText(cacheFile) is { } fallback
                ? new DocumentRead(fallback, fetched.Error, true)
                : new DocumentRead(null, fetched.Error, false);
        }

        return new DocumentRead(
            fetched.Json,
            null,
            false,
            () => TryWriteCache(cacheFile, fetched.Json!));
    }

    private static bool MatchesIndexDigest(string json, string sha256) =>
        string.Equals(
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            sha256,
            StringComparison.OrdinalIgnoreCase);

    private static string? PeekKind(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "kind", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String)
                {
                    return property.Value.GetString();
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryReadText(string path)
    {
        try
        {
            return File.Exists(path) ? RegularFile.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<(string? Json, string? Error)> FetchAsync(
        string source,
        CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var (response, redirectError) = await SendWithRedirectsAsync(
                source,
                timeout.Token).ConfigureAwait(false);
            if (response is null)
                return (null, redirectError);

            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    return (null,
                        $"Module registry '{source}' returned HTTP {(int)response.StatusCode}.");
                }

                if (response.Content.Headers.ContentLength is > MaximumRegistryBytes)
                {
                    return (null,
                        $"Module registry '{source}' is larger than {MaximumRegistryBytes} bytes.");
                }

                var declared = response.Content.Headers.ContentLength;
                await using var stream = await response.Content
                    .ReadAsStreamAsync(timeout.Token)
                    .ConfigureAwait(false);
                var (json, bytes) = await ReadLimitedAsync(stream, timeout.Token)
                    .ConfigureAwait(false);
                if (declared is { } length && bytes != length)
                {
                    return (null,
                        $"Module registry '{source}' returned a truncated body: "
                        + $"{bytes} of {length} bytes.");
                }
                return (json, null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or IOException
            or InvalidOperationException)
        {
            return (null, $"Module registry '{source}' could not be fetched: {exception.Message}");
        }
    }

    /// <summary>Sends one GET and follows at most <see cref="MaximumRedirects"/> redirects by hand.
    /// Every hop must be https, including a redirect target; automatic redirects are disabled so a
    /// secure source cannot be downgraded to a plaintext one.</summary>
    private async Task<(HttpResponseMessage? Response, string? Error)> SendWithRedirectsAsync(
        string source,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out var current)
            || current.Scheme != Uri.UriSchemeHttps)
        {
            return (null,
                $"Remote registry source '{source}' must use https.");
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
                return (null, $"Redirect from '{current}' returned HTTP {status} without a Location.");

            if (redirects >= MaximumRedirects)
            {
                return (null,
                    $"Remote registry source '{source}' exceeded {MaximumRedirects} redirects.");
            }

            current = new Uri(current, location);
            if (current.Scheme != Uri.UriSchemeHttps)
            {
                return (null,
                    $"Redirect from a registry source points to insecure '{current}'; "
                    + "remote registry transport requires https.");
            }
        }
    }

    private static bool IsRedirect(System.Net.HttpStatusCode status) =>
        status is System.Net.HttpStatusCode.MovedPermanently
            or System.Net.HttpStatusCode.Redirect
            or System.Net.HttpStatusCode.RedirectMethod
            or System.Net.HttpStatusCode.TemporaryRedirect
            or System.Net.HttpStatusCode.PermanentRedirect;

    private static async Task<(string Text, long Bytes)> ReadLimitedAsync(
        Stream stream,
        CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumRegistryBytes)
            {
                throw new InvalidOperationException(
                    $"registry is larger than {MaximumRegistryBytes} bytes.");
            }

            buffer.Write(chunk, 0, read);
        }

        return (
            Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length),
            buffer.Length);
    }

    private static void TryWriteCache(string cacheFile, string json)
    {
        try
        {
            var directory = Path.GetDirectoryName(cacheFile)!;
            Directory.CreateDirectory(directory);
            var temporary = cacheFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, cacheFile, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            // A cache miss must never turn a verified online registry into a failure.
        }
    }

    private static ModulePackageDownload VerifyDownloaded(
        string path,
        ModuleRegistryEntry entry)
    {
        try
        {
            var actual = ModuleTrustVerifier.ComputeSha256(path);
            return string.Equals(
                actual,
                entry.Package.Sha256,
                StringComparison.OrdinalIgnoreCase)
                ? new ModulePackageDownload(path, null)
                : new ModulePackageDownload(
                    null,
                    $"Package for '{entry.Id}' failed its sha256 check: registry declares "
                    + $"'{entry.Package.Sha256}', file is '{actual}'.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' could not be read: {exception.Message}");
        }
    }

    private bool CacheIsFresh(string cacheFile)
    {
        if (!File.Exists(cacheFile))
            return false;
        return DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < FreshCache;
    }

    /// <summary>Keeps the rebuildable registry cache bounded after a verified load: documents
    /// older than the retention age are removed while fresh documents and the newest package
    /// archives remain. Best-effort and throttled so a read never fails or scans repeatedly.</summary>
    private void MaintainCache()
    {
        var now = DateTime.UtcNow;
        if (_cacheMaintenanceAttempted
            && now - _lastCacheMaintenanceUtc < CacheMaintenanceInterval)
            return;
        _cacheMaintenanceAttempted = true;
        _lastCacheMaintenanceUtc = now;
        ModuleCachePruner.PruneBestEffort(CacheRoot());
    }

    private string CacheRoot() => CacheRootFor(services);

    internal static string CacheRootFor(ModuleServices services)
    {
        var paths = services.Find<ProductPaths>();
        return paths is null
            ? Path.Combine(Path.GetTempPath(), "rook-registry-cache")
            : Path.Combine(paths.Cache, "registry");
    }

    /// <summary>The ordered registry trust keys. A registry-specific anchor
    /// (<c>RL_REGISTRY_TRUST_KEY</c> or <see cref="ModuleDeployment.RegistryTrustKeyPem"/>) is the
    /// complete registry trust set and never mixes with module manifest keys; the environment
    /// anchor wins over the deployment anchor. Module policy keys are only the legacy fallback
    /// when no registry anchor is configured.</summary>
    private ModuleTrustKeySet TrustKeys()
    {
        var policy = deployment.TrustPolicy;
        IReadOnlyList<ModuleTrustKey> configured;
        var registryKeyPath = Environment.GetEnvironmentVariable("RL_REGISTRY_TRUST_KEY");
        if (!string.IsNullOrWhiteSpace(registryKeyPath))
        {
            configured = [ModuleTrustKey.FromPath("registry", registryKeyPath.Trim())];
        }
        else if (deployment.RegistryTrustKeyPem is { Length: > 0 } registryPem)
        {
            configured = [ModuleTrustKey.FromPem("registry", registryPem)];
        }
        else
        {
            configured = policy.EffectiveKeys();
        }

        return ModuleTrustVerifier.LoadPolicyKeys(
            configured.Count == 0 ? policy : policy with { Keys = configured },
            out _);
    }

    private bool AllowUnsigned() =>
        deployment.TrustPolicy.Mode == ModuleTrustMode.Permissive;

    private static string? UnsignedWarning(ModuleRegistry registry) =>
        string.IsNullOrWhiteSpace(registry.Document.Signature)
            ? "The registry is unsigned and was accepted only because module trust is permissive."
            : null;

    /// <summary>An absolute URI for transport purposes; a Windows drive path such as
    /// <c>C:\modules</c> parses as a one-letter scheme and stays a local path.</summary>
    private static Uri? TryAbsoluteUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme.Length > 1
            ? uri
            : null;

    private static bool IsRemoteLocation(string location) =>
        TryAbsoluteUri(location)?.Scheme is "http" or "https";

    private static bool IsLocalLocation(string location)
    {
        var uri = TryAbsoluteUri(location);
        return uri is null || uri.IsFile;
    }

    private static string CacheKey(string source) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
