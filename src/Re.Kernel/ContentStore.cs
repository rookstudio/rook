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
/// keeps no provenance — it holds bytes under an address and nothing about who wanted them.</summary>
public sealed class ContentStore
{
    private readonly string _root;
    private readonly long? _maxBlobBytes;

    /// <summary>Opens (creating if needed) a store rooted at <paramref name="root"/>.</summary>
    /// <param name="root">Directory that holds immutable blobs.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one blob.</param>
    public ContentStore(string root, long? maxBlobBytes = null)
    {
        if (maxBlobBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxBlobBytes));
        _root = Path.GetFullPath(root);
        _maxBlobBytes = maxBlobBytes;
        Directory.CreateDirectory(_root);
    }

    /// <summary>Where the blobs live; the same volume as the world it serves, or every
    /// materialization degrades to a copy across a device boundary.</summary>
    public string Root => _root;

    /// <summary>Where a blob is or would be. Two levels of fan-out keep directories small enough
    /// for filesystems that still care.</summary>
    public string PathOf(BlobId id) =>
        Path.Combine(_root, id.Algorithm, id.Hex[..2], id.Hex);

    /// <summary>Whether the content is already held.</summary>
    public bool Has(BlobId id) => File.Exists(PathOf(id));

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
    /// deleted because that blob - or the same bytes under another algorithm's address - is already
    /// held, which is where deduplication actually happens. The file is consumed either way, so a
    /// caller cannot keep using the path it passed.</summary>
    public async Task<BlobId> AdmitAsync(string path, string algorithm, CancellationToken ct)
    {
        if (_maxBlobBytes is { } limit && new FileInfo(path).Length > limit)
            throw new IOException($"blob exceeds the store admission limit of {limit} bytes");

        // One read pass names the bytes in every currency the store knows, so an admission can
        // recognise content it already holds under a different algorithm than the one asked for.
        var digests = await DigestAllAsync(path, algorithm, ct);
        var id = digests[algorithm];
        var blob = PathOf(id);
        if (File.Exists(blob))
        {
            await VerifyExistingAsync(blob, id, ct);
            File.Delete(path);
            return id;
        }

        // The same bytes may already sit under a different digest currency - one source promised
        // sha1, another sha256. Publish this address as a share of those bytes rather than a second
        // copy, so cross-algorithm equivalence costs nothing a filesystem can link or clone. A store
        // on a filesystem that can do neither falls through to the honest independent copy below.
        foreach (var (siblingAlgorithm, siblingId) in digests)
        {
            if (string.Equals(siblingAlgorithm, algorithm, StringComparison.Ordinal))
                continue;
            if (File.Exists(PathOf(siblingId)) && await TryShareAsync(siblingId, id, ct))
            {
                File.Delete(path);
                return id;
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        try
        {
            File.Move(path, blob, overwrite: false);
        }
        catch (IOException) when (File.Exists(blob))
        {
            await VerifyExistingAsync(blob, id, ct);
            File.Delete(path);
            return id;
        }

        Seal(blob);
        return id;
    }

    /// <summary>Publishes <paramref name="alias"/> as a link or clone of an equivalent blob already
    /// held under <paramref name="source"/>, so bytes promised in two digest currencies cost one
    /// copy. Both addresses name sealed, immutable content, so a hard link - one inode, no second
    /// bytes - is the right share and a clone is the fallback. Returns false when the source no
    /// longer verifies or the filesystem can neither link nor clone; the caller then stores the
    /// bytes it holds. The alias appears by rename, so a reader never sees a partial share.</summary>
    private async Task<bool> TryShareAsync(BlobId source, BlobId alias, CancellationToken ct)
    {
        var from = PathOf(source);
        try
        {
            await VerifyExistingAsync(from, source, ct);
        }
        catch (IOException)
        {
            return false; // an equivalent blob that no longer holds its content is no basis to share
        }

        var to = PathOf(alias);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        var pending = to + ".re-pending";
        File.Delete(pending);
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

    /// <summary>Puts a held blob at <paramref name="target"/> and says how, degrading down the
    /// ladder when a syscall refuses rather than reporting a share it did not get. The target
    /// appears by rename, so a reader sees the old file or the new one and never a partial clone.</summary>
    public Materialization Materialize(BlobId id, string target, MaterializationPolicy policy)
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

    /// <summary>Every blob the store currently holds, read from the layout on disk. A file whose
    /// path does not spell a valid <see cref="BlobId"/> — a stray, a half-written <c>.re-pending</c>,
    /// anything a fetch or a hand left behind — is skipped rather than reported, because it is not a
    /// blob and a collector must never treat a name it cannot parse as content to reason about.</summary>
    public IEnumerable<BlobId> Enumerate()
    {
        foreach (var algorithm in BlobId.Algorithms)
        {
            var algorithmRoot = Path.Combine(_root, algorithm);
            if (!Directory.Exists(algorithmRoot))
                continue;
            foreach (var fanout in Directory.EnumerateDirectories(algorithmRoot))
            foreach (var file in Directory.EnumerateFiles(fanout))
            {
                var hex = Path.GetFileName(file);
                // The fan-out directory is the first two hex digits of the name; a file misplaced
                // under the wrong prefix is not addressable here and is left for a stray sweep, not
                // reported as a collectable blob.
                if (Path.GetFileName(fanout) != hex[..Math.Min(2, hex.Length)])
                    continue;
                if (BlobId.TryParse($"{algorithm}:{hex}", out var id) && File.Exists(PathOf(id)))
                    yield return id;
            }
        }
    }

    /// <summary>Deletes one held blob, returning true when it existed. A blob is read-only, so the
    /// seal is lifted before the unlink; a blob already gone is a no-op, so a re-run after a partial
    /// collection is safe. This is the only place the store removes content, and it removes exactly
    /// the address it is given — never a range, never a guess.</summary>
    public bool Collect(BlobId id)
    {
        var blob = PathOf(id);
        if (!File.Exists(blob))
            return false;
        try
        {
            // The blob was sealed read-only at admission; on Windows a read-only file cannot be
            // deleted, and a Unix directory write is what actually authorizes the unlink, so clear
            // the attribute first and let the delete speak for permission.
            if (OperatingSystem.IsWindows())
                File.SetAttributes(blob, FileAttributes.Normal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // If the attribute cannot be cleared the delete below will report the real failure.
        }
        File.Delete(blob);
        return true;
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
