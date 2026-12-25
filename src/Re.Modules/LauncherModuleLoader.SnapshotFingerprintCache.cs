using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Modules;

public static partial class LauncherModuleLoader
{
    private const string SnapshotFingerprintCacheFileName = ".fingerprints.json";
    private const int SnapshotFingerprintCacheVersion = 1;
    private const int SnapshotStatxFdcwd = -100;
    private const int SnapshotStatxSymlinkNoFollow = 0x100;
    private const uint SnapshotStatxBasicStats = 0x7ff;
    private const uint SnapshotStatxRequiredMask =
        0x0002 // STATX_MODE
        | 0x0040 // STATX_MTIME
        | 0x0080 // STATX_CTIME
        | 0x0100 // STATX_INO
        | 0x0200; // STATX_SIZE
    private const int SnapshotStatxBufferSize = 256;
    private const uint SnapshotFileTypeMask = 0xF000;
    private const uint SnapshotFileTypeDirectory = 0x4000;
    private const uint SnapshotFileTypeRegular = 0x8000;

    private sealed record SnapshotFingerprintCache(
        int Version,
        string MetadataSignature,
        string Fingerprint);

    private readonly record struct SnapshotMetadataEntry(
        string Relative,
        bool IsDirectory,
        ulong Length,
        long ModifiedSeconds,
        uint ModifiedNanoseconds,
        long ChangedSeconds,
        uint ChangedNanoseconds,
        uint Mode,
        ulong Inode,
        uint DeviceMajor,
        uint DeviceMinor);

    private static ReadOnlySpan<byte> SnapshotMetadataHeader => "rl-module-metadata-v1"u8;

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int SnapshotStatx(
        int dirfd,
        string pathname,
        int flags,
        uint mask,
        [Out] byte[] buffer);

    /// <summary>Returns the ready persistent snapshot for a module without reading source file
    /// contents when the source metadata still matches the cached content fingerprint. A malformed
    /// or stale cache falls back to the exact fingerprint and repairs the sidecar once the matching
    /// generation proves ready. The snapshot bytes are still verified by the caller.</summary>
    private static string? ResolveReadyPersistentSnapshot(
        ModuleManifest manifest,
        string cacheRoot,
        List<string> errors)
    {
        // No generation can match on first install. Hash once, after source admission.
        if (!Directory.Exists(Path.Combine(cacheRoot, manifest.Id)))
            return null;
        var metadataSignature = ComputeSnapshotMetadataSignature(manifest.Directory);
        if (metadataSignature is not null
            && TryReadSnapshotFingerprintCache(
                cacheRoot, manifest.Id, metadataSignature, out var cachedFingerprint))
        {
            var cachedReady = ReadyPersistentSnapshotPath(
                manifest.Id, cacheRoot, cachedFingerprint);
            if (cachedReady is not null)
                return cachedReady;
        }

        var fingerprint = ModuleFingerprint(manifest.Directory, errors);
        if (fingerprint is null)
            return null;
        var ready = ReadyPersistentSnapshotPath(manifest.Id, cacheRoot, fingerprint);
        if (ready is null)
            return null;
        UpdateSnapshotFingerprintCache(
            cacheRoot, manifest.Id, manifest.Directory, metadataSignature, fingerprint);
        return ready;
    }

    /// <summary>Stores the metadata signature to exact fingerprint mapping only when the source
    /// metadata did not change around the exact hash and the generation is already ready. Cache
    /// writes are best-effort derived state and never fail admission.</summary>
    private static void UpdateSnapshotFingerprintCache(
        string cacheRoot,
        string moduleId,
        string directory,
        string? metadataSignatureBefore,
        string fingerprint)
    {
        if (metadataSignatureBefore is null)
            return;
        var metadataSignatureAfter = ComputeSnapshotMetadataSignature(directory);
        if (metadataSignatureAfter is null
            || !string.Equals(
                metadataSignatureBefore, metadataSignatureAfter, StringComparison.Ordinal))
        {
            return;
        }
        TryStoreSnapshotFingerprintCache(
            cacheRoot, moduleId, metadataSignatureAfter, fingerprint);
    }

    private static bool TryReadSnapshotFingerprintCache(
        string cacheRoot,
        string moduleId,
        string metadataSignature,
        out string fingerprint)
    {
        fingerprint = string.Empty;
        try
        {
            var cache = AtomicFile.ReadJson<SnapshotFingerprintCache>(
                SnapshotFingerprintCachePath(cacheRoot, moduleId));
            if (cache is not
                {
                    Version: SnapshotFingerprintCacheVersion,
                    MetadataSignature: not null,
                    Fingerprint: not null,
                })
            {
                return false;
            }
            if (!IsSnapshotObjectDigest(cache.MetadataSignature)
                || !IsSnapshotObjectDigest(cache.Fingerprint)
                || !string.Equals(
                    cache.MetadataSignature, metadataSignature, StringComparison.Ordinal))
            {
                return false;
            }
            fingerprint = cache.Fingerprint;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or System.Text.Json.JsonException
            or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static void TryStoreSnapshotFingerprintCache(
        string cacheRoot,
        string moduleId,
        string metadataSignature,
        string fingerprint)
    {
        if (!IsSnapshotObjectDigest(metadataSignature)
            || !IsSnapshotObjectDigest(fingerprint))
        {
            return;
        }
        try
        {
            var moduleRoot = Path.Combine(Path.GetFullPath(cacheRoot), moduleId);
            if (!Directory.Exists(moduleRoot))
                return;
            AtomicFile.WriteJson(
                Path.Combine(moduleRoot, SnapshotFingerprintCacheFileName),
                new SnapshotFingerprintCache(
                    SnapshotFingerprintCacheVersion, metadataSignature, fingerprint));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            // A read-only or racing cache root still admits through the exact fingerprint path.
        }
    }

    private static string SnapshotFingerprintCachePath(string cacheRoot, string moduleId) =>
        Path.Combine(Path.GetFullPath(cacheRoot), moduleId, SnapshotFingerprintCacheFileName);

    /// <summary>Hashes every source entry's path, type, size, timestamps, mode, inode and device
    /// without opening regular-file contents. On Linux the statx ctime, inode and device fields
    /// catch content rewrites that preserve size and mtime. Platforms without stable ctime
    /// metadata return null so callers fall back to the exact content fingerprint.</summary>
    private static string? ComputeSnapshotMetadataSignature(string directory)
    {
        if (!OperatingSystem.IsLinux() || !BitConverter.IsLittleEndian)
            return null;
        try
        {
            var entries = new List<SnapshotMetadataEntry>();
            var buffer = new byte[SnapshotStatxBufferSize];
            CollectSnapshotMetadataEntries(directory, directory, entries, buffer);
            entries.Sort((left, right) =>
                StringComparer.Ordinal.Compare(left.Relative, right.Relative));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(SnapshotMetadataHeader);
            hash.AppendData(FingerprintSeparator);
            foreach (var entry in entries)
            {
                AppendFingerprint(hash, entry.Relative);
                AppendFingerprintMarker(hash, entry.IsDirectory ? "d"u8 : "f"u8);
                AppendFingerprintNumber(hash, unchecked((long)entry.Length));
                AppendFingerprintNumber(hash, entry.ModifiedSeconds);
                AppendFingerprintNumber(hash, entry.ModifiedNanoseconds);
                AppendFingerprintNumber(hash, entry.ChangedSeconds);
                AppendFingerprintNumber(hash, entry.ChangedNanoseconds);
                AppendFingerprintNumber(hash, entry.Mode);
                AppendFingerprintNumber(hash, unchecked((long)entry.Inode));
                AppendFingerprintNumber(hash, entry.DeviceMajor);
                AppendFingerprintNumber(hash, entry.DeviceMinor);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or DllNotFoundException
            or EntryPointNotFoundException
            or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static void CollectSnapshotMetadataEntries(
        string root,
        string directory,
        List<SnapshotMetadataEntry> entries,
        byte[] buffer)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var relative = Path.GetRelativePath(root, entry);
            if (SnapshotStatx(
                    SnapshotStatxFdcwd,
                    entry,
                    SnapshotStatxSymlinkNoFollow,
                    SnapshotStatxBasicStats,
                    buffer) != 0)
            {
                throw new IOException(
                    $"module directory entry '{relative}' could not be inspected");
            }
            var mask = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            if ((mask & SnapshotStatxRequiredMask) != SnapshotStatxRequiredMask)
            {
                throw new IOException(
                    $"module directory entry '{relative}' has incomplete metadata");
            }
            // struct statx field offsets are fixed across Linux architectures:
            // stx_mode 28, stx_ino 32, stx_size 40, stx_ctime 96, stx_mtime 112,
            // stx_dev_major 136, stx_dev_minor 140.
            var mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(28));
            var type = mode & SnapshotFileTypeMask;
            if (type is not SnapshotFileTypeRegular and not SnapshotFileTypeDirectory)
            {
                throw new IOException(
                    $"module directory entry '{relative}' is not a regular file or directory");
            }
            var metadata = new SnapshotMetadataEntry(
                relative,
                type == SnapshotFileTypeDirectory,
                BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(40)),
                BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(112)),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(120)),
                BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(96)),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(104)),
                mode,
                BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32)),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(136)),
                BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(140)));
            entries.Add(metadata);
            if (metadata.IsDirectory)
                CollectSnapshotMetadataEntries(root, entry, entries, buffer);
        }
    }
}
