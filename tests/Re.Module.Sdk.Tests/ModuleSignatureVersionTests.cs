using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>Signature version 2 covers every regular file the module directory contains and
/// refuses an unlisted one; version 1 keeps the entry-assembly-only payload and is accepted only
/// outside pinned trust.</summary>
public sealed class ModuleSignatureVersionTests
{
    private static readonly string[] Permissions = ["process"];

    [Fact]
    public void CanonicalV2_EndsTheIdentityWithTheVersionAndOneTabSeparatedLinePerFile()
    {
        var payload = new ModuleSignaturePayload("fake", "1.0.0", "abc", 1, ["z", "a"])
        {
            SignatureVersion = ModuleSignaturePayload.AllFilesVersion,
            Files =
            [
                new ModuleSignedFile("z.dll", "bbb"),
                new ModuleSignedFile("a/file.bin", "aaa"),
            ],
        };

        payload.Canonical().Should().Be(
            "fake\n1.0.0\nabc\n1\na,z\n2\na/file.bin\taaa\nz.dll\tbbb\n");
    }

    [Fact]
    public void CanonicalV1_StaysByteIdentical()
    {
        var payload = new ModuleSignaturePayload("fake", "1.0.0", "abc", 1, ["z", "a"]);

        payload.Canonical().Should().Be("fake\n1.0.0\nabc\n1\na,z\n");
    }

    [Fact]
    public void CanonicalV4_AddsOneNormalizedRequiresLinePerDependency()
    {
        var payload = new ModuleSignaturePayload("fake", "1.0.0", "abc", 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = [new ModuleSignedFile("fake.dll", "abc")],
            Declarations = new ModuleSignatureDeclarations(
                SchemaVersion: 4,
                Kind: "extension",
                Distribution: "registry",
                Assembly: "fake.dll",
                Entry: "Fake.Module",
                Execution: "in-process",
                ContractVersion: 3,
                After: [],
                AfterOptional: [],
                Settings: [],
                Capabilities: [])
            {
                Requires =
                [
                    new ModuleRequirement("z", "^2.0.0", Optional: true),
                    new ModuleRequirement("a", "*"),
                ],
            },
        };

        var canonical = payload.Canonical();

        canonical.Should().Contain("4\n")
            .And.Contain("requires\ta\t*\t0\n")
            .And.Contain("requires\tz\t^2.0.0\t1\n");
        canonical.IndexOf("requires\ta\t", StringComparison.Ordinal)
            .Should().BeLessThan(canonical.IndexOf("requires\tz\t", StringComparison.Ordinal));
    }

    [Fact]
    public void CanonicalV4BindsCommandRoots()
    {
        var declarations = new ModuleSignatureDeclarations(
            SchemaVersion: 4,
            Kind: "extension",
            Distribution: "registry",
            Assembly: "fake.dll",
            Entry: "Fake.Module",
            Execution: "in-process",
            ContractVersion: 3,
            After: [],
            AfterOptional: [],
            Settings: [],
            Capabilities: ["recipe:packs"])
        {
            CommandRoots = ["z-root", "recipe"],
        };
        var payload = new ModuleSignaturePayload("fake", "1.0.0", "abc", 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = [new ModuleSignedFile("fake.dll", "abc")],
            Declarations = declarations,
        };

        var canonical = payload.Canonical();
        canonical.Should().Contain("commandRoot\trecipe\ncommandRoot\tz-root\n");

        var changed = payload with
        {
            Declarations = declarations with { CommandRoots = ["other"] },
        };
        changed.Canonical().Should().NotBe(canonical);
    }

    [Fact]
    public void CanonicalV5_BindsSortedPlatforms()
    {
        var declarations = new ModuleSignatureDeclarations(
            SchemaVersion: 4,
            Kind: "extension",
            Distribution: "registry",
            Assembly: "fake.dll",
            Entry: "Fake.Module",
            Execution: "in-process",
            ContractVersion: 4,
            After: [],
            AfterOptional: [],
            Settings: [],
            Capabilities: [])
        {
            Platforms = ["windows", "linux"],
        };
        var payload = new ModuleSignaturePayload("fake", "1.0.0", "abc", 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.PlatformsVersion,
            Files = [new ModuleSignedFile("fake.dll", "abc")],
            Declarations = declarations,
        };

        var canonical = payload.Canonical();
        canonical.Should().Contain("5\n").And.Contain("platforms\tlinux,windows\n");
        var changed = payload with
        {
            Declarations = declarations with { Platforms = ["linux"] },
        };
        changed.Canonical().Should().NotBe(canonical);
    }

    [Fact]
    public void V2SignedModulePassesPermissiveVerificationAndLoads()
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var keyPath = WritePublicKey(root, key);
            var files = ComputeFiles(directory);
            WriteSampleManifest(directory, key, files);

            var verification = ModuleTrustAudit.VerifyPackage(
                directory,
                new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath));
            verification.Valid.Should().BeTrue(verification.Error);
            verification.Verification.Should().Be(ModuleVerification.Signed);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath));
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Signed);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void V1SignedModuleLoadsButClaimsUnsignedTrust()
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var keyPath = WritePublicKey(root, key);
            WriteSampleManifest(
                directory, key, files: null,
                signatureVersion: ModuleSignaturePayload.EntryOnlyVersion);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath));
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var plugin = loaded.Plugins.Should().ContainSingle().Subject;
            loaded.VerificationOf(plugin.Id).Should().Be(
                ModuleVerification.SignedEntryOnly,
                "the evidence must keep saying which bytes the signature covered");
            loaded.TrustLevelOf(plugin.Id).Should().Be(
                TrustLevel.Unsigned,
                "a v1 signature covers only the entry assembly, so the composition must not claim "
                + "the module's executable bytes are signed");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void V2RefusesAHardLinkedModuleFile()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = TempRoot();
        try
        {
            using var package = new FakePackage(root, "hardlinked");
            package.WriteEntry();
            var outside = Path.Combine(root, "outside.bin");
            File.WriteAllBytes(outside, [0x01, 0x02, 0x03]);
            var linked = Path.Combine(package.DirectoryPath, "linked.bin");
            Link(outside, linked).Should().Be(0, "the harness needs a real hard link");
            package.WriteManifest(signatureVersion: 2);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("hard-linked").And.Contain("linked.bin");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void V1RefusesAHardLinkedEntryAssembly()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = TempRoot();
        try
        {
            using var package = new FakePackage(root, "v1-hardlink");
            package.WriteEntry();
            var outside = Path.Combine(root, "outside-entry.dll");
            File.WriteAllBytes(outside, File.ReadAllBytes(
                Path.Combine(package.DirectoryPath, "Entry.dll")));
            File.Delete(Path.Combine(package.DirectoryPath, "Entry.dll"));
            Link(outside, Path.Combine(package.DirectoryPath, "Entry.dll"))
                .Should().Be(0, "the harness needs a real hard link");
            package.WriteManifest(signatureVersion: 1, signed: true);

            var verification = package.Verify(ModuleTrustMode.Permissive);

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("hard-linked").And.Contain("Entry.dll");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void V2RefusesATamperedSiblingAssembly()
    {
        using var package = new FakePackage(TempRoot(), "tampered-sibling");
        try
        {
            package.WriteEntry();
            package.WriteFile("Sibling.dll", [0x4d, 0x5a, 0x01]);
            package.WriteManifest(signatureVersion: 2);
            package.WriteFile("Sibling.dll", [0x4d, 0x5a, 0x02]);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("Sibling.dll").And.Contain("digest mismatch");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2RefusesAnUnlistedDll()
    {
        using var package = new FakePackage(TempRoot(), "unlisted-dll");
        try
        {
            package.WriteEntry();
            package.WriteManifest(signatureVersion: 2);
            package.WriteFile("Injected.dll", [0x4d, 0x5a, 0x03]);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("Injected.dll").And.Contain("not listed");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2RefusesAListedNonDllFileThatChanged()
    {
        using var package = new FakePackage(TempRoot(), "listed-data");
        try
        {
            package.WriteEntry();
            package.WriteFile("data.bin", [0x01, 0x02]);
            package.WriteManifest(signatureVersion: 2);
            package.WriteFile("data.bin", [0x01, 0x03]);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("data.bin").And.Contain("digest mismatch");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void PinnedRefusesAV1PackageAndNamesSignatureVersionFour()
    {
        using var package = new FakePackage(TempRoot(), "v1-pinned");
        try
        {
            package.WriteEntry();
            package.WriteManifest(signatureVersion: 1, signed: true);

            var verification = package.Verify(ModuleTrustMode.Pinned);

            verification.Valid.Should().BeFalse();
            verification.Verification.Should().Be(ModuleVerification.Unsigned);
            verification.Error.Should().Contain("signature version 1")
                .And.Contain("requires signature version 4")
                .And.Contain("only the entry assembly");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void PermissiveV1PackageStillVerifiesAsEntryOnly()
    {
        using var package = new FakePackage(TempRoot(), "v1-permissive");
        try
        {
            package.WriteEntry();
            package.WriteManifest(signatureVersion: 1, signed: true);

            var verification = package.Verify(ModuleTrustMode.Permissive);

            verification.Valid.Should().BeTrue(verification.Error);
            verification.Verification.Should().Be(ModuleVerification.SignedEntryOnly);
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2RefusesAnUnlistedNestedNonDllFile()
    {
        using var package = new FakePackage(TempRoot(), "unlisted-nested");
        try
        {
            package.WriteEntry();
            package.WriteManifest(signatureVersion: 2);
            package.WriteFile("nested/data.bin", [0x01, 0x02]);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("nested/data.bin").And.Contain("not listed");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2RefusesAListedFileThatIsMissing()
    {
        using var package = new FakePackage(TempRoot(), "listed-missing");
        try
        {
            package.WriteEntry();
            package.WriteFile("extra.bin", [0x01]);
            package.WriteManifest(signatureVersion: 2);
            File.Delete(Path.Combine(package.DirectoryPath, "extra.bin"));

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("extra.bin").And.Contain("missing");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2ManifestWithFilesRemovedFailsVerification()
    {
        using var package = new FakePackage(TempRoot(), "files-removed");
        try
        {
            package.WriteEntry();
            package.WriteManifest(signatureVersion: 2);

            package.RemoveManifestFields("files");
            var withoutFiles = package.Verify(ModuleTrustMode.Pinned);
            withoutFiles.Valid.Should().BeFalse();
            withoutFiles.Error.Should().Contain("no files list");

            package.RemoveManifestFields("signatureVersion");
            var withoutVersionAndFiles = package.Verify(ModuleTrustMode.Pinned);
            withoutVersionAndFiles.Valid.Should().BeFalse();
            withoutVersionAndFiles.Error.Should().Contain("requires signature version 4");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void V2RefusesAPathThatEscapesTheModuleDirectory()
    {
        using var package = new FakePackage(TempRoot(), "traversal");
        try
        {
            package.WriteEntry();
            var entrySha256 = package.EntrySha256();
            package.WriteManifest(
                signatureVersion: 2,
                files:
                [
                    new ModuleSignedFile("../evil.dll", new string('a', 64)),
                    new ModuleSignedFile("Entry.dll", entrySha256),
                ]);

            var verification = package.Verify();

            verification.Valid.Should().BeFalse();
            verification.Error.Should().Contain("../evil.dll")
                .And.Contain("not a relative path");
        }
        finally
        {
            Delete(package.Root);
        }
    }

    [Fact]
    public void AuditLabelsDistinguishV2PermissiveV1PermissiveV1PinnedAndUnsigned()
    {
        AssertAuditLabel(2, signed: true, ModuleTrustMode.Permissive, ModuleVerification.Signed);
        AssertAuditLabel(
            1, signed: true, ModuleTrustMode.Permissive, ModuleVerification.SignedEntryOnly);
        AssertAuditLabel(1, signed: true, ModuleTrustMode.Pinned, ModuleVerification.Unsigned);
        AssertAuditLabel(
            1, signed: false, ModuleTrustMode.Permissive, ModuleVerification.Unsigned);
    }

    private static void AssertAuditLabel(
        int signatureVersion,
        bool signed,
        ModuleTrustMode mode,
        ModuleVerification expected)
    {
        var root = TempRoot();
        try
        {
            using var package = new FakePackage(root, "audit-module");
            package.WriteEntry();
            package.WriteManifest(signatureVersion, signed);

            var audit = ModuleTrustAudit.Inspect(
                root,
                new ModuleTrustPolicy(mode, package.KeyPath));

            audit.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(expected);
        }
        finally
        {
            Delete(root);
        }
    }

    private static List<ModuleSignedFile> ComputeFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
            .Where(path => !string.Equals(path, "module.json", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new ModuleSignedFile(
                path,
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, path))))
            .ToList();

    [DllImport("libc", SetLastError = true, EntryPoint = "link")]
    private static extern int Link(string oldpath, string newpath);

    private static void CopySampleModule(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    }

    private static void WriteSampleManifest(
        string directory,
        ECDsa key,
        IReadOnlyList<ModuleSignedFile>? files,
        int signatureVersion = ModuleSignaturePayload.AllFilesVersion)
    {
        const string assembly = "Re.Sample.ExternalModule.dll";
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, assembly));
        var allFiles = signatureVersion != ModuleSignaturePayload.EntryOnlyVersion;
        var payload = new ModuleSignaturePayload(
            "external-sample",
            "1.0.0",
            digest,
            ModuleContract.Version,
            Permissions)
        {
            SignatureVersion = signatureVersion,
            Files = allFiles ? files ?? [] : [],
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var manifest = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["id"] = "external-sample",
            ["version"] = "1.0.0",
            ["assembly"] = assembly,
            ["entry"] = "Re.Sample.ExternalModule.ExternalModule",
            ["minHostApi"] = ModuleContract.Version,
            ["permissions"] = Permissions,
            ["capabilities"] = new[] { "example:hello" },
            ["sha256"] = digest,
            ["signature"] = signature,
            ["signatureAlgorithm"] = ModuleTrustVerifier.SignatureAlgorithm,
        };
        if (allFiles)
        {
            manifest["signatureVersion"] = signatureVersion;
            manifest["files"] = files ?? [];
        }
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(manifest));
    }

    private static string WritePublicKey(string root, ECDsa key, string? name = null)
    {
        var path = Path.Combine(root, name is null ? "public.pem" : name + ".pem");
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private static string TempRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-module-signature-tests",
            Guid.NewGuid().ToString("n"),
            "modules");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Delete(string directory)
    {
        var parent = Path.GetDirectoryName(directory);
        if (parent is not null && Directory.Exists(parent))
            TestDirectory.Delete(parent);
    }

    private sealed class FakePackage : IDisposable
    {
        private readonly ECDsa _key;

        public FakePackage(string root, string id)
        {
            Id = id;
            Root = root;
            DirectoryPath = Path.Combine(root, id);
            System.IO.Directory.CreateDirectory(DirectoryPath);
            _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyPath = WritePublicKey(root, _key, id);
        }

        public string Id { get; }

        public string Root { get; }

        public string DirectoryPath { get; }

        public string KeyPath { get; }

        public void WriteEntry() => WriteFile("Entry.dll", [0x4d, 0x5a, 0x00]);

        public void WriteFile(string relativePath, byte[] bytes)
        {
            var path = Path.Combine(DirectoryPath, relativePath);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        public string EntrySha256() =>
            ModuleTrustVerifier.ComputeSha256(Path.Combine(DirectoryPath, "Entry.dll"));

        public void WriteManifest(
            int signatureVersion,
            bool signed = true,
            IReadOnlyList<ModuleSignedFile>? files = null)
        {
            var entryDigest = EntrySha256();
            var declaredFiles = signatureVersion == 2
                ? files ?? ComputeFiles(DirectoryPath)
                : null;
            var payload = new ModuleSignaturePayload(
                Id,
                "1.0.0",
                entryDigest,
                1,
                Permissions)
            {
                SignatureVersion = signatureVersion,
                Files = declaredFiles ?? [],
            };
            var signature = signed
                ? Convert.ToBase64String(
                    _key.SignData(
                        payload.CanonicalBytes(),
                        HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                : null;

            var manifest = new Dictionary<string, object?>
            {
                ["schemaVersion"] = 1,
                ["id"] = Id,
                ["version"] = "1.0.0",
                ["assembly"] = "Entry.dll",
                ["entry"] = "Fake.Module",
                ["minHostApi"] = 1,
                ["permissions"] = Permissions,
                ["sha256"] = signed ? entryDigest : null,
                ["signature"] = signature,
                ["signatureAlgorithm"] = signed
                    ? ModuleTrustVerifier.SignatureAlgorithm
                    : null,
            };
            if (signatureVersion == 2)
            {
                manifest["signatureVersion"] = 2;
                manifest["files"] = declaredFiles;
            }

            File.WriteAllText(
                Path.Combine(DirectoryPath, "module.json"),
                JsonSerializer.Serialize(manifest));
        }

        public void RemoveManifestFields(params string[] names)
        {
            var path = Path.Combine(DirectoryPath, "module.json");
            var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            foreach (var name in names)
                manifest.Remove(name);
            File.WriteAllText(path, manifest.ToJsonString());
        }

        public ModulePackageVerification Verify(
            ModuleTrustMode mode = ModuleTrustMode.Permissive) =>
            ModuleTrustAudit.VerifyPackage(
                DirectoryPath,
                new ModuleTrustPolicy(mode, KeyPath));

        public void Dispose() => _key.Dispose();
    }
}
