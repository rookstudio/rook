using System.Security.Cryptography;
using System.Text;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Cli.App;

/// <summary>The loaded registry, the source it came from, and any offline/unsigned warning that a
/// surface should show before the user trusts the list.</summary>
internal sealed record ModuleRegistryLoad(
    ModuleRegistry? Registry,
    string Source,
    string? Warning,
    string? Error);

/// <summary>A verified package archive on disk, or the reason it could not be obtained.</summary>
internal sealed record ModulePackageDownload(string? Path, string? Error);

/// <summary>Fetches a signed registry from a file or HTTP(S), caches the last successful document,
/// and falls back to that cache when the network is unavailable. Verification uses the deployment
/// trust key; an unsigned registry is accepted only when trust is permissive.</summary>
internal sealed class ModuleRegistryLoader(
    ModuleDeployment deployment,
    ModuleServices services)
{
    /// <summary>The official registry location. A deployment can override it with RL_REGISTRY or
    /// --registry; the repository name is the only deployment detail the core owns.</summary>
    internal const string DefaultSource =
        "https://raw.githubusercontent.com/ReLauncherMC/ReLauncherEx.Registry/main/registry.json";

    private const int MaximumRegistryBytes = 4 * 1024 * 1024;
    private const long MaximumPackageBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan FreshCache = TimeSpan.FromMinutes(5);

    public async Task<ModuleRegistryLoad> LoadAsync(
        string? explicitSource,
        bool refresh,
        CancellationToken ct)
    {
        var source = FirstNonEmpty(
            explicitSource,
            Environment.GetEnvironmentVariable("RL_REGISTRY"),
            DefaultSource);
        if (source is null)
        {
            return new ModuleRegistryLoad(
                null,
                string.Empty,
                null,
                "No module registry is configured. Pass --registry <path|url> or set RL_REGISTRY.");
        }

        var isHttp = Uri.TryCreate(source, UriKind.Absolute, out var sourceUri)
            && sourceUri.Scheme is "http" or "https";
        var cacheRoot = CacheRoot();
        var cacheFile = Path.Combine(cacheRoot, CacheKey(source) + ".json");

        if (!isHttp)
            return LoadLocal(source);

        if (!refresh && CacheIsFresh(cacheFile))
        {
            var fresh = ReadCache(cacheFile, source);
            if (fresh is not null)
                return new ModuleRegistryLoad(fresh, source, UnsignedWarning(fresh), null);
        }

        var fetched = await FetchAsync(source, ct).ConfigureAwait(false);
        if (fetched.Error is not null)
        {
            var fallback = ReadCache(cacheFile, source);
            return fallback is null
                ? new ModuleRegistryLoad(null, source, null, fetched.Error)
                : new ModuleRegistryLoad(
                    fallback,
                    source,
                    $"{fetched.Error} Using the cached registry.",
                    null);
        }

        TryWriteCache(cacheFile, fetched.Json!);
        return LoadJson(fetched.Json!, source);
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
            || uri.Scheme is not ("http" or "https"))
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

        var http = services.Find<HttpClient>();
        if (http is null)
            return new ModulePackageDownload(null, "The HTTP client is not available.");

        try
        {
            Directory.CreateDirectory(packageRoot);
            var temporary = cached + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var response = await http.GetAsync(
                uri,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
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
                        return new ModulePackageDownload(
                            null,
                            $"Package for '{entry.Id}' exceeds "
                            + $"{MaximumPackageBytes / (1024 * 1024)} MiB.");
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token)
                        .ConfigureAwait(false);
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
            return new ModulePackageDownload(
                null,
                $"Package for '{entry.Id}' could not be downloaded: {exception.Message}");
        }
    }

    private ModuleRegistryLoad LoadLocal(string source)
    {
        string json;
        try
        {
            json = File.ReadAllText(source);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new ModuleRegistryLoad(
                null,
                source,
                null,
                $"Module registry '{source}' could not be read: {exception.Message}");
        }

        return LoadJson(json, source);
    }

    private ModuleRegistryLoad LoadJson(string json, string source)
    {
        var registry = LoadVerified(json, source, out var error);
        return registry is null
            ? new ModuleRegistryLoad(null, source, null, error)
            : new ModuleRegistryLoad(registry, source, UnsignedWarning(registry), null);
    }

    private ModuleRegistry? LoadVerified(string json, string source, out string? error)
    {
        using var key = TrustKey();
        return ModuleRegistry.Load(
            json,
            source,
            key,
            AllowUnsigned(),
            deployment.TrustPolicy.OfflineGraceDays,
            DateTimeOffset.UtcNow,
            out error);
    }

    private ModuleRegistry? ReadCache(string cacheFile, string source)
    {
        if (!File.Exists(cacheFile))
            return null;

        try
        {
            return LoadVerified(File.ReadAllText(cacheFile), source, out _);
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
        var http = services.Find<HttpClient>();
        if (http is null)
            return (null, "The HTTP client is not available in this composition.");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await http.GetAsync(
                source,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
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

            await using var stream = await response.Content
                .ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            return (await ReadLimitedAsync(stream, timeout.Token).ConfigureAwait(false), null);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or TaskCanceledException
            or IOException
            or InvalidOperationException)
        {
            return (null, $"Module registry '{source}' could not be fetched: {exception.Message}");
        }
    }

    private static async Task<string> ReadLimitedAsync(Stream stream, CancellationToken ct)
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

        return Encoding.UTF8.GetString(buffer.ToArray());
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

    private static bool CacheIsFresh(string cacheFile)
    {
        if (!File.Exists(cacheFile))
            return false;
        return DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < FreshCache;
    }

    private string CacheRoot()
    {
        var paths = services.Find<ProductPaths>();
        return paths is null
            ? Path.Combine(Path.GetTempPath(), "relauncher-registry-cache")
            : Path.Combine(paths.Cache, "registry");
    }

    private ECDsa? TrustKey()
    {
        var path = Environment.GetEnvironmentVariable("RL_REGISTRY_TRUST_KEY");
        if (string.IsNullOrWhiteSpace(path))
            path = deployment.TrustPolicy.PublicKeyPath;
        if (!string.IsNullOrWhiteSpace(path)
            && ModuleTrustVerifier.TryLoadPublicKey(path, out var key, out _))
        {
            return key;
        }

        return null;
    }

    private bool AllowUnsigned() =>
        deployment.TrustPolicy.Mode == ModuleTrustMode.Permissive;

    private static string? UnsignedWarning(ModuleRegistry registry) =>
        string.IsNullOrWhiteSpace(registry.Document.Signature)
            ? "The registry is unsigned and was accepted only because module trust is permissive."
            : null;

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
