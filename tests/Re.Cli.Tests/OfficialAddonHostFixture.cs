using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Cli.Tests;

/// <summary>Builds a complete isolated profile fixture for official add-on host tests: signed
/// module package, update-key-signed snapshot, cache + watermark, verified enrollment and
/// revocation documents, and the content-addressed store install. Uses throwaway keys only.</summary>
internal sealed class OfficialAddonHostFixture : IDisposable
{
    internal const string AddonId = "external-sample";

    private readonly List<ECDsa> _keys = [];

    internal OfficialAddonHostFixture()
    {
        Root = Directory.CreateTempSubdirectory("rook-official-host-").FullName;
        Work = Path.Combine(Root, "work");
        Directory.CreateDirectory(Work);
        Paths = ProductPaths.FromProfileRoot(Path.Combine(Root, "profile"));
        Directory.CreateDirectory(Paths.UserModules);
        Directory.CreateDirectory(Paths.Cache);
        EnrollmentPath = Path.Combine(Work, "enrollment.json");
        RevocationPath = Path.Combine(Work, "revocations.json");
        ModuleKey = Key();
        UpdateKey = Key();
        EnrollmentKey = Key();
        RevocationKey = Key();
        RegistryKey = Key();
        ModulePublicPath = WritePublic("module-public.pem", ModuleKey);
        UpdatePublicPath = WritePublic("update-public.pem", UpdateKey);
        EnrollmentPublicPath = WritePublic("enrollment-public.pem", EnrollmentKey);
        RevocationPublicPath = WritePublic("revocation-public.pem", RevocationKey);
        RegistryPublicPath = WritePublic("registry-public.pem", RegistryKey);
        PackageDirectory = CreatePackage(AddonId, "1.0.0");
        PinnedPolicy = new ModuleTrustPolicy(ModuleTrustMode.Pinned, ModulePublicPath);
    }

    internal ModuleTrustPolicy PinnedPolicy { get; }

    internal string Root { get; }

    internal string Work { get; }

    internal ProductPaths Paths { get; }

    internal ECDsa ModuleKey { get; }

    internal ECDsa UpdateKey { get; }

    internal ECDsa EnrollmentKey { get; }

    internal ECDsa RevocationKey { get; }

    internal ECDsa RegistryKey { get; }

    internal string ModulePublicPath { get; }

    internal string UpdatePublicPath { get; }

    internal string EnrollmentPublicPath { get; }

    internal string RevocationPublicPath { get; }

    internal string RegistryPublicPath { get; }

    internal string PackageDirectory { get; }

    internal string EnrollmentPath { get; private set; } = string.Empty;

    internal string RevocationPath { get; private set; } = string.Empty;

    internal string FeedPath { get; private set; } = string.Empty;

    internal string ModulePublicKeyPem => ModuleKey.ExportSubjectPublicKeyInfoPem();

    internal string ModuleFingerprint => ModuleTrustVerifier.ComputeSignerHash(ModuleKey);

    internal string CreatePackage(
        string id,
        string version,
        bool withGrants = false,
        Type? moduleType = null,
        Type? componentType = null)
    {
        var directory = Path.Combine(Work, "packages", id + "-" + version);
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
        Directory.CreateDirectory(directory);
        var sourceType = moduleType ?? typeof(Re.Sample.ExternalModule.ExternalModule);
        var assemblySource = sourceType.Assembly.Location;
        File.Copy(
            assemblySource,
            Path.Combine(directory, Path.GetFileName(assemblySource)),
            overwrite: true);
        if (componentType is not null)
        {
            if (!typeof(ILauncherModule).IsAssignableFrom(componentType)
                || Activator.CreateInstance(componentType) is not ILauncherModule componentModule)
            {
                throw new InvalidOperationException(
                    $"Component type '{componentType}' is not a constructible ILauncherModule.");
            }
            var componentAssembly = componentType.Assembly.Location;
            File.Copy(
                componentAssembly,
                Path.Combine(directory, Path.GetFileName(componentAssembly)),
                overwrite: true);
            var components = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["components"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = componentModule.Id,
                        ["assembly"] = Path.GetFileName(componentAssembly),
                        ["entry"] = componentType.FullName!,
                        ["placement"] = "host-trusted",
                    },
                },
            };
            File.WriteAllText(
                Path.Combine(directory, ModulePackageComponents.FileName),
                components.ToJsonString());
        }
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
            ["assembly"] = Path.GetFileName(assemblySource),
            ["entry"] = sourceType.FullName!,
            ["minHostApi"] = 5,
            ["distribution"] = "registry",
            ["kind"] = "extension",
        };
        var manifestPath = Path.Combine(directory, ModuleManifest.FileName);
        File.WriteAllText(manifestPath, manifest.ToJsonString());
        if (!ModuleManifestReader.TryRead(directory, out var parsed, out var error))
            throw new InvalidOperationException(error);
        var assemblyPath = Path.Combine(directory, parsed.Assembly);
        var assemblyDigest = ModuleTrustVerifier.ComputeSha256(assemblyPath);
        var signedFiles = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => !string.Equals(
                Path.GetRelativePath(directory, path),
                ModuleManifest.FileName,
                StringComparison.Ordinal))
            .Select(path => new ModuleSignedFile(
                Path.GetRelativePath(directory, path).Replace('\\', '/'),
                ModuleTrustVerifier.ComputeSha256(path),
                new FileInfo(path).Length))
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
        var signature = Convert.ToBase64String(ModuleKey.SignData(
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

    internal OfficialAddonInventory Prepare(
        IReadOnlyList<string> packageDirectories,
        string channel = "stable",
        long generation = 1,
        DateTimeOffset? issuedAt = null,
        DateTimeOffset? expiresAt = null,
        bool installIntoStore = true,
        bool writeCache = true,
        bool writeAdmissionEvidence = true)
    {
        var now = DateTimeOffset.UtcNow;
        var inventory = OfficialAddonInventory.GenerateFromDirectories(
            packageDirectories,
            channel,
            generation,
            issuedAt ?? now.AddHours(-1),
            expiresAt ?? now.AddDays(1),
            OfficialAddonHost.Rid,
            trustPolicy: PinnedPolicy);
        var signature = OfficialAddonSignatures.Sign(inventory, UpdateKey);
        var feedDirectory = Path.Combine(Work, "feed");
        Directory.CreateDirectory(feedDirectory);
        FeedPath = Path.Combine(feedDirectory, OfficialAddonInventory.FileName);
        WriteFeed(inventory);
        if (writeCache)
        {
            var accepted = OfficialAddonCache.Accept(
                Paths.Data,
                channel,
                inventory.WriteBytes(),
                signature,
                null,
                OfficialAddonHost.Rid,
                ModuleContract.Version,
                null,
                [UpdateKey],
                now);
            if (!accepted.Success)
                throw new InvalidOperationException(accepted.Error);
        }
        if (writeAdmissionEvidence)
        {
            WriteEnrollment(packageDirectories, now);
            WriteRevocation(now);
        }
        if (installIntoStore)
        {
            foreach (var directory in packageDirectories)
                InstallIntoStore(directory, inventory);
        }
        return inventory;
    }

    internal void WriteFeed(OfficialAddonInventory inventory)
    {
        inventory.Write(FeedPath);
        File.WriteAllBytes(
            FeedPath + OfficialAddonInventory.SignatureSuffix,
            OfficialAddonSignatures.Sign(inventory, UpdateKey));
    }

    internal void ReplaceCache(OfficialAddonInventory inventory)
    {
        var signature = OfficialAddonSignatures.Sign(inventory, UpdateKey);
        var accepted = OfficialAddonCache.Accept(
            Paths.Data,
            inventory.Channel,
            inventory.WriteBytes(),
            signature,
            null,
            OfficialAddonHost.Rid,
            ModuleContract.Version,
            null,
            [UpdateKey],
            DateTimeOffset.UtcNow);
        if (!accepted.Success)
            throw new InvalidOperationException(accepted.Error);
    }

    internal void OverwriteCacheSnapshot(
        OfficialAddonInventory inventory)
    {
        var paths = OfficialAddonCachePaths.ForDataRoot(Paths.Data, inventory.Channel);
        inventory.Write(paths.SnapshotPath);
        File.WriteAllBytes(
            paths.PrimarySignaturePath,
            OfficialAddonSignatures.Sign(inventory, UpdateKey));
    }

    internal void WriteAdmissionEvidence(
        IReadOnlyList<string> packageDirectories,
        DateTimeOffset? now = null)
    {
        WriteEnrollment(packageDirectories, now ?? DateTimeOffset.UtcNow);
        WriteRevocation(now ?? DateTimeOffset.UtcNow);
    }

    internal string WriteRegistry(string name, string packageDirectory) =>
        WriteRegistry(name, [packageDirectory]);

    internal string WriteRegistry(
        string name,
        IReadOnlyList<string> packageDirectories,
        bool signed = true,
        IReadOnlyList<string>? platforms = null,
        IReadOnlyDictionary<string, IReadOnlyList<ModuleRegistryDependency>>? dependencies = null)
    {
        var directory = Path.Combine(Work, "registries", name);
        var packages = Path.Combine(directory, "packages");
        Directory.CreateDirectory(packages);
        var entries = new List<ModuleRegistryEntry>();
        foreach (var packageDirectory in packageDirectories)
        {
            if (!ModuleManifestReader.TryRead(packageDirectory, out var manifest, out var error))
                throw new InvalidOperationException(error);
            var archiveName = manifest.Id + "-" + manifest.Version + ".tar.gz";
            var archive = Path.Combine(packages, archiveName);
            CreateArchive(packageDirectory, archive);
            entries.Add(new ModuleRegistryEntry(
                manifest.Id,
                manifest.Version,
                ModuleKinds.Extension,
                manifest.Id,
                "Official add-on test package",
                new ModuleRegistryPackage(
                    "packages/" + archiveName,
                    ModuleTrustVerifier.ComputeSha256(archive)),
                Dependencies: dependencies is not null
                    && dependencies.TryGetValue(manifest.Id, out var declaredDependencies)
                        ? declaredDependencies
                        : null,
                Platforms: platforms));
        }
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRegistryDocument(
            SchemaVersion: ModuleRegistry.CurrentSchemaVersion,
            Name: "Test signed registry",
            IssuedAt: now.AddHours(-1),
            ExpiresAt: now.AddDays(1),
            Modules: entries);
        if (signed)
        {
            document = document with
            {
                Signature = Convert.ToBase64String(RegistryKey.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
        }
        var path = Path.Combine(directory, "registry.json");
        File.WriteAllText(path, JsonSerializer.Serialize(document));
        return path;
    }

    internal void SetEnvironment()
    {
        Environment.SetEnvironmentVariable("RL_MODULES", null);
        Environment.SetEnvironmentVariable("RL_RELEASE_INVENTORY", null);
        Environment.SetEnvironmentVariable("RL_RELEASE_ROOT", null);
        Environment.SetEnvironmentVariable("RL_DEVELOPMENT_ALLOW_MISSING_RELEASE_INVENTORY", "1");
        Environment.SetEnvironmentVariable("RL_MODULE_TRUST_MODE", "pinned");
        Environment.SetEnvironmentVariable("RL_MODULE_PLACEMENT", null);
        Environment.SetEnvironmentVariable("RL_MODULE_TRUST_KEY", ModulePublicPath);
        Environment.SetEnvironmentVariable("RL_MODULE_REVOCATIONS", RevocationPath);
        Environment.SetEnvironmentVariable("RL_MODULE_ENROLLMENT", EnrollmentPath);
        Environment.SetEnvironmentVariable("RL_REVOCATION_TRUST_KEY", RevocationPublicPath);
        Environment.SetEnvironmentVariable("RL_ENROLLMENT_TRUST_KEY", EnrollmentPublicPath);
        Environment.SetEnvironmentVariable("RL_UPDATE_TRUST_KEY", UpdatePublicPath);
        Environment.SetEnvironmentVariable("RL_UPDATE_PREVIOUS_TRUST_KEY", null);
        Environment.SetEnvironmentVariable("RL_OFFICIAL_ADDONS_CHANNEL", "stable");
        Environment.SetEnvironmentVariable("RL_OFFICIAL_ADDONS_INVENTORY", FeedPath);
        Environment.SetEnvironmentVariable("RL_REGISTRY_TRUST_KEY", RegistryPublicPath);
    }

    internal void WriteEnrollment(
        IReadOnlyList<string> packageDirectories,
        DateTimeOffset now,
        IReadOnlyList<string>? namespacesOverride = null,
        string authority = "official",
        ECDsa? publisherKey = null)
    {
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        if (namespacesOverride is not null)
        {
            foreach (var @namespace in namespacesOverride)
                namespaces.Add(@namespace);
        }
        else
        {
            foreach (var directory in packageDirectories)
            {
                if (ModuleManifestReader.TryRead(directory, out var manifest, out _))
                    namespaces.Add(manifest.Id);
            }
        }
        var ownership = new ModuleDomainOwnership(
            "rook",
            authority,
            namespaces.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            ModuleTrustVerifier.ComputeSignerHash(publisherKey ?? ModuleKey),
            ModuleRevocationV2.ComputeFingerprint(RevocationKey));
        var unsigned = new ModuleDomainEnrollmentDocument(
            ModuleRevocationV2.EnrollmentSchemaVersion,
            ModuleRevocationV2.EnrollmentKind,
            now.AddHours(-1),
            now.AddDays(1),
            [ownership],
            ModuleRevocationV2.SignatureAlgorithm);
        var enrollment = unsigned with
        {
            Signature = Convert.ToBase64String(EnrollmentKey.SignData(
                ModuleRevocationV2.SignatureInputBytes(
                    ModuleRevocationV2.CanonicalUnsignedBytes(unsigned)),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        EnrollmentPath = Path.Combine(Work, "enrollment.json");
        File.WriteAllBytes(
            EnrollmentPath,
            ModuleRevocationV2.CanonicalDocumentBytes(enrollment));
    }

    private void WriteRevocation(DateTimeOffset now) => WriteRevocation(now, []);

    internal void WriteRevocation(DateTimeOffset now, IReadOnlyList<ModuleRevocationV2Entry> revoked)
    {
        var unsigned = new ModuleRevocationV2Document(
            ModuleRevocationV2.RevocationSchemaVersion,
            ModuleRevocationV2.RevocationKind,
            "rook",
            1,
            now.AddHours(-1),
            now.AddDays(1),
            ModuleRevocationV2.ComputeFingerprint(RevocationKey),
            revoked,
            ModuleRevocationV2.SignatureAlgorithm);
        var document = unsigned with
        {
            Signature = Convert.ToBase64String(RevocationKey.SignData(
                ModuleRevocationV2.SignatureInputBytes(
                    ModuleRevocationV2.CanonicalUnsignedBytes(unsigned)),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        RevocationPath = Path.Combine(Work, "revocations.json");
        File.WriteAllBytes(
            RevocationPath,
            ModuleRevocationV2.CanonicalDocumentBytes(document));
    }

    private void InstallIntoStore(string directory, OfficialAddonInventory inventory)
    {
        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var error))
            throw new InvalidOperationException(error);
        var entry = inventory.FindEntry(manifest.Id)
            ?? throw new InvalidOperationException($"Missing inventory entry for {manifest.Id}.");
        var target = OfficialAddonStore.TreePath(Paths.UserModules, entry.TreeDigest, entry.Id);
        CopyDirectory(directory, target);
        var activePath = OfficialAddonStore.ActivePath(Paths.UserModules, entry.Id);
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        var record = new OfficialAddonInstallRecord(
            entry.Id,
            entry.Version,
            entry.TreeDigest,
            entry.DescriptorDigest,
            entry.PackageDigest,
            entry.Files,
            entry.Bytes,
            inventory.Generation,
            ModuleFingerprint,
            DateTimeOffset.UtcNow);
        File.WriteAllBytes(activePath, OfficialAddonStore.WriteRecordBytes(record));
    }

    private ECDsa Key()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _keys.Add(key);
        return key;
    }

    private string WritePublic(string name, ECDsa key)
    {
        var path = Path.Combine(Work, name);
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private static void CreateArchive(string packageDirectory, string archivePath)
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
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (Directory.Exists(entry))
                CopyDirectory(entry, target);
            else
                File.Copy(entry, target, overwrite: true);
        }
    }

    public void Dispose()
    {
        foreach (var key in _keys)
            key.Dispose();
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
