using System.Globalization;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Digests;

namespace Re.GameKit;

/// <summary>The digest names a known-file entry or blob transfer may carry. SHA-256 is the platform
/// ownership proof; MD5, xxHash3 and Blake2b-256 exist for provider protocols and catalogs that
/// publish those identifiers. Blake2b-256 is a protocol-required content digest, not the platform
/// ownership proof; a match is evidence from the named algorithm, never a promotion of a weaker
/// digest to a security boundary.</summary>
public static class ContentHashAlgorithms
{
    /// <summary>The platform ownership digest.</summary>
    public const string Sha256 = "sha256";

    /// <summary>A provider legacy digest; useful for catalog matching, not for trust.</summary>
    public const string Md5 = "md5";

    /// <summary>A fast provider digest for large catalogs.</summary>
    public const string XxHash3 = "xxhash3";

    /// <summary>A protocol-required 256-bit Blake2b digest; not the platform ownership proof.</summary>
    public const string Blake2b256 = "blake2b-256";
}

/// <summary>One incremental content digest. The implementation owns the streaming state and
/// returns lowercase hexadecimal text from <see cref="ComputeHex"/>.</summary>
public interface IContentDigest : IDisposable
{
    /// <summary>The normalized algorithm token.</summary>
    string Algorithm { get; }

    /// <summary>Number of hexadecimal characters the digest text contains.</summary>
    int HexLength { get; }

    /// <summary>Feeds more bytes into the digest.</summary>
    void Append(ReadOnlySpan<byte> data);

    /// <summary>Returns the current digest as lowercase hexadecimal text.</summary>
    string ComputeHex();
}

/// <summary>Creates incremental digests for the content hashing algorithms and reports their
/// hexadecimal lengths.</summary>
public static class ContentDigests
{
    /// <summary>Validates and normalizes one algorithm token. Unknown algorithms are refused.</summary>
    public static string Normalize(string algorithm) =>
        algorithm?.Trim().ToLowerInvariant() switch
        {
            ContentHashAlgorithms.Sha256 => ContentHashAlgorithms.Sha256,
            ContentHashAlgorithms.Md5 => ContentHashAlgorithms.Md5,
            ContentHashAlgorithms.XxHash3 => ContentHashAlgorithms.XxHash3,
            ContentHashAlgorithms.Blake2b256 => ContentHashAlgorithms.Blake2b256,
            _ => throw new ArgumentException(
                $"Unknown content hash algorithm '{algorithm}'.", nameof(algorithm)),
        };

    /// <summary>Number of hexadecimal characters a digest for <paramref name="algorithm"/>
    /// contains.</summary>
    public static int HexLength(string algorithm) => Normalize(algorithm) switch
    {
        ContentHashAlgorithms.Sha256 => 64,
        ContentHashAlgorithms.Md5 => 32,
        ContentHashAlgorithms.XxHash3 => 16,
        ContentHashAlgorithms.Blake2b256 => 64,
        _ => throw new ArgumentException(
            $"Unknown content hash algorithm '{algorithm}'.", nameof(algorithm)),
    };

    /// <summary>Creates an incremental digest for <paramref name="algorithm"/>.</summary>
    public static IContentDigest Create(string algorithm) => Normalize(algorithm) switch
    {
        ContentHashAlgorithms.Sha256 => new CryptoDigest(
            ContentHashAlgorithms.Sha256, 64, HashAlgorithmName.SHA256),
        ContentHashAlgorithms.Md5 => new CryptoDigest(
            ContentHashAlgorithms.Md5, 32, HashAlgorithmName.MD5),
        ContentHashAlgorithms.XxHash3 => new XxHash3Digest(),
        ContentHashAlgorithms.Blake2b256 => new Blake2b256Digest(),
        _ => throw new ArgumentException(
            $"Unknown content hash algorithm '{algorithm}'.", nameof(algorithm)),
    };

    private sealed class CryptoDigest : IContentDigest
    {
        private readonly IncrementalHash _hash;

        public CryptoDigest(string algorithm, int hexLength, HashAlgorithmName name)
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

    private sealed class XxHash3Digest : IContentDigest
    {
        private readonly XxHash3 _hash = new();

        public string Algorithm => ContentHashAlgorithms.XxHash3;

        public int HexLength => 16;

        public void Append(ReadOnlySpan<byte> data) => _hash.Append(data);

        public string ComputeHex() => _hash
            .GetCurrentHashAsUInt64()
            .ToString("x16", CultureInfo.InvariantCulture);

        public void Dispose()
        {
        }
    }

    private sealed class Blake2b256Digest : IContentDigest
    {
        private readonly Blake2bDigest _digest = new(256);

        public string Algorithm => ContentHashAlgorithms.Blake2b256;

        public int HexLength => 64;

        public void Append(ReadOnlySpan<byte> data) => _digest.BlockUpdate(data);

        public string ComputeHex()
        {
            var copy = new Blake2bDigest(_digest);
            var output = new byte[32];
            copy.DoFinal(output);
            return Convert.ToHexStringLower(output);
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>Bounded local hashing shared by the known-file index, installers and deployment
/// adapters. It never loads a whole file into memory.</summary>
public static class ContentHashes
{
    /// <summary>Computes one digest over a file. Algorithm names are
    /// <see cref="ContentHashAlgorithms"/> values.</summary>
    public static async Task<string> ComputeAsync(
        string path,
        string algorithm,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RegularFile.EnsureRegular(path);
        var normalized = Normalize(algorithm);
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ComputeAsync(stream, normalized, ct).ConfigureAwait(false);
    }

    /// <summary>Computes every requested digest in one pass.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> ComputeAllAsync(
        string path,
        IEnumerable<string> algorithms,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        RegularFile.EnsureRegular(path);
        ArgumentNullException.ThrowIfNull(algorithms);
        var names = algorithms
            .Select(Normalize)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0)
            return new Dictionary<string, string>(StringComparer.Ordinal);

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ComputeAllAsync(stream, names, ct).ConfigureAwait(false);
    }

    /// <summary>Computes one digest over a stream; the stream is read to its end.</summary>
    public static async Task<string> ComputeAsync(
        Stream stream,
        string algorithm,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var normalized = Normalize(algorithm);
        using var digest = ContentDigests.Create(normalized);
        var buffer = new byte[128 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            digest.Append(buffer.AsSpan(0, read));
        return digest.ComputeHex();
    }

    private static async Task<IReadOnlyDictionary<string, string>> ComputeAllAsync(
        Stream stream,
        IReadOnlyList<string> algorithms,
        CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        var digests = new Dictionary<string, IContentDigest>(StringComparer.Ordinal);
        try
        {
            foreach (var algorithm in algorithms)
                digests[algorithm] = ContentDigests.Create(algorithm);

            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                foreach (var digest in digests.Values)
                    digest.Append(buffer.AsSpan(0, read));
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (algorithm, digest) in digests)
                result[algorithm] = digest.ComputeHex();
            return result;
        }
        finally
        {
            foreach (var digest in digests.Values)
                digest.Dispose();
        }
    }

    /// <summary>Validates and normalizes one algorithm token.</summary>
    public static string Normalize(string algorithm) => ContentDigests.Normalize(algorithm);
}

/// <summary>One known file: its size and one or more provider-visible digests.</summary>
public sealed record ContentKnownFile(
    string Id,
    long Size,
    IReadOnlyDictionary<string, string> Digests);

/// <summary>A durable local catalog of files a provider or game can recognize by size and digest.
/// It is a lookup aid, not an ownership record: a match names a possible provider file, and the
/// caller still decides whether that identity may replace a target.</summary>
public sealed class ContentKnownFileIndex
{
    private static readonly JsonSerializerOptions Json = AtomicFile.JsonOptions;
    private readonly Dictionary<string, ContentKnownFile> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<long, List<ContentKnownFile>> _bySize = [];

    /// <summary>Number of indexed identities.</summary>
    public int Count => _byId.Count;

    /// <summary>Adds or replaces one identity. Digests are normalized to lowercase and validated
    /// against their algorithm length.</summary>
    public void Add(ContentKnownFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(file.Id);
        ArgumentOutOfRangeException.ThrowIfNegative(file.Size);
        ArgumentNullException.ThrowIfNull(file.Digests);
        var digests = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (algorithm, digest) in file.Digests)
        {
            var name = ContentHashes.Normalize(algorithm);
            var normalized = digest?.Trim().ToLowerInvariant();
            var expected = ContentDigests.HexLength(name);
            if (normalized is null || normalized.Length != expected
                || normalized.Any(character => !Uri.IsHexDigit(character)))
            {
                throw new ArgumentException(
                    $"The {name} digest for '{file.Id}' is not {expected} hexadecimal characters.",
                    nameof(file));
            }
            digests[name] = normalized;
        }
        if (digests.Count == 0)
            throw new ArgumentException("A known file needs at least one digest.", nameof(file));

        var normalizedFile = new ContentKnownFile(file.Id, file.Size, digests);
        if (_byId.TryGetValue(file.Id, out var old))
            _bySize[old.Size].RemoveAll(candidate => candidate.Id == file.Id);
        _byId[file.Id] = normalizedFile;
        if (!_bySize.TryGetValue(file.Size, out var bucket))
            _bySize[file.Size] = bucket = [];
        bucket.Add(normalizedFile);
    }

    /// <summary>Returns identities with this exact size, without hashing.</summary>
    public IReadOnlyList<ContentKnownFile> FindBySize(long size) =>
        _bySize.TryGetValue(size, out var bucket) ? bucket : [];

    /// <summary>Hashes one file with every requested algorithm and returns the identities whose
    /// size and every requested digest match. No match is a normal empty answer.</summary>
    public async Task<IReadOnlyList<ContentKnownFile>> MatchAsync(
        string path,
        IEnumerable<string> algorithms,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var names = algorithms.Select(ContentHashes.Normalize)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (names.Length == 0)
            throw new ArgumentException("At least one algorithm is required.", nameof(algorithms));
        var size = new FileInfo(path).Length;
        var candidates = FindBySize(size);
        if (candidates.Count == 0)
            return [];
        var digests = await ContentHashes.ComputeAllAsync(path, names, ct).ConfigureAwait(false);
        return candidates
            .Where(candidate => names.All(name =>
                candidate.Digests.TryGetValue(name, out var expected)
                && string.Equals(expected, digests[name], StringComparison.Ordinal)))
            .ToArray();
    }

    /// <summary>Loads an index document; a missing file is an empty index.</summary>
    public static ContentKnownFileIndex Load(string path)
    {
        var index = new ContentKnownFileIndex();
        var document = AtomicFile.ReadJson<ContentKnownFileDocument>(path, Json);
        if (document is null)
            return index;
        if (document.Version != 1 || document.Files is null)
            throw new InvalidDataException("The known-file index has an unsupported shape.");
        foreach (var file in document.Files)
            index.Add(file);
        return index;
    }

    /// <summary>Writes the index atomically; the document is a local reconstructible aid.</summary>
    public void Save(string path) =>
        AtomicFile.WriteJson(
            path,
            new ContentKnownFileDocument(1, _byId.Values
                .OrderBy(file => file.Id, StringComparer.Ordinal)
                .ToArray()),
            Json);

    private sealed record ContentKnownFileDocument(
        int Version,
        IReadOnlyList<ContentKnownFile> Files);
}
