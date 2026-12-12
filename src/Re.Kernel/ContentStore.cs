using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Re.Kernel;

/// <summary>A blob's address: the algorithm that named it together with the digest, because a
/// promise a source published and one the platform computed must be the same kind of token or the
/// comparison is theatre. Also the fingerprint form, so a post-check over stored content is a
/// string comparison and costs nothing.</summary>
public readonly record struct BlobId
{
    /// <summary>Hex digits per algorithm; the length is also what makes a path component out of a
    /// digest safe, since nothing of that length and alphabet can be <c>..</c> or a separator.</summary>
    private static readonly Dictionary<string, int> Lengths = new(StringComparer.Ordinal)
    {
        ["sha1"] = 40,
        ["sha256"] = 64,
        ["sha512"] = 128,
    };

    /// <summary>Creates a confined blob address. Public callers cannot construct path components
    /// that the parser would refuse.</summary>
    public BlobId(string algorithm, string hex)
    {
        if (!IsValid(algorithm, hex))
            throw new ArgumentException($"'{algorithm}:{hex}' is not a blob address");
        Algorithm = algorithm;
        Hex = hex;
    }

    /// <summary>Lower-case hash name supported by this store.</summary>
    public string Algorithm { get; }

    /// <summary>Lower-case hexadecimal digest with the algorithm's exact length.</summary>
    public string Hex { get; }

    /// <summary>The algorithms a store can admit and verify.</summary>
    public static IReadOnlyCollection<string> Algorithms => Lengths.Keys;

    /// <summary>The token form, <c>algorithm:hex</c>.</summary>
    public override string ToString() => $"{Algorithm}:{Hex}";

    /// <summary>This blob's address as a fingerprint, which is the same string.</summary>
    public Fingerprint Fingerprint => new(ToString());

    /// <summary>Reads a token, refusing anything it cannot verify; a digest from a manifest is
    /// untrusted input that becomes a file name, so this is a boundary, not a formality.</summary>
    public static bool TryParse(string token, out BlobId id)
    {
        id = default;
        var colon = token.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == token.Length - 1)
            return false;

        var algorithm = token[..colon];
        var hex = token[(colon + 1)..];
        if (!IsValid(algorithm, hex))
            return false;

        id = new BlobId(algorithm, hex);
        return true;
    }

    /// <summary>Reads a token or throws; for tokens the platform itself produced.</summary>
    public static BlobId Parse(string token) => TryParse(token, out var id)
        ? id
        : throw new ArgumentException($"'{token}' is not a blob address", nameof(token));

    /// <summary>Whether an algorithm can be computed and verified here.</summary>
    public static bool Knows(string algorithm) => Lengths.ContainsKey(algorithm);

    private static bool IsValid(string algorithm, string hex)
    {
        if (!Lengths.TryGetValue(algorithm, out var length) || hex.Length != length)
            return false;
        return hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    /// <summary>The algorithm a promise is stated in, or null when the promise is not a blob
    /// address at all - a realm then answers in its own currency and any mismatch is honest.</summary>
    public static string? AlgorithmOf(Fingerprint? fingerprint) =>
        fingerprint is { } f && TryParse(f.Value, out var id) ? id.Algorithm : null;

    internal static HashAlgorithmName Name(string algorithm) => algorithm switch
    {
        "sha1" => HashAlgorithmName.SHA1,
        "sha256" => HashAlgorithmName.SHA256,
        "sha512" => HashAlgorithmName.SHA512,
        _ => throw new ArgumentException($"unknown hash algorithm '{algorithm}'", nameof(algorithm)),
    };
}

/// <summary>Which materializations a realm may use, as distinct from which the filesystem can do;
/// sharing an inode makes a target and its blob one file, which is right for content nothing writes
/// to and wrong everywhere else, so it is a decision rather than an optimisation.</summary>
/// <param name="Reflink">Copy-on-write clones are allowed; always safe, since a write breaks the share.</param>
/// <param name="Hardlink">Inode sharing is allowed; only for targets nothing writes through.</param>
public readonly record struct MaterializationPolicy(bool Reflink, bool Hardlink)
{
    /// <summary>Clone where the filesystem can, copy otherwise: the safe default, since a
    /// hardlinked target would carry the store's read-only mode and its identity.</summary>
    public static MaterializationPolicy Default => new(Reflink: true, Hardlink: false);

    /// <summary>For a realm whose targets are read-only content — game libraries, assets, jars —
    /// where inode sharing is the difference between a second instance costing gigabytes or nothing.</summary>
    public static MaterializationPolicy ImmutableTargets => new(Reflink: true, Hardlink: true);

    /// <summary>Nothing shared; every target is independent bytes.</summary>
    public static MaterializationPolicy Independent => new(Reflink: false, Hardlink: false);

    /// <summary>What is both permitted here and possible on <paramref name="features"/>; the realm
    /// narrows its policy by what it probed rather than by what it hoped.</summary>
    public MaterializationPolicy Within(RealmFeatures features) =>
        new(Reflink && features.Reflink, Hardlink && features.Hardlink);
}

/// <summary>An immutable, content-addressed blob store: bytes are admitted once under the digest
/// that names them and put in place by clone, link or copy. Two versions of a game that share a
/// library share its bytes, and an orphaned blob is a cache entry rather than garbage - the retry
/// that lost its target finds the content already there. Blobs are never rewritten, so nothing here
/// needs a lock. <see cref="Enumerate"/> and <see cref="Collect"/> are the primitives a reachability
/// sweep is built from; deciding which blobs are reachable is not the store's business, because it
/// keeps no provenance — it holds bytes under an address and nothing about who wanted them.
/// <see cref="Usage"/> and <see cref="VerifyAsync"/> are the read-only audit over the same layout:
/// what it costs and whether every blob still names its content, without repairing either.
/// <see cref="RelocateAsync"/> drains one root into another, and <see cref="RebalanceAsync"/>
/// derives that plan from per-root capacity targets; both copy under the same verification, and a
/// source is deleted only after its target proves itself.</summary>
public sealed class ContentStore
{
    private readonly string[] _roots;
    private readonly long? _maxBlobBytes;
    private readonly Dictionary<string, long> _capacities;
    private readonly object _usageGate = new();
    private long[]? _rootBytes;

    /// <summary>Opens (creating if needed) a store rooted at <paramref name="root"/>.</summary>
    /// <param name="root">Directory that holds immutable blobs.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one blob.</param>
    public ContentStore(string root, long? maxBlobBytes = null)
        : this([root], maxBlobBytes, capacities: null, create: true)
    {
    }

    /// <summary>Opens a single-root store with a content target.</summary>
    /// <param name="root">Directory that holds immutable blobs.</param>
    /// <param name="capacities">At most one entry, naming <paramref name="root"/>.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one blob.</param>
    public ContentStore(
        string root,
        IReadOnlyList<ContentStoreRootCapacity> capacities,
        long? maxBlobBytes = null)
        : this([root], maxBlobBytes, capacities, create: true)
    {
    }

    /// <summary>Opens (creating if needed) a store whose primary root is the first entry and whose
    /// additional roots are searched in order. Only the primary is created here; an additional
    /// root appears when admission places content in it.</summary>
    /// <param name="roots">Directories that hold immutable blobs, primary first. Blanks and exact
    /// duplicates are ignored.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one blob.</param>
    public ContentStore(IReadOnlyList<string> roots, long? maxBlobBytes = null)
        : this(roots, maxBlobBytes, capacities: null, create: true)
    {
    }

    /// <summary>Opens a multi-root store with content targets for some or all roots.</summary>
    /// <param name="roots">Directories that hold immutable blobs, primary first. Blanks and exact
    /// duplicates are ignored.</param>
    /// <param name="capacities">Optional byte targets, each naming a configured root. A target is a
    /// soft ceiling: admission prefers a root below it, and rebalancing moves overflow out.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one blob.</param>
    public ContentStore(
        IReadOnlyList<string> roots,
        IReadOnlyList<ContentStoreRootCapacity> capacities,
        long? maxBlobBytes = null)
        : this(roots, maxBlobBytes, capacities, create: true)
    {
    }

    private ContentStore(
        IReadOnlyList<string> roots,
        long? maxBlobBytes,
        IReadOnlyList<ContentStoreRootCapacity>? capacities,
        bool create)
    {
        ArgumentNullException.ThrowIfNull(roots);
        if (maxBlobBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxBlobBytes));
        _roots = Normalize(roots);
        if (_roots.Length == 0)
            throw new ArgumentException("a store needs at least one root", nameof(roots));
        _maxBlobBytes = maxBlobBytes;
        _capacities = NormalizeCapacities(capacities);
        Capacities = [.. _roots
            .Where(_capacities.ContainsKey)
            .Select(root => new ContentStoreRootCapacity(root, _capacities[root]))];
        if (create)
            Directory.CreateDirectory(_roots[0]);
    }

    /// <summary>Opens a store for read-only inspection without creating its roots. An absent root is
    /// an ordinary state: usage is zero and verification checked nothing, rather than a probe
    /// quietly bringing a store into existence.</summary>
    /// <param name="root">Directory that holds immutable blobs; it is not created.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling retained for a caller that later
    /// admits; inspection itself ignores it.</param>
    public static ContentStore OpenExisting(string root, long? maxBlobBytes = null) =>
        new([root], maxBlobBytes, capacities: null, create: false);

    /// <summary>Opens an existing single-root store with a content target, without creating it.</summary>
    /// <param name="root">Directory that holds immutable blobs; it is not created.</param>
    /// <param name="capacities">At most one entry, naming <paramref name="root"/>.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling retained for a caller that later
    /// admits; inspection itself ignores it.</param>
    public static ContentStore OpenExisting(
        string root,
        IReadOnlyList<ContentStoreRootCapacity> capacities,
        long? maxBlobBytes = null) =>
        new([root], maxBlobBytes, capacities, create: false);

    /// <summary>Opens a multi-root store for read-only inspection without creating any root.</summary>
    /// <param name="roots">Directories that hold immutable blobs, primary first. Blanks and exact
    /// duplicates are ignored.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling retained for a caller that later
    /// admits; inspection itself ignores it.</param>
    public static ContentStore OpenExisting(
        IReadOnlyList<string> roots, long? maxBlobBytes = null) =>
        new(roots, maxBlobBytes, capacities: null, create: false);

    /// <summary>Opens an existing multi-root store with content targets, without creating it.</summary>
    /// <param name="roots">Directories that hold immutable blobs, primary first. Blanks and exact
    /// duplicates are ignored.</param>
    /// <param name="capacities">Byte targets, each naming a configured root.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling retained for a caller that later
    /// admits; inspection itself ignores it.</param>
    public static ContentStore OpenExisting(
        IReadOnlyList<string> roots,
        IReadOnlyList<ContentStoreRootCapacity> capacities,
        long? maxBlobBytes = null) =>
        new(roots, maxBlobBytes, capacities, create: false);

    /// <summary>Where the blobs live, primary first. The same volume as the world it serves keeps a
    /// materialization a clone or a link rather than a copy across a device boundary.</summary>
    public IReadOnlyList<string> Roots => _roots;

    /// <summary>The configured soft byte target for each root that has one, primary first.</summary>
    public IReadOnlyList<ContentStoreRootCapacity> Capacities { get; }

    /// <summary>The primary root: where a blob goes when no additional root has more room, and
    /// where <see cref="PathOf"/> points when no root holds the blob.</summary>
    public string Root => _roots[0];

    /// <summary>Where a blob is or would be: the first root that holds it, otherwise the primary
    /// root. Two levels of fan-out keep directories small enough for filesystems that still care.</summary>
    public string PathOf(BlobId id) => FindPath(id) ?? BlobPath(Root, id);

    /// <summary>Whether the content is already held in any root.</summary>
    public bool Has(BlobId id) => FindPath(id) is not null;

    private string? FindPath(BlobId id)
    {
        foreach (var root in _roots)
        {
            var path = BlobPath(root, id);
            if (IsAddressable(root, id))
                return path;
        }
        return null;
    }

    /// <summary>Whether the address is a regular file reached through real algorithm and fan-out
    /// directories. A symbolic link anywhere in that layout is not a blob: following one would let
    /// a replaced fan-out make the store read or overwrite bytes outside its own root.</summary>
    private static bool IsAddressable(string root, BlobId id)
    {
        try
        {
            var algorithm = new DirectoryInfo(Path.Combine(root, id.Algorithm));
            if (!algorithm.Exists || algorithm.LinkTarget is not null
                || (algorithm.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            var fanout = new DirectoryInfo(Path.Combine(algorithm.FullName, id.Hex[..2]));
            if (!fanout.Exists || fanout.LinkTarget is not null
                || (fanout.Attributes & FileAttributes.ReparsePoint) != 0)
                return false;
            var file = new FileInfo(Path.Combine(fanout.FullName, id.Hex));
            return file.Exists && file.LinkTarget is null
                && (file.Attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException)
        {
            // A concurrent collection removed the address between the existence check and the
            // attribute read; that is an absent blob, not a store failure.
            return false;
        }
    }

    private (string Root, string Relative)? FindBlob(BlobId id)
    {
        foreach (var root in _roots)
        {
            if (IsAddressable(root, id))
                return (root, Path.GetRelativePath(root, BlobPath(root, id)));
        }
        return null;
    }

    private static string BlobPath(string root, BlobId id) =>
        Path.Combine(root, id.Algorithm, id.Hex[..2], id.Hex);

    private static StringComparer PathComparison =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static StringComparison PathStringComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string[] Normalize(IReadOnlyList<string> roots)
    {
        var seen = new HashSet<string>(PathComparison);
        var normalized = new List<string>(roots.Count);
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var full = Path.GetFullPath(root);
            // The configured root is trusted and may itself be reached through a symlink (a
            // library or home directory); resolve that final spelling so descriptor-relative
            // opens can still use O_NOFOLLOW.
            var info = new DirectoryInfo(full);
            if (info.LinkTarget is not null
                && info.ResolveLinkTarget(returnFinalTarget: true) is { } resolved)
                full = Path.GetFullPath(resolved.FullName);
            if (seen.Add(full))
                normalized.Add(full);
        }
        return [.. normalized];
    }

    /// <summary>Resolves each target to the configured root it names, refusing a negative target,
    /// an unknown root or two targets for one root before any content is touched.</summary>
    private Dictionary<string, long> NormalizeCapacities(
        IReadOnlyList<ContentStoreRootCapacity>? capacities)
    {
        var normalized = new Dictionary<string, long>(PathComparison);
        foreach (var capacity in capacities ?? [])
        {
            ArgumentNullException.ThrowIfNull(capacity);
            if (capacity.CapacityBytes < 0)
                throw new ArgumentOutOfRangeException(
                    nameof(capacities), "a content-store capacity target cannot be negative");
            var root = ResolveConfiguredRoot(capacity.Root, nameof(capacities));
            if (!normalized.TryAdd(root, capacity.CapacityBytes))
                throw new ArgumentException(
                    $"content-store root '{root}' has more than one capacity target",
                    nameof(capacities));
        }
        return normalized;
    }

    /// <summary>Hashes a file without reading it into memory; a game jar is not a byte array.</summary>
    public static async Task<BlobId> DigestAsync(
        string path, string algorithm, CancellationToken ct)
    {
        await using var file = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return await DigestAsync(file, algorithm, ct);
    }

    internal static async Task<BlobId> DigestAsync(
        Stream stream, string algorithm, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(BlobId.Name(algorithm));
        var buffer = new byte[1 << 16];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            hash.AppendData(buffer, 0, read);
        return new BlobId(algorithm, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private static async Task<Dictionary<string, BlobId>> DigestAllAsync(
        SafeFileHandle source, string primary, CancellationToken ct)
    {
        var algorithms = new List<string> { primary };
        algorithms.AddRange(
            BlobId.Algorithms.Where(a => !string.Equals(a, primary, StringComparison.Ordinal)));
        var hashes = algorithms.ToDictionary(
            a => a, a => IncrementalHash.CreateHash(BlobId.Name(a)), StringComparer.Ordinal);
        try
        {
            var buffer = new byte[1 << 16];
            long offset = 0;
            int read;
            while ((read = await RandomAccess.ReadAsync(source, buffer, offset, ct)) > 0)
            {
                foreach (var hash in hashes.Values)
                    hash.AppendData(buffer, 0, read);
                offset += read;
            }

            return hashes.ToDictionary(
                pair => pair.Key,
                pair => new BlobId(pair.Key, Convert.ToHexStringLower(pair.Value.GetHashAndReset())),
                StringComparer.Ordinal);
        }
        finally
        {
            foreach (var hash in hashes.Values)
                hash.Dispose();
        }
    }

    /// <summary>Names a file under every algorithm the store knows in one read pass, the asked-for
    /// currency leading. Admission uses this so equivalent bytes are recognised whichever digest a
    /// source published them in; a game jar is still read once, not once per algorithm.</summary>
    private static async Task<Dictionary<string, BlobId>> DigestAllAsync(
        string path, string primary, CancellationToken ct)
    {
        var algorithms = new List<string> { primary };
        algorithms.AddRange(
            BlobId.Algorithms.Where(a => !string.Equals(a, primary, StringComparison.Ordinal)));
        var hashes = algorithms.ToDictionary(
            a => a, a => IncrementalHash.CreateHash(BlobId.Name(a)), StringComparer.Ordinal);
        try
        {
            await using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            int read;
            while ((read = await file.ReadAsync(buffer, ct)) > 0)
                foreach (var hash in hashes.Values)
                    hash.AppendData(buffer, 0, read);

            return hashes.ToDictionary(
                pair => pair.Key,
                pair => new BlobId(pair.Key, Convert.ToHexStringLower(pair.Value.GetHashAndReset())),
                StringComparer.Ordinal);
        }
        finally
        {
            foreach (var hash in hashes.Values)
                hash.Dispose();
        }
    }
    /// <summary>Takes ownership of a written file: it becomes the blob its digest names, or is
    /// deleted because that blob - in any root, or the same bytes under another algorithm's address
    /// - is already held, which is where deduplication actually happens. The file is consumed
    /// either way, so a caller cannot keep using the path it passed.</summary>
    public async Task<BlobId> AdmitAsync(string path, string algorithm, CancellationToken ct)
    {
        // A staged path is predictable. A link at it is not content the caller wrote, so admission
        // refuses before hashing or linking through it; the create side already uses O_EXCL.
        if (new FileInfo(path).LinkTarget is not null)
            throw new IOException($"'{path}' is a symbolic link, not admitted content");
        var size = new FileInfo(path).Length;
        if (_maxBlobBytes is { } limit && size > limit)
            throw new IOException($"blob exceeds the store admission limit of {limit} bytes");

        // One read pass names the bytes in every currency the store knows, so an admission can
        // recognise content it already holds under a different algorithm than the one asked for.
        var digests = await DigestAllAsync(path, algorithm, ct);
        var id = digests[algorithm];
        if (FindPath(id) is { } existing)
        {
            await VerifyExistingAsync(existing, id, ct);
            File.Delete(path);
            return id;
        }

        var rootIndex = SelectAdmissionRoot(size);
        var root = _roots[rootIndex];

        // The same bytes may already sit under a different digest currency - one source promised
        // sha1, another sha256. Publish this address as a share of those bytes rather than a second
        // copy, so cross-algorithm equivalence costs nothing a filesystem can link or clone. A store
        // on a filesystem that can do neither falls through to the honest independent copy below.
        foreach (var (siblingAlgorithm, siblingId) in digests)
        {
            if (string.Equals(siblingAlgorithm, algorithm, StringComparison.Ordinal))
                continue;
            if (FindPath(siblingId) is { } sibling
                && await TryShareAsync(sibling, siblingId, root, id, ct))
            {
                RecordPlacement(rootIndex, size);
                File.Delete(path);
                return id;
            }
        }

        var blob = BlobPath(root, id);
        if (SafeTree.Available)
        {
            var relative = Path.GetRelativePath(root, blob);
            var parent = SafeTree.OpenDirectory(
                root, Path.GetDirectoryName(relative)!, create: true);
            try
            {
                SafeTree.PublishPath(
                    parent,
                    Path.GetFileName(relative),
                    path,
                    new MaterializationPolicy(Reflink: true, Hardlink: true),
                    replace: false);
            }
            catch (IOException) when (FindPath(id) is { } publishedElsewhere)
            {
                // Another admission published the same address. The bytes are already verified by
                // the address they live under; consuming the caller's file is the admission.
                await VerifyExistingAsync(publishedElsewhere, id, ct);
                File.Delete(path);
                return id;
            }
            finally
            {
                _ = SafeTree.Close(parent);
            }

            SafeTree.Seal(root, relative);
            File.Delete(path);
            RecordPlacement(rootIndex, size);
            return id;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        // A unique pending name keeps two admissions of one address from deleting each other's
        // staged file; the blob itself still appears only by the rename below.
        var pending = $"{blob}.re-pending-{Guid.NewGuid():N}";
        var published = false;
        var consumed = false;
        try
        {
            File.Move(path, pending);
            File.Move(pending, blob, overwrite: false);
            published = true;
        }
        catch (IOException) when (File.Exists(blob))
        {
            await VerifyExistingAsync(blob, id, ct);
            File.Delete(path);
            if (File.Exists(pending))
                File.Delete(pending);
            consumed = true;
            return id;
        }
        finally
        {
            // A failed placement gives the caller its file back rather than consuming it; a
            // successful one leaves nothing pending beside the blob.
            if (!published && !consumed && File.Exists(pending))
            {
                try
                {
                    File.Move(pending, path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    File.Delete(pending);
                }
            }
        }

        Seal(blob);
        RecordPlacement(rootIndex, size);
        return id;
    }

    /// <summary>Takes ownership of bytes already open for reading, without reopening the stage
    /// path. The descriptor is the identity that was written and flushed, so replacing the name
    /// after the write cannot substitute different bytes between staging and admission.</summary>
    internal async Task<BlobId> AdmitAsync(
        SafeFileHandle source, string path, string algorithm, CancellationToken ct)
    {
        if (!SafeTree.Available)
            return await AdmitAsync(path, algorithm, ct);

        var size = RandomAccess.GetLength(source);
        if (_maxBlobBytes is { } limit && size > limit)
            throw new IOException($"blob exceeds the store admission limit of {limit} bytes");
        var digests = await DigestAllAsync(source, algorithm, ct);
        var id = digests[algorithm];
        if (FindPath(id) is { } existing)
        {
            await VerifyExistingAsync(existing, id, ct);
            File.Delete(path);
            return id;
        }

        var rootIndex = SelectAdmissionRoot(size);
        var root = _roots[rootIndex];
        foreach (var (siblingAlgorithm, siblingId) in digests)
        {
            if (string.Equals(siblingAlgorithm, algorithm, StringComparison.Ordinal))
                continue;
            if (FindPath(siblingId) is { } sibling
                && await TryShareAsync(sibling, siblingId, root, id, ct))
            {
                RecordPlacement(rootIndex, size);
                File.Delete(path);
                return id;
            }
        }

        var blob = BlobPath(root, id);
        var relative = Path.GetRelativePath(root, blob);
        var parent = SafeTree.OpenDirectory(
            root, Path.GetDirectoryName(relative)!, create: true);
        try
        {
            try
            {
                _ = SafeTree.Publish(
                    parent, Path.GetFileName(relative),
                    (int)source.DangerousGetHandle(),
                    new MaterializationPolicy(Reflink: true, Hardlink: true),
                    replace: false);
            }
            catch (IOException) when (FindPath(id) is { } publishedElsewhere)
            {
                await VerifyExistingAsync(publishedElsewhere, id, ct);
                File.Delete(path);
                return id;
            }
        }
        finally
        {
            _ = SafeTree.Close(parent);
        }

        SafeTree.Seal(root, relative);
        File.Delete(path);
        RecordPlacement(rootIndex, size);
        return id;
    }

    /// <summary>Chooses where an admitted blob lands. With no targets this is the root with the
    /// most available bytes, primary on a tie and when the probe cannot answer. With targets,
    /// a root below its target that can hold the whole blob wins, then an untargeted root with
    /// room, then a targeted root with any remaining room; a full set falls back to free space
    /// because a target is a placement preference, not a write quota. The choice is a placement
    /// decision only; lookup still reads whichever root already holds the blob.</summary>
    private int SelectAdmissionRoot(long blobBytes)
    {
        if (_roots.Length == 1)
            return 0;
        if (_capacities.Count == 0)
            return SelectMostFreeRoot();

        lock (_usageGate)
        {
            var bytes = _rootBytes ??= MeasureRoots();

            var selected = -1;
            var bestRemaining = -1L;
            for (var index = 0; index < _roots.Length; index++)
            {
                if (!_capacities.TryGetValue(_roots[index], out var capacity))
                    continue;
                var remaining = capacity - bytes[index];
                var free = AvailableFreeBytes(_roots[index]);
                if (free is not null && free < blobBytes)
                    continue;
                if (remaining >= blobBytes && remaining > bestRemaining)
                {
                    selected = index;
                    bestRemaining = remaining;
                }
            }
            if (selected >= 0)
                return selected;

            selected = -1;
            long? bestFree = null;
            for (var index = 0; index < _roots.Length; index++)
            {
                if (_capacities.ContainsKey(_roots[index]))
                    continue;
                var free = AvailableFreeBytes(_roots[index]);
                if (free is null || free < blobBytes)
                    continue;
                if (bestFree is null || free > bestFree)
                {
                    selected = index;
                    bestFree = free;
                }
            }
            if (selected >= 0)
                return selected;

            selected = -1;
            bestRemaining = 0;
            for (var index = 0; index < _roots.Length; index++)
            {
                if (!_capacities.TryGetValue(_roots[index], out var capacity))
                    continue;
                var remaining = capacity - bytes[index];
                if (remaining <= 0)
                    continue;
                var free = AvailableFreeBytes(_roots[index]);
                if (free is not null && free < blobBytes)
                    continue;
                if (remaining > bestRemaining)
                {
                    selected = index;
                    bestRemaining = remaining;
                }
            }
            if (selected >= 0)
                return selected;
        }

        return SelectMostFreeRoot();
    }

    /// <summary>The original placement rule: most available bytes, primary first on a tie, and the
    /// primary whenever its free-space probe cannot answer.</summary>
    private int SelectMostFreeRoot()
    {
        var selected = 0;
        long? mostFree = AvailableFreeBytes(_roots[0]);
        if (mostFree is null)
            return selected;
        for (var index = 1; index < _roots.Length; index++)
        {
            var free = AvailableFreeBytes(_roots[index]);
            if (free is null)
                continue;
            if (free > mostFree)
            {
                selected = index;
                mostFree = free;
            }
        }
        return selected;
    }

    /// <summary>Physical bytes per root, not deduplicated: a target is about what a volume holds,
    /// so two copies of one address count against both roots that carry them. An unreadable blob
    /// is skipped rather than failing placement.</summary>
    private long[] MeasureRoots()
    {
        var bytes = new long[_roots.Length];
        for (var index = 0; index < _roots.Length; index++)
            bytes[index] = RootBytes(_roots[index]);
        return bytes;
    }

    private static long RootBytes(string root)
    {
        long bytes = 0;
        foreach (var id in EnumerateRoot(root))
        {
            try
            {
                bytes += new FileInfo(BlobPath(root, id)).Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A blob collected while the walk runs is not part of this measurement.
            }
        }
        return bytes;
    }

    /// <summary>Keeps the admission cache honest for a placement this instance just made; a new
    /// process measures the disk again, and another process's writes are corrected by the next
    /// measurement.</summary>
    private void RecordPlacement(int index, long bytes)
    {
        lock (_usageGate)
        {
            if (_rootBytes is { } totals && index >= 0 && index < totals.Length)
                totals[index] += bytes;
        }
    }

    /// <summary>Drops the cached per-root totals after a move or removal, so a later admission
    /// measures what is actually on disk.</summary>
    private void InvalidateRootBytes()
    {
        lock (_usageGate)
            _rootBytes = null;
    }

    private static long? AvailableFreeBytes(string root)
    {
        try
        {
            var volume = Path.GetPathRoot(Path.GetFullPath(root));
            if (string.IsNullOrEmpty(volume))
                return null;
            return new DriveInfo(volume).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Publishes <paramref name="alias"/> as a link or clone of an equivalent blob already
    /// held under <paramref name="source"/>, so bytes promised in two digest currencies cost one
    /// copy. Both addresses name sealed, immutable content, so a hard link - one inode, no second
    /// bytes - is the right share and a clone is the fallback. Returns false when the source no
    /// longer verifies or the filesystem can neither link nor clone; the caller then stores the
    /// bytes it holds. The alias appears by rename, so a reader never sees a partial share.</summary>
    private async Task<bool> TryShareAsync(
        string from, BlobId source, string root, BlobId alias, CancellationToken ct)
    {
        try
        {
            await VerifyExistingAsync(from, source, ct);
        }
        catch (IOException)
        {
            return false; // an equivalent blob that no longer holds its content is no basis to share
        }

        var to = BlobPath(root, alias);
        var toRelative = Path.GetRelativePath(root, to);
        if (!SafeTree.Available)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var pending = $"{to}.re-pending-{Guid.NewGuid():N}";
            try
            {
                if (!FileLinks.TryHardLink(pending, from) && !FileLinks.TryClone(from, pending))
                    return false;
                File.Move(pending, to, overwrite: false);
                Seal(to);
                return true;
            }
            catch (IOException) when (File.Exists(to))
            {
                return true; // another admission won the race to publish this address
            }
            finally
            {
                // A refused or superseded share leaves no half-built alias beside the blob.
                if (File.Exists(pending))
                    File.Delete(pending);
            }
        }

        var sourceBlob = FindBlob(source);
        if (sourceBlob is null)
            return false;
        var parent = SafeTree.OpenDirectory(
            root, Path.GetDirectoryName(toRelative)!, create: true);
        try
        {
            using var sourceParent = new SafeFileHandle(
                (IntPtr)SafeTree.OpenDirectory(
                    sourceBlob.Value.Root,
                    Path.GetDirectoryName(sourceBlob.Value.Relative)!,
                    create: false),
                ownsHandle: true);
            using var sourceHandle = SafeTree.OpenRead(
                (int)sourceParent.DangerousGetHandle(),
                Path.GetFileName(sourceBlob.Value.Relative));
            _ = SafeTree.Publish(
                parent, Path.GetFileName(toRelative),
                (int)sourceHandle.DangerousGetHandle(),
                new MaterializationPolicy(Reflink: true, Hardlink: true),
                replace: false);
            SafeTree.Seal(root, toRelative);
            return true;
        }
        catch (IOException) when (IsAddressable(root, alias))
        {
            return true; // another admission won the race to publish this address
        }
        finally
        {
            _ = SafeTree.Close(parent);
        }
    }

    /// <summary>Puts a held blob at <paramref name="target"/> and says how, degrading down the
    /// ladder when a syscall refuses rather than reporting a share it did not get. The target
    /// appears by rename, so a reader sees the old file or the new one and never a partial clone.</summary>
    public Materialization Materialize(BlobId id, string target, MaterializationPolicy policy) =>
        Materialize(
            id, target, policy,
            Path.GetPathRoot(Path.GetFullPath(target))
                ?? throw new IOException($"'{target}' has no filesystem root"));

    /// <summary>Materializes into <paramref name="target"/> while anchoring every parent below
    /// <paramref name="confinementRoot"/>. A caller that already resolved and authorized a path
    /// passes the realm root here, so a symbolic link planted after the check cannot redirect the
    /// final rename out of the granted tree.</summary>
    internal Materialization Materialize(
        BlobId id, string target, MaterializationPolicy policy, string confinementRoot)
    {
        if (!SafeTree.Available)
            return MaterializePortable(id, target, policy);

        var full = Path.GetFullPath(target);
        var relative = Path.GetRelativePath(confinementRoot, full);
        if (relative is "." || relative == ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
            throw new IOException($"'{target}' is outside '{confinementRoot}'");
        return MaterializeRelative(id, relative, policy, confinementRoot);
    }

    /// <summary>Materializes at a target written relative to <paramref name="confinementRoot"/>.
    /// The relative spelling is opened component by component, so a symbolic link at any parent
    /// fails instead of being resolved; callers that already authorized a target pass its raw
    /// spelling here rather than the resolved path.</summary>
    internal Materialization MaterializeRelative(
        BlobId id, string relative, MaterializationPolicy policy, string confinementRoot)
    {
        if (!SafeTree.Available)
            return MaterializePortable(
                id, Path.Combine(confinementRoot, relative), policy);

        if (relative is "." || relative == ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
            throw new IOException($"'{relative}' is outside '{confinementRoot}'");

        var blob = FindBlob(id)
            ?? throw new FileNotFoundException($"blob {id} is not in the store", PathOf(id));
        var parts = relative.Split(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentRelative = string.Join('/', parts[..^1]);
        var parent = SafeTree.OpenDirectory(confinementRoot, parentRelative, create: true);
        try
        {
            using var blobParent = new SafeFileHandle(
                (IntPtr)SafeTree.OpenDirectory(blob.Root, Path.GetDirectoryName(blob.Relative)!, false),
                ownsHandle: true);
            using var source = SafeTree.OpenRead(
                (int)blobParent.DangerousGetHandle(), Path.GetFileName(blob.Relative));
            return SafeTree.Publish(
                parent, Path.GetFileName(relative),
                (int)source.DangerousGetHandle(), policy, replace: true);
        }
        finally
        {
            _ = SafeTree.Close(parent);
        }
    }

    private Materialization MaterializePortable(
        BlobId id, string target, MaterializationPolicy policy)
    {
        var blob = PathOf(id);
        if (!File.Exists(blob))
            throw new FileNotFoundException($"blob {id} is not in the store", blob);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        // Beside the target, so the rename that publishes it stays within one filesystem.
        var pending = target + ".re-pending";
        File.Delete(pending);
        try
        {
            var how = Place(blob, pending, policy);
            File.Move(pending, target, overwrite: true);
            return how;
        }
        catch
        {
            File.Delete(pending);
            throw;
        }
    }

    /// <summary>Every blob the store currently holds across all roots, read from the layout on disk
    /// and reported once even when several roots hold the same address. A file whose path does not
    /// spell a valid <see cref="BlobId"/> — a stray, a half-written <c>.re-pending</c>, anything a
    /// fetch or a hand left behind — is skipped rather than reported, because it is not a blob and a
    /// collector must never treat a name it cannot parse as content to reason about.</summary>
    public IEnumerable<BlobId> Enumerate()
    {
        var seen = new HashSet<BlobId>();
        foreach (var root in _roots)
        foreach (var algorithm in BlobId.Algorithms)
        {
            var algorithmRoot = Path.Combine(root, algorithm);
            if (!Directory.Exists(algorithmRoot)
                || new DirectoryInfo(algorithmRoot).LinkTarget is not null)
                continue;
            foreach (var fanout in Directory.EnumerateDirectories(algorithmRoot))
            {
                if (new DirectoryInfo(fanout).LinkTarget is not null)
                    continue;
                foreach (var file in Directory.EnumerateFiles(fanout))
                {
                    if (new FileInfo(file).LinkTarget is not null)
                        continue;
                    var hex = Path.GetFileName(file);
                    // The fan-out directory is the first two hex digits of the name; a file
                    // misplaced under the wrong prefix is not addressable here and is left for a
                    // stray sweep, not reported as a collectable blob.
                    if (Path.GetFileName(fanout) != hex[..Math.Min(2, hex.Length)])
                        continue;
                    if (BlobId.TryParse($"{algorithm}:{hex}", out var id)
                        && IsAddressable(root, id)
                        && seen.Add(id))
                        yield return id;
                }
            }
        }
    }

    /// <summary>Deletes every copy of one held blob, returning true when any existed. A blob is
    /// read-only, so the seal is lifted before the unlink; a blob already gone is a no-op, so a
    /// re-run after a partial collection is safe. This is the only place the store removes content,
    /// and it removes exactly the address it is given — never a range, never a guess.</summary>
    public bool Collect(BlobId id)
    {
        var removed = false;
        foreach (var root in _roots)
        {
            var blob = BlobPath(root, id);
            if (!IsAddressable(root, id))
                continue;
            try
            {
                // The blob was sealed read-only at admission; on Windows a read-only file cannot be
                // deleted, and a Unix directory write is what actually authorizes the unlink, so
                // clear the attribute first and let the delete speak for permission.
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(blob, FileAttributes.Normal);
                if (SafeTree.Available)
                    SafeTree.Delete(root, Path.GetRelativePath(root, blob));
                else
                    File.Delete(blob);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A collected or swapped entry is no longer this address; the caller sees only the
                // copies that were actually removed.
                continue;
            }
            removed = true;
        }
        if (removed)
            InvalidateRootBytes();
        return removed;
    }

    /// <summary>Computes what <see cref="RebalanceAsync"/> would move to bring every targeted root
    /// back under its soft byte target. The plan is read-only: it hashes nothing and changes
    /// nothing. A root's <see cref="ContentStoreRootBalance.Bytes"/> in the plan is the projected
    /// size after those moves, not the current size.</summary>
    public ContentStoreRebalancePlan PlanRebalance()
    {
        var states = SnapshotBalance();
        var moves = PlanMoves(states, CancellationToken.None);
        return new ContentStoreRebalancePlan(
            [.. states.Select(state =>
                new ContentStoreRootBalance(state.Root, state.Bytes, state.Capacity))],
            moves.Count,
            moves.Sum(move => move.CopyBytes));
    }

    /// <summary>Moves blobs out of every root that exceeds its soft byte target into roots with
    /// room, verifying every source and target copy exactly as a relocation does. The plan is
    /// derived from the layout and the configured targets, never from a caller-supplied pair;
    /// roots without a target receive overflow but are never drained. A root with no destination
    /// room keeps its excess and is reported in the result. The operation is resumable and leaves
    /// a corrupt source in place.</summary>
    /// <param name="ct">Cancels between blobs and inside a copy.</param>
    public async Task<ContentStoreRebalance> RebalanceAsync(CancellationToken ct)
    {
        var states = SnapshotBalance(ct);
        var moves = PlanMoves(states, ct);
        long moved = 0;
        long skipped = 0;
        long movedBytes = 0;
        var corrupt = new List<ContentStoreCorruption>();
        foreach (var move in moves)
        {
            ct.ThrowIfCancellationRequested();
            var source = states[move.Source].Root;
            var target = states[move.Target].Root;
            if (!File.Exists(BlobPath(source, move.Id)))
                continue; // another process already moved or collected this address
            var outcome = await RelocateOneAsync(source, target, move.Id, corrupt, ct)
                .ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case RelocationKind.Moved:
                    moved++;
                    movedBytes += outcome.Bytes;
                    break;
                case RelocationKind.Skipped:
                    skipped++;
                    break;
            }
        }

        InvalidateRootBytes();
        var after = SnapshotBalance(ct);
        corrupt.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return new ContentStoreRebalance(
            [.. after.Select(state =>
                new ContentStoreRootBalance(state.Root, state.Bytes, state.Capacity))],
            moved,
            skipped,
            movedBytes,
            corrupt);
    }

    private List<RootState> SnapshotBalance(CancellationToken ct = default)
    {
        var states = new List<RootState>(_roots.Length);
        for (var index = 0; index < _roots.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            states.Add(new RootState(
                index,
                _roots[index],
                RootBytes(_roots[index]),
                _capacities.TryGetValue(_roots[index], out var capacity) ? capacity : null,
                AvailableFreeBytes(_roots[index])));
        }
        return states;
    }

    /// <summary>Chooses the largest blobs first so a target is reached with the fewest copies. A
    /// destination that already holds the address is preferred because it costs no bytes, and a
    /// targeted destination is never filled past its target. A blob no destination can hold is
    /// skipped and a smaller blob is considered instead.</summary>
    private List<RebalanceMove> PlanMoves(
        List<RootState> states, CancellationToken ct)
    {
        var moves = new List<RebalanceMove>();
        if (_capacities.Count == 0)
            return moves;

        for (var sourceIndex = 0; sourceIndex < states.Count; sourceIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var source = states[sourceIndex];
            if (source.Capacity is not { } target || source.Bytes <= target)
                continue;

            var blobs = new List<(BlobId Id, long Size)>();
            foreach (var id in EnumerateRoot(source.Root))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    blobs.Add((id, new FileInfo(BlobPath(source.Root, id)).Length));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A blob collected while the plan is built is no longer excess to move.
                }
            }
            blobs.Sort((left, right) =>
            {
                var bySize = right.Size.CompareTo(left.Size);
                return bySize != 0 ? bySize : string.CompareOrdinal(
                    left.Id.ToString(), right.Id.ToString());
            });

            foreach (var (id, size) in blobs)
            {
                ct.ThrowIfCancellationRequested();
                if (source.Bytes <= target)
                    break;
                var destination = FindDestination(states, sourceIndex, id, size);
                if (destination is null)
                    continue;
                var holds = File.Exists(BlobPath(destination.Root, id));
                moves.Add(new RebalanceMove(
                    sourceIndex, destination.Index, id, holds ? 0 : size));
                source.Bytes -= size;
                if (!holds)
                    destination.Place(size);
            }
        }

        return moves;
    }

    private static RootState? FindDestination(
        List<RootState> states, int sourceIndex, BlobId id, long size)
    {
        RootState? best = null;
        var bestHeadroom = -1L;
        for (var index = 0; index < states.Count; index++)
        {
            if (index == sourceIndex)
                continue;
            var state = states[index];
            if (File.Exists(BlobPath(state.Root, id)))
                return state;
            var headroom = state.Headroom;
            if (headroom < size || headroom <= bestHeadroom)
                continue;
            best = state;
            bestHeadroom = headroom;
        }
        return best;
    }

    private sealed class RootState(
        int index,
        string root,
        long bytes,
        long? capacity,
        long? freeBytes)
    {
        public int Index { get; } = index;

        public string Root { get; } = root;

        public long Bytes { get; set; } = bytes;

        public long? Capacity { get; } = capacity;

        public long? FreeBytes { get; set; } = freeBytes;

        public long Headroom => Capacity is { } target
            ? Math.Max(0, Math.Min(target - Bytes, FreeBytes ?? long.MaxValue))
            : Math.Max(0, FreeBytes ?? 0);

        public void Place(long size)
        {
            Bytes += size;
            if (FreeBytes is { } free)
                FreeBytes = Math.Max(0, free - size);
        }
    }

    private readonly record struct RebalanceMove(
        int Source, int Target, BlobId Id, long CopyBytes);

    /// <summary>Moves every blob held by one configured root into another without ever putting the
    /// source at risk: each source blob is re-hashed first, the target copy is written to a unique
    /// pending name, re-hashed, sealed and published by rename, and only then is the source copy
    /// removed. A target that already holds a valid copy is skipped rather than copied again, and
    /// its source copy is still removed, so a completed relocation drains exactly the source root.
    /// A blob whose source bytes no longer name it is reported and left in place; it is never
    /// moved. The operation is resumable: a run that stopped after publishing but before deleting
    /// finds the verified target copy and finishes the removal, and a run cancelled mid-copy
    /// leaves the source untouched and deletes its pending file.</summary>
    /// <param name="sourceRoot">A configured root to drain; compared by full path.</param>
    /// <param name="targetRoot">A different configured root to fill; an absent root is created
    /// when the first blob is placed in it.</param>
    /// <param name="ct">Cancels the walk between blobs and the bytes of a copy.</param>
    /// <exception cref="ArgumentException">Either root is not configured, or they are the same
    /// root after normalization.</exception>
    public async Task<ContentStoreRelocation> RelocateAsync(
        string sourceRoot, string targetRoot, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sourceRoot);
        ArgumentNullException.ThrowIfNull(targetRoot);
        var source = ResolveConfiguredRoot(sourceRoot, nameof(sourceRoot));
        var target = ResolveConfiguredRoot(targetRoot, nameof(targetRoot));
        if (PathComparison.Equals(ComparableRoot(source), ComparableRoot(target)))
            throw new ArgumentException(
                "source and target must be different content-store roots", nameof(targetRoot));
        ct.ThrowIfCancellationRequested();

        long moved = 0;
        long skipped = 0;
        long movedBytes = 0;
        var corrupt = new List<ContentStoreCorruption>();
        foreach (var id in EnumerateRoot(source))
        {
            ct.ThrowIfCancellationRequested();
            var outcome = await RelocateOneAsync(source, target, id, corrupt, ct)
                .ConfigureAwait(false);
            switch (outcome.Kind)
            {
                case RelocationKind.Moved:
                    moved++;
                    movedBytes += outcome.Bytes;
                    break;
                case RelocationKind.Skipped:
                    skipped++;
                    break;
            }
        }

        InvalidateRootBytes();
        corrupt.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return new ContentStoreRelocation(source, target, moved, skipped, movedBytes, corrupt);
    }

    /// <summary>Moves one verified blob between configured roots. The caller receives the bytes
    /// that crossed; a target copy that already verified removes only the source and reports
    /// <see cref="RelocationKind.Skipped"/>, while a corrupt source is reported and left alone.
    /// </summary>
    private async Task<RelocationOutcome> RelocateOneAsync(
        string source,
        string target,
        BlobId id,
        List<ContentStoreCorruption> corrupt,
        CancellationToken ct)
    {
        var from = BlobPath(source, id);
        if (SafeTree.Available)
            return await RelocateOneLinuxAsync(source, target, id, from, corrupt, ct)
                .ConfigureAwait(false);

        long size;
        try
        {
            var actual = await DigestAsync(from, id.Algorithm, ct).ConfigureAwait(false);
            if (actual != id)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(from), id.ToString(), actual.ToString(), null));
                return RelocationOutcome.Failed;
            }
            size = new FileInfo(from).Length;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(from), id.ToString(), null, e.Message));
            return RelocationOutcome.Failed;
        }

        var to = BlobPath(target, id);
        if (File.Exists(to))
        {
            if (await TargetHoldsAsync(to, id, corrupt, ct).ConfigureAwait(false))
            {
                if (RemoveSource(source, Path.GetRelativePath(source, from), from, id, corrupt))
                    return RelocationOutcome.Skipped;
            }
            return RelocationOutcome.Failed;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(to), id.ToString(), null, e.Message));
            return RelocationOutcome.Failed;
        }

        var pending = $"{to}.re-pending-{Guid.NewGuid():N}";
        var published = false;
        try
        {
            await CopyDurableAsync(from, pending, ct).ConfigureAwait(false);
            var actual = await DigestAsync(pending, id.Algorithm, ct).ConfigureAwait(false);
            if (actual != id)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(from), id.ToString(), actual.ToString(), null));
                return RelocationOutcome.Failed;
            }

            File.Move(pending, to, overwrite: false);
            published = true;
            Seal(to);
            if (RemoveSource(source, Path.GetRelativePath(source, from), from, id, corrupt))
                return RelocationOutcome.Moved(size);
            return RelocationOutcome.Failed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (IOException) when (File.Exists(to))
        {
            // Another writer published the same address while this copy was staged. The
            // source is only removed once that copy verifies, so a race never loses bytes.
            if (await TargetHoldsAsync(to, id, corrupt, ct).ConfigureAwait(false))
            {
                if (RemoveSource(source, Path.GetRelativePath(source, from), from, id, corrupt))
                    return RelocationOutcome.Skipped;
            }
            return RelocationOutcome.Failed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(from), id.ToString(), null, e.Message));
            return RelocationOutcome.Failed;
        }
        finally
        {
            if (!published && File.Exists(pending))
            {
                try
                {
                    File.Delete(pending);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A pending file left behind is a stray, not a moved or lost blob; the
                    // address it was staging is still absent from the target.
                }
            }
        }
    }

    /// <summary>Relocates one blob with every path anchored: the source is opened without
    /// following a final link, hashed from that descriptor, copied to a random temporary file
    /// inside the target directory, and published by rename. A fan-out or parent swapped after the
    /// address check therefore fails the open or lands in the already-open directory.</summary>
    private async Task<RelocationOutcome> RelocateOneLinuxAsync(
        string source,
        string target,
        BlobId id,
        string from,
        List<ContentStoreCorruption> corrupt,
        CancellationToken ct)
    {
        var fromRelative = Path.GetRelativePath(source, from);
        SafeFileHandle sourceParent;
        try
        {
            sourceParent = new SafeFileHandle(
                (IntPtr)SafeTree.OpenDirectory(
                    source, Path.GetDirectoryName(fromRelative)!, create: false),
                ownsHandle: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(from), id.ToString(), null, e.Message));
            return RelocationOutcome.Failed;
        }

        using (sourceParent)
        using (var sourceFile = SafeTree.OpenRead(
            (int)sourceParent.DangerousGetHandle(), Path.GetFileName(fromRelative)))
        {
            var actual = await DigestHandleAsync(sourceFile, id.Algorithm, ct)
                .ConfigureAwait(false);
            if (actual != id)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(from), id.ToString(), actual.ToString(), null));
                return RelocationOutcome.Failed;
            }

            long size;
            try
            {
                size = RandomAccess.GetLength(sourceFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(from), id.ToString(), null, e.Message));
                return RelocationOutcome.Failed;
            }

            var to = BlobPath(target, id);
            var toRelative = Path.GetRelativePath(target, to);
            if (IsAddressable(target, id))
            {
                if (await TargetHoldsAsync(to, id, corrupt, ct).ConfigureAwait(false)
                    && RemoveSource(source, fromRelative, from, id, corrupt))
                    return RelocationOutcome.Skipped;
                return RelocationOutcome.Failed;
            }

            if (File.Exists(to))
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(to), id.ToString(), "the target address is a link", null));
                return RelocationOutcome.Failed;
            }

            int parent;
            try
            {
                parent = SafeTree.OpenDirectory(
                    target, Path.GetDirectoryName(toRelative)!, create: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(to), id.ToString(), null, e.Message));
                return RelocationOutcome.Failed;
            }

            try
            {
                try
                {
                    _ = SafeTree.Publish(
                        parent, Path.GetFileName(toRelative),
                        (int)sourceFile.DangerousGetHandle(),
                        MaterializationPolicy.Independent,
                        replace: false);
                }
                catch (IOException) when (IsAddressable(target, id))
                {
                    if (await TargetHoldsAsync(to, id, corrupt, ct).ConfigureAwait(false)
                        && RemoveSource(source, fromRelative, from, id, corrupt))
                        return RelocationOutcome.Skipped;
                    return RelocationOutcome.Failed;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    corrupt.Add(new ContentStoreCorruption(
                        StoreRelative(to), id.ToString(), null, e.Message));
                    return RelocationOutcome.Failed;
                }

                SafeTree.Seal(target, toRelative);
                if (RemoveSource(source, fromRelative, from, id, corrupt))
                    return RelocationOutcome.Moved(size);
                return RelocationOutcome.Failed;
            }
            finally
            {
                _ = SafeTree.Close(parent);
            }
        }
    }

    internal static async Task<BlobId> DigestHandleAsync(
        SafeFileHandle handle, string algorithm, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(BlobId.Name(algorithm));
        var buffer = new byte[1 << 16];
        long offset = 0;
        int read;
        while ((read = await RandomAccess.ReadAsync(handle, buffer, offset, ct)
                   .ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            offset += read;
        }
        return new BlobId(algorithm, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    private enum RelocationKind
    {
        Moved,
        Skipped,
        Failed,
    }

    private readonly record struct RelocationOutcome(RelocationKind Kind, long Bytes)
    {
        public static RelocationOutcome Failed => new(RelocationKind.Failed, 0);

        public static RelocationOutcome Skipped => new(RelocationKind.Skipped, 0);

        public static RelocationOutcome Moved(long bytes) => new(RelocationKind.Moved, bytes);
    }

    /// <summary>Verifies a target-resident blob before its source is allowed to go. A target copy
    /// that does not name the address is reported, not overwritten, because silently replacing
    /// bytes the store already advertised would be a repair this operation must not perform.</summary>
    private async Task<bool> TargetHoldsAsync(
        string target, BlobId id, List<ContentStoreCorruption> corrupt, CancellationToken ct)
    {
        try
        {
            var actual = await DigestAsync(target, id.Algorithm, ct).ConfigureAwait(false);
            if (actual == id)
                return true;
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(target), id.ToString(), actual.ToString(), null));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(target), id.ToString(), null, e.Message));
        }
        return false;
    }

    /// <summary>Removes one verified source copy, lifting the read-only seal only where the
    /// platform needs it. Returns false and reports the failure rather than throwing, because a
    /// refused removal leaves a valid duplicate and must not abort the rest of the walk.</summary>
    private bool RemoveSource(
        string root, string relative, string from, BlobId id,
        List<ContentStoreCorruption> corrupt)
    {
        try
        {
            if (SafeTree.Available)
            {
                SafeTree.Delete(root, relative);
                return true;
            }
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetAttributes(from, FileAttributes.Normal);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // The delete below reports the real failure if the seal cannot be cleared.
                }
            }
            File.Delete(from);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            corrupt.Add(new ContentStoreCorruption(
                StoreRelative(from), id.ToString(), null, e.Message));
            return false;
        }
    }

    /// <summary>Copies bytes into a pending file and forces them to the device before the caller
    /// verifies and publishes it, so a rename never exposes content that a crash could truncate.</summary>
    private static async Task CopyDurableAsync(
        string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        await using var output = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1 << 16, useAsync: true);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    /// <summary>The configured root a caller named, matched by full path so a relative argument,
    /// a trailing separator or case on Windows still identifies the root it means.</summary>
    private string ResolveConfiguredRoot(string root, string paramName)
    {
        var full = ComparableRoot(root);
        foreach (var configured in _roots)
        {
            if (PathComparison.Equals(ComparableRoot(configured), full))
                return configured;
        }
        throw new ArgumentException(
            $"'{root}' is not a configured content-store root", paramName);
    }

    /// <summary>A root path reduced to the form two spellings of one directory agree on: fully
    /// qualified and without a trailing separator (except a filesystem root).</summary>
    private static string ComparableRoot(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>The blobs one root holds, read from the same layout <see cref="Enumerate"/> walks
    /// but restricted to that root. Non-blob files, including <c>.re-pending</c> strays, are not
    /// addressable and are skipped.</summary>
    private static IEnumerable<BlobId> EnumerateRoot(string root)
    {
        foreach (var algorithm in BlobId.Algorithms)
        {
            var algorithmRoot = Path.Combine(root, algorithm);
            if (!Directory.Exists(algorithmRoot)
                || new DirectoryInfo(algorithmRoot).LinkTarget is not null)
                continue;
            foreach (var fanout in Directory.EnumerateDirectories(algorithmRoot))
            {
                if (new DirectoryInfo(fanout).LinkTarget is not null)
                    continue;
                foreach (var file in Directory.EnumerateFiles(fanout))
                {
                    if (new FileInfo(file).LinkTarget is not null
                        || !IsBlobPath(root, file))
                        continue;
                    var hex = Path.GetFileName(file);
                    if (BlobId.TryParse($"{algorithm}:{hex}", out var id)
                        && IsAddressable(root, id))
                        yield return id;
                }
            }
        }
    }

    /// <summary>What the store spends on content, read from the same layout <see cref="Enumerate"/>
    /// walks. A blob held in more than one root is one entry, not two. No root is created and no
    /// file is touched beyond opening it for its length, so a monitoring surface can call this
    /// without changing what it measures.</summary>
    public ContentStoreUsage Usage()
    {
        var algorithms = new SortedDictionary<string, (long Count, long Bytes)>(StringComparer.Ordinal);
        long blobs = 0;
        long total = 0;
        foreach (var id in Enumerate())
        {
            long size;
            try
            {
                size = new FileInfo(PathOf(id)).Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A blob collected while the audit walks is simply not part of this measurement.
                continue;
            }

            var previous = algorithms.GetValueOrDefault(id.Algorithm);
            algorithms[id.Algorithm] = (previous.Count + 1, previous.Bytes + size);
            blobs++;
            total += size;
        }

        return new ContentStoreUsage(
            blobs,
            total,
            [.. algorithms.Select(pair => new ContentStoreAlgorithmUsage(
                pair.Key, pair.Value.Count, pair.Value.Bytes))])
        {
            Roots = RootUsage(),
        };
    }

    /// <summary>Usage of each configured root, counted independently: a blob named by two roots
    /// counts against both, so these bytes can exceed the deduplicated
    /// <see cref="ContentStoreUsage.TotalBytes"/>. An absent root reads as zero and is not
    /// created.</summary>
    public IReadOnlyList<ContentStoreRootUsage> RootUsage()
    {
        var roots = new List<ContentStoreRootUsage>(_roots.Length);
        foreach (var root in _roots)
        {
            long blobs = 0;
            long bytes = 0;
            foreach (var id in EnumerateRoot(root))
            {
                try
                {
                    bytes += new FileInfo(BlobPath(root, id)).Length;
                    blobs++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Collected while the audit walks; not part of this measurement.
                }
            }
            roots.Add(new ContentStoreRootUsage(
                root,
                blobs,
                bytes,
                _capacities.TryGetValue(root, out var capacity) ? capacity : null,
                AvailableFreeBytes(root)));
        }
        return roots;
    }

    /// <summary>Re-hashes every blob the store holds and reports each one whose bytes no longer
    /// name it. A blob held in more than one root is checked once. With
    /// <paramref name="includeStrays"/> the walk also names files outside the
    /// <c>&lt;algorithm&gt;/&lt;2-hex&gt;/&lt;hex&gt;</c> layout, which are never blobs however
    /// plausible their name. Verification only reads: a corrupt blob or a stray is reported, not
    /// deleted, moved or repaired, because deciding what content should exist is the caller's
    /// business.</summary>
    /// <param name="includeStrays">Whether files that are not addressable blobs are reported.</param>
    /// <param name="ct">Cancels the walk between blobs and files.</param>
    public async Task<ContentStoreVerification> VerifyAsync(
        bool includeStrays, CancellationToken ct)
    {
        var corrupt = new List<ContentStoreCorruption>();
        long checkedBlobs = 0;
        foreach (var id in Enumerate())
        {
            ct.ThrowIfCancellationRequested();
            var blob = FindPath(id) ?? PathOf(id);
            checkedBlobs++;
            try
            {
                var actual = await DigestAsync(blob, id.Algorithm, ct).ConfigureAwait(false);
                if (actual != id)
                    corrupt.Add(new ContentStoreCorruption(
                        StoreRelative(blob), id.ToString(), actual.ToString(), null));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                corrupt.Add(new ContentStoreCorruption(
                    StoreRelative(blob), id.ToString(), null, e.Message));
            }
        }

        IReadOnlyList<string> strays = [];
        if (includeStrays)
        {
            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var root in _roots)
            {
                if (!Directory.Exists(root))
                    continue;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(
                                 root, "*", SearchOption.AllDirectories))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!IsBlobPath(root, file))
                            found.Add(Path.GetRelativePath(root, file));
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A directory that disappears mid-walk ends the stray list at what was reachable.
                }
            }

            strays = [.. found];
        }

        corrupt.Sort((left, right) => string.CompareOrdinal(left.Path, right.Path));
        return new ContentStoreVerification(checkedBlobs, corrupt, strays);
    }

    /// <summary>Reports a blob path relative to the deepest configured root that contains it,
    /// falling back to the primary root when no configured root does.</summary>
    private string StoreRelative(string path)
    {
        var full = Path.GetFullPath(path);
        string? containing = null;
        foreach (var root in _roots)
        {
            var fullRoot = Path.GetFullPath(root);
            var prefix = Path.EndsInDirectorySeparator(fullRoot)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;
            if (full.Equals(fullRoot, PathStringComparison)
                || full.StartsWith(prefix, PathStringComparison)
                || full.StartsWith(
                    prefix.Replace(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    PathStringComparison))
            {
                if (containing is null || fullRoot.Length > containing.Length)
                    containing = fullRoot;
            }
        }
        return Path.GetRelativePath(containing ?? Root, full);
    }

    /// <summary>The layout check strays are found by: three relative components, a known
    /// algorithm, the fan-out directory equal to the digest's first two digits, and a digest the
    /// parser accepts. A file that fails any part is not addressable and therefore not a blob.</summary>
    private static bool IsBlobPath(string root, string path)
    {
        var parts = Path.GetRelativePath(root, path)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length == 3
            && BlobId.TryParse($"{parts[0]}:{parts[2]}", out var id)
            && string.Equals(parts[1], id.Hex[..2], StringComparison.Ordinal);
    }

    private static async Task VerifyExistingAsync(
        string blob, BlobId expected, CancellationToken ct)
    {
        var actual = await DigestAsync(blob, expected.Algorithm, ct);
        if (actual != expected)
            throw new IOException(
                $"stored blob {expected} contains {actual}; refusing corrupted content");
    }

    private static Materialization Place(string blob, string pending, MaterializationPolicy policy)
    {
        if (policy.Reflink && FileLinks.TryClone(blob, pending))
            return Materialization.Reflink;

        if (policy.Hardlink && FileLinks.TryHardLink(pending, blob))
            return Materialization.Hardlink;

        using var source = new FileStream(blob, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var destination = new FileStream(pending, FileMode.CreateNew, FileAccess.Write);
        source.CopyTo(destination);
        destination.Flush();
        return Materialization.Copy;
    }

    /// <summary>Makes a blob read-only: the store's promise is that content never changes under a
    /// name, and a hardlinked target would otherwise be a writable handle on shared bytes.</summary>
    private static void Seal(string blob)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                File.SetAttributes(blob, FileAttributes.ReadOnly);
            else
                File.SetUnixFileMode(
                    blob,
                    UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or PlatformNotSupportedException)
        {
            // A store on a filesystem without modes is still content-addressed; the seal is a
            // guard against accident, not the reason the address holds.
        }
    }
}

/// <summary>The two ways one file can become another without copying its bytes. No BCL API reaches
/// either, so both are direct calls, and both answer "no" rather than throw: the ladder above needs
/// a filesystem's refusal to be an ordinary result.</summary>
internal static class FileLinks
{
    /// <summary>Linux <c>FICLONE</c>: <c>_IOW(0x94, 9, int)</c>. Cloning is per-filesystem, so this
    /// is asked and never assumed - the same ioctl the probe uses, so what was measured is what
    /// runs.</summary>
    private const ulong FiClone = 0x40049409;

    /// <summary>Shares extents copy-on-write; <paramref name="clone"/> must not exist.</summary>
    public static bool TryClone(string source, string clone)
    {
        if (OperatingSystem.IsWindows())
            return false; // NTFS has no clone; ReFS block cloning needs a different call entirely

        SafeFileHandle? from = null;
        SafeFileHandle? to = null;
        try
        {
            from = File.OpenHandle(source, FileMode.Open, FileAccess.Read);
            to = File.OpenHandle(clone, FileMode.CreateNew, FileAccess.Write);
            if (Ioctl((int)to.DangerousGetHandle(), FiClone, (int)from.DangerousGetHandle()) == 0)
                return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Treated as "this filesystem will not clone"; the caller copies instead.
        }
        finally
        {
            from?.Dispose();
            to?.Dispose();
        }

        File.Delete(clone); // an empty destination left by a refused clone would fail the copy below
        return false;
    }

    /// <summary>Creates a hard link, or answers false when the filesystem will not.</summary>
    public static bool TryHardLink(string link, string target)
    {
        try
        {
            CreateHardLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Creates a real hard link (no BCL API exists, hence the two platform calls).</summary>
    public static void CreateHardLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!CreateHardLinkWindows(link, target, IntPtr.Zero))
                throw new IOException($"CreateHardLink('{link}', '{target}') failed");
        }
        else if (LinkUnix(target, link) != 0)
        {
            throw new IOException($"link('{target}', '{link}') failed");
        }
    }

    [DllImport("libc", SetLastError = true, EntryPoint = "ioctl")]
    private static extern int Ioctl(int file, ulong request, int argument);

    [DllImport("libc", SetLastError = true, EntryPoint = "link")]
    private static extern int LinkUnix(string target, string link);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateHardLink")]
    private static extern bool CreateHardLinkWindows(string link, string target, IntPtr securityAttributes);
}

/// <summary>One algorithm's share of a store, counted from the layout rather than remembered in a
/// side table, so the answer survives restarts and manual removal.</summary>
/// <param name="Algorithm">Lower-case hash name.</param>
/// <param name="BlobCount">Blobs held under this algorithm.</param>
/// <param name="TotalBytes">Sum of those blobs' bytes.</param>
public sealed record ContentStoreAlgorithmUsage(string Algorithm, long BlobCount, long TotalBytes);

/// <summary>A soft byte target for one configured content-store root. A target is a placement
/// preference, not a write quota: admission prefers a root below it, and <c>rl storage
/// rebalance</c> moves overflow to roots with room.</summary>
/// <param name="Root">A configured root, matched by full path.</param>
/// <param name="CapacityBytes">Target content bytes for that root; must not be negative.</param>
public sealed record ContentStoreRootCapacity(string Root, long CapacityBytes);

/// <summary>Usage of one root as named by its layout. Unlike the deduplicated store total, a blob
/// held by two roots is counted in both; a hard link also counts under each name.</summary>
/// <param name="Root">The configured root.</param>
/// <param name="BlobCount">Blobs named under this root.</param>
/// <param name="Bytes">Bytes of the blobs named under this root.</param>
/// <param name="CapacityBytes">The configured soft target, when there is one.</param>
/// <param name="FreeBytes">Available bytes on the volume, when the probe answered.</param>
public sealed record ContentStoreRootUsage(
    string Root,
    long BlobCount,
    long Bytes,
    long? CapacityBytes,
    long? FreeBytes);

/// <summary>What a store holds: blob count, total bytes and the same numbers per algorithm.</summary>
/// <param name="BlobCount">Blobs the layout names.</param>
/// <param name="TotalBytes">Total bytes of those blobs.</param>
/// <param name="Algorithms">The split by algorithm, ordered by name.</param>
public sealed record ContentStoreUsage(
    long BlobCount,
    long TotalBytes,
    IReadOnlyList<ContentStoreAlgorithmUsage> Algorithms)
{
    /// <summary>Usage per configured root, in root order. Empty when a caller constructs
    /// the record itself rather than reading <see cref="ContentStore.Usage"/>.</summary>
    public IReadOnlyList<ContentStoreRootUsage> Roots { get; init; } = [];
}

/// <summary>A blob whose bytes no longer hash to its address. <paramref name="Path"/> is relative
/// to the store root, and exactly one of <paramref name="Actual"/> and <paramref name="Error"/> is
/// present: the digest that was found, or why the blob could not be read.</summary>
/// <param name="Path">Store-relative path of the blob.</param>
/// <param name="Expected">The address the blob was stored under.</param>
/// <param name="Actual">The digest the bytes produced, when they could be read.</param>
/// <param name="Error">Why the blob could not be read, when it could not.</param>
public sealed record ContentStoreCorruption(
    string Path,
    string Expected,
    string? Actual,
    string? Error);

/// <summary>The outcome of a read-only integrity walk: how many blobs were hashed, which failed,
/// and, when asked for, the files that are not blobs at all.</summary>
/// <param name="Checked">Blobs whose bytes were hashed.</param>
/// <param name="Corrupt">Blobs that no longer match their address.</param>
/// <param name="Strays">Files outside the blob layout, empty unless asked for.</param>
public sealed record ContentStoreVerification(
    long Checked,
    IReadOnlyList<ContentStoreCorruption> Corrupt,
    IReadOnlyList<string> Strays)
{
    /// <summary>True when every blob still names its content; strays do not affect it.</summary>
    public bool Healthy => Corrupt.Count == 0;
}

/// <summary>What one root-to-root relocation did: how many blobs were copied and removed, how many
/// were already present in the target and only removed from the source, and how many bytes actually
/// crossed. <paramref name="Corrupt"/> names every blob that could not be moved because either its
/// source no longer named it or the target copy did not; those sources are left in place.</summary>
/// <param name="Source">The configured root that was drained.</param>
/// <param name="Target">The configured root that received the blobs.</param>
/// <param name="Moved">Blobs copied to the target and then removed from the source.</param>
/// <param name="Skipped">Blobs whose target copy already verified; only the source was removed.</param>
/// <param name="MovedBytes">Bytes of the blobs counted in <paramref name="Moved"/>.</param>
/// <param name="Corrupt">Blobs left where they were because moving them would move bad bytes.</param>
public sealed record ContentStoreRelocation(
    string Source,
    string Target,
    long Moved,
    long Skipped,
    long MovedBytes,
    IReadOnlyList<ContentStoreCorruption> Corrupt)
{
    /// <summary>True when every source blob either moved or was already safely present.</summary>
    public bool Healthy => Corrupt.Count == 0;
}

/// <summary>One root's size before or after a rebalance, with the soft target that decided it.
/// <see cref="Bytes"/> is the projected size in a plan and the observed size in a completed
/// rebalance.</summary>
/// <param name="Root">The configured root.</param>
/// <param name="Bytes">Physical content bytes on that root.</param>
/// <param name="CapacityBytes">The configured target, when there is one.</param>
public sealed record ContentStoreRootBalance(string Root, long Bytes, long? CapacityBytes);

/// <summary>What a rebalance would do: the projected size of every root, how many blobs would
/// cross, and how many bytes those copies add to the destinations. A blob already present in its
/// destination counts as a move but contributes no copied bytes.</summary>
/// <param name="Roots">Projected per-root sizes, in configured order.</param>
/// <param name="MoveCount">Blobs the plan would relocate or remove as duplicates.</param>
/// <param name="MoveBytes">Bytes the plan would copy between roots.</param>
public sealed record ContentStoreRebalancePlan(
    IReadOnlyList<ContentStoreRootBalance> Roots,
    long MoveCount,
    long MoveBytes)
{
    /// <summary>True when every targeted root is at or below its target after the plan.</summary>
    public bool WithinTargets => Roots.All(root =>
        root.CapacityBytes is not { } capacity || root.Bytes <= capacity);
}

/// <summary>What a rebalance moved and where every root ended. <paramref name="Moved"/> counts
/// copied blobs, <paramref name="Skipped"/> counts blobs whose destination already held verified
/// bytes and whose source copy was removed, and <paramref name="MovedBytes"/> is the bytes that
/// actually crossed. A root still over target means no destination had room; its excess is left
/// in place rather than forced into a full or over-target root.</summary>
/// <param name="Roots">Observed per-root sizes after the walk.</param>
/// <param name="Moved">Blobs copied to another root and removed from their source.</param>
/// <param name="Skipped">Blobs already verified in the destination; only the source was removed.</param>
/// <param name="MovedBytes">Bytes of the blobs counted in <paramref name="Moved"/>.</param>
/// <param name="Corrupt">Blobs left where they were because moving them would move bad bytes.</param>
public sealed record ContentStoreRebalance(
    IReadOnlyList<ContentStoreRootBalance> Roots,
    long Moved,
    long Skipped,
    long MovedBytes,
    IReadOnlyList<ContentStoreCorruption> Corrupt)
{
    /// <summary>True when no blob failed verification.</summary>
    public bool Healthy => Corrupt.Count == 0;

    /// <summary>True when every targeted root ended at or below its target.</summary>
    public bool WithinTargets => Roots.All(root =>
        root.CapacityBytes is not { } capacity || root.Bytes <= capacity);
}
