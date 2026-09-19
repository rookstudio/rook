using System.Security.Cryptography;
using System.Text.Json;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>Reads the asset index a version points at, at plan time, because the plan cannot be
/// written without it: every asset object is a step of its own, and the index is the only list of
/// them.
///
/// <para>The index is verified against the digest the version manifest published for it before
/// one promise is derived from it, for the same reason the version JSON is: a promise made from
/// an index nobody checked would be a confident promise about the wrong bytes, and the platform
/// would then hold the world to it.</para>
///
/// <para>It is also cached, under the digest the publisher named it by. A version's index is
/// immutable - a changed index is a changed digest and therefore a different file - so a hit can
/// never be stale, and the cached bytes are verified on the way out exactly as fetched bytes are.
/// The point is not speed: planning is on the path of every apply <em>and</em> of the launch
/// preflight, and a launcher that cannot tell whether a game is installed without reaching Mojang
/// is a launcher that cannot start an installed game on a train.</para></summary>
internal sealed class AssetIndexReader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;
    private readonly string? _cache;

    /// <summary>Creates a reader over <paramref name="http"/>, which it does not own.</summary>
    /// <param name="http">The transport for the plan-time read.</param>
    /// <param name="cache">Where to keep indexes between processes; null reads every time.</param>
    public AssetIndexReader(HttpClient http, string? cache = null)
    {
        _http = http;
        _cache = cache;
    }

    /// <summary>Returns the digest and exact size of every object <paramref name="index"/> lists,
    /// once each and in a fixed order, so planning the same version twice yields the same plan.</summary>
    public async Task<IReadOnlyList<AssetObject>> ReadAsync(
        AssetEntry index, CancellationToken ct)
    {
        var bytes = await CachedAsync(index, ct) ?? await FetchedAsync(index, ct);
        if (bytes.LongLength != index.Size)
            throw new InvalidOperationException(
                $"asset index '{index.Id}' contains {bytes.LongLength} bytes while its manifest "
                + $"published {index.Size}");
        var actual = Convert.ToHexStringLower(SHA1.HashData(bytes));

        if (!string.Equals(actual, index.Sha1, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"asset index '{index.Id}' hashed to {actual} while the version manifest published "
                + $"{index.Sha1}, so nothing derived from it can be promised");

        AssetIndexBodyJson? body;
        try
        {
            body = JsonSerializer.Deserialize<AssetIndexBodyJson>(bytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"asset index '{index.Id}' is not the shape expected", ex);
        }

        if (body?.Objects is null)
            throw new InvalidOperationException($"asset index '{index.Id}' listed no objects");

        // Many names share one object: the index maps a name to content, and it is the content that
        // gets a step. A sorted dictionary collapses duplicates, detects contradictions and fixes the
        // order in one move.
        var objects = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, entry) in body.Objects)
        {
            // Hex SHA-1 is 40 characters, and the whole layout is derived from it: the first two
            // characters name the directory. Refused rather than skipped - an asset the game asks
            // for and the install does not have is a broken install, not a smaller one.
            if (entry.Hash is not { Length: 40 })
                throw new InvalidOperationException(
                    $"asset '{name}' in index '{index.Id}' published no SHA-1 to address it by");
            if (entry.Size is not { } publishedSize || publishedSize < 0)
                throw new InvalidOperationException(
                    $"asset '{name}' in index '{index.Id}' published no valid byte size");

            var digest = entry.Hash.ToLowerInvariant();
            if (objects.TryGetValue(digest, out var size) && size != publishedSize)
                throw new InvalidOperationException(
                    $"asset index '{index.Id}' published object {digest} as both {size} and "
                    + $"{publishedSize} bytes");
            objects[digest] = publishedSize;
        }

        return objects.Select(pair => new AssetObject(pair.Key, pair.Value)).ToList();
    }

    /// <summary>The cached body, or null when there is no cache, no hit, or an unreadable one. A
    /// cache that cannot be read is a cache miss and never an error: nothing here is authoritative,
    /// and the digest check downstream is what makes that safe.</summary>
    private async Task<byte[]?> CachedAsync(AssetEntry index, CancellationToken ct)
    {
        if (Path(index) is not { } path)
            return null;

        try
        {
            return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The published body, read from the declared host and written to the cache. The same
    /// ungoverned plan-time read the manifests are, confined to a declared host.</summary>
    private async Task<byte[]> FetchedAsync(AssetEntry index, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            Layout.Declared(index.Url), HttpCompletionOption.ResponseHeadersRead, ct);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"asset index '{index.Id}' answered {(int)response.StatusCode} at {index.Url}");
        if (index.Size < 0)
            throw new InvalidOperationException(
                $"asset index '{index.Id}' published invalid size {index.Size}");
        if (response.Content.Headers.ContentLength is { } announced && announced != index.Size)
            throw new InvalidOperationException(
                $"asset index '{index.Id}' announced {announced} bytes while its manifest published "
                + $"{index.Size}");

        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream(index.Size <= int.MaxValue ? (int)index.Size : 0);
        await CopyExactAsync(body, buffer, index.Size, index, ct);
        var bytes = buffer.ToArray();

        if (Path(index) is { } path)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);

                // Written beside and moved over: a reader in another process sees either the whole
                // index or none of it, never the half a crash left behind.
                var partial = path + ".partial";
                await File.WriteAllBytesAsync(partial, bytes, ct);
                File.Move(partial, path, overwrite: true);
            }
            catch (IOException)
            {
                // A cache that could not be written is a cache that will miss next time.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return bytes;
    }

    private static async Task CopyExactAsync(
        Stream body, Stream sink, long exactBytes, AssetEntry index, CancellationToken ct)
    {
        var bytes = new byte[81920];
        long copied = 0;
        while (copied < exactBytes)
        {
            var wanted = (int)Math.Min(bytes.Length, exactBytes - copied);
            var read = await body.ReadAsync(bytes.AsMemory(0, wanted), ct);
            if (read == 0)
                throw new InvalidOperationException(
                    $"asset index '{index.Id}' ended after {copied} bytes while its manifest "
                    + $"published {exactBytes}");
            await sink.WriteAsync(bytes.AsMemory(0, read), ct);
            copied += read;
        }

        if (await body.ReadAsync(bytes.AsMemory(0, 1), ct) != 0)
            throw new InvalidOperationException(
                $"asset index '{index.Id}' exceeded its published {exactBytes} bytes");
    }

    /// <summary>Where an index is kept: under the digest that names it, so a hit is a hit on
    /// exactly the bytes the manifest asked for and a new index is a new file rather than an
    /// invalidation anyone has to remember to perform.</summary>
    private string? Path(AssetEntry index) =>
        _cache is null || index.Sha1 is not { Length: 40 } sha1
            ? null
            : System.IO.Path.Combine(_cache, "asset-index", sha1.ToLowerInvariant() + ".json");

    /// <summary>One content-addressed asset and the exact size its index publishes.</summary>
    internal readonly record struct AssetObject(string Digest, long Size);
}
