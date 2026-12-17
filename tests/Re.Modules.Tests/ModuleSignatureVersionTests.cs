using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

/// <summary>Signature version 3 binds the manifest declarations the loader acts on, version 4 adds
/// the normalized dependency graph, and the file set is compared ordinally so a case-variant sibling
/// cannot slip past a listed path. Pinned trust requires version 4; permissive trust keeps version 2
/// as file integrity without a declaration binding.</summary>
public sealed class ModuleSignatureVersionTests
{
    [Fact]
    public void PinnedRefusesVersion2ButAdmitsTheSameManifestUnderVersion4()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("pinned-version");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x06]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        ModuleSignedFile[] files = [new ModuleSignedFile("Entry.dll", digest)];
        string[] permissions = [];
        var pinned = new ModuleTrustPolicy(ModuleTrustMode.Pinned);

        var version2 = new ModuleSignaturePayload("pinned", "1.0.0", digest, 2, permissions)
        {
            SignatureVersion = ModuleSignaturePayload.AllFilesVersion,
            Files = files,
        };
        var refused = ModuleTrustVerifier.VerifyManifest(
            "pinned", "1.0.0", "Entry.dll", digest, Sign(key, version2),
            ModuleTrustVerifier.SignatureAlgorithm, 2, permissions, directory, pinned,
            key, null, ModuleSignaturePayload.AllFilesVersion, files);

        refused.Verification.Should().Be(ModuleVerification.Unsigned);
        refused.Error.Should().Contain("signature version 2")
            .And.Contain("requires signature version 4")
            .And.Contain("dependency graph");

        var declarations = Declarations("Re.Sample.Entry");
        var version4 = new ModuleSignaturePayload("pinned", "1.0.0", digest, 2, permissions)
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = files,
            Declarations = declarations,
        };
        var admitted = ModuleTrustVerifier.VerifyManifest(
            "pinned", "1.0.0", "Entry.dll", digest, Sign(key, version4),
            ModuleTrustVerifier.SignatureAlgorithm, 2, permissions, directory, pinned,
            key, null, ModuleSignaturePayload.DependencyGraphVersion, files,
            declarations: declarations);

        admitted.Error.Should().BeNull();
        admitted.Verification.Should().Be(ModuleVerification.Signed);
    }

    [Fact]
    public void PinnedRefusesVersion3BecauseTheDependencyGraphIsUnbound()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("pinned-v3");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x09]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest) };
        var declarations = Declarations("Re.Sample.Entry");
        var payload = new ModuleSignaturePayload("pinned-v3", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.ManifestAndFilesVersion,
            Files = files,
            Declarations = declarations,
        };

        var refused = ModuleTrustVerifier.VerifyManifest(
            "pinned-v3", "1.0.0", "Entry.dll", digest, Sign(key, payload),
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.ManifestAndFilesVersion, files,
            declarations: declarations);

        refused.Verification.Should().Be(ModuleVerification.Unsigned);
        refused.Error.Should().Contain("requires signature version 4")
            .And.Contain("dependency graph");
    }

    [Fact]
    public void PermissiveVersion2StillLoadsAsFileIntegrity()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("permissive-v2");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x07]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        ModuleSignedFile[] files = [new ModuleSignedFile("Entry.dll", digest)];
        var payload = new ModuleSignaturePayload("permissive-v2", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.AllFilesVersion,
            Files = files,
        };

        var accepted = ModuleTrustVerifier.VerifyManifest(
            "permissive-v2", "1.0.0", "Entry.dll", digest, Sign(key, payload),
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, new ModuleTrustPolicy(),
            key, null, ModuleSignaturePayload.AllFilesVersion, files);

        accepted.Error.Should().BeNull();
        accepted.Verification.Should().Be(ModuleVerification.Signed);
    }

    [Fact]
    public void Version4SignatureBindsTheDependencyGraph()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v4-dependencies");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x08]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest) };
        var declarations = Declarations("Re.Sample.Entry") with
        {
            Requires = [new ModuleRequirement("dep", "^1.0.0")],
        };
        var payload = new ModuleSignaturePayload("v4", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = files,
            Declarations = declarations,
        };
        var signature = Sign(key, payload);

        var accepted = ModuleTrustVerifier.VerifyManifest(
            "v4", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.DependencyGraphVersion, files,
            declarations: declarations);
        accepted.Error.Should().BeNull();

        var changed = declarations with
        {
            Requires = [new ModuleRequirement("dep", "^2.0.0")],
        };
        var refused = ModuleTrustVerifier.VerifyManifest(
            "v4", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.DependencyGraphVersion, files,
            declarations: changed);
        refused.Error.Should().Contain("signature");
        refused.Verification.Should().Be(ModuleVerification.Unsigned);
    }

    [Fact]
    public void PinnedRefusesVersion4WithPlatformsAndAdmitsVersion5()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v5-platforms");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x0a]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest) };
        var declarations = Declarations("Re.Sample.Entry") with
        {
            Platforms = ["windows", "linux"],
        };
        var pinned = new ModuleTrustPolicy(ModuleTrustMode.Pinned);
        var version4 = new ModuleSignaturePayload("v5", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = files,
            Declarations = declarations,
        };
        var refused = ModuleTrustVerifier.VerifyManifest(
            "v5", "1.0.0", "Entry.dll", digest, Sign(key, version4),
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, pinned, key, null,
            ModuleSignaturePayload.DependencyGraphVersion, files,
            declarations: declarations);
        refused.Verification.Should().Be(ModuleVerification.Unsigned);
        refused.Error.Should().Contain("platform")
            .And.Contain("requires signature version 5");

        var version5 = version4 with
        {
            SignatureVersion = ModuleSignaturePayload.PlatformsVersion,
        };
        var signature = Sign(key, version5);
        var admitted = ModuleTrustVerifier.VerifyManifest(
            "v5", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, pinned, key, null,
            ModuleSignaturePayload.PlatformsVersion, files,
            declarations: declarations);
        admitted.Error.Should().BeNull();
        admitted.Verification.Should().Be(ModuleVerification.Signed);

        var changed = declarations with { Platforms = ["linux"] };
        var tampered = ModuleTrustVerifier.VerifyManifest(
            "v5", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, pinned, key, null,
            ModuleSignaturePayload.PlatformsVersion, files,
            declarations: changed);
        tampered.Verification.Should().Be(ModuleVerification.Unsigned);
        tampered.Error.Should().Contain("signature");
    }

    [Fact]
    public void Version3SignatureBindsTheDeclarations()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v3");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x03]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", digest),
        };
        var declarations = Declarations("Re.Sample.Entry");
        var payload = new ModuleSignaturePayload("v3", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.ManifestAndFilesVersion,
            Files = files,
            Declarations = declarations,
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var accepted = ModuleTrustVerifier.VerifyManifest(
            "v3", "1.0.0", "Entry.dll", digest, signature, ModuleTrustVerifier.SignatureAlgorithm,
            2, [], directory, new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.ManifestAndFilesVersion, files,
            declarations: declarations);
        accepted.Error.Should().BeNull();
        accepted.Verification.Should().Be(ModuleVerification.Signed);

        var changed = declarations with { Entry = "Re.Other.Entry" };
        var refused = ModuleTrustVerifier.VerifyManifest(
            "v3", "1.0.0", "Entry.dll", digest, signature, ModuleTrustVerifier.SignatureAlgorithm,
            2, [], directory, new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.ManifestAndFilesVersion, files,
            declarations: changed);
        refused.Error.Should().Contain("signature");
        refused.Verification.Should().Be(ModuleVerification.Unsigned);
    }

    [Fact]
    public void Version2RefusesASymlinkedDirectoryThatSuppliesAListedFile()
    {
        if (!OperatingSystem.IsLinux())
            return;
        using var tree = new TempTree();
        var directory = tree.PathFor("linked");
        var outside = tree.PathFor("outside");
        Directory.CreateDirectory(Path.Combine(directory, "libs"));
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x01]);
        File.WriteAllBytes(Path.Combine(directory, "libs", "a.dll"), [0x01, 0x02]);
        File.WriteAllBytes(Path.Combine(outside, "a.dll"), [0x01, 0x02]);
        File.WriteAllBytes(Path.Combine(outside, "evil.dll"), [0x03]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var entryDigest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", entryDigest),
            new ModuleSignedFile(
                "libs/a.dll",
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "libs", "a.dll"))),
        };
        var payload = new ModuleSignaturePayload("linked", "1.0.0", entryDigest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.AllFilesVersion,
            Files = files,
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        // The listed bytes still match, but they now live outside the module directory; a sibling
        // that was never signed is reachable through the same link.
        Directory.Delete(Path.Combine(directory, "libs"), recursive: true);
        Directory.CreateSymbolicLink(Path.Combine(directory, "libs"), outside);

        var refused = ModuleTrustVerifier.VerifyManifest(
            "linked", "1.0.0", "Entry.dll", entryDigest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.AllFilesVersion, files);

        refused.Verification.Should().Be(ModuleVerification.Unsigned);
        refused.Error.Should().Contain("symbolic link");
    }

    [Fact]
    public void Version3RequiresDeclarations()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v3-no-declarations");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x04]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest) };

        var refused = ModuleTrustVerifier.VerifyManifest(
            "v3", "1.0.0", "Entry.dll", digest, "AA==", ModuleTrustVerifier.SignatureAlgorithm,
            2, [], directory, new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.ManifestAndFilesVersion, files);
        refused.Error.Should().Contain("declarations");
    }

    [Fact]
    public void Version2FileSetIsOrdinal()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;
        using var tree = new TempTree();
        var directory = tree.PathFor("case");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x05]);
        File.WriteAllBytes(Path.Combine(directory, "X.dll"), [0x01]);
        File.WriteAllBytes(Path.Combine(directory, "x.dll"), [0x02]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var entryDigest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", entryDigest),
            new ModuleSignedFile(
                "X.dll", ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "X.dll"))),
        };
        var payload = new ModuleSignaturePayload("case", "1.0.0", entryDigest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.AllFilesVersion,
            Files = files,
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var refused = ModuleTrustVerifier.VerifyManifest(
            "case", "1.0.0", "Entry.dll", entryDigest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.AllFilesVersion, files);
        refused.Error.Should().Contain("x.dll");
    }

    [Fact]
    public void Version6SignatureIsDomainSeparatedCanonicalJsonAndBindsDeclarationOrder()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x06]);
        File.WriteAllBytes(Path.Combine(directory, "Helper.dll"), [0x4d, 0x5a, 0x07]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var entryBytes = new FileInfo(Path.Combine(directory, "Entry.dll")).Length;
        var helperBytes = new FileInfo(Path.Combine(directory, "Helper.dll")).Length;
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", digest, entryBytes),
            new ModuleSignedFile(
                "Helper.dll",
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Helper.dll")),
                helperBytes),
        };
        var declarations = Declarations("Re.Sample.Entry") with
        {
            After = ["zeta", "alpha"],
            Requires =
            [
                new ModuleRequirement("zeta", "1.0.0"),
                new ModuleRequirement("alpha", "2.0.0"),
            ],
            Platforms = ["windows", "linux"],
        };
        var payload = new ModuleSignaturePayload("v6", "1.0.0", digest, 2, ["z", "a"])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Declarations = declarations,
        };

        var canonical = Encoding.UTF8.GetString(payload.CanonicalBytes());
        canonical.Should().StartWith(ModuleSignaturePayload.JsonDescriptorDomain);
        using (var document = JsonDocument.Parse(
                   canonical[ModuleSignaturePayload.JsonDescriptorDomain.Length..]))
        {
            var root = document.RootElement;
            root.GetProperty("signatureVersion").GetInt32()
                .Should().Be(ModuleSignaturePayload.JsonDescriptorVersion);
            root.GetProperty("packageFormat").GetInt32()
                .Should().Be(ModuleManifest.CurrentPackageFormat);
            root.GetProperty("permissions").EnumerateArray()
                .Select(value => value.GetString()).Should().Equal("a", "z");
            var declared = root.GetProperty("declarations");
            declared.GetProperty("after").EnumerateArray()
                .Select(value => value.GetString()).Should().Equal("alpha", "zeta");
            declared.GetProperty("requires").EnumerateArray()
                .Select(value => value.GetProperty("id").GetString()).Should().Equal("alpha", "zeta");
            root.GetProperty("files").EnumerateArray()
                .Select(value => value.GetProperty("path").GetString())
                .Should().Equal("Entry.dll", "Helper.dll");
        }

        var reordered = payload with
        {
            Files = [files[1], files[0]],
            Declarations = declarations with
            {
                After = ["alpha", "zeta"],
                Requires = [declarations.Requires[1], declarations.Requires[0]],
            },
        };
        reordered.CanonicalBytes().Should().Equal(payload.CanonicalBytes());

        var signature = Sign(key, payload);
        var verified = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, ["z", "a"], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, files,
            declarations: declarations);
        verified.Error.Should().BeNull();
        verified.Verification.Should().Be(ModuleVerification.Signed);

        var changed = declarations with { Platforms = ["linux"] };
        var tampered = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, ["z", "a"], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, files,
            declarations: changed);
        tampered.Verification.Should().Be(ModuleVerification.Unsigned);
        tampered.Error.Should().Contain("signature");
    }

    [Fact]
    public void Version6DescriptorEmitterCoversFullSandboxDescriptorDeterministically()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-full");
        Directory.CreateDirectory(directory);
        var entryPath = Path.Combine(directory, "Fixture.Module.dll");
        var dataPath = Path.Combine(directory, "notes.txt");
        File.WriteAllBytes(entryPath, [0x4d, 0x5a, 0x06]);
        File.WriteAllBytes(dataPath, [0x4e, 0x4f, 0x54, 0x45]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(entryPath);
        var dataDigest = ModuleTrustVerifier.ComputeSha256(dataPath);
        var files = new[]
        {
            new ModuleSignedFile("notes.txt", dataDigest, 4),
            new ModuleSignedFile("Fixture.Module.dll", digest, 3),
        };
        var declarations = Declarations("Fixture.Module.Entry") with
        {
            Assembly = "Fixture.Module.dll",
            After = ["legacy"],
            AfterOptional = ["extra"],
            Requires =
            [
                new ModuleRequirement("base", "^1.0.0"),
                new ModuleRequirement("extra", "*", Optional: true),
                new ModuleRequirement("legacy", "*"),
            ],
            Games =
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string> { ["steam"] = "42" },
                    "Fixture.exe",
                    ["data"],
                    ["tool"]),
            ],
            CommandRoots = ["catalog"],
            Platforms = ["linux"],
            Settings = ["RL_FIXTURE"],
            Capabilities = ["fixture:read"],
        };
        var payload = new ModuleSignaturePayload(
            "fixture-catalog",
            "1.2.3",
            digest,
            4,
            ["network", "filesystem"])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Publisher = "org.example",
            PackageFormat = ModuleManifest.CurrentPackageFormat,
            Files = files,
            Declarations = declarations,
            Targets = [new ModuleDescriptorTarget("managed", "Fixture.Module.dll")],
            Schemas =
            [
                new ModuleDescriptorSchema("org.example.catalog", 1, new string('a', 64)),
            ],
            Routes =
            [
                new ModuleDescriptorRoute(
                    "catalog preview",
                    "org.example/catalog.preview@1",
                    "catalog",
                    "Preview catalog metadata"),
            ],
            Exports =
            [
                new ModuleDescriptorExport(
                    "org.example/catalog.preview@1",
                    "PublicCatalogQuery",
                    "MetadataDraft",
                    "read",
                    "public",
                    Optional: false,
                    new ModuleDescriptorOperationLimits(4096, 16384, 1),
                    [
                        new ModuleDescriptorImport(
                            "rook/catalog.lookup@1",
                            Required: false,
                            MaxCalls: 1,
                            [new ModuleDescriptorScope("public-index", "selected-public-id")]),
                    ]),
            ],
            Limits = new ModuleDescriptorLimits(16, 1_048_576, 65_536),
        };

        var canonical = Encoding.UTF8.GetString(payload.CanonicalBytes());
        canonical.Should().StartWith(ModuleSignaturePayload.JsonDescriptorDomain);
        using (var document = JsonDocument.Parse(
                   canonical[ModuleSignaturePayload.JsonDescriptorDomain.Length..]))
        {
            var root = document.RootElement;
            root.GetProperty("descriptorVersion").GetInt32().Should().Be(1);
            root.GetProperty("publisher").GetString().Should().Be("org.example");
            root.GetProperty("signatureVersion").GetInt32()
                .Should().Be(ModuleSignaturePayload.JsonDescriptorVersion);
            root.GetProperty("packageFormat").GetInt32()
                .Should().Be(ModuleManifest.CurrentPackageFormat);
            root.GetProperty("entrySha256").GetString().Should().Be(digest);
            root.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("path").GetString())
                .Should().Equal("Fixture.Module.dll", "notes.txt");
            root.GetProperty("files").EnumerateArray().Select(file => file.GetProperty("bytes").GetInt64())
                .Should().Equal(3, 4);
            var declared = root.GetProperty("declarations");
            declared.GetProperty("requires").EnumerateArray()
                .Select(item => item.GetProperty("id").GetString())
                .Should().Equal("base", "extra", "legacy");
            declared.GetProperty("games").EnumerateArray()
                .Select(item => item.GetProperty("id").GetString())
                .Should().Equal("eco:fixture");
            declared.GetProperty("commandRoots").EnumerateArray()
                .Select(item => item.GetString()).Should().Equal("catalog");
            root.GetProperty("targets").EnumerateArray()
                .Select(item => item.GetProperty("entry").GetString())
                .Should().Equal("Fixture.Module.dll");
            var schema = root.GetProperty("schemas").EnumerateArray().Single();
            schema.GetProperty("id").GetString().Should().Be("org.example.catalog");
            schema.GetProperty("digest").GetString().Should().Be(new string('a', 64));
            var route = root.GetProperty("routes").EnumerateArray().Single();
            route.GetProperty("route").GetString().Should().Be("catalog preview");
            route.GetProperty("group").GetString().Should().Be("catalog");
            var export = root.GetProperty("exports").EnumerateArray().Single();
            export.GetProperty("operation").GetString()
                .Should().Be("org.example/catalog.preview@1");
            export.GetProperty("limits").GetProperty("maxInputBytes").GetInt32().Should().Be(4096);
            var import = export.GetProperty("imports").EnumerateArray().Single();
            import.GetProperty("operation").GetString().Should().Be("rook/catalog.lookup@1");
            import.GetProperty("scopes").EnumerateArray().Single()
                .GetProperty("id").GetString().Should().Be("selected-public-id");
            root.GetProperty("limits").GetProperty("maxFiles").GetInt32().Should().Be(16);
        }

        var reordered = payload with
        {
            Files = [files[1], files[0]],
            Declarations = declarations with
            {
                After = ["legacy"],
                AfterOptional = ["extra"],
                Requires = [declarations.Requires[2], declarations.Requires[1], declarations.Requires[0]],
                Settings = ["RL_FIXTURE"],
                Capabilities = ["fixture:read"],
            },
        };
        reordered.CanonicalBytes().Should().Equal(payload.CanonicalBytes());

        var signature = Sign(key, payload);
        ModuleTrustVerifier.VerifySignature(key, payload, signature).Should().BeNull();
        ModuleTrustVerifier.VerifySignature(
                key, reordered, signature)
            .Should().BeNull("reordering descriptor arrays must not change the signed bytes");
        ModuleTrustVerifier.VerifySignature(
                key,
                payload with
                {
                    Routes = [payload.Routes[0] with { Summary = "Tampered" }],
                },
                signature)
            .Should().Contain("does not match");
        ModuleTrustVerifier.VerifySignature(
                key,
                payload with
                {
                    Exports =
                    [
                        payload.Exports[0] with
                        {
                            Limits = payload.Exports[0].Limits with { MaxCalls = 2 },
                        },
                    ],
                },
                signature)
            .Should().Contain("does not match");
    }

    [Fact]
    public void Version6RequiresDeclaredFileBytesAndRefusesMismatchedSizes()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-bytes");
        Directory.CreateDirectory(directory);
        var entryPath = Path.Combine(directory, "Entry.dll");
        File.WriteAllBytes(entryPath, [0x4d, 0x5a, 0x06]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(entryPath);
        var declarations = Declarations("Re.Sample.Entry");
        var missingBytes = new ModuleSignaturePayload("v6", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = [new ModuleSignedFile("Entry.dll", digest)],
            Declarations = declarations,
        };
        Action canonical = () => missingBytes.CanonicalBytes();
        canonical.Should().Throw<InvalidOperationException>().WithMessage("*byte size*");

        var refusedMissing = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, "AA==",
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion,
            [new ModuleSignedFile("Entry.dll", digest)],
            declarations: declarations);
        refusedMissing.Error.Should().Contain("byte size");
        refusedMissing.Verification.Should().Be(ModuleVerification.Unsigned);

        var wrongBytesFiles = new[] { new ModuleSignedFile("Entry.dll", digest, 4) };
        var wrongBytesPayload = missingBytes with { Files = wrongBytesFiles };
        var signature = Sign(key, wrongBytesPayload);
        var refusedMismatch = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, wrongBytesFiles,
            declarations: declarations);
        refusedMismatch.Error.Should().Contain("size mismatch");
        refusedMismatch.Verification.Should().Be(ModuleVerification.Unsigned);

        var wrongEntryFiles = new[] { new ModuleSignedFile("Entry.dll", new string('0', 64), 3) };
        var wrongEntry = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, "AA==",
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory,
            new ModuleTrustPolicy(), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, wrongEntryFiles,
            declarations: declarations);
        wrongEntry.Error.Should().Contain("canonical signature payload is invalid")
            .And.Contain("entrySha256");
        wrongEntry.Verification.Should().Be(ModuleVerification.Unsigned);
    }

    [Fact]
    public void Version6AcceptsSchemaValidMixedCaseAndUnderscoreStoreIdsThroughManifestSigning()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-stores");
        Directory.CreateDirectory(directory);
        var entryPath = Path.Combine(directory, "Entry.dll");
        File.WriteAllBytes(entryPath, [0x4d, 0x5a, 0x06]);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 4,
              "id": "v6-stores",
              "version": "1.0.0",
              "kind": "extension",
              "distribution": "registry",
              "assembly": "Entry.dll",
              "entry": "Re.Sample.Entry",
              "minHostApi": 2,
              "contributes": {
                "games": [{
                  "id": "eco:fixture",
                  "name": "Fixture Game",
                  "storeIds": { "steam_deck": "42", "Steam": "99", "xbox-live": "x" }
                }]
              }
            }
            """);

        ModuleManifestReader.TryRead(directory, out var manifest, out var error)
            .Should().BeTrue(error);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(entryPath);
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", digest, new FileInfo(entryPath).Length),
        };
        var declarations = manifest.SignatureDeclarations();
        var payload = new ModuleSignaturePayload(
            manifest.Id,
            manifest.Version,
            digest,
            manifest.MinHostApi,
            manifest.Permissions ?? [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            PackageFormat = manifest.PackageFormat,
            Files = files,
            Declarations = declarations,
        };

        var canonical = Encoding.UTF8.GetString(payload.CanonicalBytes());
        using (var document = JsonDocument.Parse(
                   canonical[ModuleSignaturePayload.JsonDescriptorDomain.Length..]))
        {
            var storeIds = document.RootElement
                .GetProperty("declarations")
                .GetProperty("games")
                .EnumerateArray()
                .Single()
                .GetProperty("storeIds");
            storeIds.EnumerateObject().Select(property => property.Name)
                .Should().BeEquivalentTo("steam_deck", "Steam", "xbox-live");
        }

        var signature = Sign(key, payload);
        ModuleTrustVerifier.VerifySignature(key, payload, signature).Should().BeNull();
        var verified = ModuleTrustVerifier.VerifyManifest(
            manifest.Id,
            manifest.Version,
            manifest.Assembly,
            digest,
            signature,
            ModuleTrustVerifier.SignatureAlgorithm,
            manifest.MinHostApi,
            manifest.Permissions,
            directory,
            new ModuleTrustPolicy(),
            key,
            null,
            ModuleSignaturePayload.JsonDescriptorVersion,
            files,
            declarations: declarations,
            packageFormat: manifest.PackageFormat);
        verified.Error.Should().BeNull();
        verified.Verification.Should().Be(ModuleVerification.Signed);

        var invalidDeclarations = declarations with
        {
            Games =
            [
                new ModuleGameContribution(
                    "eco:fixture",
                    "Fixture Game",
                    new Dictionary<string, string> { ["_steam"] = "42" },
                    null,
                    null,
                    null),
            ],
        };
        Action invalid = () => (payload with { Declarations = invalidDeclarations }).CanonicalBytes();
        invalid.Should().Throw<InvalidOperationException>()
            .WithMessage("*store '_steam' is invalid*");
    }

    [Fact]
    public void MalformedDirectPayloadsReturnInvalidPayloadDiagnostic()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-malformed");
        Directory.CreateDirectory(directory);
        var entryPath = Path.Combine(directory, "Entry.dll");
        File.WriteAllBytes(entryPath, [0x4d, 0x5a, 0x06]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(entryPath);
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", digest, new FileInfo(entryPath).Length),
        };
        var declarations = Declarations("Re.Sample.Entry");
        var valid = new ModuleSignaturePayload("v6", "1.0.0", digest, 2, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Declarations = declarations,
        };
        ModuleTrustVerifier.VerifySignature(key, valid, "AA==")
            .Should().Contain("does not match");

        var malformed = new (string Message, ModuleSignaturePayload Payload)[]
        {
            ("null file", valid with { Files = [null!] }),
            ("null requirement", valid with
            {
                Declarations = declarations with { Requires = [null!] },
            }),
            ("null game", valid with
            {
                Declarations = declarations with { Games = [null!] },
            }),
            ("publisher", valid with { Publisher = null! }),
            ("version", new ModuleSignaturePayload("v6", null!, digest, 2, [])
            {
                SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                Files = files,
                Declarations = declarations,
            }),
            ("targets", valid with { Targets = [null!] }),
        };
        foreach (var (message, payload) in malformed)
        {
            Action canonical = () => payload.CanonicalBytes();
            canonical.Should().Throw<InvalidOperationException>().WithMessage($"*{message}*");
            var error = ModuleTrustVerifier.VerifySignature(key, payload, "AA==");
            error.Should().NotBeNull(message);
            error.Should().Contain("canonical signature payload is invalid").And.Contain(message);
        }

        var nullGame = declarations with { Games = [null!] };
        var manifestError = ModuleTrustVerifier.VerifyManifest(
            "v6",
            "1.0.0",
            "Entry.dll",
            digest,
            "AA==",
            ModuleTrustVerifier.SignatureAlgorithm,
            2,
            [],
            directory,
            new ModuleTrustPolicy(),
            key,
            null,
            ModuleSignaturePayload.JsonDescriptorVersion,
            files,
            declarations: nullGame);
        manifestError.Error.Should().NotBeNull();
        manifestError.Error.Should()
            .Contain("canonical signature payload is invalid")
            .And.Contain("null game");
        manifestError.Verification.Should().Be(ModuleVerification.Unsigned);
    }

    [Fact]
    public void RequiredRevocationRefusesWhenNoListIsAvailable()
    {
        using var tree = new TempTree();
        var module = tree.PathFor("module");
        Directory.CreateDirectory(module);
        File.WriteAllText(
            Path.Combine(module, "module.json"),
            """{"schemaVersion":1,"id":"sample","version":"1.0.0","assembly":"sample.dll","entry":"Sample","minHostApi":2}""");
        File.WriteAllBytes(Path.Combine(module, "sample.dll"), [0x4d, 0x5a]);

        var result = LauncherModuleLoader.Load(
            [tree.PathFor("")],
            new ModuleServices(),
            new ModuleTrustPolicy { RequireRevocation = true });

        result.Errors.Should().Contain(error => error.Contains("revocation"));

        var policy = new ModuleTrustPolicy { RequireRevocation = true };
        var audit = ModuleTrustAudit.Inspect(tree.PathFor(""), policy);
        audit.Healthy.Should().BeFalse();
        audit.Errors.Should().Contain(error => error.Contains("revocation"));
        audit.Modules.Should().ContainSingle(entry => entry.Id == "sample");

        var package = ModuleTrustAudit.VerifyPackage(module, policy);
        package.Valid.Should().BeFalse();
        package.Error.Should().Contain("revocation");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void EntryTamperAndManifestDigestMismatchAreRefusedForEverySignedVersion(int version)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor($"entry-{version}");
        Directory.CreateDirectory(directory);
        var entryPath = Path.Combine(directory, "Entry.dll");
        File.WriteAllBytes(entryPath, [0x4d, 0x5a, (byte)version]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(entryPath);
        var files = new[]
        {
            new ModuleSignedFile("Entry.dll", digest, new FileInfo(entryPath).Length),
        };
        var platforms = version == ModuleSignaturePayload.PlatformsVersion
            ? new[] { "linux" }
            : Array.Empty<string>();
        var declarations = version >= ModuleSignaturePayload.ManifestAndFilesVersion
            ? Declarations("Re.Sample.Entry") with { Platforms = platforms }
            : null;
        var signature = Sign(key, BuildPayload(version, digest, files, declarations));
        var policy = new ModuleTrustPolicy();

        var accepted = ModuleTrustVerifier.VerifyManifest(
            "entry", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, policy,
            key, null, version, files, declarations: declarations);
        accepted.Error.Should().BeNull();
        accepted.Verification.Should().Be(ModuleVerification.Signed);

        var wrongDigest = new string('0', 64);
        var mismatchFiles = version == ModuleSignaturePayload.JsonDescriptorVersion
            ? new[]
            {
                new ModuleSignedFile(
                    "Entry.dll",
                    wrongDigest,
                    new FileInfo(entryPath).Length),
            }
            : files;
        var mismatchSignature = Sign(
            key, BuildPayload(version, wrongDigest, mismatchFiles, declarations));
        var mismatch = ModuleTrustVerifier.VerifyManifest(
            "entry", "1.0.0", "Entry.dll", wrongDigest, mismatchSignature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, policy,
            key, null, version, mismatchFiles, declarations: declarations);
        mismatch.Verification.Should().Be(ModuleVerification.Unsigned);
        if (version == ModuleSignaturePayload.JsonDescriptorVersion)
        {
            mismatch.Error.Should().Contain("digest mismatch").And.Contain(digest);
        }
        else
        {
            mismatch.Error.Should().Contain("assembly digest mismatch")
                .And.Contain($"file is {digest}");
        }

        File.WriteAllBytes(entryPath, [0x4d, 0x5a, 0xff]);
        var tampered = ModuleTrustVerifier.VerifyManifest(
            "entry", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, 2, [], directory, policy,
            key, null, version, files, declarations: declarations);
        tampered.Verification.Should().Be(ModuleVerification.Unsigned);
        tampered.Error.Should().Contain("Entry.dll").And.Contain("digest mismatch");
    }

    private static ModuleSignaturePayload BuildPayload(
        int version,
        string digest,
        IReadOnlyList<ModuleSignedFile> files,
        ModuleSignatureDeclarations? declarations) =>
        new("entry", "1.0.0", digest, 2, [])
        {
            SignatureVersion = version,
            Files = files,
            Declarations = declarations,
        };

    private static string Sign(ECDsa key, ModuleSignaturePayload payload) =>
        Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    private static ModuleSignatureDeclarations Declarations(string entry) => new(
        SchemaVersion: 1,
        Kind: "extension",
        Distribution: "registry",
        Assembly: "Entry.dll",
        Entry: entry,
        Execution: "in-process",
        ContractVersion: 2,
        After: [],
        AfterOptional: [],
        Settings: ["RL_SAMPLE"],
        Capabilities: ["sample:read"]);

    private sealed class TempTree : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "re-module-signature-tests", Guid.NewGuid().ToString("n"));

        public string PathFor(string relative) => Path.Combine(_root, relative);

        public void Dispose()
        {
            if (Directory.Exists(_root))
                TestDirectory.Delete(_root);
        }
    }
}
