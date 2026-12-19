using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

/// <summary>Contract 5 accepts only signature version 6: the domain-separated canonical JSON
/// descriptor. Earlier line-oriented versions are refused without compatibility shims.</summary>
public sealed class ModuleSignatureVersionTests
{
    [Fact]
    public void CanonicalV6IsDomainSeparatedCanonicalJsonCoveringFilesAndDeclarations()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-canonical");
        Directory.CreateDirectory(directory);
        var entryBytes = new byte[] { 0x4d, 0x5a, 0x06 };
        var helperBytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), entryBytes);
        File.WriteAllBytes(Path.Combine(directory, "Helper.dll"), helperBytes);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        ModuleSignedFile[] files =
        [
            new("Helper.dll", ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Helper.dll")), helperBytes.Length),
            new("Entry.dll", digest, entryBytes.Length),
        ];
        var declarations = Declarations("Entry.dll") with
        {
            After = ["zeta", "alpha"],
            Requires =
            [
                new ModuleRequirement("zeta", "1.0.0"),
                new ModuleRequirement("alpha", "2.0.0"),
            ],
            Platforms = ["windows", "linux"],
        };
        var payload = new ModuleSignaturePayload("v6", "1.0.0", digest, ModuleContract.Version, ["z", "a"])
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
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void NonV6PayloadCanonicalIsRefused(int version)
    {
        var payload = new ModuleSignaturePayload("old", "1.0.0", new string('a', 64), 1, [])
        {
            SignatureVersion = version,
            Declarations = Declarations("Entry.dll"),
            Files = [new ModuleSignedFile("Entry.dll", new string('a', 64), 3)],
        };

        var act = () => payload.Canonical();
        act.Should().Throw<InvalidOperationException>().WithMessage("*signature version 6*");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void VerifyManifestRefusesEveryPreCutSignatureVersion(int version)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor($"old-{version}");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x06]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));

        var check = ModuleTrustVerifier.VerifyManifest(
            "old", "1.0.0", "Entry.dll", digest, "AAAA",
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive), key, null,
            version, [new ModuleSignedFile("Entry.dll", digest, 3)],
            declarations: Declarations("Entry.dll"));

        check.Verification.Should().Be(ModuleVerification.Unsigned);
        check.Error.Should().Contain($"signature version {version}")
            .And.Contain("only signature version 6");
    }

    [Fact]
    public void V6RequiresEveryFileByteSize()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-no-bytes");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x06]);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest) };
        var declarations = Declarations("Entry.dll");
        var payload = new ModuleSignaturePayload("v6", "1.0.0", digest, ModuleContract.Version, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Declarations = declarations,
        };
        var signature = Convert.ToBase64String(key.SignData(
            Encoding.UTF8.GetBytes(ModuleSignaturePayload.JsonDescriptorDomain + "{}"),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        var check = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, files,
            declarations: declarations);

        check.Verification.Should().Be(ModuleVerification.Unsigned);
        check.Error.Should().Contain("byte size");
    }

    [Fact]
    public void PinnedV6SignatureCoversFilesAndDeclarations()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("v6-pinned");
        Directory.CreateDirectory(directory);
        var entryBytes = new byte[] { 0x4d, 0x5a, 0x06 };
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), entryBytes);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var files = new[] { new ModuleSignedFile("Entry.dll", digest, entryBytes.Length) };
        var declarations = Declarations("Entry.dll");
        var payload = new ModuleSignaturePayload("v6", "1.0.0", digest, ModuleContract.Version, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Declarations = declarations,
        };
        var signature = Sign(key, payload);

        var verified = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, files,
            declarations: declarations);

        verified.Error.Should().BeNull();
        verified.Verification.Should().Be(ModuleVerification.Signed);

        var tampered = ModuleTrustVerifier.VerifyManifest(
            "v6", "1.0.0", "Entry.dll", digest, signature,
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), key, null,
            ModuleSignaturePayload.JsonDescriptorVersion, files,
            declarations: declarations with { Platforms = ["windows"] });

        tampered.Verification.Should().Be(ModuleVerification.Unsigned);
        tampered.Error.Should().Contain("signature");
    }

    [Fact]
    public void UnsignedManifestRemainsPermissiveOnly()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("unsigned");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x06]);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));

        var permissive = ModuleTrustVerifier.VerifyManifest(
            "unsigned", "1.0.0", "Entry.dll", null, null,
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive), null, null);
        permissive.Error.Should().BeNull();
        permissive.Verification.Should().Be(ModuleVerification.Unsigned);

        var pinned = ModuleTrustVerifier.VerifyManifest(
            "unsigned", "1.0.0", "Entry.dll", digest, null,
            ModuleTrustVerifier.SignatureAlgorithm, ModuleContract.Version, [], directory,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned), null, null);
        pinned.Verification.Should().Be(ModuleVerification.Unsigned);
        pinned.Error.Should().Contain("not signed");
    }

    private static ModuleSignatureDeclarations Declarations(string assembly) => new(
        5,
        Kind: "extension",
        Distribution: "registry",
        assembly,
        "Re.Sample.Entry",
        Execution: "in-process",
        ContractVersion: ModuleContract.Version,
        After: [],
        AfterOptional: [],
        Settings: [],
        Capabilities: []);

    private static string Sign(ECDsa key, ModuleSignaturePayload payload) =>
        Convert.ToBase64String(key.SignData(
            payload.CanonicalBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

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
