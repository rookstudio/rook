using System.Security.Cryptography;

namespace Re.GameKit;

/// <summary>One verified download. The destination is a cache path; the bytes are not trusted
/// until the declared hash matches.</summary>
public sealed record VerifiedContent(
    string Path,
    long Bytes,
    string Algorithm,
    string Checksum);

/// <summary>Progress for a content transfer. <see cref="Total"/> is null when the server or file
/// does not report a length.</summary>
public sealed record ContentProgress(long Bytes, long? Total);

/// <summary>A download request with an explicit integrity expectation. An empty checksum is
/// rejected: a caller that cannot name the expected bytes must use a different API and say why.</summary>
public sealed record ContentRequest(
    Uri Url,
    string CacheDirectory,
    string Checksum,
    string Algorithm = "sha256",
    long? ExpectedBytes = null,
    string? CacheExtension = null,
    bool AllowFileUri = true);

/// <summary>Downloads and caches one content-addressed file. HTTP and file URLs are supported;
/// cached bytes are re-hashed before reuse, and a failed transfer never replaces the cache entry.</summary>
public sealed class ContentFetcher(HttpClient http)
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>Fetches a URL into the cache and returns the verified path.</summary>
    public async Task<VerifiedContent> FetchAsync(
        ContentRequest request,
        IProgress<ContentProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Url is null || !request.Url.IsAbsoluteUri)
            throw new ContentException("content.invalid-url", "A content URL must be absolute.");
        if (request.Url.Scheme is not ("https" or "http" or "file"))
            throw new ContentException(
                "content.invalid-url",
                "Content URLs must use https, http or file.");
        if (request.Url.IsFile && !request.AllowFileUri)
            throw new ContentException(
                "content.file-not-allowed",
                "Local file content is not allowed for this request.");

        var algorithm = HashAlgorithm(request.Algorithm);
        var checksum = NormalizeChecksum(request.Checksum, algorithm);
        var cache = Path.GetFullPath(request.CacheDirectory);
        Directory.CreateDirectory(cache);
        var extension = SafeExtension(request.CacheExtension)
            ?? SafeExtension(request.Url.IsFile
                ? Path.GetExtension(request.Url.LocalPath)
                : Path.GetExtension(request.Url.AbsolutePath))
            ?? ".bin";
        var cached = Path.Combine(cache, algorithm + "-" + checksum + extension);

        if (File.Exists(cached))
        {
            if (request.ExpectedBytes is { } expected && new FileInfo(cached).Length != expected)
            {
                TryDelete(cached);
            }
            else
            {
                var actual = await HashAsync(cached, algorithm, ct).ConfigureAwait(false);
                if (string.Equals(actual, checksum, StringComparison.Ordinal))
                    return new VerifiedContent(cached, new FileInfo(cached).Length, algorithm, actual);
                TryDelete(cached);
            }
        }

        var temporary = cached + ".part-" + Guid.NewGuid().ToString("n");
        try
        {
            var (bytes, actual) = await DownloadAsync(
                request.Url,
                temporary,
                algorithm,
                request.ExpectedBytes,
                progress,
                ct).ConfigureAwait(false);
            if (!string.Equals(actual, checksum, StringComparison.Ordinal))
            {
                throw new ContentException(
                    "content.checksum-mismatch",
                    $"Content {algorithm.ToUpperInvariant()} is {actual}, expected {checksum}.");
            }
            File.Move(temporary, cached, overwrite: true);
            return new VerifiedContent(cached, bytes, algorithm, actual);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Downloads to an exact destination and verifies it before replacing the file.
    /// This is for a caller that owns the layout (a Mojang library, an asset object or a JDK)
    /// rather than a content-addressed cache.</summary>
    public async Task<VerifiedContent> DownloadToAsync(
        ContentRequest request,
        string destination,
        IProgress<ContentProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (request.Url is null || !request.Url.IsAbsoluteUri)
            throw new ContentException("content.invalid-url", "A content URL must be absolute.");
        if (request.Url.Scheme is not ("https" or "http" or "file"))
            throw new ContentException(
                "content.invalid-url",
                "Content URLs must use https, http or file.");
        if (request.Url.IsFile && !request.AllowFileUri)
            throw new ContentException(
                "content.file-not-allowed",
                "Local file content is not allowed for this request.");

        var algorithm = HashAlgorithm(request.Algorithm);
        var checksum = NormalizeChecksum(request.Checksum, algorithm);
        destination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The destination has no parent directory.", nameof(destination));
        Directory.CreateDirectory(directory);
        if (File.Exists(destination))
        {
            var existing = await HashAsync(destination, algorithm, ct).ConfigureAwait(false);
            if (string.Equals(existing, checksum, StringComparison.Ordinal))
                return new VerifiedContent(
                    destination, new FileInfo(destination).Length, algorithm, existing);
            File.Delete(destination);
        }

        var temporary = destination + ".part-" + Guid.NewGuid().ToString("n");
        try
        {
            var (bytes, actual) = await DownloadAsync(
                request.Url,
                temporary,
                algorithm,
                request.ExpectedBytes,
                progress,
                ct).ConfigureAwait(false);
            if (!string.Equals(actual, checksum, StringComparison.Ordinal))
            {
                throw new ContentException(
                    "content.checksum-mismatch",
                    $"Content {algorithm.ToUpperInvariant()} is {actual}, expected {checksum}.");
            }
            File.Move(temporary, destination, overwrite: true);
            return new VerifiedContent(destination, bytes, algorithm, actual);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Hashes an existing file with sha1, sha256 or sha512.</summary>
    public static async Task<string> HashAsync(
        string path,
        string algorithm,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var name = HashAlgorithm(algorithm);
        await using var stream = File.OpenRead(path);
        var hash = name switch
        {
            "sha1" => await SHA1.HashDataAsync(stream, ct).ConfigureAwait(false),
            "sha512" => await SHA512.HashDataAsync(stream, ct).ConfigureAwait(false),
            _ => await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false),
        };
        return Convert.ToHexStringLower(hash);
    }

    private async Task<(long Bytes, string Hash)> DownloadAsync(
        Uri url,
        string destination,
        string algorithm,
        long? expectedBytes,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(algorithm switch
        {
            "sha1" => HashAlgorithmName.SHA1,
            "sha512" => HashAlgorithmName.SHA512,
            _ => HashAlgorithmName.SHA256,
        });
        await using var output = new FileStream(
            destination,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            128 * 1024,
            FileOptions.Asynchronous);
        long total = 0;
        long? reported = expectedBytes;
        Stream input;
        HttpResponseMessage? response = null;
        if (url.IsFile)
        {
            input = File.OpenRead(url.LocalPath);
            reported ??= input.Length;
        }
        else
        {
            response = await _http.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new ContentException(
                    "content.http-failed",
                    $"Content request returned {(int)response.StatusCode} {response.ReasonPhrase}.");
            }
            reported ??= response.Content.Headers.ContentLength;
            input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var buffer = new byte[128 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (expectedBytes is { } max && total > max)
                {
                    throw new ContentException(
                        "content.size-mismatch",
                        $"Content is larger than the expected {max} bytes.");
                }
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(new ContentProgress(total, reported));
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await input.DisposeAsync().ConfigureAwait(false);
            response?.Dispose();
        }

        if (expectedBytes is { } exact && total != exact)
        {
            throw new ContentException(
                "content.size-mismatch",
                $"Content is {total} bytes, expected {exact}.");
        }
        return (total, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static string HashAlgorithm(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "sha1" => "sha1",
            "sha256" => "sha256",
            "sha512" => "sha512",
            _ => throw new ContentException(
                "content.invalid-hash",
                "Checksum algorithm must be sha256 or sha512."),
        };

    private static string NormalizeChecksum(string value, string algorithm)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var checksum = value.Trim().ToLowerInvariant();
        var length = algorithm switch
        {
            "sha1" => 40,
            "sha512" => 128,
            _ => 64,
        };
        if (checksum.Length != length || !checksum.All(char.IsAsciiHexDigit))
        {
            throw new ContentException(
                "content.invalid-hash",
                $"{algorithm.ToUpperInvariant()} must be {length} hexadecimal characters.");
        }
        return checksum;
    }

    private static string? SafeExtension(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var extension = value.StartsWith('.') ? value : "." + value;
        return extension.Length is > 1 and <= 16
            && extension[1..].All(character => char.IsAsciiLetterOrDigit(character))
                ? extension.ToLowerInvariant()
                : null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; the original failure is the useful diagnostic.
        }
    }
}

/// <summary>A stable content-transfer or verification failure.</summary>
public sealed class ContentException(string code, string message) : Exception(message)
{
    /// <summary>Stable token a caller can map to its own surface.</summary>
    public string Code { get; } = code;
}
