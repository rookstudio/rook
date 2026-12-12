using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

namespace Re.GameKit;

/// <summary>Provider-neutral options for one mirror or artifact-source speed test. The source owns
/// how the ping and sample URLs are discovered; the shared tester owns the probe policy, timeout,
/// range read, header application and cache lifetime.</summary>
public sealed record ArtifactSpeedTestOptions(
    Uri PingUri,
    TimeSpan Timeout,
    long SampleBytes,
    TimeSpan CacheLifetime,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>The outcome of one speed test. A failed probe is a result, not an exception: a mirror
/// list can show it beside the others and a later refresh can retry.</summary>
public sealed record ArtifactSpeedTestResult(
    string SourceId,
    bool Available,
    long PingMilliseconds,
    double? MegabytesPerSecond,
    DateTimeOffset TestedAt,
    string? Error = null);

/// <summary>An artifact source that can describe a non-destructive speed probe. Sources without a
/// ping endpoint simply do not implement this interface.</summary>
public interface IArtifactSpeedTestSource
{
    /// <summary>The probe options, or null when this source has no speed endpoint.</summary>
    ArtifactSpeedTestOptions? SpeedTest { get; }
}

/// <summary>Probes an artifact source's ping endpoint and, when a sample is known, reads a bounded
/// range to estimate throughput. Results are cached by source and endpoint; a refresh bypasses the
/// cache. This is shared so every game gets the same timeout, range and failure semantics.</summary>
public sealed class ArtifactSpeedTester(
    HttpClient http,
    ArtifactCache? cache = null,
    TimeProvider? time = null)
{
    private const long MaximumSampleBytes = 64L * 1024 * 1024;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly ArtifactCache _cache = cache ?? new ArtifactCache(time);
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Tests one source. <paramref name="sample"/> is optional; without it only the ping
    /// is measured. A previous result inside <see cref="ArtifactSpeedTestOptions.CacheLifetime"/>
    /// is returned unless <paramref name="refresh"/> is true.</summary>
    public async Task<ArtifactSpeedTestResult> TestAsync(
        string sourceId,
        ArtifactSpeedTestOptions options,
        Uri? sample = null,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentNullException.ThrowIfNull(options);
        Validate(options, sample);

        var key = CacheKey(sourceId, options, sample);
        if (!refresh && _cache.TryGet<ArtifactSpeedTestResult>(key, out var cached))
            return cached;

        var result = await ProbeAsync(sourceId, options, sample, ct).ConfigureAwait(false);
        _cache.Set(key, result, options.CacheLifetime);
        return result;
    }

    /// <summary>Drops the cached result for one source, or every source when null.</summary>
    public void Invalidate(string? sourceId = null)
    {
        if (sourceId is not null)
        {
            _cache.RemovePrefix($"artifact-speed:{sourceId}:");
            return;
        }
        _cache.RemovePrefix("artifact-speed:");
    }

    private async Task<ArtifactSpeedTestResult> ProbeAsync(
        string sourceId,
        ArtifactSpeedTestOptions options,
        Uri? sample,
        CancellationToken ct)
    {
        var started = _time.GetUtcNow();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.Timeout);
            var stopwatch = Stopwatch.StartNew();
            var available = await PingAsync(options, timeout.Token).ConfigureAwait(false);
            var ping = stopwatch.ElapsedMilliseconds;
            if (!available)
            {
                return new ArtifactSpeedTestResult(
                    sourceId, false, ping, null, started, "The ping endpoint did not answer.");
            }

            double? speed = null;
            if (sample is not null && options.SampleBytes > 0)
            {
                stopwatch.Restart();
                var read = await ReadSampleAsync(
                    sample, options, timeout.Token).ConfigureAwait(false);
                var elapsed = stopwatch.Elapsed.TotalSeconds;
                if (read > 0 && elapsed > 0)
                    speed = read / 1024d / 1024d / elapsed;
            }

            return new ArtifactSpeedTestResult(
                sourceId, true, ping, speed, started);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ArtifactSpeedTestResult(
                sourceId, false, 0, null, started, "The speed test timed out.");
        }
        catch (Exception exception) when (exception is HttpRequestException
            or IOException or NotSupportedException or InvalidOperationException
            or ArtifactSourceException)
        {
            return new ArtifactSpeedTestResult(
                sourceId, false, 0, null, started, exception.Message);
        }
    }

    private async Task<bool> PingAsync(
        ArtifactSpeedTestOptions options,
        CancellationToken ct)
    {
        using var head = Request(HttpMethod.Head, options.PingUri, options.Headers);
        using var response = await _http.SendAsync(
            head, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return true;
        // Some APIs reject HEAD but exist; a GET with headers only proves reachability without
        // buffering the body.
        if ((int)response.StatusCode is not (400 or 405 or 422))
            return false;

        using var get = Request(HttpMethod.Get, options.PingUri, options.Headers);
        using var fallback = await _http.SendAsync(
            get, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        return fallback.IsSuccessStatusCode;
    }

    private async Task<long> ReadSampleAsync(
        Uri sample,
        ArtifactSpeedTestOptions options,
        CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, sample, options.Headers);
        request.Headers.Range = new RangeHeaderValue(0, options.SampleBytes - 1);
        using var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.PartialContent)
            return 0;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[81920];
        long total = 0;
        while (total < options.SampleBytes)
        {
            var wanted = (int)Math.Min(buffer.Length, options.SampleBytes - total);
            var read = await stream.ReadAsync(buffer.AsMemory(0, wanted), ct).ConfigureAwait(false);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static HttpRequestMessage Request(
        HttpMethod method,
        Uri uri,
        IReadOnlyDictionary<string, string>? headers)
    {
        var request = new HttpRequestMessage(method, uri);
        if (headers is null)
            return request;
        foreach (var header in headers)
        {
            if (!request.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                request.Dispose();
                throw new ArtifactSourceException(
                    $"Speed-test header '{header.Key}' cannot be applied to a request.");
            }
        }
        return request;
    }

    private static void Validate(ArtifactSpeedTestOptions options, Uri? sample)
    {
        if (!options.PingUri.IsAbsoluteUri)
            throw new ArtifactSourceException("A speed-test ping URI must be absolute.");
        ArtifactPolicy.Validate(
            new ArtifactBuild("speed-test", null, null, options.PingUri), requireDownload: true);
        if (sample is not null)
        {
            ArtifactPolicy.Validate(
                new ArtifactBuild("speed-test", null, null, sample), requireDownload: true);
        }
        if (options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromMinutes(1))
            throw new ArtifactSourceException(
                "A speed-test timeout must be positive and no longer than one minute.");
        if (options.SampleBytes < 0 || options.SampleBytes > MaximumSampleBytes)
            throw new ArtifactSourceException(
                $"A speed-test sample must be between 0 and {MaximumSampleBytes} bytes.");
    }

    private static string CacheKey(
        string sourceId,
        ArtifactSpeedTestOptions options,
        Uri? sample) =>
        $"artifact-speed:{sourceId}:{options.PingUri.AbsoluteUri}:"
        + $"{sample?.AbsoluteUri ?? "none"}:"
        + options.SampleBytes.ToString(CultureInfo.InvariantCulture);
}
