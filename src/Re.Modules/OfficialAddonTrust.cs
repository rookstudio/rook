using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The current host identity an official add-on snapshot must match. The RID uses the
/// release packaging vocabulary (<c>linux-x64</c>, <c>osx-arm64</c>, <c>win-x64</c>).</summary>
internal static class OfficialAddonHost
{
    internal const int ContractVersion = ModuleContract.Version;
    internal static readonly TimeSpan MaximumFutureSkew = TimeSpan.FromMinutes(5);

    internal static string Rid
    {
        get
        {
            var os = OperatingSystem.IsLinux() ? "linux"
                : OperatingSystem.IsWindows() ? "win"
                : OperatingSystem.IsMacOS() ? "osx"
                : OperatingSystem.IsFreeBSD() ? "freebsd"
                : "unknown";
            var architecture = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                Architecture.Arm => "arm",
                Architecture.X64 => "x64",
                _ => "unknown",
            };
            return os + "-" + architecture;
        }
    }
}

/// <summary>The detached update-key signatures that authorize one canonical official add-on
/// snapshot. Verification accepts a signature from any configured update anchor (current or the
/// previous anchor during a rotation window) on either the primary <c>.sig</c> or the rotation
/// <c>.sig.next</c>. Module, registry and enrollment keys are never accepted here.</summary>
internal static class OfficialAddonSignatures
{
    internal static byte[] Sign(OfficialAddonInventory inventory, ECDsa privateKey)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(privateKey);
        return privateKey.SignData(
            inventory.SignatureInputBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
    }

    internal static string? Verify(
        OfficialAddonInventory inventory,
        byte[]? primarySignature,
        byte[]? nextSignature,
        IReadOnlyList<ECDsa> updateAnchors)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(updateAnchors);
        if (updateAnchors.Count == 0)
            return "no update trust anchor is configured.";
        if ((primarySignature is null || primarySignature.Length == 0)
            && (nextSignature is null || nextSignature.Length == 0))
        {
            return "signature is missing.";
        }

        var input = inventory.SignatureInputBytes();
        string? lastError = null;
        foreach (var signature in new[] { primarySignature, nextSignature })
        {
            if (signature is null || signature.Length == 0)
                continue;
            if (signature.Length > OfficialAddonInventory.MaximumSignatureBytes)
                return $"signature exceeds the {OfficialAddonInventory.MaximumSignatureBytes}-byte bound.";
            var encoded = Convert.ToBase64String(signature);
            foreach (var anchor in updateAnchors)
            {
                var error = ModuleTrustVerifier.VerifySignature(anchor, input, encoded);
                if (error is null)
                    return null;
                lastError = error;
            }
        }
        return lastError ?? "signature is missing or invalid.";
    }

    internal static byte[]? TryReadSignatureFile(string path, out string? error)
    {
        error = null;
        if (!File.Exists(path))
            return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length < 0 || info.Length > OfficialAddonInventory.MaximumSignatureBytes)
            {
                error = $"signature '{path}' exceeds the {OfficialAddonInventory.MaximumSignatureBytes}-byte bound.";
                return null;
            }
            return RegularFile.ReadAllBytes(path, OfficialAddonInventory.MaximumSignatureBytes);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            error = $"signature '{path}' could not be read: {exception.Message}";
            return null;
        }
    }
}

/// <summary>Host-compatibility, freshness, reserved-id and enrollment-namespace checks shared by
/// cache acceptance and runtime admission. A snapshot that cannot target this exact host or
/// contains an id owned by the host release is refused as a whole.</summary>
internal static class OfficialAddonRules
{
    internal static string? ValidateForHost(
        OfficialAddonInventory inventory,
        string expectedRid,
        int expectedContractVersion,
        IReadOnlySet<string>? reservedIds,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (!string.Equals(inventory.Rid, expectedRid, StringComparison.Ordinal))
        {
            return $"Official add-on inventory RID '{inventory.Rid}' does not match this host RID "
                + $"'{expectedRid}'.";
        }
        if (inventory.HostContractVersion != expectedContractVersion)
        {
            return $"Official add-on inventory host contract version "
                + $"{inventory.HostContractVersion} does not match this host contract version "
                + $"{expectedContractVersion}.";
        }
        if (expectedContractVersion != ModuleContract.Version)
        {
            return $"Official add-on host contract version {expectedContractVersion} does not match "
                + $"this build's contract version {ModuleContract.Version}.";
        }
        if (reservedIds is not null)
        {
            foreach (var entry in inventory.Entries)
            {
                if (reservedIds.Contains(entry.Id))
                {
                    return $"Official add-on inventory entry '{entry.Id}' collides with a reserved "
                        + "host release id.";
                }
            }
        }
        if (inventory.IssuedAt.ToUniversalTime() - now.ToUniversalTime() > OfficialAddonHost.MaximumFutureSkew)
        {
            return $"Official add-on inventory issuedAt {OfficialAddonInventory.FormatTimestamp(inventory.IssuedAt)} "
                + $"is in the future beyond the {OfficialAddonHost.MaximumFutureSkew} skew.";
        }
        if (now.ToUniversalTime() >= inventory.ExpiresAt.ToUniversalTime())
        {
            return $"Official add-on inventory expired at "
                + $"{OfficialAddonInventory.FormatTimestamp(inventory.ExpiresAt)}.";
        }
        return null;
    }

    internal static string? ValidateEnrollmentNamespaces(
        OfficialAddonInventory inventory,
        IReadOnlyList<ModuleDomainOwnership> officialDomains)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(officialDomains);
        if (officialDomains.Count == 0)
            return "No official enrollment domain is available for official add-ons.";
        foreach (var entry in inventory.Entries)
        {
            if (!officialDomains.Any(domain => domain.Namespaces.Any(@namespace =>
                    IsWithinNamespace(entry.Id, @namespace))))
            {
                return $"Official add-on entry '{entry.Id}' is outside the official enrollment namespaces.";
            }
        }
        return null;
    }

    internal static bool IsWithinNamespace(string moduleId, string @namespace) =>
        string.Equals(moduleId, @namespace, StringComparison.Ordinal)
        || (moduleId.Length > @namespace.Length
            && moduleId.StartsWith(@namespace, StringComparison.Ordinal)
            && moduleId[@namespace.Length] is '.' or '/');
}

/// <summary>The durable per-channel watermark accepted beside the cached official add-on
/// snapshot. It is separate from the revocation watermark and records only channel, generation
/// and canonical inventory digest; an older generation or same-generation conflict is refused.</summary>
internal sealed record OfficialAddonWatermark(
    string Channel,
    long Generation,
    string Digest)
{
    internal const int CurrentSchemaVersion = 1;
    internal const string KindValue = "rook.official-addons-watermark";
    internal const string FileName = "watermark.json";
    private static readonly string[] ExactFields =
        ["schemaVersion", "kind", "channel", "generation", "digest"];

    internal static bool TryRead(
        string path,
        out OfficialAddonWatermark? watermark,
        out string? error)
    {
        watermark = null;
        error = null;
        if (!File.Exists(path))
            return true;
        try
        {
            var text = RegularFile.ReadAllText(path, 4096);
            if (!StrictJson.TryParseObject(
                    text,
                    $"official add-on watermark '{path}'",
                    out var document,
                    out var shapeError))
            {
                error = shapeError;
                return false;
            }
            using (document)
            {
                var root = document!.RootElement;
                var names = root.EnumerateObject().Select(property => property.Name).ToArray();
                if (names.Length != ExactFields.Length
                    || !names.OrderBy(name => name, StringComparer.Ordinal)
                        .SequenceEqual(ExactFields.OrderBy(name => name, StringComparer.Ordinal), StringComparer.Ordinal))
                {
                    error = $"official add-on watermark '{path}' must contain exactly "
                        + $"{string.Join(", ", ExactFields)}.";
                    return false;
                }
                if (!root.TryGetProperty("schemaVersion", out var schemaElement)
                    || schemaElement.ValueKind != JsonValueKind.Number
                    || !schemaElement.TryGetInt32(out var schema)
                    || schema != CurrentSchemaVersion)
                {
                    error = $"official add-on watermark '{path}' has an unsupported schemaVersion.";
                    return false;
                }
                if (!root.TryGetProperty("kind", out var kindElement)
                    || kindElement.ValueKind != JsonValueKind.String
                    || !string.Equals(kindElement.GetString(), KindValue, StringComparison.Ordinal))
                {
                    error = $"official add-on watermark '{path}' has an invalid kind.";
                    return false;
                }
                if (!root.TryGetProperty("channel", out var channelElement)
                    || channelElement.ValueKind != JsonValueKind.String
                    || channelElement.GetString() is not { } channel
                    || !OfficialAddonInventory.IsChannel(channel))
                {
                    error = $"official add-on watermark '{path}' has an invalid channel.";
                    return false;
                }
                if (!root.TryGetProperty("generation", out var generationElement)
                    || generationElement.ValueKind != JsonValueKind.Number
                    || !generationElement.TryGetInt64(out var generation)
                    || generation < 1)
                {
                    error = $"official add-on watermark '{path}' has an invalid generation.";
                    return false;
                }
                if (!root.TryGetProperty("digest", out var digestElement)
                    || digestElement.ValueKind != JsonValueKind.String
                    || !OfficialAddonInventory.IsLowerHexDigest(digestElement.GetString()))
                {
                    error = $"official add-on watermark '{path}' has an invalid digest.";
                    return false;
                }
                watermark = new OfficialAddonWatermark(
                    channel,
                    generation,
                    digestElement.GetString()!);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or JsonException)
        {
            error = $"official add-on watermark '{path}' could not be read: {exception.Message}";
            return false;
        }
    }

    internal static byte[] WriteBytes(OfficialAddonWatermark watermark)
    {
        ArgumentNullException.ThrowIfNull(watermark);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = false,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", CurrentSchemaVersion);
            writer.WriteString("kind", KindValue);
            writer.WriteString("channel", watermark.Channel);
            writer.WriteNumber("generation", watermark.Generation);
            writer.WriteString("digest", watermark.Digest);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    internal static bool TryWrite(
        string path,
        OfficialAddonWatermark watermark,
        out string? error)
    {
        error = null;
        if (!OfficialAddonInventory.IsChannel(watermark.Channel)
            || watermark.Generation < 1
            || !OfficialAddonInventory.IsLowerHexDigest(watermark.Digest))
        {
            error = "official add-on watermark is malformed and cannot be persisted.";
            return false;
        }
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            AtomicFile.Write(path, WriteBytes(watermark));
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or PathSafetyException)
        {
            error = $"official add-on watermark '{path}' could not be persisted: {exception.Message}";
            return false;
        }
    }
}

/// <summary>The durable profile trust-state layout for one official add-on channel below
/// <c>&lt;data&gt;/trust/official-addons/&lt;channel&gt;</c>: the canonical signed snapshot, its
/// detached signatures and the independent monotonic watermark. Nothing here lives in the user
/// module root or shares state with the revocation watermark.</summary>
internal sealed record OfficialAddonCachePaths(
    string Directory,
    string SnapshotPath,
    string PrimarySignaturePath,
    string NextSignaturePath,
    string WatermarkPath,
    string LockPath)
{
    internal static OfficialAddonCachePaths ForDataRoot(string dataRoot, string channel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        if (!OfficialAddonInventory.IsChannel(channel))
            throw new ArgumentException($"Channel '{channel}' is not a canonical channel token.", nameof(channel));
        var directory = Path.Combine(
            Path.GetFullPath(dataRoot),
            "trust",
            "official-addons",
            channel);
        return new OfficialAddonCachePaths(
            directory,
            Path.Combine(directory, OfficialAddonInventory.FileName),
            Path.Combine(directory, OfficialAddonInventory.FileName + OfficialAddonInventory.SignatureSuffix),
            Path.Combine(directory, OfficialAddonInventory.FileName + OfficialAddonInventory.NextSignatureSuffix),
            Path.Combine(directory, OfficialAddonWatermark.FileName),
            Path.Combine(directory, ".lock"));
    }
}

internal enum OfficialAddonCacheState
{
    Missing,
    Valid,
    Invalid,
}

internal sealed record OfficialAddonCacheReadResult(
    OfficialAddonCacheState State,
    OfficialAddonInventory? Inventory,
    string? Error)
{
    internal bool IsValid => State == OfficialAddonCacheState.Valid && Inventory is not null;
}

internal sealed record OfficialAddonCacheAcceptResult(
    bool Success,
    OfficialAddonInventory? Inventory,
    bool Updated,
    string? Error);

/// <summary>Verified durable cache and acceptance for the official add-on snapshot. Startup reads
/// and re-verifies the cached signature, host compatibility, freshness and watermark before
/// returning an inventory; refresh verifies before promotion and writes the snapshot, signatures
/// and watermark under one cross-process lock with the watermark last for crash consistency.</summary>
internal static class OfficialAddonCache
{
    internal static OfficialAddonCacheReadResult ReadCached(
        string dataRoot,
        string channel,
        string expectedRid,
        int expectedContractVersion,
        IReadOnlySet<string>? reservedIds,
        IReadOnlyList<ECDsa> updateAnchors,
        DateTimeOffset now,
        bool repairWatermark = true)
    {
        OfficialAddonCachePaths paths;
        try
        {
            paths = OfficialAddonCachePaths.ForDataRoot(dataRoot, channel);
        }
        catch (ArgumentException exception)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                exception.Message);
        }
        if (!File.Exists(paths.SnapshotPath))
        {
            if (File.Exists(paths.WatermarkPath) || File.Exists(paths.PrimarySignaturePath)
                || File.Exists(paths.NextSignaturePath))
            {
                return new OfficialAddonCacheReadResult(
                    OfficialAddonCacheState.Invalid,
                    null,
                    $"Official add-on cache '{paths.Directory}' has no cached inventory but carries "
                    + "orphaned state.");
            }
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Missing,
                null,
                null);
        }

        if (OfficialAddonWatermark.TryRead(paths.WatermarkPath, out var watermark, out var watermarkError)
            is false || watermark is null)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                watermarkError ?? "Official add-on watermark is missing.");
        }
        if (!string.Equals(watermark.Channel, channel, StringComparison.Ordinal))
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Official add-on watermark channel '{watermark.Channel}' does not match '{channel}'.");
        }

        OfficialAddonInventory inventory;
        string? readError;
        try
        {
            var info = new FileInfo(paths.SnapshotPath);
            if (info.Length < 0 || info.Length > OfficialAddonInventory.MaximumInventoryBytes)
            {
                return new OfficialAddonCacheReadResult(
                    OfficialAddonCacheState.Invalid,
                    null,
                    $"Cached official add-on inventory exceeds the "
                    + $"{OfficialAddonInventory.MaximumInventoryBytes}-byte bound.");
            }
            var bytes = RegularFile.ReadAllBytes(
                paths.SnapshotPath,
                OfficialAddonInventory.MaximumInventoryBytes);
            if (!OfficialAddonInventory.TryRead(bytes, reservedIds, out inventory, out readError))
            {
                return new OfficialAddonCacheReadResult(
                    OfficialAddonCacheState.Invalid,
                    null,
                    $"Cached official add-on inventory is invalid: {readError}");
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Cached official add-on inventory could not be read: {exception.Message}");
        }

        var primary = OfficialAddonSignatures.TryReadSignatureFile(
            paths.PrimarySignaturePath, out var primaryError);
        if (primaryError is not null)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                primaryError);
        }
        var next = OfficialAddonSignatures.TryReadSignatureFile(
            paths.NextSignaturePath, out var nextError);
        if (nextError is not null)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                nextError);
        }
        if (OfficialAddonSignatures.Verify(inventory, primary, next, updateAnchors) is { } signatureError)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Cached official add-on inventory signature is invalid: {signatureError}");
        }
        if (OfficialAddonRules.ValidateForHost(
                inventory,
                expectedRid,
                expectedContractVersion,
                reservedIds,
                now) is { } hostError)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                hostError);
        }
        if (!string.Equals(watermark.Channel, inventory.Channel, StringComparison.Ordinal))
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Cached official add-on inventory channel '{inventory.Channel}' does not match "
                + $"watermark channel '{watermark.Channel}'.");
        }
        if (inventory.Generation < watermark.Generation)
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Cached official add-on generation {inventory.Generation} is older than the "
                + $"recorded watermark generation {watermark.Generation} for channel '{channel}'.");
        }
        if (inventory.Generation == watermark.Generation
            && !string.Equals(inventory.Digest, watermark.Digest, StringComparison.Ordinal))
        {
            return new OfficialAddonCacheReadResult(
                OfficialAddonCacheState.Invalid,
                null,
                $"Cached official add-on inventory conflicts with the recorded watermark at "
                + $"generation {watermark.Generation} for channel '{channel}'.");
        }
        if (inventory.Generation > watermark.Generation && repairWatermark)
        {
            // A crash after the signed snapshot was promoted but before the watermark was
            // rewritten leaves a newer verified snapshot. Accept it and repair the watermark
            // under the cross-process lock; any tampering is already rejected by the signature.
            TryRepairWatermark(paths, inventory);
        }
        return new OfficialAddonCacheReadResult(
            OfficialAddonCacheState.Valid,
            inventory,
            null);
    }

    internal static OfficialAddonCacheAcceptResult Accept(
        string dataRoot,
        string channel,
        byte[] snapshotBytes,
        byte[]? primarySignature,
        byte[]? nextSignature,
        string expectedRid,
        int expectedContractVersion,
        IReadOnlySet<string>? reservedIds,
        IReadOnlyList<ECDsa> updateAnchors,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshotBytes);
        OfficialAddonCachePaths paths;
        try
        {
            paths = OfficialAddonCachePaths.ForDataRoot(dataRoot, channel);
        }
        catch (ArgumentException exception)
        {
            return new OfficialAddonCacheAcceptResult(false, null, false, exception.Message);
        }
        if (!OfficialAddonInventory.TryRead(snapshotBytes, reservedIds, out var inventory, out var parseError))
        {
            return new OfficialAddonCacheAcceptResult(
                false,
                null,
                false,
                $"Official add-on inventory is invalid: {parseError}");
        }
        if (!string.Equals(inventory.Channel, channel, StringComparison.Ordinal))
        {
            return new OfficialAddonCacheAcceptResult(
                false,
                inventory,
                false,
                $"Official add-on inventory channel '{inventory.Channel}' does not match "
                + $"configured channel '{channel}'.");
        }
        if (OfficialAddonSignatures.Verify(inventory, primarySignature, nextSignature, updateAnchors)
            is { } signatureError)
        {
            return new OfficialAddonCacheAcceptResult(
                false,
                inventory,
                false,
                $"Official add-on inventory signature is invalid: {signatureError}");
        }
        if (OfficialAddonRules.ValidateForHost(
                inventory,
                expectedRid,
                expectedContractVersion,
                reservedIds,
                now) is { } hostError)
        {
            return new OfficialAddonCacheAcceptResult(false, inventory, false, hostError);
        }

        try
        {
            Directory.CreateDirectory(paths.Directory);
            using var fileLock = new FileStream(
                paths.LockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            if (OfficialAddonWatermark.TryRead(paths.WatermarkPath, out var existing, out var watermarkError)
                is false)
            {
                return new OfficialAddonCacheAcceptResult(
                    false,
                    inventory,
                    false,
                    watermarkError ?? "Official add-on watermark is invalid.");
            }
            if (existing is null && File.Exists(paths.SnapshotPath))
            {
                return new OfficialAddonCacheAcceptResult(
                    false,
                    inventory,
                    false,
                    $"Official add-on cache '{paths.Directory}' has a snapshot without a watermark; "
                    + "refusing to overwrite unsigned-generation cache state.");
            }
            if (existing is not null)
            {
                if (!string.Equals(existing.Channel, channel, StringComparison.Ordinal))
                {
                    return new OfficialAddonCacheAcceptResult(
                        false,
                        inventory,
                        false,
                        $"Official add-on watermark channel '{existing.Channel}' does not match '{channel}'.");
                }
                if (inventory.Generation < existing.Generation)
                {
                    return new OfficialAddonCacheAcceptResult(
                        false,
                        inventory,
                        false,
                        $"Official add-on generation {inventory.Generation} is older than the "
                        + $"recorded watermark generation {existing.Generation} for channel '{channel}'.");
                }
                if (inventory.Generation == existing.Generation)
                {
                    if (!string.Equals(inventory.Digest, existing.Digest, StringComparison.Ordinal))
                    {
                        return new OfficialAddonCacheAcceptResult(
                            false,
                            inventory,
                            false,
                            $"Official add-on inventory conflicts with the recorded watermark at "
                            + $"generation {existing.Generation} for channel '{channel}'.");
                    }
                    if (File.Exists(paths.SnapshotPath)
                        && File.Exists(paths.PrimarySignaturePath)
                        && (nextSignature is null || File.Exists(paths.NextSignaturePath))
                        && CacheFilesMatch(
                            paths,
                            snapshotBytes,
                            primarySignature,
                            nextSignature))
                    {
                        return new OfficialAddonCacheAcceptResult(true, inventory, false, null);
                    }
                }
            }

            // A leftover cached snapshot above the watermark (crash between snapshot and
            // watermark) still bounds the accepted generation; never overwrite newer signed state
            // with an older refresh.
            if (existing is not null && File.Exists(paths.SnapshotPath))
            {
                try
                {
                    var cachedBytes = RegularFile.ReadAllBytes(
                        paths.SnapshotPath,
                        OfficialAddonInventory.MaximumInventoryBytes);
                    if (OfficialAddonInventory.TryRead(cachedBytes, reservedIds, out var cached, out _)
                        && string.Equals(cached.Channel, channel, StringComparison.Ordinal))
                    {
                        if (inventory.Generation < cached.Generation)
                        {
                            return new OfficialAddonCacheAcceptResult(
                                false,
                                inventory,
                                false,
                                $"Official add-on generation {inventory.Generation} is older than the "
                                + $"cached generation {cached.Generation} for channel '{channel}'.");
                        }
                        if (inventory.Generation == cached.Generation
                            && !string.Equals(inventory.Digest, cached.Digest, StringComparison.Ordinal))
                        {
                            return new OfficialAddonCacheAcceptResult(
                                false,
                                inventory,
                                false,
                                $"Official add-on inventory conflicts with the cached generation "
                                + $"{cached.Generation} for channel '{channel}'.");
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or ArgumentException)
                {
                    // The new snapshot will replace unreadable residue after validation.
                }
            }

            AtomicFile.Write(paths.SnapshotPath, snapshotBytes);
            if (primarySignature is { Length: > 0 })
                AtomicFile.Write(paths.PrimarySignaturePath, primarySignature);
            else
                TryDelete(paths.PrimarySignaturePath);
            if (nextSignature is { Length: > 0 })
                AtomicFile.Write(paths.NextSignaturePath, nextSignature);
            else
                TryDelete(paths.NextSignaturePath);
            if (!OfficialAddonWatermark.TryWrite(
                    paths.WatermarkPath,
                    new OfficialAddonWatermark(channel, inventory.Generation, inventory.Digest),
                    out var writeError))
            {
                return new OfficialAddonCacheAcceptResult(false, inventory, false, writeError);
            }
            return new OfficialAddonCacheAcceptResult(true, inventory, true, null);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or PathSafetyException)
        {
            return new OfficialAddonCacheAcceptResult(
                false,
                inventory,
                false,
                $"Official add-on cache could not be updated: {exception.Message}");
        }
    }

    private static bool CacheFilesMatch(
        OfficialAddonCachePaths paths,
        byte[] snapshotBytes,
        byte[]? primarySignature,
        byte[]? nextSignature)
    {
        try
        {
            if (!File.ReadAllBytes(paths.SnapshotPath).AsSpan().SequenceEqual(snapshotBytes))
                return false;
            var primary = OfficialAddonSignatures.TryReadSignatureFile(
                paths.PrimarySignaturePath,
                out _);
            if ((primary ?? []) is var existingPrimary
                && !existingPrimary.AsSpan().SequenceEqual(primarySignature ?? []))
            {
                return false;
            }
            var next = OfficialAddonSignatures.TryReadSignatureFile(
                paths.NextSignaturePath,
                out _);
            return (next ?? []).AsSpan().SequenceEqual(nextSignature ?? []);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static void TryRepairWatermark(
        OfficialAddonCachePaths paths,
        OfficialAddonInventory inventory)
    {
        try
        {
            Directory.CreateDirectory(paths.Directory);
            using var fileLock = new FileStream(
                paths.LockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            if (!OfficialAddonWatermark.TryRead(paths.WatermarkPath, out var existing, out _)
                || existing is null
                || existing.Generation > inventory.Generation)
            {
                return;
            }
            if (existing.Generation == inventory.Generation
                && !string.Equals(existing.Digest, inventory.Digest, StringComparison.Ordinal))
            {
                return;
            }
            _ = OfficialAddonWatermark.TryWrite(
                paths.WatermarkPath,
                new OfficialAddonWatermark(
                    inventory.Channel,
                    inventory.Generation,
                    inventory.Digest),
                out _);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or PathSafetyException)
        {
            // Best-effort repair; the verified snapshot is still bounded by the watermark read.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
