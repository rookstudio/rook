using System.Globalization;
using System.Text.Json;

namespace Re.Eco.Terraria;

/// <summary>The public tModLoader catalog used for name resolution, dependency discovery and
/// search. It is metadata only: downloads still go through the Steam client, so no credential,
/// Steam Web API key or third-party file host is involved.</summary>
public sealed class TerrariaModCatalog
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(6);
    private const long MaxResponseBytes = 64L * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly SemaphoreSlim _listGate = new(1, 1);

    /// <summary>Creates a catalog over the launcher's shared HTTP client.</summary>
    public TerrariaModCatalog(HttpClient http, string cacheDirectory)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        _cacheDirectory = cacheDirectory;
    }

    /// <summary>The public mirror's versioned base address.</summary>
    public string BaseAddress { get; init; } = "https://tmlapis.le0n.dev/1.4";

    /// <summary>Resolves a Workshop id or internal mod name. Returns null when the catalog has no
    /// such item.</summary>
    public async Task<TerrariaModInfo?> FindAsync(string idOrName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idOrName);
        var query = idOrName.Trim();
        var path = ulong.TryParse(query, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? $"mod/{query}"
            : $"mod/{Uri.EscapeDataString(query)}";
        try
        {
            using var response = await _http.GetAsync(
                $"{BaseAddress.TrimEnd('/')}/{path}",
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            var bytes = await ReadBoundedAsync(response.Content, MaxResponseBytes, ct)
                .ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            return Parse(document.RootElement);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException
            or JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Searches the public list, using a six-hour cache because the list is tens of
    /// megabytes. A stale cache is better than no results when the mirror is down.</summary>
    public async Task<IReadOnlyList<TerrariaModInfo>> SearchAsync(
        string query,
        int limit,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var all = await AllAsync(ct).ConfigureAwait(false);
        var needle = query.Trim();
        return all
            .Where(mod => mod.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase)
                || mod.InternalName.Contains(needle, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(mod =>
                mod.InternalName.StartsWith(needle, StringComparison.OrdinalIgnoreCase)
                || mod.DisplayName.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
            .ThenBy(mod => mod.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 1, 100))
            .ToArray();
    }

    /// <summary>Returns the full public catalog, refreshing the cache when it is older than six
    /// hours.</summary>
    public async Task<IReadOnlyList<TerrariaModInfo>> AllAsync(CancellationToken ct)
    {
        await _listGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var cache = Path.Combine(_cacheDirectory, "mods.json");
            var fresh = File.Exists(cache)
                && DateTimeOffset.UtcNow - File.GetLastWriteTimeUtc(cache)
                <= CacheLifetime;
            if (!fresh)
            {
                try
                {
                    using var response = await _http.GetAsync(
                        $"{BaseAddress.TrimEnd('/')}/list",
                        HttpCompletionOption.ResponseHeadersRead,
                        ct).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var bytes = await ReadBoundedAsync(response.Content, MaxResponseBytes, ct)
                        .ConfigureAwait(false);
                    using var parsed = JsonDocument.Parse(bytes);
                    if (parsed.RootElement.ValueKind != JsonValueKind.Array)
                        throw new JsonException("The mod list is not an array.");
                    Directory.CreateDirectory(_cacheDirectory);
                    var temporary = cache + ".tmp";
                    await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
                    File.Move(temporary, cache, overwrite: true);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (!File.Exists(cache))
                        throw;
                }
                catch (Exception exception) when (exception is HttpRequestException
                    or JsonException or IOException)
                {
                    if (!File.Exists(cache))
                        throw;
                }
            }

            if (!File.Exists(cache))
                return [];
            var content = await File.ReadAllBytesAsync(cache, ct).ConfigureAwait(false);
            using var document = JsonDocument.Parse(content);
            var mods = new List<TerrariaModInfo>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (Parse(item) is { } mod)
                    mods.Add(mod);
            }
            return mods;
        }
        finally
        {
            _listGate.Release();
        }
    }

    /// <summary>Resolves one item and its transitive internal-name references. Duplicate cycles
    /// collapse by internal name. Unresolved references are returned as warnings rather than
    /// silently omitted.</summary>
    public async Task<(IReadOnlyList<TerrariaModInfo> Mods, IReadOnlyList<string> Warnings)>
        ResolveClosureAsync(string idOrName, CancellationToken ct)
    {
        var result = new List<TerrariaModInfo>();
        var warnings = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        pending.Enqueue(idOrName);
        while (pending.Count > 0 && result.Count < 64)
        {
            var current = pending.Dequeue();
            if (!seen.Add(current))
                continue;
            var info = await FindAsync(current, ct).ConfigureAwait(false);
            if (info is null)
            {
                warnings.Add($"Could not resolve mod '{current}'.");
                continue;
            }
            if (result.Any(existing => string.Equals(
                existing.InternalName, info.InternalName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            result.Add(info);
            foreach (var reference in info.References)
                pending.Enqueue(reference);
        }
        if (pending.Count > 0)
            warnings.Add("Dependency closure was capped at 64 mods.");
        return (result, warnings);
    }

    private static TerrariaModInfo? Parse(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        var id = UInt64(item, "mod_id");
        var internalName = String(item, "internal_name");
        if (id is null || string.IsNullOrWhiteSpace(internalName))
            return null;

        var display = String(item, "display_name") ?? internalName!;
        var version = String(item, "version") ?? VersionFromArray(item) ?? "unknown";
        var references = (String(item, "mod_references") ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new TerrariaModInfo(id.Value, internalName!, display, version, references);
    }

    private static string? VersionFromArray(JsonElement item)
    {
        if (!item.TryGetProperty("versions", out var versions)
            || versions.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        return versions.EnumerateArray()
            .Select(version => String(version, "mod_version"))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static string? String(JsonElement item, string name) =>
        item.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static ulong? UInt64(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var property))
            return null;
        return property.ValueKind switch
        {
            JsonValueKind.Number when property.TryGetUInt64(out var number) => number,
            JsonValueKind.String when ulong.TryParse(
                property.GetString(), NumberStyles.None, CultureInfo.InvariantCulture,
                out var number) => number,
            _ => null,
        };
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        long maxBytes,
        CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 and var length
            && length > maxBytes)
        {
            throw new HttpRequestException(
                $"The catalog response exceeds {maxBytes} bytes.");
        }

        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
            if (read == 0)
                break;
            if (buffer.Length + read > maxBytes)
                throw new HttpRequestException(
                    $"The catalog response exceeds {maxBytes} bytes.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
