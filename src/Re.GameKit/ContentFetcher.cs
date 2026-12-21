using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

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
/// rejected: a caller that cannot name the expected bytes must use a different API and say why.
/// <paramref name="Resume"/> keeps a verified partial file beside the destination so a later
/// attempt can ask for the remainder; set it false to discard any partial transfer first.</summary>
public sealed record ContentRequest(
    Uri Url,
    string CacheDirectory,
    string Checksum,
    string Algorithm = "sha256",
    long? ExpectedBytes = null,
    string? CacheExtension = null,
    bool AllowFileUri = true,
    bool Resume = true)
{
    /// <summary>Per-request transport policy. The defaults keep every existing caller's behavior.</summary>
    public ContentFetchOptions Options { get; init; } = new();

    /// <summary>Optional digest delegate used instead of the built-in algorithm. When set it
    /// supplies the expected digest length and the observed digest for this request.</summary>
    public Func<IContentDigest>? DigestFactory { get; init; }
}

/// <summary>Transport options for one content transfer. Headers are attached to both a fresh
/// request and a resume; their values are never logged. Redirect behavior still belongs to the
/// injected <see cref="HttpClient"/> (its handler may follow a redirect automatically), so a caller
/// that must not send a header to another origin has to supply a client with redirects disabled.</summary>
public sealed record ContentFetchOptions
{
    /// <summary>Headers to send with the request; names are matched case-insensitively.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

/// <summary>How a caller can prove downloaded bytes. <see cref="Required"/> means the provider
/// published a digest and the bytes must match it. <see cref="Observed"/> means no provider digest
/// exists, so the host records the digest it observed and can detect cache corruption later; it
/// must never be presented as provider verification.</summary>
public enum IntegrityPolicy
{
    /// <summary>The caller supplies a provider-published checksum.</summary>
    Required,
    /// <summary>The host observes and records a checksum because the provider publishes none.</summary>
    Observed,
}

/// <summary>A download with no provider-published digest. The host computes SHA-256 (or the
/// requested algorithm), records it in a sidecar, and re-verifies that sidecar on cache reuse.
/// This detects cache corruption, not a malicious mirror: the observed digest is evidence of what
/// arrived, never a claim that the provider signed it.</summary>
public sealed record ObservedContentRequest(
    Uri Url,
    string CacheDirectory,
    long MaxBytes,
    long? ExpectedBytes = null,
    string Algorithm = "sha256",
    string? CacheExtension = null,
    bool AllowFileUri = true)
{
    /// <summary>Only <see cref="IntegrityPolicy.Observed"/> is accepted by this request.</summary>
    public IntegrityPolicy Policy { get; init; } = IntegrityPolicy.Observed;

    /// <summary>Per-request transport policy. The defaults keep every existing caller's behavior.</summary>
    public ContentFetchOptions Options { get; init; } = new();

    /// <summary>Optional digest delegate used instead of the built-in algorithm. When set it
    /// supplies the expected digest length and the observed sidecar digest for this request.</summary>
    public Func<IContentDigest>? DigestFactory { get; init; }
}

/// <summary>Downloads and caches one content-addressed file. HTTP and file URLs are supported;
/// cached bytes are re-hashed before reuse, and a failed transfer never replaces the cache entry.
/// An interrupted HTTP transfer leaves a <c>.part</c> beside the destination with metadata so the
/// next attempt continues from the last byte instead of starting over.</summary>
public sealed class ContentFetcher(HttpClient http)
{
    private const int BufferSize = 128 * 1024;
    private const int PartVersion = 1;
    private const int MaxDownloadAttempts = 4;

    private static readonly TimeSpan[] RetryDelays =
    {
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
    };

    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReadIdleTimeout = TimeSpan.FromSeconds(60);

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

        var digest = ResolveDigest(request.Algorithm, request.DigestFactory);
        var algorithm = digest.Algorithm;
        var checksum = NormalizeChecksum(request.Checksum, digest);
        var cache = Path.GetFullPath(request.CacheDirectory);
        Directory.CreateDirectory(cache);
        var extension = SafeExtension(request.CacheExtension)
            ?? SafeExtension(request.Url.IsFile
                ? Path.GetExtension(request.Url.LocalPath)
                : Path.GetExtension(request.Url.AbsolutePath))
            ?? ".bin";
        var cached = Path.Combine(cache, FileToken(algorithm) + "-" + checksum + extension);
        using var transfer = AcquireTransferLock(cached);

        if (File.Exists(cached))
        {
            if (request.ExpectedBytes is { } expected && new FileInfo(cached).Length != expected)
            {
                TryDelete(cached);
            }
            else
            {
                var actual = await HashFileAsync(cached, digest, ct).ConfigureAwait(false);
                if (string.Equals(actual, checksum, StringComparison.Ordinal))
                    return new VerifiedContent(cached, new FileInfo(cached).Length, algorithm, actual);
                TryDelete(cached);
            }
        }

        var part = cached + ".part";
        try
        {
            var (bytes, actual) = await DownloadAsync(
                request,
                cached,
                digest,
                checksum,
                progress,
                ct).ConfigureAwait(false);
            if (!string.Equals(actual, checksum, StringComparison.Ordinal))
            {
                throw new ContentException(
                    "content.checksum-mismatch",
                    $"Content {algorithm.ToUpperInvariant()} is {actual}, expected {checksum}.");
            }
            File.Move(part, cached, overwrite: true);
            TryDelete(part + ".json");
            return new VerifiedContent(cached, bytes, algorithm, actual);
        }
        catch (Exception exception)
        {
            DiscardFailedPart(part, exception);
            throw;
        }
    }

    /// <summary>Downloads to an exact destination and verifies it before replacing the file. The
    /// existing destination stays in place until a verified part is ready to replace it, so a
    /// failed transfer cannot destroy the last good copy. This is for a caller that owns the
    /// layout (a Mojang library, an asset object or a JDK) rather than a content-addressed
    /// cache.</summary>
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

        var digest = ResolveDigest(request.Algorithm, request.DigestFactory);
        var algorithm = digest.Algorithm;
        var checksum = NormalizeChecksum(request.Checksum, digest);
        destination = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(destination)
            ?? throw new ArgumentException("The destination has no parent directory.", nameof(destination));
        Directory.CreateDirectory(directory);
        using var transfer = AcquireTransferLock(destination);
        if (File.Exists(destination))
        {
            var existing = await HashFileAsync(destination, digest, ct).ConfigureAwait(false);
            if (string.Equals(existing, checksum, StringComparison.Ordinal))
                return new VerifiedContent(
                    destination, new FileInfo(destination).Length, algorithm, existing);
        }

        var part = destination + ".part";
        try
        {
            var (bytes, actual) = await DownloadAsync(
                request,
                destination,
                digest,
                checksum,
                progress,
                ct).ConfigureAwait(false);
            if (!string.Equals(actual, checksum, StringComparison.Ordinal))
            {
                throw new ContentException(
                    "content.checksum-mismatch",
                    $"Content {algorithm.ToUpperInvariant()} is {actual}, expected {checksum}.");
            }
            File.Move(part, destination, overwrite: true);
            TryDelete(part + ".json");
            return new VerifiedContent(destination, bytes, algorithm, actual);
        }
        catch (Exception exception)
        {
            DiscardFailedPart(part, exception);
            throw;
        }
    }

    /// <summary>Downloads a URL that has no provider-published digest, records the observed
    /// digest in a sidecar and re-verifies it on reuse. The returned checksum is evidence of the
    /// bytes that arrived, not provider verification; callers that need the latter must use
    /// <see cref="FetchAsync"/> or <see cref="DownloadToAsync"/>.</summary>
    public async Task<VerifiedContent> FetchObservedAsync(
        ObservedContentRequest request,
        IProgress<ContentProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Policy != IntegrityPolicy.Observed)
            throw new ContentException(
                "content.integrity-policy",
                "Observed downloads require IntegrityPolicy.Observed.");
        if (request.MaxBytes <= 0)
            throw new ContentException(
                "content.invalid-limit", "Observed downloads require a positive byte limit.");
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

        var digest = ResolveDigest(request.Algorithm, request.DigestFactory);
        var algorithm = digest.Algorithm;
        var cache = Path.GetFullPath(request.CacheDirectory);
        Directory.CreateDirectory(cache);
        var extension = SafeExtension(request.CacheExtension)
            ?? SafeExtension(request.Url.IsFile
                ? Path.GetExtension(request.Url.LocalPath)
                : Path.GetExtension(request.Url.AbsolutePath))
            ?? ".bin";
        var key = AtomicFile.Sha256(System.Text.Encoding.UTF8.GetBytes(request.Url.AbsoluteUri));
        var cached = Path.Combine(cache, "observed-" + key + extension);
        var sidecar = cached + ".observed";
        using var transfer = AcquireTransferLock(cached);

        var reused = await TryReadObservedCacheAsync(cached, sidecar, request, digest, ct)
            .ConfigureAwait(false);
        if (reused is not null)
            return reused;

        TryDelete(cached);
        TryDelete(sidecar);
        var part = cached + ".part";
        try
        {
            var (bytes, checksum) = await DownloadObservedAsync(
                request,
                part,
                digest,
                progress,
                ct).ConfigureAwait(false);
            if (request.ExpectedBytes is { } expected && bytes != expected)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content is {bytes} bytes, expected {expected}.");
            }

            File.Move(part, cached, overwrite: true);
            await AtomicFile.WriteAsync(
                sidecar,
                System.Text.Encoding.UTF8.GetBytes(
                    $"{algorithm}\n{checksum}\n{bytes.ToString(CultureInfo.InvariantCulture)}\n"),
                ct: ct).ConfigureAwait(false);
            return new VerifiedContent(cached, bytes, algorithm, checksum);
        }
        catch
        {
            TryDelete(part);
            throw;
        }
    }

    private async Task<VerifiedContent?> TryReadObservedCacheAsync(
        string cached,
        string sidecar,
        ObservedContentRequest request,
        DigestSelection digest,
        CancellationToken ct)
    {
        if (!File.Exists(cached) || !File.Exists(sidecar))
            return null;
        try
        {
            var lines = File.ReadAllLines(sidecar);
            if (lines.Length < 3
                || !string.Equals(lines[0], digest.Algorithm, StringComparison.Ordinal)
                || !long.TryParse(
                    lines[2], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                || bytes < 0
                || bytes > request.MaxBytes
                || request.ExpectedBytes is { } expected && bytes != expected)
            {
                return null;
            }

            var file = new FileInfo(cached);
            if (file.Length != bytes)
                return null;
            var actual = await HashFileAsync(cached, digest, ct).ConfigureAwait(false);
            if (!string.Equals(actual, lines[1], StringComparison.Ordinal))
                return null;
            return new VerifiedContent(cached, bytes, digest.Algorithm, actual);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private async Task<(long Bytes, string Hash)> DownloadObservedAsync(
        ObservedContentRequest request,
        string destination,
        DigestSelection digest,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (request.Url.IsFile)
        {
            var source = request.Url.LocalPath;
            var info = new FileInfo(source);
            if (!info.Exists)
                throw new ContentException(
                    "content.not-found", $"Content file '{source}' does not exist.");
            if (info.Length > request.MaxBytes)
                throw new ContentException(
                    "content.too-large",
                    $"Content is {info.Length} bytes, above the {request.MaxBytes} byte limit.");
            await using var input = RegularFile.OpenRead(source);
            return await CopyObservedAsync(input, destination, digest, request, progress, ct)
                .ConfigureAwait(false);
        }

        using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
        ApplyHeaders(message, request.Options.Headers);
        using var response = await _http.SendAsync(
            message,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ContentException(
                "content.http-status",
                $"Content request returned HTTP {(int)response.StatusCode}.");
        }
        if (response.Content.Headers.ContentLength is { } length
            && length > request.MaxBytes)
        {
            throw new ContentException(
                "content.too-large",
                $"Content is {length} bytes, above the {request.MaxBytes} byte limit.");
        }

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await CopyObservedAsync(body, destination, digest, request, progress, ct)
            .ConfigureAwait(false);
    }

    private static void ApplyHeaders(
        HttpRequestMessage message,
        IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
            return;
        foreach (var (name, value) in headers)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ContentException(
                    "content.invalid-header", "A content request header has an empty name.");
            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                throw new ContentException(
                    "content.invalid-header",
                    $"Content request header '{name}' cannot be set on a request.");
            }
        }
    }

    private static async Task<(long Bytes, string Hash)> CopyObservedAsync(
        Stream input,
        string destination,
        DigestSelection digest,
        ObservedContentRequest request,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        await using var output = CreatePart(destination, FileOptions.Asynchronous);
        using var hash = CreateDigest(digest);
        var buffer = new byte[BufferSize];
        long total = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
            if (total > request.MaxBytes)
            {
                throw new ContentException(
                    "content.too-large",
                    $"Content exceeded the {request.MaxBytes} byte limit.");
            }
            hash.Append(buffer.AsSpan(0, read));
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report(new ContentProgress(total, request.ExpectedBytes));
        }
        await output.FlushAsync(ct).ConfigureAwait(false);
        return (total, hash.ComputeHex());
    }

    /// <summary>Hashes an existing file with sha1, sha256, sha512, md5, blake2b-256 or xxhash3.</summary>
    public static async Task<string> HashAsync(
        string path,
        string algorithm,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var digest = ResolveDigest(algorithm, factory: null);
        return await HashFileAsync(path, digest, ct).ConfigureAwait(false);
    }

    private async Task<(long Bytes, string Hash)> DownloadAsync(
        ContentRequest request,
        string destination,
        DigestSelection digest,
        string checksum,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        var part = destination + ".part";
        if (request.Url.IsFile)
        {
            TryDelete(part + ".json");
            return await CopyFileAsync(
                request.Url,
                part,
                digest,
                request.ExpectedBytes,
                progress,
                ct).ConfigureAwait(false);
        }

        var metadataPath = part + ".json";
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await DownloadAttemptAsync(
                        request,
                        part,
                        metadataPath,
                        digest,
                        checksum,
                        progress,
                        ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    attempt < MaxDownloadAttempts
                    && TryRetryDelay(exception, ct, attempt, out var delay))
                {
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                }
            }
        }
        catch (HttpStatusException failure)
        {
            ct.ThrowIfCancellationRequested();
            throw new ContentException("content.http-failed", failure.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ContentException(
                "content.timeout",
                $"The content server stopped sending bytes for "
                + $"{ReadIdleTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>Reads one chunk with an idle deadline. A peer that sends headers and then stalls
    /// must not hold the transfer lock forever; the resulting cancellation is classified as a
    /// retryable timeout when the caller did not cancel.</summary>
    private static async ValueTask<int> ReadWithIdleAsync(
        Stream input,
        Memory<byte> buffer,
        CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(ReadIdleTimeout);
        try
        {
            return await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TaskCanceledException(
                $"The content server sent no bytes for {ReadIdleTimeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>One logical attempt: resume the verified part when the metadata still matches,
    /// then fall back to a clean request when the server restarts the document.</summary>
    private async Task<(long Bytes, string Hash)> DownloadAttemptAsync(
        ContentRequest request,
        string part,
        string metadataPath,
        DigestSelection digest,
        string checksum,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        ResumeState? resume = request.Resume
            ? LoadResume(part, metadataPath, request, digest.Algorithm, checksum)
            : null;
        if (!request.Resume)
        {
            TryDelete(part);
            TryDelete(metadataPath);
        }

        if (resume is not null)
        {
            var resumed = await TryHttpAsync(
                request,
                part,
                metadataPath,
                digest,
                checksum,
                resume,
                progress,
                ct).ConfigureAwait(false);
            if (resumed is not null)
                return resumed.Value;
            TryDelete(part);
            TryDelete(metadataPath);
        }

        var fresh = await TryHttpAsync(
            request,
            part,
            metadataPath,
            digest,
            checksum,
            resume: null,
            progress,
            ct).ConfigureAwait(false);
        return fresh
            ?? throw new ContentException(
                "content.resume-failed",
                "The content server refused an unconditional request.");
    }

    private static bool TryRetryDelay(
        Exception exception,
        CancellationToken ct,
        int attempt,
        out TimeSpan delay)
    {
        delay = default;
        if (ct.IsCancellationRequested)
            return false;

        TimeSpan? serverDelay = null;
        switch (exception)
        {
            case HttpStatusException failure when IsRetryableStatus(failure.StatusCode):
                serverDelay = failure.RetryAfter;
                break;
            case HttpRequestException:
            case IOException:
            case TaskCanceledException:
                break;
            default:
                return false;
        }

        if (serverDelay is { } retryAfter)
        {
            delay = retryAfter > MaxRetryAfter ? MaxRetryAfter : retryAfter;
            return true;
        }

        delay = RetryDelays[attempt - 1];
        return delay <= MaxRetryDelay;
    }

    private static bool IsRetryableStatus(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private async Task<(long Bytes, string Hash)?> TryHttpAsync(
        ContentRequest request,
        string part,
        string metadataPath,
        DigestSelection digest,
        string checksum,
        ResumeState? resume,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        FileStream output;
        try
        {
            output = resume is null
                ? CreatePart(part, FileOptions.Asynchronous)
                : OpenPart(part);
        }
        catch (IOException exception)
        {
            throw new ContentException(
                "content.part-busy",
                $"Download part '{part}' is in use by another transfer: {exception.Message}");
        }

        await using (output)
        {
            using var hash = CreateDigest(digest);
            long existing = 0;
            if (resume is { } state)
            {
                existing = state.Length;
                if (output.Length != existing)
                    return null;

                output.Position = 0;
                var replay = new byte[BufferSize];
                long remaining = existing;
                while (remaining > 0)
                {
                    var read = await output.ReadAsync(
                        replay.AsMemory(0, (int)Math.Min(replay.Length, remaining)),
                        ct).ConfigureAwait(false);
                    if (read == 0)
                        return null;
                    hash.Append(replay.AsSpan(0, read));
                    remaining -= read;
                }
                output.Position = existing;
            }

            using var message = new HttpRequestMessage(HttpMethod.Get, request.Url);
            ApplyHeaders(message, request.Options.Headers);
            if (resume is { Length: > 0 } rangeState)
            {
                message.Headers.Range = new RangeHeaderValue(rangeState.Length, null);
                if (IfRange(rangeState) is { } condition)
                    message.Headers.IfRange = condition;
            }

            using var response = await _http.SendAsync(
                message,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);

            long? total;
            long? announced;
            if (resume is { Length: > 0 } resumeState)
            {
                if (response.StatusCode == HttpStatusCode.PartialContent)
                {
                    var range = response.Content.Headers.ContentRange;
                    if (range?.From != resumeState.Length
                        || !ValidatorMatches(resumeState, response))
                    {
                        return null;
                    }

                    total = range!.Length;
                    if (total is { } length
                        && request.ExpectedBytes is { } expected
                        && length != expected)
                    {
                        return null;
                    }
                    total ??= resumeState.Total ?? request.ExpectedBytes;
                    announced = response.Content.Headers.ContentLength;
                }
                else if (response.StatusCode is HttpStatusCode.OK
                    or HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    // The server ignored the range or the file shrank: restart clean.
                    return null;
                }
                else if (!response.IsSuccessStatusCode)
                {
                    throw new HttpStatusException(response);
                }
                else
                {
                    return null;
                }
            }
            else
            {
                if (!response.IsSuccessStatusCode)
                    throw new HttpStatusException(response);
                total = response.Content.Headers.ContentLength ?? request.ExpectedBytes;
                announced = response.Content.Headers.ContentLength;
            }

            WriteMetadata(metadataPath, new PartMetadata(
                request.Url.AbsoluteUri,
                checksum,
                digest.Algorithm,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified?.ToString(
                    "O", CultureInfo.InvariantCulture),
                total,
                PartVersion));

            long bytes = existing;
            progress?.Report(new ContentProgress(bytes, total));
            var buffer = new byte[BufferSize];
            await using (var input = await response.Content
                .ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                int read;
                while ((read = await ReadWithIdleAsync(input, buffer, ct).ConfigureAwait(false)) > 0)
                {
                    bytes += read;
                    if (request.ExpectedBytes is { } max && bytes > max)
                    {
                        throw new ContentException(
                            "content.size-mismatch",
                            $"Content is larger than the expected {max} bytes.");
                    }
                    hash.Append(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report(new ContentProgress(bytes, total));
                }
            }
            await output.FlushAsync(ct).ConfigureAwait(false);

            if (request.ExpectedBytes is { } exact && bytes != exact)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content is {bytes} bytes, expected {exact}.");
            }
            if (resume is null && announced is { } declared && bytes != declared)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content is {bytes} bytes, but the server announced {declared}.");
            }
            return (bytes, hash.ComputeHex());
        }
    }

    private static async Task<(long Bytes, string Hash)> CopyFileAsync(
        Uri url,
        string part,
        DigestSelection digest,
        long? expectedBytes,
        IProgress<ContentProgress>? progress,
        CancellationToken ct)
    {
        FileStream output;
        try
        {
            output = CreatePart(part, FileOptions.Asynchronous);
        }
        catch (IOException exception)
        {
            throw new ContentException(
                "content.part-busy",
                $"Download part '{part}' is in use by another transfer: {exception.Message}");
        }

        await using (output)
        {
            using var hash = CreateDigest(digest);
            await using var input = RegularFile.OpenRead(url.LocalPath);
            var total = input.Length;
            long bytes = 0;
            progress?.Report(new ContentProgress(bytes, total));
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                bytes += read;
                if (expectedBytes is { } max && bytes > max)
                {
                    throw new ContentException(
                        "content.size-mismatch",
                        $"Content is larger than the expected {max} bytes.");
                }
                hash.Append(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(new ContentProgress(bytes, total));
            }
            await output.FlushAsync(ct).ConfigureAwait(false);

            if (expectedBytes is { } exact && bytes != exact)
            {
                throw new ContentException(
                    "content.size-mismatch",
                    $"Content is {bytes} bytes, expected {exact}.");
            }
            return (bytes, hash.ComputeHex());
        }
    }

    private static ResumeState? LoadResume(
        string part,
        string metadataPath,
        ContentRequest request,
        string algorithm,
        string checksum)
    {
        if (!File.Exists(part))
        {
            TryDelete(metadataPath);
            return null;
        }

        var metadata = TryReadMetadata(metadataPath);
        long length;
        try
        {
            var info = new FileInfo(part);
            if (info.LinkTarget is not null
                || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                TryDelete(part);
                TryDelete(metadataPath);
                return null;
            }
            length = info.Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(part);
            TryDelete(metadataPath);
            return null;
        }

        var compatible = metadata is not null
            && metadata.Version == PartVersion
            && string.Equals(metadata.Url, request.Url.AbsoluteUri, StringComparison.Ordinal)
            && string.Equals(metadata.Checksum, checksum, StringComparison.Ordinal)
            && string.Equals(metadata.Algorithm, algorithm, StringComparison.Ordinal)
            && length > 0
            && (metadata.Total is not { } total || length < total)
            && (request.ExpectedBytes is not { } expected
                || (length <= expected
                    && (metadata.Total is not { } declared || declared == expected)));
        if (!compatible)
        {
            TryDelete(part);
            TryDelete(metadataPath);
            return null;
        }

        return new ResumeState(
            length,
            metadata!.ETag,
            metadata.LastModified,
            metadata.Total);
    }

    private static PartMetadata? TryReadMetadata(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null || !info.Exists)
                return null;
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            RegularFile.EnsureRegularNoFollow(path);
            return JsonSerializer.Deserialize<PartMetadata>(RegularFile.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return null;
        }
    }

    private static void WriteMetadata(string path, PartMetadata metadata)
    {
        try
        {
            // Publish atomically so a pre-planted symlink at the metadata path is replaced as a
            // link instead of followed and truncated at its target.
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(metadata));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            // Losing metadata costs a future resume, never correctness: the part is re-hashed and
            // the transfer restarts when the metadata cannot be read.
        }
    }

    private static RangeConditionHeaderValue? IfRange(ResumeState state)
    {
        if (!string.IsNullOrEmpty(state.ETag)
            && EntityTagHeaderValue.TryParse(state.ETag, out var etag))
        {
            return new RangeConditionHeaderValue(etag);
        }

        if (!string.IsNullOrEmpty(state.LastModified)
            && DateTimeOffset.TryParse(
                state.LastModified,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var modified))
        {
            return new RangeConditionHeaderValue(modified);
        }

        return null;
    }

    private static bool ValidatorMatches(ResumeState state, HttpResponseMessage response)
    {
        if (!string.IsNullOrEmpty(state.ETag))
        {
            var etag = response.Headers.ETag?.ToString();
            if (etag is not null && !string.Equals(etag, state.ETag, StringComparison.Ordinal))
                return false;
        }

        if (!string.IsNullOrEmpty(state.LastModified)
            && response.Content.Headers.LastModified is { } modified
            && !string.Equals(
                modified.ToString("O", CultureInfo.InvariantCulture),
                state.LastModified,
                StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private sealed class HttpStatusException(HttpResponseMessage response)
        : Exception(
            $"Content request returned {(int)response.StatusCode} {response.ReasonPhrase}.")
    {
        public HttpStatusCode StatusCode { get; } = response.StatusCode;

        public TimeSpan? RetryAfter { get; } = response.Headers.RetryAfter?.Delta;
    }

    private static void DiscardFailedPart(string part, Exception exception)
    {
        if (exception is ContentException failure
            && failure.Code is "content.checksum-mismatch" or "content.size-mismatch")
        {
            TryDelete(part);
            TryDelete(part + ".json");
        }
    }

    private readonly record struct DigestSelection(
        string Algorithm,
        int HexLength,
        Func<IContentDigest>? Factory);

    private static DigestSelection ResolveDigest(string? value, Func<IContentDigest>? factory)
    {
        if (factory is not null)
        {
            var token = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(token)
                || token.Any(character =>
                    char.IsControl(character) || char.IsWhiteSpace(character)))
            {
                throw new ContentException(
                    "content.invalid-hash",
                    "Checksum algorithm must be a non-empty printable token.");
            }
            using IContentDigest? probe = factory();
            if (probe is null)
            {
                throw new ContentException(
                    "content.invalid-hash",
                    "The digest factory returned no digest.");
            }
            if (probe.HexLength <= 0)
            {
                throw new ContentException(
                    "content.invalid-hash",
                    "The digest factory returned an invalid digest length.");
            }
            return new DigestSelection(token, probe.HexLength, factory);
        }

        var algorithm = value?.Trim().ToLowerInvariant() switch
        {
            "sha1" => "sha1",
            ContentHashAlgorithms.Sha256 => ContentHashAlgorithms.Sha256,
            "sha512" => "sha512",
            ContentHashAlgorithms.Md5 => ContentHashAlgorithms.Md5,
            ContentHashAlgorithms.Blake2b256 => ContentHashAlgorithms.Blake2b256,
            ContentHashAlgorithms.XxHash3 => ContentHashAlgorithms.XxHash3,
            _ => throw new ContentException(
                "content.invalid-hash",
                "Checksum algorithm must be sha1, sha256, sha512, md5, blake2b-256 or xxhash3."),
        };
        var hexLength = algorithm switch
        {
            "sha1" => 40,
            "sha512" => 128,
            ContentHashAlgorithms.Md5 => 32,
            ContentHashAlgorithms.XxHash3 => 16,
            _ => 64,
        };
        return new DigestSelection(algorithm, hexLength, null);
    }

    private static IContentDigest CreateDigest(DigestSelection selection)
    {
        if (selection.Factory is { } factory)
        {
            IContentDigest? digest = factory();
            return digest ?? throw new ContentException(
                "content.invalid-hash",
                "The digest factory returned no digest.");
        }
        return selection.Algorithm switch
        {
            "sha1" => new IncrementalHashDigest(
                selection.Algorithm, selection.HexLength, HashAlgorithmName.SHA1),
            "sha512" => new IncrementalHashDigest(
                selection.Algorithm, selection.HexLength, HashAlgorithmName.SHA512),
            _ => ContentDigests.Create(selection.Algorithm),
        };
    }

    private static async Task<string> HashFileAsync(
        string path,
        DigestSelection digest,
        CancellationToken ct)
    {
        await using var stream = RegularFile.OpenRead(path);
        using var hash = CreateDigest(digest);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            hash.Append(buffer.AsSpan(0, read));
        return hash.ComputeHex();
    }

    private static string NormalizeChecksum(string value, DigestSelection digest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var checksum = value.Trim().ToLowerInvariant();
        var length = digest.HexLength;
        if (checksum.Length != length || !checksum.All(char.IsAsciiHexDigit))
        {
            throw new ContentException(
                "content.invalid-hash",
                $"{digest.Algorithm.ToUpperInvariant()} must be {length} hexadecimal characters.");
        }
        return checksum;
    }

    private static string FileToken(string algorithm)
    {
        static bool Safe(char character) =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.';

        if (algorithm.Length is > 0 and <= 64 && algorithm.All(Safe))
            return algorithm;
        var token = new string(algorithm.Select(character => Safe(character) ? character : '_').ToArray());
        if (token.Length == 0)
            return "digest";
        return token.Length > 64 ? token[..64] : token;
    }

    private sealed class IncrementalHashDigest : IContentDigest
    {
        private readonly IncrementalHash _hash;

        public IncrementalHashDigest(
            string algorithm,
            int hexLength,
            HashAlgorithmName name)
        {
            Algorithm = algorithm;
            HexLength = hexLength;
            _hash = IncrementalHash.CreateHash(name);
        }

        public string Algorithm { get; }

        public int HexLength { get; }

        public void Append(ReadOnlySpan<byte> data) => _hash.AppendData(data);

        public string ComputeHex() => Convert.ToHexStringLower(_hash.GetCurrentHash());

        public void Dispose() => _hash.Dispose();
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

    /// <summary>A per-destination transfer lease. Two fetchers for the same file would otherwise
    /// unlink each other's part and one could publish the other's incomplete bytes; the lock is a
    /// separate file so a crash never leaves a half-owned content file behind.</summary>
    internal static FileStream AcquireTransferLock(string destination)
    {
        var directory = Path.Combine(Path.GetDirectoryName(destination)!, ".transfer-locks");
        Directory.CreateDirectory(directory);
        var key = AtomicFile.Sha256(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(destination)));
        try
        {
            return new FileStream(
                Path.Combine(directory, key + ".lock"),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
        }
        catch (IOException exception)
        {
            throw new ContentException(
                "content.part-busy",
                $"Another transfer owns '{destination}': {exception.Message}");
        }
    }

    /// <summary>Creates a fresh part file without following a link planted at its path. Deleting a
    /// pre-existing entry first is safe because a link is removed, never its target; a racing
    /// replacement then fails <see cref="FileMode.CreateNew"/> instead of being written through.</summary>
    private static FileStream CreatePart(string path, FileOptions options)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The create below reports the real conflict if the entry is still there.
        }

        try
        {
            return new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                options);
        }
        catch (IOException exception)
        {
            throw new ContentException(
                "content.part-busy",
                $"Download part '{path}' is not a fresh regular file: {exception.Message}");
        }
    }

    /// <summary>Opens an existing part for resume after proving it is not a link. The check and the
    /// open are separate syscalls, so a concurrent same-user replacement is still a race the caller
    /// cannot win; a link that is already there when a transfer starts is refused instead of being
    /// followed.</summary>
    private static FileStream OpenPart(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null
                || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new ContentException(
                    "content.part-busy",
                    $"Download part '{path}' is a symbolic link or reparse point.");
            }

            return new FileStream(
                path,
                FileMode.Open,
                FileAccess.ReadWrite,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous);
        }
        catch (IOException exception)
        {
            throw new ContentException(
                "content.part-busy",
                $"Download part '{path}' is in use by another transfer: {exception.Message}");
        }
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

    private readonly record struct ResumeState(
        long Length,
        string? ETag,
        string? LastModified,
        long? Total);

    private sealed record PartMetadata(
        string Url,
        string Checksum,
        string Algorithm,
        string? ETag,
        string? LastModified,
        long? Total,
        int Version);
}

/// <summary>A stable content-transfer or verification failure.</summary>
public sealed class ContentException(string code, string message) : Exception(message)
{
    /// <summary>Stable token a caller can map to its own surface.</summary>
    public string Code { get; } = code;
}
