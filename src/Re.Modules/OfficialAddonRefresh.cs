using System.Net;
using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Modules;

/// <summary>Deployment configuration names for the official add-on refresh workflow. The channel
/// selects the cache directory; a local signed snapshot path wins over a URL. The default source
/// is the official registry branch's per-RID feed
/// <c>official-addons/&lt;channel&gt;/&lt;rid&gt;/inventory.v1.json</c> for this host's RID. Nothing
/// here grants authority: every fetched snapshot must verify under the update anchors and pass
/// the cache watermark and host RID/contract checks.</summary>
internal static class OfficialAddonEnvironment
{
    internal const string ChannelVariable = "RL_OFFICIAL_ADDONS_CHANNEL";
    internal const string UrlVariable = "RL_OFFICIAL_ADDONS_URL";
    internal const string InventoryPathVariable = "RL_OFFICIAL_ADDONS_INVENTORY";
    internal const string DefaultSourceBase =
        "https://raw.githubusercontent.com/rookstudio/rook-registry/registry/official-addons";

    internal static string DefaultInventoryUrl(string channel, string rid)
    {
        if (!OfficialAddonInventory.IsChannel(channel))
            throw new ArgumentException($"Channel '{channel}' is not a canonical channel token.", nameof(channel));
        if (!OfficialAddonInventory.IsRid(rid))
            throw new ArgumentException($"RID '{rid}' is not a canonical path-safe RID token.", nameof(rid));
        return $"{DefaultSourceBase}/{channel}/{rid}/{OfficialAddonInventory.FileName}";
    }
}

internal sealed record OfficialAddonRefreshResult(
    bool Success,
    OfficialAddonInventory? Inventory,
    bool Updated,
    string? Error);

/// <summary>A callable seam that refreshes the official add-on snapshot and promotes it into the
/// durable trust cache after update-key verification and monotonic watermark acceptance. A
/// deployment may invoke it from registry sync; startup never fetches. Implementations serialize
/// concurrent calls.</summary>
internal interface IOfficialAddonRefresh
{
    Task<OfficialAddonRefreshResult> RefreshAsync(CancellationToken ct = default);
}

/// <summary>Single-flight refresh over a local snapshot or HTTPS feed. Concurrent calls serialize
/// through one gate; acceptance then takes the cache's cross-process lock and watermark. A failed
/// fetch or verification leaves the previously accepted cache untouched.</summary>
internal sealed class OfficialAddonRefreshService : IOfficialAddonRefresh, IDisposable
{
    private const int MaximumRedirects = 5;
    private static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(20);
    private static readonly HttpClient SharedHttp = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    });

    private readonly string _dataRoot;
    private readonly string _channel;
    private readonly string _source;
    private readonly string _expectedRid;
    private readonly int _expectedContractVersion;
    private readonly IReadOnlySet<string>? _reservedIds;
    private readonly IReadOnlyList<ECDsa> _anchors;
    private readonly string? _anchorError;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    internal OfficialAddonRefreshService(
        string dataRoot,
        string channel,
        string source,
        string expectedRid,
        int expectedContractVersion,
        IReadOnlySet<string>? reservedIds,
        IReadOnlyList<ECDsa> anchors,
        string? anchorError = null,
        HttpClient? http = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedRid);
        ArgumentNullException.ThrowIfNull(anchors);
        _dataRoot = Path.GetFullPath(dataRoot);
        _channel = channel;
        _source = source;
        _expectedRid = expectedRid;
        _expectedContractVersion = expectedContractVersion;
        _reservedIds = reservedIds;
        _anchors = anchors;
        _anchorError = anchorError;
        _http = http ?? SharedHttp;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<OfficialAddonRefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_anchorError))
                return new OfficialAddonRefreshResult(false, null, false, _anchorError);
            if (_anchors.Count == 0)
            {
                return new OfficialAddonRefreshResult(
                    false,
                    null,
                    false,
                    "No update trust anchor is configured for official add-on refresh.");
            }

            byte[] snapshot;
            byte[]? primary;
            byte[]? next;
            try
            {
                var fetched = await FetchAsync(ct).ConfigureAwait(false);
                if (fetched.Error is not null)
                    return new OfficialAddonRefreshResult(false, null, false, fetched.Error);
                snapshot = fetched.Snapshot!;
                primary = fetched.Primary;
                next = fetched.Next;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or HttpRequestException
                or InvalidOperationException
                or ArgumentException
                or FormatException
                or TimeoutException
                or TaskCanceledException
                or OperationCanceledException)
            {
                return new OfficialAddonRefreshResult(
                    false,
                    null,
                    false,
                    $"Official add-on snapshot could not be fetched: {exception.Message}");
            }

            var accepted = OfficialAddonCache.Accept(
                _dataRoot,
                _channel,
                snapshot,
                primary,
                next,
                _expectedRid,
                _expectedContractVersion,
                _reservedIds,
                _anchors,
                _clock());
            return new OfficialAddonRefreshResult(
                accepted.Success,
                accepted.Inventory,
                accepted.Updated,
                accepted.Error);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<(byte[]? Snapshot, byte[]? Primary, byte[]? Next, string? Error)> FetchAsync(
        CancellationToken ct)
    {
        var uri = TryAbsoluteUri(_source);
        if (uri is null || uri.IsFile)
        {
            var path = uri?.IsFile == true ? uri.LocalPath : _source;
            try
            {
                path = Path.GetFullPath(path);
                if (!File.Exists(path))
                    return (null, null, null, $"Official add-on snapshot '{path}' does not exist.");
                var snapshot = RegularFile.ReadAllBytes(
                    path,
                    OfficialAddonInventory.MaximumInventoryBytes);
                var primary = TryReadOptionalLocal(path + OfficialAddonInventory.SignatureSuffix);
                var next = TryReadOptionalLocal(path + OfficialAddonInventory.NextSignatureSuffix);
                return (snapshot, primary, next, null);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
            {
                return (
                    null,
                    null,
                    null,
                    $"Official add-on snapshot '{path}' could not be read: {exception.Message}");
            }
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return (
                null,
                null,
                null,
                $"Official add-on snapshot source '{_source}' uses unsupported scheme '{uri.Scheme}'; "
                + "remote snapshots require https.");
        }

        var snapshotResult = await FetchResourceAsync(
            uri,
            OfficialAddonInventory.MaximumInventoryBytes,
            required: true,
            ct).ConfigureAwait(false);
        if (snapshotResult.Error is not null || snapshotResult.Bytes is null)
        {
            return (
                null,
                null,
                null,
                snapshotResult.Error ?? "Official add-on snapshot response was empty.");
        }
        var primaryUrl = new Uri(uri.AbsoluteUri + OfficialAddonInventory.SignatureSuffix);
        var nextUrl = new Uri(uri.AbsoluteUri + OfficialAddonInventory.NextSignatureSuffix);
        var primaryResult = await FetchResourceAsync(
            primaryUrl,
            OfficialAddonInventory.MaximumSignatureBytes,
            required: false,
            ct).ConfigureAwait(false);
        if (primaryResult.Error is not null)
            return (null, null, null, primaryResult.Error);
        var nextResult = await FetchResourceAsync(
            nextUrl,
            OfficialAddonInventory.MaximumSignatureBytes,
            required: false,
            ct).ConfigureAwait(false);
        if (nextResult.Error is not null)
            return (null, null, null, nextResult.Error);
        return (snapshotResult.Bytes, primaryResult.Bytes, nextResult.Bytes, null);
    }

    private static byte[]? TryReadOptionalLocal(string path)
    {
        if (!File.Exists(path))
            return null;
        var info = new FileInfo(path);
        if (info.Length < 0 || info.Length > OfficialAddonInventory.MaximumSignatureBytes)
            throw new IOException(
                $"signature '{path}' exceeds the {OfficialAddonInventory.MaximumSignatureBytes}-byte bound.");
        return RegularFile.ReadAllBytes(path, OfficialAddonInventory.MaximumSignatureBytes);
    }

    private async Task<(byte[]? Bytes, string? Error)> FetchResourceAsync(
        Uri source,
        long maximumBytes,
        bool required,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(FetchTimeout);
        var current = source;
        for (var redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            using var response = await _http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Redirect
                or HttpStatusCode.RedirectMethod
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect)
            {
                var location = response.Headers.Location;
                if (location is null)
                {
                    if (response.Headers.TryGetValues("Location", out var rawLocations))
                    {
                        var raw = rawLocations.FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            return (
                                null,
                                $"Official add-on source '{current}' returned an invalid redirect Location "
                                + $"'{raw}'.");
                        }
                    }
                    return (
                        null,
                        $"Official add-on source '{current}' returned HTTP {(int)response.StatusCode} "
                        + "without a Location.");
                }
                if (redirects >= MaximumRedirects)
                    return (null, $"Official add-on source '{current}' exceeded {MaximumRedirects} redirects.");
                try
                {
                    current = new Uri(current, location);
                }
                catch (Exception exception) when (exception is UriFormatException
                    or FormatException
                    or ArgumentException)
                {
                    return (
                        null,
                        $"Official add-on source '{current}' returned an invalid redirect Location "
                        + $"'{location}': {exception.Message}");
                }
                if (!string.Equals(current.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    return (
                        null,
                        $"Official add-on source redirect points to insecure '{current}'.");
                }
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotFound && !required)
                return (null, null);
            if (!response.IsSuccessStatusCode)
            {
                return (
                    null,
                    $"Official add-on source '{current}' returned HTTP {(int)response.StatusCode}.");
            }
            if (response.Content.Headers.ContentLength is { } length && length > maximumBytes)
            {
                return (
                    null,
                    $"Official add-on source '{current}' is {length} bytes; the limit is {maximumBytes}.");
            }
            await using var stream = await response.Content
                .ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maximumBytes)
                {
                    return (
                        null,
                        $"Official add-on source '{current}' exceeds the {maximumBytes}-byte bound.");
                }
                buffer.Write(chunk, 0, read);
            }
            return (buffer.ToArray(), null);
        }
    }

    private static Uri? TryAbsoluteUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return null;
        // A Windows drive path parses as a one-letter scheme and stays a local path.
        return uri.Scheme.Length > 1 ? uri : null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _gate.Dispose();
    }
}
