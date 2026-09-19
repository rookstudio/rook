using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Re.Platform.Local.Metadata;

/// <summary>An atomic, restart-safe cache for bounded metadata response bodies.</summary>
public sealed class LocalMetadataCache
{
    private const int SchemaVersion = 1;
    private const int CopyBufferSize = 64 * 1024;
    private readonly string _root;
    private readonly long _maxBodyBytes;
    private readonly TimeProvider _clock;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Creates a cache rooted at <paramref name="root"/>.</summary>
    public LocalMetadataCache(
        string root,
        long maxBodyBytes = 16 * 1024 * 1024,
        TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBodyBytes, 1);
        _root = Path.GetFullPath(root);
        _maxBodyBytes = maxBodyBytes;
        _clock = clock ?? TimeProvider.System;
        Directory.CreateDirectory(_root);
    }

    /// <summary>Reads cache-root presence and readability at <paramref name="root"/> without
    /// constructing the cache, creating the directory, or reading any entry. A doctor calls this to
    /// classify the rebuildable cache without the directory-creating side effect of the
    /// constructor.</summary>
    public static MetadataCacheRootHealth InspectHealth(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            return MetadataCacheRootHealth.Absent;

        try
        {
            // Enumeration touches the directory listing, not any entry body: enough to prove the
            // root is readable without reading, hashing, or validating a cached response.
            using var enumerator = Directory
                .EnumerateFileSystemEntries(fullRoot).GetEnumerator();
            enumerator.MoveNext();
            return MetadataCacheRootHealth.Ok;
        }
        catch (IOException)
        {
            return MetadataCacheRootHealth.Unreadable;
        }
        catch (UnauthorizedAccessException)
        {
            return MetadataCacheRootHealth.Unreadable;
        }
    }

    /// <summary>Commits one exactly bounded entry by atomic replacement.</summary>
    public async Task WriteAsync(
        Uri address,
        Stream body,
        long exactSize,
        TimeSpan freshness,
        bool verified,
        CancellationToken ct = default)
    {
        ValidateAddress(address);
        ArgumentNullException.ThrowIfNull(body);
        ArgumentOutOfRangeException.ThrowIfNegative(exactSize);
        if (exactSize > _maxBodyBytes)
            throw new MetadataCacheException("Metadata body exceeds the configured cache limit.");
        if (freshness < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(freshness));

        var destination = EntryPath(address);
        var temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        byte[] digest;
        try
        {
            digest = await CopyExactlyAsync(body, temporary, exactSize, ct).ConfigureAwait(false);
            var storedAt = _clock.GetUtcNow();
            var digestHex = Convert.ToHexStringLower(digest);
            var bodyFile = Path.GetFileName(destination) + "." + digestHex + ".body";
            var document = new CacheDocument(
                SchemaVersion,
                CanonicalAddress(address),
                exactSize,
                digestHex,
                storedAt,
                storedAt.Add(freshness),
                verified,
                bodyFile);
            await CommitAsync(destination, temporary, document, ct).ConfigureAwait(false);
        }
        catch
        {
            DeleteIfExists(temporary);
            DeleteIfExists(temporary + ".body");
            throw;
        }
    }

    /// <summary>Reads an entry under an explicit freshness policy, or returns null when absent.</summary>
    public async Task<MetadataCacheEntry?> ReadAsync(
        Uri address,
        MetadataCacheReadPolicy policy = MetadataCacheReadPolicy.FreshOnly,
        CancellationToken ct = default)
    {
        ValidateAddress(address);
        if (!Enum.IsDefined(policy))
            throw new ArgumentOutOfRangeException(nameof(policy));

        var metadataPath = EntryPath(address);
        if (!File.Exists(metadataPath))
            return null;

        CacheDocument document;
        try
        {
            await using var metadata = OpenReadNoShare(metadataPath);
            document = await JsonSerializer.DeserializeAsync<CacheDocument>(metadata, _json, ct)
                .ConfigureAwait(false)
                ?? throw Corrupt();
        }
        catch (JsonException exception)
        {
            throw Corrupt(exception);
        }

        ValidateDocument(document, address, metadataPath);
        var stale = _clock.GetUtcNow() > document.FreshUntilUtc;
        if (stale && (policy != MetadataCacheReadPolicy.AllowVerifiedStale || !document.Verified))
            return null;

        var bodyPath = Path.Combine(_root, document.BodyFile);
        byte[] body;
        try
        {
            await using var source = OpenReadNoShare(bodyPath);
            body = await ReadExactlyAsync(source, document.ExactSize, ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException exception)
        {
            throw Corrupt(exception);
        }

        var actual = Convert.ToHexStringLower(SHA256.HashData(body));
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actual),
                Encoding.ASCII.GetBytes(document.BodySha256)))
            throw Corrupt();

        return new MetadataCacheEntry
        {
            Body = body,
            StoredAtUtc = document.StoredAtUtc,
            FreshUntilUtc = document.FreshUntilUtc,
            Verified = document.Verified,
            IsStale = stale,
            BodySha256 = document.BodySha256,
        };
    }

    private async Task<byte[]> CopyExactlyAsync(
        Stream input,
        string temporary,
        long exactSize,
        CancellationToken ct)
    {
        await using var output = new FileStream(
            temporary + ".body",
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            CopyBufferSize,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(CopyBufferSize);
        try
        {
            long copied = 0;
            while (copied < exactSize)
            {
                var requested = (int)Math.Min(buffer.Length, exactSize - copied);
                var read = await input.ReadAsync(buffer.AsMemory(0, requested), ct).ConfigureAwait(false);
                if (read == 0)
                    throw new MetadataCacheException("Metadata body ended before its declared size.");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                copied += read;
            }

            var extra = new byte[1];
            if (await input.ReadAsync(extra, ct).ConfigureAwait(false) != 0)
                throw new MetadataCacheException("Metadata body exceeded its declared size.");
            await output.FlushAsync(ct).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task CommitAsync(
        string destination,
        string temporary,
        CacheDocument document,
        CancellationToken ct)
    {
        await using (var metadata = new FileStream(
                         temporary,
                         FileMode.CreateNew,
                         FileAccess.Write,
                         FileShare.None,
                         4096,
                         FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(metadata, document, _json, ct).ConfigureAwait(false);
            await metadata.FlushAsync(ct).ConfigureAwait(false);
            metadata.Flush(flushToDisk: true);
        }

        var finalBody = Path.Combine(_root, document.BodyFile);
        File.Move(temporary + ".body", finalBody);
        try
        {
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            DeleteIfExists(finalBody);
            throw;
        }
    }

    private async Task<byte[]> ReadExactlyAsync(Stream source, long exactSize, CancellationToken ct)
    {
        if (exactSize < 0 || exactSize > _maxBodyBytes || exactSize > int.MaxValue)
            throw Corrupt();
        var bytes = new byte[(int)exactSize];
        var offset = 0;
        while (offset < bytes.Length)
        {
            var read = await source.ReadAsync(bytes.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0)
                throw Corrupt();
            offset += read;
        }
        if (source.ReadByte() != -1)
            throw Corrupt();
        return bytes;
    }

    private void ValidateDocument(CacheDocument document, Uri address, string metadataPath)
    {
        if (document.SchemaVersion != SchemaVersion
            || !string.Equals(document.Address, CanonicalAddress(address), StringComparison.Ordinal)
            || document.ExactSize < 0
            || document.ExactSize > _maxBodyBytes
            || document.BodySha256.Length != 64
            || document.BodySha256.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
            || document.FreshUntilUtc < document.StoredAtUtc
            || document.BodyFile != Path.GetFileName(document.BodyFile)
            || !document.BodyFile.StartsWith(Path.GetFileName(metadataPath) + ".", StringComparison.Ordinal)
            || !document.BodyFile.EndsWith("." + document.BodySha256 + ".body", StringComparison.Ordinal))
            throw Corrupt();
    }

    private string EntryPath(Uri address)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(CanonicalAddress(address)));
        return Path.Combine(_root, Convert.ToHexStringLower(key) + ".json");
    }

    private static string CanonicalAddress(Uri address) => address.AbsoluteUri;

    private static void ValidateAddress(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(address.UserInfo))
            throw new ArgumentException("Metadata cache keys must be absolute HTTPS addresses without user information.", nameof(address));
    }

    private static FileStream OpenReadNoShare(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);

    private static void DeleteIfExists(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static MetadataCacheException Corrupt(Exception? inner = null) =>
        new("The metadata cache entry is corrupt or incomplete.", inner);

    private sealed record CacheDocument(
        int SchemaVersion,
        string Address,
        long ExactSize,
        string BodySha256,
        DateTimeOffset StoredAtUtc,
        DateTimeOffset FreshUntilUtc,
        bool Verified,
        string BodyFile);
}

/// <summary>Indicates an incomplete, corrupt, or incorrectly bounded cache entry.</summary>
public sealed class MetadataCacheException : IOException
{
    /// <summary>Creates a sanitized cache failure.</summary>
    public MetadataCacheException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
