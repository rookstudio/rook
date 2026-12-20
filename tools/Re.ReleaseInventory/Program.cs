using System.Globalization;
using System.Security.Cryptography;
using Re.Modules;

namespace Re.ReleaseInventory;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 1 && string.Equals(args[0], "official-addons", StringComparison.Ordinal))
            return OfficialAddons(args[1..]);

        switch (args)
        {
            case ["build", var modulesRoot, var releaseId, var rid, var output]:
            {
                try
                {
                    var inventory = ModuleReleaseInventory.Generate(
                        modulesRoot,
                        releaseId,
                        rid);
                    inventory.Write(output);
                    Console.WriteLine(
                        $"release-inventory: wrote {inventory.Entries.Count} modules "
                        + $"({inventory.ReleaseId}/{inventory.Rid}, schema {inventory.SchemaVersion}, "
                        + $"policy {inventory.PolicyVersion}) digest {inventory.Digest} to {output}");
                    return 0;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or ArgumentException)
                {
                    Console.Error.WriteLine($"release-inventory: {exception.Message}");
                    return 1;
                }
            }
            case ["verify", var inventoryPath, var modulesRoot]:
            {
                if (!ModuleReleaseAuthority.TryLoad(
                        inventoryPath,
                        modulesRoot,
                        out var authority,
                        out var loadError)
                    || authority is null)
                {
                    Console.Error.WriteLine($"release-inventory: {loadError}");
                    return 1;
                }

                var inventory = authority.Inventory;
                var listed = inventory.Entries
                    .Select(entry => entry.Id)
                    .ToHashSet(StringComparer.Ordinal);
                var found = new HashSet<string>(StringComparer.Ordinal);
                var failed = false;
                foreach (var directory in Directory
                             .EnumerateDirectories(modulesRoot)
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    if (!File.Exists(Path.Combine(directory, "module.json")))
                        continue;
                    var match = authority.CheckDirectory(directory);
                    if (!match.IsReleaseMember)
                    {
                        var subject = match.Entry?.Id ?? Path.GetFileName(directory);
                        Console.Error.WriteLine(
                            $"release-inventory: module '{subject}' is not an exact "
                            + $"{inventory.ReleaseId}/{inventory.Rid} release member: "
                            + $"status {match.Status}, reason {match.Reason}"
                            + (match.Error is null ? string.Empty : " — " + match.Error));
                        failed = true;
                        continue;
                    }
                    found.Add(match.Entry!.Id);
                }

                foreach (var missing in listed.Except(found, StringComparer.Ordinal))
                {
                    Console.Error.WriteLine(
                        $"release-inventory: listed module '{missing}' is missing from {modulesRoot}.");
                    failed = true;
                }

                if (!failed)
                {
                    Console.WriteLine(
                        $"release-inventory: verified {found.Count} modules against "
                        + $"{inventory.ReleaseId}/{inventory.Rid} schema "
                        + $"{inventory.SchemaVersion} policy {inventory.PolicyVersion} "
                        + $"digest {inventory.Digest}");
                }
                return failed ? 1 : 0;
            }
            default:
                Usage();
                return 2;
        }
    }

    private static int OfficialAddons(string[] args)
    {
        if (args.Length == 0)
        {
            Usage();
            return 2;
        }
        return args[0] switch
        {
            "build" => Build(args[1..]),
            "sign" => Sign(args[1..]),
            "verify" => Verify(args[1..]),
            _ => Unknown(),
        };

        static int Unknown()
        {
            Usage();
            return 2;
        }
    }

    private static int Build(string[] args)
    {
        if (args.Length < 7)
        {
            Usage();
            return 2;
        }
        try
        {
            var channel = args[0];
            if (!long.TryParse(
                    args[1],
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var generation))
            {
                throw new ArgumentException($"generation '{args[1]}' is not an integer.");
            }
            var issuedAt = DateTimeOffset.Parse(
                args[2],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var expiresAt = DateTimeOffset.Parse(
                args[3],
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
            var rid = args[4];
            var output = args[5];
            string? hostReleasePath = null;
            string? moduleTrustKeyPath = null;
            var moduleDirectories = new List<string>();
            for (var index = 6; index < args.Length; index++)
            {
                switch (args[index])
                {
                    case "--host-release":
                        if (index + 1 >= args.Length)
                            throw new ArgumentException("option '--host-release' needs a value.");
                        hostReleasePath = args[++index];
                        break;
                    case "--module-trust-key":
                        if (index + 1 >= args.Length)
                            throw new ArgumentException("option '--module-trust-key' needs a value.");
                        moduleTrustKeyPath = args[++index];
                        break;
                    default:
                        if (args[index].StartsWith("--", StringComparison.Ordinal))
                            throw new ArgumentException($"unknown option '{args[index]}'.");
                        moduleDirectories.Add(args[index]);
                        break;
                }
            }
            if (moduleDirectories.Count == 0)
                throw new ArgumentException("An explicit module directory allowlist is required.");
            var trustPolicy = LoadPinnedModuleTrustPolicy(moduleTrustKeyPath);
            ModuleReleaseInventory? hostRelease = null;
            if (hostReleasePath is not null)
            {
                if (!ModuleReleaseInventory.TryRead(hostReleasePath, out hostRelease, out var hostError))
                    throw new InvalidDataException(hostError);
                if (!string.Equals(hostRelease!.Rid, rid, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Host release inventory RID '{hostRelease.Rid}' does not match "
                        + $"the official add-on RID '{rid}'.");
                }
            }
            var inventory = OfficialAddonInventory.GenerateFromDirectories(
                moduleDirectories,
                channel,
                generation,
                issuedAt,
                expiresAt,
                rid,
                hostRelease?.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal),
                hostRelease,
                trustPolicy);
            inventory.Write(output);
            Console.WriteLine(
                $"official-addons: wrote {inventory.Entries.Count} entries "
                + $"(channel {inventory.Channel}, generation {inventory.Generation}, "
                + $"rid {inventory.Rid}, contract {inventory.HostContractVersion}) "
                + $"digest {inventory.Digest} to {output}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or FormatException)
        {
            Console.Error.WriteLine($"official-addons: {exception.Message}");
            return 1;
        }
    }

    private static int Sign(string[] args)
    {
        var positional = new List<string>();
        string? hostReleasePath = null;
        string? hostRid = null;
        for (var index = 0; index < args.Length; index++)
        {
            if (string.Equals(args[index], "--host-release", StringComparison.Ordinal))
            {
                if (index + 1 >= args.Length)
                {
                    Usage();
                    return 2;
                }
                hostReleasePath = args[++index];
                continue;
            }
            if (string.Equals(args[index], "--host-rid", StringComparison.Ordinal))
            {
                if (index + 1 >= args.Length)
                {
                    Usage();
                    return 2;
                }
                hostRid = args[++index];
                continue;
            }
            positional.Add(args[index]);
        }
        if (positional.Count is not (2 or 3))
        {
            Usage();
            return 2;
        }
        try
        {
            var expectedRid = hostRid ?? OfficialAddonHost.Rid;
            if (!OfficialAddonInventory.IsIdentifier(expectedRid, 64))
                throw new ArgumentException($"Host RID '{expectedRid}' is not a canonical identifier.");
            IReadOnlySet<string>? hostIds = null;
            if (hostReleasePath is not null)
            {
                if (!ModuleReleaseInventory.TryRead(hostReleasePath, out var hostInventory, out var hostError)
                    || hostInventory is null)
                {
                    throw new InvalidDataException(hostError ?? "Host release inventory is invalid.");
                }
                if (!string.Equals(hostInventory.Rid, expectedRid, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Host release inventory RID '{hostInventory.Rid}' does not match host RID "
                        + $"'{expectedRid}'.");
                }
                hostIds = hostInventory.Entries.Select(entry => entry.Id)
                    .ToHashSet(StringComparer.Ordinal);
            }
            if (!OfficialAddonInventory.TryRead(
                    positional[0],
                    hostIds,
                    out var inventory,
                    out var error))
            {
                throw new InvalidDataException(error);
            }
            if (OfficialAddonRules.ValidateForHost(
                    inventory,
                    expectedRid,
                    OfficialAddonHost.ContractVersion,
                    hostIds,
                    DateTimeOffset.UtcNow) is { } hostValidationError)
            {
                throw new InvalidDataException(hostValidationError);
            }
            using var current = LoadPrivateKey(positional[1]);
            ECDsa? previous = null;
            try
            {
                if (positional.Count == 3)
                {
                    previous = LoadPrivateKey(positional[2]);
                    if (string.Equals(
                            ModuleTrustVerifier.ComputeSignerHash(current),
                            ModuleTrustVerifier.ComputeSignerHash(previous),
                            StringComparison.Ordinal))
                    {
                        throw new InvalidDataException(
                            "The current and previous update keys must be distinct for a rotation release.");
                    }
                    File.WriteAllBytes(
                        positional[0] + OfficialAddonInventory.SignatureSuffix,
                        OfficialAddonSignatures.Sign(inventory, previous));
                    File.WriteAllBytes(
                        positional[0] + OfficialAddonInventory.NextSignatureSuffix,
                        OfficialAddonSignatures.Sign(inventory, current));
                    Console.WriteLine(
                        $"official-addons: signed {positional[0]} (previous .sig, current .sig.next)");
                }
                else
                {
                    File.WriteAllBytes(
                        positional[0] + OfficialAddonInventory.SignatureSuffix,
                        OfficialAddonSignatures.Sign(inventory, current));
                    var next = positional[0] + OfficialAddonInventory.NextSignatureSuffix;
                    if (File.Exists(next))
                        File.Delete(next);
                    Console.WriteLine($"official-addons: signed {positional[0]}");
                }
            }
            finally
            {
                previous?.Dispose();
            }
            return 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or CryptographicException
            or InvalidDataException
            or ArgumentException)
        {
            Console.Error.WriteLine($"official-addons: {exception.Message}");
            return 1;
        }
    }

    private static int Verify(string[] args)
    {
        if (args.Length < 1)
        {
            Usage();
            return 2;
        }
        var inventoryPath = args[0];
        string? signaturePath = null;
        string? nextPath = null;
        string? moduleTrustKeyPath = null;
        var anchors = new List<string>();
        var modules = new List<string>();
        string? hostReleasePath = null;
        string? hostRid = null;
        for (var index = 1; index < args.Length; index++)
        {
            var value = args[index];
            string NextValue()
            {
                if (index + 1 >= args.Length)
                    throw new ArgumentException($"option '{value}' needs a value.");
                return args[++index];
            }
            switch (value)
            {
                case "--anchor":
                    anchors.Add(NextValue());
                    break;
                case "--signature":
                    signaturePath = NextValue();
                    break;
                case "--next":
                    nextPath = NextValue();
                    break;
                case "--module":
                    modules.Add(NextValue());
                    break;
                case "--module-trust-key":
                    moduleTrustKeyPath = NextValue();
                    break;
                case "--host-release":
                    hostReleasePath = NextValue();
                    break;
                case "--host-rid":
                    hostRid = NextValue();
                    break;
                default:
                    throw new ArgumentException($"unknown option '{value}'.");
            }
        }
        var keys = new List<ECDsa>();
        try
        {
            var expectedRid = hostRid ?? OfficialAddonHost.Rid;
            if (!OfficialAddonInventory.IsRid(expectedRid))
                throw new ArgumentException($"Host RID '{expectedRid}' is not a canonical path-safe RID token.");
            if (anchors.Count is < 1 or > 2)
                throw new ArgumentException("Pass one update anchor, or a current and one previous rotation anchor.");
            foreach (var path in anchors)
            {
                if (!ModuleTrustVerifier.TryImportPublicKey(File.ReadAllText(path), out var key, out var keyError))
                    throw new InvalidDataException(keyError);
                keys.Add(key!);
            }
            var rotation = keys.Count == 2;
            if (rotation
                && string.Equals(
                    ModuleTrustVerifier.ComputeSignerHash(keys[0]),
                    ModuleTrustVerifier.ComputeSignerHash(keys[1]),
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "The current and previous update anchors must be distinct for a rotation verification.");
            }
            IReadOnlySet<string>? hostIds = null;
            if (hostReleasePath is not null)
            {
                if (!ModuleReleaseInventory.TryRead(
                        hostReleasePath,
                        out var hostInventory,
                        out var hostReadError)
                    || hostInventory is null)
                {
                    throw new InvalidDataException(hostReadError ?? "Host release inventory is invalid.");
                }
                if (!string.Equals(hostInventory.Rid, expectedRid, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Host release inventory RID '{hostInventory.Rid}' does not match host RID "
                        + $"'{expectedRid}'.");
                }
                hostIds = hostInventory.Entries.Select(entry => entry.Id)
                    .ToHashSet(StringComparer.Ordinal);
            }
            if (!OfficialAddonInventory.TryRead(
                    inventoryPath,
                    hostIds,
                    out var inventory,
                    out var readError))
            {
                throw new InvalidDataException(readError);
            }
            signaturePath ??= inventoryPath + OfficialAddonInventory.SignatureSuffix;
            nextPath ??= inventoryPath + OfficialAddonInventory.NextSignatureSuffix;
            var primary = ReadSignature(signaturePath);
            var next = ReadSignature(nextPath);
            if (rotation)
            {
                if (primary is null || primary.Length == 0)
                    throw new InvalidDataException(
                        "Rotation snapshot is missing the previous-key .sig signature.");
                if (next is null || next.Length == 0)
                    throw new InvalidDataException(
                        "Rotation snapshot is missing the current-key .sig.next signature.");
                VerifyRoleSignature(inventory, next, keys[0], "current update anchor", ".sig.next");
                VerifyRoleSignature(inventory, primary, keys[1], "previous update anchor", ".sig");
            }
            else
            {
                if (primary is null || primary.Length == 0)
                    throw new InvalidDataException("Snapshot signature .sig is missing.");
                VerifyRoleSignature(inventory, primary, keys[0], "update anchor", ".sig");
                if (next is not null && next.Length > 0)
                    VerifyRoleSignature(inventory, next, keys[0], "update anchor", ".sig.next");
            }
            if (OfficialAddonRules.ValidateForHost(
                    inventory,
                    expectedRid,
                    OfficialAddonHost.ContractVersion,
                    hostIds,
                    DateTimeOffset.UtcNow) is { } hostError)
            {
                throw new InvalidDataException(hostError);
            }
            if (modules.Count > 0)
            {
                var trustPolicy = LoadPinnedModuleTrustPolicy(moduleTrustKeyPath);
                var availableIds = new HashSet<string>(
                    inventory.Entries.Select(entry => entry.Id),
                    StringComparer.Ordinal);
                if (hostIds is not null)
                    availableIds.UnionWith(hostIds);
                var found = new HashSet<string>(StringComparer.Ordinal);
                foreach (var directory in modules)
                {
                    if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
                        throw new InvalidDataException(manifestError);
                    var entry = inventory.FindEntry(manifest.Id)
                        ?? throw new InvalidDataException(
                            $"module '{manifest.Id}' is not listed in the official add-on snapshot.");
                    var inspection = ModulePackageInspector.InspectDirectory(
                        directory,
                        trustPolicy,
                        availableIds,
                        verifyTrust: true);
                    if (!inspection.Valid
                        || inspection.Descriptor is null
                        || inspection.Tree is null
                        || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
                    {
                        throw new InvalidDataException(
                            $"module '{manifest.Id}' failed inspection: {inspection.Error}");
                    }
                    if (inspection.Verification.Verification != ModuleVerification.Signed)
                    {
                        throw new InvalidDataException(
                            $"module '{manifest.Id}' must carry a valid signature-version-6 manifest signature.");
                    }
                    if (!string.Equals(manifest.Sha256, entry.PackageDigest, StringComparison.Ordinal)
                        || !string.Equals(
                            inspection.CanonicalDescriptorDigest,
                            entry.DescriptorDigest,
                            StringComparison.Ordinal)
                        || !string.Equals(inspection.Tree.Digest, entry.TreeDigest, StringComparison.Ordinal)
                        || inspection.Tree.Files.Count != entry.Files
                        || inspection.Tree.TotalBytes != entry.Bytes)
                    {
                        throw new InvalidDataException(
                            $"module '{manifest.Id}' does not match the canonical snapshot entry.");
                    }
                    found.Add(manifest.Id);
                }
                foreach (var missing in inventory.Entries.Select(entry => entry.Id)
                             .Except(found, StringComparer.Ordinal))
                {
                    throw new InvalidDataException(
                        $"listed official add-on '{missing}' was not verified by an explicit module.");
                }
            }
            Console.WriteLine(
                $"official-addons: verified {inventory.Entries.Count} entries "
                + $"(channel {inventory.Channel}, generation {inventory.Generation}, "
                + $"rid {inventory.Rid}, digest {inventory.Digest})");
            return 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or CryptographicException
            or InvalidDataException
            or ArgumentException)
        {
            Console.Error.WriteLine($"official-addons: {exception.Message}");
            return 1;
        }
        finally
        {
            foreach (var key in keys)
                key.Dispose();
        }
    }

    private static byte[]? ReadSignature(string path)
    {
        if (!File.Exists(path))
            return null;
        var info = new FileInfo(path);
        if (info.Length < 0 || info.Length > OfficialAddonInventory.MaximumSignatureBytes)
        {
            throw new InvalidDataException(
                $"signature '{path}' exceeds the {OfficialAddonInventory.MaximumSignatureBytes}-byte bound.");
        }
        return File.ReadAllBytes(path);
    }

    private static void VerifyRoleSignature(
        OfficialAddonInventory inventory,
        byte[] signature,
        ECDsa anchor,
        string role,
        string suffix)
    {
        var error = ModuleTrustVerifier.VerifySignature(
            anchor,
            inventory.SignatureInputBytes(),
            Convert.ToBase64String(signature));
        if (error is not null)
            throw new InvalidDataException($"snapshot {suffix} signature is invalid for the {role}: {error}");
    }

    private static ModuleTrustPolicy LoadPinnedModuleTrustPolicy(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("--module-trust-key <public-key.pem> is required for module verification.");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new InvalidDataException($"Module trust key '{path}' is missing.");
        if (!ModuleTrustVerifier.TryLoadPublicKey(full, out var key, out var error) || key is null)
            throw new InvalidDataException(error ?? $"Module trust key '{path}' could not be loaded.");
        key.Dispose();
        return new ModuleTrustPolicy(ModuleTrustMode.Pinned, full);
    }

    private static ECDsa LoadPrivateKey(string path)
    {
        var pem = File.ReadAllText(path);
        if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal) is false)
            throw new InvalidDataException($"signing key '{path}' is not a private key PEM.");
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(pem);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static void Usage()
    {
        Console.Error.WriteLine(
            "usage: Re.ReleaseInventory build <modules-root> <release-id> <rid> <output>\n"
            + "       Re.ReleaseInventory verify <inventory.json> <modules-root>\n"
            + "       Re.ReleaseInventory official-addons build <channel> <generation> <issued-at> "
            + "<expires-at> <rid> <output> --module-trust-key <module-public.pem> "
            + "[--host-release <release-inventory.json>] <module-directory>...\n"
            + "       Re.ReleaseInventory official-addons sign <inventory.json> <current-private-key.pem> "
            + "[<previous-private-key.pem>] [--host-release <release-inventory.json>] "
            + "[--host-rid <rid>]\n"
            + "       Re.ReleaseInventory official-addons verify <inventory.json> --anchor <current-public.pem> "
            + "[--anchor <previous-public.pem>] [--signature <file>] [--next <file>] "
            + "[--module-trust-key <module-public.pem>] [--host-release <release-inventory.json>] "
            + "[--host-rid <rid>] [--module <directory>]...");
    }
}
