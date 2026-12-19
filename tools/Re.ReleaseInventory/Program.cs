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
            var rest = args[6..].ToList();
            ModuleReleaseInventory? hostRelease = null;
            if (rest.Count >= 2 && string.Equals(rest[0], "--host-release", StringComparison.Ordinal))
            {
                if (!ModuleReleaseInventory.TryRead(rest[1], out hostRelease, out var hostError))
                    throw new InvalidDataException(hostError);
                rest.RemoveRange(0, 2);
            }
            if (rest.Count == 0)
                throw new ArgumentException("An explicit module directory allowlist is required.");
            var inventory = OfficialAddonInventory.GenerateFromDirectories(
                rest,
                channel,
                generation,
                issuedAt,
                expiresAt,
                rid,
                hostRelease?.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal),
                hostRelease);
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
            positional.Add(args[index]);
        }
        if (positional.Count is not (2 or 3))
        {
            Usage();
            return 2;
        }
        try
        {
            IReadOnlySet<string>? hostIds = null;
            if (hostReleasePath is not null)
            {
                if (!ModuleReleaseInventory.TryRead(hostReleasePath, out var hostInventory, out var hostError)
                    || hostInventory is null)
                {
                    throw new InvalidDataException(hostError ?? "Host release inventory is invalid.");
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
                    OfficialAddonHost.Rid,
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
        var anchors = new List<string>();
        var modules = new List<string>();
        string? hostReleasePath = null;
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
                case "--host-release":
                    hostReleasePath = NextValue();
                    break;
                default:
                    throw new ArgumentException($"unknown option '{value}'.");
            }
        }
        var keys = new List<ECDsa>();
        try
        {
            if (anchors.Count == 0)
                throw new ArgumentException("At least one --anchor update public key is required.");
            foreach (var path in anchors)
            {
                if (!ModuleTrustVerifier.TryImportPublicKey(File.ReadAllText(path), out var key, out var keyError))
                    throw new InvalidDataException(keyError);
                keys.Add(key!);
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
            var primary = File.Exists(signaturePath) ? File.ReadAllBytes(signaturePath) : null;
            nextPath ??= inventoryPath + OfficialAddonInventory.NextSignatureSuffix;
            var next = File.Exists(nextPath) ? File.ReadAllBytes(nextPath) : null;
            if (OfficialAddonSignatures.Verify(inventory, primary, next, keys) is { } signatureError)
                throw new InvalidDataException($"snapshot signature is invalid: {signatureError}");
            if (OfficialAddonRules.ValidateForHost(
                    inventory,
                    OfficialAddonHost.Rid,
                    OfficialAddonHost.ContractVersion,
                    hostIds,
                    DateTimeOffset.UtcNow) is { } hostError)
            {
                throw new InvalidDataException(hostError);
            }
            if (modules.Count > 0)
            {
                var found = new HashSet<string>(StringComparer.Ordinal);
                foreach (var directory in modules)
                {
                    if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
                        throw new InvalidDataException(manifestError);
                    var entry = inventory.FindEntry(manifest.Id)
                        ?? throw new InvalidDataException(
                            $"module '{manifest.Id}' is not listed in the official add-on snapshot.");
                    var inspection = ModulePackageInspector.InspectDirectory(directory, verifyTrust: false);
                    if (!inspection.Valid
                        || inspection.Descriptor is null
                        || inspection.Tree is null
                        || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
                    {
                        throw new InvalidDataException(
                            $"module '{manifest.Id}' failed inspection: {inspection.Error}");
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
            + "<expires-at> <rid> <output> [--host-release <release-inventory.json>] "
            + "<module-directory>...\n"
            + "       Re.ReleaseInventory official-addons sign <inventory.json> <current-private-key.pem> "
            + "[<previous-private-key.pem>] [--host-release <release-inventory.json>]\n"
            + "       Re.ReleaseInventory official-addons verify <inventory.json> --anchor <update-public.pem>... "
            + "[--signature <file>] [--next <file>] [--host-release <release-inventory.json>] "
            + "[--module <directory>]...");
    }
}
