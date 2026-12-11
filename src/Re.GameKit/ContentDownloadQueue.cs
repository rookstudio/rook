using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Re.GameKit;

/// <summary>Stable states of one durable download item.</summary>
public static class ContentDownloadStatuses
{
    /// <summary>Waiting for a run.</summary>
    public const string Queued = "queued";

    /// <summary>A run is transferring this item.</summary>
    public const string Running = "running";

    /// <summary>A person paused the item; a run must not start it until resume.</summary>
    public const string Paused = "paused";

    /// <summary>Bytes were verified at the destination.</summary>
    public const string Completed = "completed";

    /// <summary>The last attempt failed; the item is resumable.</summary>
    public const string Failed = "failed";

    /// <summary>A person cancelled the item; it is not resumed automatically.</summary>
    public const string Cancelled = "cancelled";
}

/// <summary>Stable refusal codes for the durable download queue.</summary>
public static class ContentDownloadErrorCodes
{
    /// <summary>The URL, destination or digest is not usable.</summary>
    public const string Invalid = "content.download.invalid";

    /// <summary>Two items claim one destination with different digests.</summary>
    public const string DestinationConflict = "content.download.destination-conflict";

    /// <summary>The named item does not exist.</summary>
    public const string NotFound = "content.download.not-found";

    /// <summary>The queue state file is malformed; nothing is overwritten.</summary>
    public const string StateInvalid = "content.download.state-invalid";

    /// <summary>Another process holds the queue lock.</summary>
    public const string Busy = "content.download.busy";

    /// <summary>The transfer or its digest verification failed.</summary>
    public const string TransferFailed = "content.download.transfer-failed";
}

/// <summary>A typed download queue refusal.</summary>
public sealed class ContentDownloadException(string code, string message) : Exception(message)
{
    /// <summary>The stable machine code.</summary>
    public string Code { get; } = code;
}

/// <summary>One requested transfer. The digest is required: a queue that cannot prove bytes is a
/// downloader, not an installer.</summary>
public sealed record ContentDownloadRequest(
    Uri Url,
    string Destination,
    string Sha256,
    long? ExpectedBytes = null);

/// <summary>One durable queue row. <see cref="Aliases"/> are alternate URLs for the same digest
/// and destination; they are tried in order after <see cref="Url"/>.</summary>
public sealed record ContentDownloadItem(
    string Id,
    string Url,
    string Destination,
    string Sha256,
    long? ExpectedBytes,
    string Status,
    long Downloaded,
    long? Total,
    string? Error,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    IReadOnlyList<string> Aliases);

/// <summary>Progress for one queue item. A missing total is honest; no percentage is invented.</summary>
public sealed record ContentDownloadProgress(
    string Id,
    string Stage,
    long Done,
    long? Total,
    double? Fraction);

/// <summary>A durable, single-writer download queue over <see cref="ContentFetcher"/>. The queue
/// records intent (URL, destination, digest, size), survives a process restart, and reuses the
/// fetcher's verified <c>.part</c> resume. It is an explicit CLI operation, not a daemon; a running
/// transfer is not preempted from another process, but a later <c>resume</c> continues its part.</summary>
public sealed class ContentDownloadQueue
{
    private const int StateVersion = 1;
    private const string StateName = "downloads.queue.json";
    private const string LockName = "downloads.lock";

    private static readonly JsonSerializerOptions Json = AtomicFile.JsonOptions;
    private static readonly StringComparison DestinationComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private readonly string _stateDirectory;
    private readonly ContentFetcher _fetcher;

    /// <summary>Creates a queue in one durable state directory.</summary>
    public ContentDownloadQueue(string stateDirectory, HttpClient http)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        ArgumentNullException.ThrowIfNull(http);
        _stateDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stateDirectory));
        _fetcher = new ContentFetcher(http);
    }

    /// <summary>Adds a request, deduplicating by destination and digest. A different URL for the
    /// same bytes becomes an alias; a different digest at the same destination is a refusal.</summary>
    public async Task<ContentDownloadItem> EnqueueAsync(
        ContentDownloadRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        using var handle = await AcquireAsync(ct).ConfigureAwait(false);
        var state = await ReadAsync(ct).ConfigureAwait(false);
        var items = state.Items.ToList();
        var digest = request.Sha256.ToLowerInvariant();
        var destination = Path.GetFullPath(request.Destination);
        var existing = items.FirstOrDefault(item =>
            string.Equals(item.Destination, destination, DestinationComparison));
        if (existing is not null)
        {
            if (!string.Equals(existing.Sha256, digest, StringComparison.OrdinalIgnoreCase))
            {
                throw new ContentDownloadException(
                    ContentDownloadErrorCodes.DestinationConflict,
                    $"'{destination}' is already queued for a different digest.");
            }

            var aliases = existing.Aliases.ToList();
            var url = request.Url.AbsoluteUri;
            if (!string.Equals(existing.Url, url, StringComparison.Ordinal)
                && !aliases.Contains(url, StringComparer.Ordinal))
            {
                aliases.Add(url);
            }
            var updated = existing with
            {
                Aliases = aliases,
                UpdatedUtc = DateTimeOffset.UtcNow,
                ExpectedBytes = existing.ExpectedBytes ?? request.ExpectedBytes,
            };
            items[items.IndexOf(existing)] = updated;
            await WriteAsync(state with { Items = items }, ct).ConfigureAwait(false);
            return updated;
        }

        var id = "dl-" + Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(destination + "\0" + digest)))[..16];
        var created = DateTimeOffset.UtcNow;
        var item = new ContentDownloadItem(
            id,
            request.Url.AbsoluteUri,
            destination,
            digest,
            request.ExpectedBytes,
            ContentDownloadStatuses.Queued,
            0,
            request.ExpectedBytes,
            null,
            created,
            created,
            []);
        items.Add(item);
        await WriteAsync(state with { Items = items }, ct).ConfigureAwait(false);
        return item;
    }

    /// <summary>Lists queue rows in creation order without changing them.</summary>
    public async Task<IReadOnlyList<ContentDownloadItem>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(_stateDirectory))
            return [];
        using var handle = await AcquireAsync(ct).ConfigureAwait(false);
        var state = await ReadAsync(ct).ConfigureAwait(false);
        return state.Items.OrderBy(item => item.CreatedUtc).ToArray();
    }

    /// <summary>Marks a queued item paused. A running transfer is not preempted; its final status
    /// remains paused so the next resume starts from the verified part.</summary>
    public Task<ContentDownloadItem> PauseAsync(string id, CancellationToken ct = default) =>
        SetStatusAsync(id, ContentDownloadStatuses.Paused,
            [ContentDownloadStatuses.Queued, ContentDownloadStatuses.Running], ct);

    /// <summary>Makes a paused, failed or cancelled item eligible for a run.</summary>
    public Task<ContentDownloadItem> ResumeAsync(string id, CancellationToken ct = default) =>
        SetStatusAsync(id, ContentDownloadStatuses.Queued,
            [ContentDownloadStatuses.Paused, ContentDownloadStatuses.Failed,
                ContentDownloadStatuses.Cancelled, ContentDownloadStatuses.Queued], ct);

    /// <summary>Cancels a non-completed item. A running transfer is not preempted; its final status
    /// remains cancelled.</summary>
    public Task<ContentDownloadItem> CancelAsync(string id, CancellationToken ct = default) =>
        SetStatusAsync(id, ContentDownloadStatuses.Cancelled,
            [ContentDownloadStatuses.Queued, ContentDownloadStatuses.Running,
                ContentDownloadStatuses.Paused, ContentDownloadStatuses.Failed], ct);

    /// <summary>Runs one item, or every queued item when <paramref name="id"/> is null. A failed
    /// item does not stop the rest. Progress is reported per item and never fabricates a total.</summary>
    public async Task<IReadOnlyList<ContentDownloadItem>> RunAsync(
        string? id = null,
        IProgress<ContentDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var completed = new List<ContentDownloadItem>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var item = await NextAsync(id, ct).ConfigureAwait(false);
            if (item is null)
                break;
            var result = await RunItemAsync(item, progress, ct).ConfigureAwait(false);
            completed.Add(result);
            if (id is not null)
                break;
        }
        return completed;
    }

    private async Task<ContentDownloadItem?> NextAsync(string? id, CancellationToken ct)
    {
        using var handle = await AcquireAsync(ct).ConfigureAwait(false);
        var state = await ReadAsync(ct).ConfigureAwait(false);
        var item = id is null
            ? state.Items
                .Where(candidate => candidate.Status == ContentDownloadStatuses.Queued)
                .OrderBy(candidate => candidate.CreatedUtc)
                .FirstOrDefault()
            : state.Items.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal));
        if (item is null)
        {
            if (id is not null)
            {
                throw new ContentDownloadException(
                    ContentDownloadErrorCodes.NotFound, $"No download '{id}' is queued.");
            }
            return null;
        }
        if (item.Status is not (ContentDownloadStatuses.Queued
            or ContentDownloadStatuses.Paused))
        {
            if (id is null)
                return null;
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid,
                $"Download '{id}' is {item.Status}, not queued or paused.");
        }

        var running = item with
        {
            Status = ContentDownloadStatuses.Running,
            Error = null,
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        await WriteAsync(state with
        {
            Items = state.Items.Select(candidate =>
                string.Equals(candidate.Id, id, StringComparison.Ordinal) ? running : candidate)
                .ToArray(),
        }, ct).ConfigureAwait(false);
        return running;
    }

    private async Task<ContentDownloadItem> RunItemAsync(
        ContentDownloadItem item,
        IProgress<ContentDownloadProgress>? progress,
        CancellationToken ct)
    {
        var urls = new[] { item.Url }.Concat(item.Aliases).ToArray();
        Exception? last = null;
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                progress?.Report(new ContentDownloadProgress(
                    item.Id, "download", 0, item.ExpectedBytes, null));
                var verified = await _fetcher.DownloadToAsync(
                        new ContentRequest(
                            new Uri(url),
                            Path.GetDirectoryName(item.Destination)!,
                            item.Sha256,
                            ExpectedBytes: item.ExpectedBytes,
                            Resume: true),
                        item.Destination,
                        new Progress<ContentProgress>(value => progress?.Report(
                            new ContentDownloadProgress(
                                item.Id,
                                "download",
                                value.Bytes,
                                value.Total ?? item.ExpectedBytes,
                                value.Total is { } total && total > 0
                                    ? (double)value.Bytes / total
                                    : null))),
                        ct)
                    .ConfigureAwait(false);
                return await FinishAsync(
                        item.Id,
                        ContentDownloadStatuses.Completed,
                        verified.Bytes,
                        verified.Bytes,
                        null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await FinishAsync(
                        item.Id,
                        ContentDownloadStatuses.Paused,
                        item.Downloaded,
                        item.Total,
                        "paused",
                        CancellationToken.None)
                    .ConfigureAwait(false);
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                last = exception;
            }
        }

        return await FinishAsync(
                item.Id,
                ContentDownloadStatuses.Failed,
                item.Downloaded,
                item.Total,
                last?.Message ?? "The transfer failed.",
                ct)
            .ConfigureAwait(false);
    }

    private async Task<ContentDownloadItem> FinishAsync(
        string id,
        string status,
        long downloaded,
        long? total,
        string? error,
        CancellationToken ct)
    {
        using var handle = await AcquireAsync(ct).ConfigureAwait(false);
        var state = await ReadAsync(ct).ConfigureAwait(false);
        var index = IndexOf(state.Items, id);
        if (index < 0)
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.NotFound, $"No download '{id}' is queued.");
        }

        var current = state.Items[index];
        // A pause/cancel from another process wins over every status the transfer reports: the
        // queue records the person's intent even though this process cannot preempt the socket.
        var finalStatus = current.Status is ContentDownloadStatuses.Paused
            or ContentDownloadStatuses.Cancelled
            ? current.Status
            : status;
        var updated = current with
        {
            Status = finalStatus,
            Downloaded = downloaded,
            Total = total ?? current.Total,
            Error = finalStatus == ContentDownloadStatuses.Completed ? null : error,
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        await WriteAsync(state with
        {
            Items = state.Items.Select((item, i) => i == index ? updated : item).ToArray(),
        }, ct).ConfigureAwait(false);
        return updated;
    }

    private async Task<ContentDownloadItem> SetStatusAsync(
        string id,
        string status,
        string[] allowed,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var handle = await AcquireAsync(ct).ConfigureAwait(false);
        var state = await ReadAsync(ct).ConfigureAwait(false);
        var index = IndexOf(state.Items, id);
        if (index < 0)
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.NotFound, $"No download '{id}' exists.");
        }

        var current = state.Items[index];
        if (current.Status == ContentDownloadStatuses.Completed)
            return current;
        if (!allowed.Contains(current.Status, StringComparer.Ordinal))
            return current;
        var updated = current with
        {
            Status = status,
            Error = status == ContentDownloadStatuses.Queued ? null : current.Error,
            UpdatedUtc = DateTimeOffset.UtcNow,
        };
        await WriteAsync(state with
        {
            Items = state.Items.Select((item, i) => i == index ? updated : item).ToArray(),
        }, ct).ConfigureAwait(false);
        return updated;
    }

    private static void Validate(ContentDownloadRequest request)
    {
        if (request.Url is null || !request.Url.IsAbsoluteUri
            || request.Url.Scheme is not ("https" or "http" or "file"))
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid, "The download URL must be absolute http(s) or file.");
        }
        if (string.IsNullOrWhiteSpace(request.Destination)
            || !Path.IsPathFullyQualified(request.Destination))
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid, "The destination must be an absolute path.");
        }
        if (!Regex.IsMatch(request.Sha256 ?? string.Empty, "^[0-9a-fA-F]{64}$"))
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid, "The digest must be 64 hexadecimal characters.");
        }
        if (request.ExpectedBytes is < 0)
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.Invalid, "The expected size cannot be negative.");
        }
    }

    private async Task<ContentDownloadState> ReadAsync(CancellationToken ct)
    {
        var path = Path.Combine(_stateDirectory, StateName);
        if (!File.Exists(path))
            return new ContentDownloadState(StateVersion, []);
        try
        {
            var state = await AtomicFile.ReadJsonAsync<ContentDownloadState>(path, Json, ct)
                .ConfigureAwait(false);
            if (state is null || state.Version != StateVersion || state.Items is null)
            {
                throw new JsonException("The download queue has an unsupported shape.");
            }
            // A process that died mid-transfer leaves a running row. The verified .part is still
            // usable; make the item visible to the next run instead of silently stranding it.
            return state with
            {
                Items = state.Items.Select(item =>
                        item.Status == ContentDownloadStatuses.Running
                            ? item with
                            {
                                Status = ContentDownloadStatuses.Queued,
                                Error = "interrupted",
                                UpdatedUtc = DateTimeOffset.UtcNow,
                            }
                            : item)
                    .ToArray(),
            };
        }
        catch (Exception exception) when (exception is JsonException or IOException
            or UnauthorizedAccessException)
        {
            throw new ContentDownloadException(
                ContentDownloadErrorCodes.StateInvalid,
                $"The download queue at '{path}' cannot be read: {exception.Message}");
        }
    }

    private Task WriteAsync(ContentDownloadState state, CancellationToken ct)
    {
        Directory.CreateDirectory(_stateDirectory);
        return AtomicFile.WriteJsonAsync(
            Path.Combine(_stateDirectory, StateName), state, Json, ct: ct);
    }

    private async Task<LockHandle> AcquireAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(_stateDirectory);
        var path = Path.Combine(_stateDirectory, LockName);
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new LockHandle(new FileStream(
                    path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                throw new ContentDownloadException(
                    ContentDownloadErrorCodes.Busy,
                    "Another process holds the download queue lock.");
            }
        }
    }

    private static int IndexOf(IReadOnlyList<ContentDownloadItem> items, string id)
    {
        for (var index = 0; index < items.Count; index++)
        {
            if (string.Equals(items[index].Id, id, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    private sealed record ContentDownloadState(int Version, IReadOnlyList<ContentDownloadItem> Items);

    private sealed class LockHandle(FileStream stream) : IDisposable
    {
        public void Dispose() => stream.Dispose();
    }
}

/// <summary>A stable list payload for the download surface.</summary>
public sealed record ContentDownloadList(IReadOnlyList<ContentDownloadItem> Items);
