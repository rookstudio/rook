using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

/// <summary>Builds signed official add-on package fixtures, enrollment statements, update-key
/// signed snapshots, cache layouts and content-addressed store installs without network or
/// repository keys.</summary>
internal sealed class OfficialAddonTestSupport : IDisposable
{
    internal const string SampleAssembly = "Re.Sample.ExternalModule.dll";
    internal const string SampleEntry = "Re.Sample.ExternalModule.ExternalModule";
    internal const string SampleId = "external-sample";

    private readonly string _base;
    private readonly List<ECDsa> _keys = [];

    internal OfficialAddonTestSupport()
    {
        _base = Directory.CreateTempSubdirectory("rook-official-addon-test-").FullName;
        PublisherKey = CreateKey();
        UpdateKey = CreateKey();
        PreviousUpdateKey = CreateKey();
        EnrollmentKey = CreateKey();
        RevocationKey = CreateKey();
        Policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive)
        {
            PublicKeyPem = PublisherKey.ExportSubjectPublicKeyInfoPem(),
        };
        PublisherPublicKeyPath = Path.Combine(_base, "publisher-public.pem");
        File.WriteAllText(
            PublisherPublicKeyPath,
            PublisherKey.ExportSubjectPublicKeyInfoPem());
        PinnedPolicy = new ModuleTrustPolicy(ModuleTrustMode.Pinned, PublisherPublicKeyPath);
    }

    internal string PublisherPublicKeyPath { get; }

    internal ModuleTrustPolicy PinnedPolicy { get; }

    internal ECDsa PublisherKey { get; }

    internal ECDsa UpdateKey { get; }

    internal ECDsa PreviousUpdateKey { get; }

    internal ECDsa EnrollmentKey { get; }

    internal ECDsa RevocationKey { get; }

    internal ModuleTrustPolicy Policy { get; }

    internal string BaseRoot => _base;

    internal string PublisherFingerprint => ModuleTrustVerifier.ComputeSignerHash(PublisherKey);

    internal string CreatePackage(
        string id,
        string version = "1.0.0",
        IReadOnlyList<(string Id, string Range, bool Optional)>? requires = null,
        Action<JsonObject>? editManifest = null,
        Type? moduleType = null,
        string? entry = null,
        bool withGrants = false)
    {
        var directory = Path.Combine(_base, "packages", id + "-" + version);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(directory);
        var sourceType = moduleType ?? typeof(Re.Sample.ExternalModule.ExternalModule);
        var assemblySource = sourceType.Assembly.Location;
        var assemblyName = Path.GetFileName(assemblySource);
        File.Copy(
            assemblySource,
            Path.Combine(directory, assemblyName),
            overwrite: true);
        if (withGrants)
        {
            File.WriteAllText(
                Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
                """
                {
                  "schemaVersion": 1,
                  "state": [{ "name": "data", "maxBytes": 1048576 }]
                }
                """);
        }
        var manifest = new JsonObject
        {
            ["schemaVersion"] = 5,
            ["packageFormat"] = 2,
            ["id"] = id,
            ["version"] = version,
            ["assembly"] = assemblyName,
            ["entry"] = entry ?? (moduleType is null ? SampleEntry : sourceType.FullName!),
            ["minHostApi"] = 5,
            ["distribution"] = "registry",
            ["kind"] = "extension",
        };
        if (requires is not null)
        {
            var items = new JsonArray();
            foreach (var requirement in requires)
            {
                items.Add(new JsonObject
                {
                    ["id"] = requirement.Id,
                    ["range"] = requirement.Range,
                    ["optional"] = requirement.Optional,
                });
            }
            manifest["requires"] = items;
        }
        editManifest?.Invoke(manifest);
        var manifestPath = Path.Combine(directory, ModuleManifest.FileName);
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        if (!ModuleManifestReader.TryRead(directory, out var parsed, out var manifestError))
            throw new InvalidOperationException(manifestError);
        var assemblyPath = Path.Combine(directory, parsed.Assembly);
        var assemblyDigest = ModuleTrustVerifier.ComputeSha256(assemblyPath);
        var signedFiles = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !string.Equals(
                Path.GetRelativePath(directory, path),
                ModuleManifest.FileName,
                StringComparison.Ordinal))
            .Select(path =>
            {
                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                return new ModuleSignedFile(
                    relative,
                    ModuleTrustVerifier.ComputeSha256(path),
                    new FileInfo(path).Length);
            })
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToArray();
        var payload = new ModuleSignaturePayload(
            parsed.Id,
            parsed.Version,
            assemblyDigest,
            parsed.MinHostApi,
            parsed.Permissions ?? [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            PackageFormat = parsed.PackageFormat,
            Files = signedFiles,
            Declarations = parsed.SignatureDeclarations(),
        };
        var signature = Convert.ToBase64String(PublisherKey.SignData(
            payload.CanonicalBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var files = new JsonArray();
        foreach (var file in signedFiles)
        {
            files.Add(new JsonObject
            {
                ["path"] = file.Path,
                ["sha256"] = file.Sha256,
                ["bytes"] = file.Bytes!.Value,
            });
        }
        manifest["sha256"] = assemblyDigest;
        manifest["signature"] = signature;
        manifest["signatureAlgorithm"] = ModuleTrustVerifier.SignatureAlgorithm;
        manifest["signatureVersion"] = ModuleSignaturePayload.JsonDescriptorVersion;
        manifest["files"] = files;
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        return directory;
    }

    internal ModuleDomainEnrollmentDocument CreateEnrollment(
        IEnumerable<string> namespaces,
        string authority = "official",
        ECDsa? publisherKey = null,
        ECDsa? enrollmentKey = null,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        string domain = "rook")
    {
        var now = DateTimeOffset.UtcNow;
        var signingKey = enrollmentKey ?? EnrollmentKey;
        var ownership = new ModuleDomainOwnership(
            domain,
            authority,
            namespaces.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            ModuleTrustVerifier.ComputeSignerHash(publisherKey ?? PublisherKey),
            ModuleRevocationV2.ComputeFingerprint(RevocationKey));
        var unsigned = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            issuedAt ?? now.AddHours(-1),
            expiresAt ?? now.AddDays(1),
            [ownership],
            ModuleRevocationV2.SignatureAlgorithm);
        var input = ModuleRevocationV2.SignatureInputBytes(
            ModuleRevocationV2.CanonicalUnsignedBytes(unsigned));
        return unsigned with
        {
            Signature = Convert.ToBase64String(signingKey.SignData(
                input,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
    }

    internal OfficialAddonInventory CreateInventory(
        IEnumerable<string> packageDirectories,
        ModuleDomainEnrollmentDocument? enrollment = null,
        string channel = "stable",
        long generation = 1,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        IReadOnlySet<string>? reservedIds = null,
        ModuleReleaseInventory? hostReleaseInventory = null)
    {
        var now = DateTimeOffset.UtcNow;
        return OfficialAddonInventory.GenerateFromDirectories(
            packageDirectories.ToArray(),
            channel,
            generation,
            issuedAt ?? now.AddHours(-1),
            expiresAt ?? now.AddDays(1),
            OfficialAddonHost.Rid,
            reservedIds,
            hostReleaseInventory,
            PinnedPolicy);
    }

    internal byte[] SignInventory(OfficialAddonInventory inventory, ECDsa? key = null) =>
        OfficialAddonSignatures.Sign(inventory, key ?? UpdateKey);

    internal void InstallIntoStore(
        string userRoot,
        IReadOnlyList<string> packageDirectories,
        OfficialAddonInventory? inventory = null,
        long? inventoryGeneration = null,
        ECDsa? signerKey = null)
    {
        var signer = ModuleTrustVerifier.ComputeSignerHash(signerKey ?? PublisherKey);
        foreach (var directory in packageDirectories)
        {
            if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
                throw new InvalidOperationException(error);
            var inspection = ModulePackageInspector.InspectDirectory(directory, verifyTrust: false);
            if (!inspection.Valid || inspection.Tree is null || string.IsNullOrEmpty(inspection.CanonicalDescriptorDigest))
                throw new InvalidOperationException(inspection.Error ?? "package inspection failed");
            var treeDigest = inspection.Tree.Digest;
            var entry = inventory?.FindEntry(manifest.Id);
            var target = OfficialAddonStore.TreePath(
                userRoot,
                entry?.TreeDigest ?? treeDigest,
                manifest.Id);
            CopyDirectory(directory, target);
            var record = new OfficialAddonInstallRecord(
                manifest.Id,
                manifest.Version,
                entry?.TreeDigest ?? treeDigest,
                entry?.DescriptorDigest ?? inspection.CanonicalDescriptorDigest,
                entry?.PackageDigest ?? manifest.Sha256 ?? string.Empty,
                entry?.Files ?? inspection.Tree.Files.Count,
                entry?.Bytes ?? inspection.Tree.TotalBytes,
                inventory?.Generation ?? inventoryGeneration ?? 1,
                signer,
                DateTimeOffset.UtcNow);
            var activePath = OfficialAddonStore.ActivePath(userRoot, manifest.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
            File.WriteAllBytes(activePath, OfficialAddonStore.WriteRecordBytes(record));
        }
    }

    internal OfficialAddonAuthority CreateAuthority(
        OfficialAddonInventory inventory,
        string? userRoot = null,
        ModuleDomainEnrollmentDocument? enrollment = null,
        IReadOnlySet<string>? reservedIds = null)
    {
        if (!OfficialAddonAuthority.TryCreate(
                inventory,
                userRoot ?? Path.Combine(_base, "user-modules"),
                enrollment ?? CreateEnrollment(inventory.Entries.Select(entry => entry.Id)),
                reservedIds,
                out var authority,
                out var error))
        {
            throw new InvalidOperationException(error);
        }
        return authority!;
    }

    internal string CreateCachedSnapshot(
        string dataRoot,
        OfficialAddonInventory inventory,
        byte[]? primarySignature = null,
        byte[]? nextSignature = null,
        string channel = "stable",
        bool writeWatermark = true)
    {
        var paths = OfficialAddonCachePaths.ForDataRoot(dataRoot, channel);
        Directory.CreateDirectory(paths.Directory);
        inventory.Write(paths.SnapshotPath);
        if (primarySignature is not null)
            File.WriteAllBytes(paths.PrimarySignaturePath, primarySignature);
        if (nextSignature is not null)
            File.WriteAllBytes(paths.NextSignaturePath, nextSignature);
        if (writeWatermark)
        {
            var watermark = new OfficialAddonWatermark(
                inventory.Channel,
                inventory.Generation,
                inventory.Digest);
            OfficialAddonWatermark.TryWrite(paths.WatermarkPath, watermark, out var writeError)
                .Should().BeTrue(writeError);
        }
        return paths.SnapshotPath;
    }

    internal static string CreateArchive(string packageDirectory, string archivePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        var tarPath = archivePath + ".tar";
        TarFile.CreateFromDirectory(packageDirectory, tarPath, includeBaseDirectory: true);
        using (var input = File.OpenRead(tarPath))
        using (var output = File.Create(archivePath))
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
        {
            input.CopyTo(gzip);
        }
        File.Delete(tarPath);
        return archivePath;
    }

    internal static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
            {
                CopyDirectory(entry, target);
            }
            else
            {
                File.Copy(entry, target, overwrite: true);
            }
        }
    }

    private ECDsa CreateKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _keys.Add(key);
        return key;
    }

    public void Dispose()
    {
        foreach (var key in _keys)
            key.Dispose();
        try
        {
            if (Directory.Exists(_base))
                Directory.Delete(_base, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
