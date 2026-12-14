using System.Security.Cryptography;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

/// <summary>An ordered key set verifies a manifest with any configured key and reports the key that
/// matched; a key outside the set never verifies.</summary>
public sealed class ModuleTrustMultiKeyTests
{
    private static readonly string[] Permissions = ["build"];

    [Fact]
    public void VerifyManifest_UsesTheSecondConfiguredKeyAndReportsItsIdentity()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("multi");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x01]);

        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var primaryPath = WriteKey(tree, "primary", primary);
        var secondaryPath = WriteKey(tree, "secondary", secondary);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var signature = Sign(secondary, "multi", digest);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("primary", primaryPath),
                ModuleTrustKey.FromPath("secondary", secondaryPath),
            ],
        };

        var check = ModuleTrustVerifier.VerifyManifest(
            "multi",
            "1.0.0",
            "Entry.dll",
            digest,
            signature,
            ModuleTrustVerifier.SignatureAlgorithm,
            1,
            Permissions,
            directory,
            policy,
            null,
            null);

        check.Error.Should().BeNull();
        check.Verification.Should().Be(ModuleVerification.SignedEntryOnly);
        check.SignerId.Should().Be("secondary");
        check.SignerSha256.Should().Be(ModuleTrustVerifier.ComputeSignerHash(secondary));
    }

    [Fact]
    public void VerifyManifest_RefusesAForeignSignatureAcrossEveryConfiguredKey()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("foreign");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Entry.dll"), [0x4d, 0x5a, 0x02]);

        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, "Entry.dll"));
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("primary", WriteKey(tree, "primary", primary)),
                ModuleTrustKey.FromPath("secondary", WriteKey(tree, "secondary", secondary)),
            ],
        };

        var check = ModuleTrustVerifier.VerifyManifest(
            "foreign",
            "1.0.0",
            "Entry.dll",
            digest,
            Sign(foreign, "foreign", digest),
            ModuleTrustVerifier.SignatureAlgorithm,
            1,
            Permissions,
            directory,
            policy,
            null,
            null);

        check.Verification.Should().Be(ModuleVerification.Unsigned);
        check.Error.Should().Contain("signature")
            .And.Contain("does not match")
            .And.Contain("trust key");
        check.SignerId.Should().BeNull();
    }

    [Fact]
    public void Loader_AcceptsAModuleSignedByASecondaryKey()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySampleAssembly(moduleDirectory);

        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var primaryPath = WriteKey(tree, "primary", primary);
        var secondaryPath = WriteKey(tree, "secondary", secondary);
        WriteSignedManifest(moduleDirectory, secondary);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("primary", primaryPath),
                ModuleTrustKey.FromPath("secondary", secondaryPath),
            ],
            RevocationPath = WriteRevocation(tree, secondary),
        };

        var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices(), policy);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle().Which.Verification
            .Should().Be(ModuleVerification.Signed);
    }

    [Fact]
    public void Loader_KeepsUsableKeysWhenAnotherConfiguredKeyIsMissing()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/external-sample");
        CopySampleAssembly(moduleDirectory);

        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var primaryPath = WriteKey(tree, "primary", primary);
        WriteSignedManifest(moduleDirectory, primary);

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("primary", primaryPath),
                ModuleTrustKey.FromPath("missing", tree.PathFor("keys/missing.pem")),
            ],
            RevocationPath = WriteRevocation(tree, primary),
        };

        var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices(), policy);

        loaded.Modules.Should().ContainSingle().Which.Verification
            .Should().Be(ModuleVerification.Signed);
        loaded.Errors.Should().Contain(error =>
            error.Contains("missing", StringComparison.Ordinal));
    }

    [Fact]
    public void FromEnvironment_ParsesSemicolonSeparatedKeysInOrder()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_MODE" => "pinned",
            "RL_MODULE_TRUST_KEYS" => "primary=/keys/a.pem;secondary=/keys/b.pem",
            _ => null,
        });

        policy.Mode.Should().Be(ModuleTrustMode.Pinned);
        policy.Keys.Select(key => key.Id).Should().Equal("primary", "secondary");
        policy.Keys.Select(key => key.Path).Should().Equal("/keys/a.pem", "/keys/b.pem");
        policy.PublicKeyPath.Should().Be("/keys/a.pem");
        policy.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void FromEnvironment_ParsesColonSeparatedKeys()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_KEYS" => "one=/keys/a.pem:two=/keys/b.pem",
            _ => null,
        });

        policy.Keys.Select(key => key.Id).Should().Equal("one", "two");
        policy.Keys.Select(key => key.Path).Should().Equal("/keys/a.pem", "/keys/b.pem");
    }

    [Fact]
    public void FromEnvironment_KeepsTheSingleDefaultKey()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_KEY" => "/keys/default.pem",
            _ => null,
        });

        policy.PublicKeyPath.Should().Be("/keys/default.pem");
        policy.Keys.Should().BeEmpty();
        policy.EffectiveKeys().Should().ContainSingle()
            .Which.Id.Should().Be("default");
    }

    [Fact]
    public void ComputeSigner_IsAStableSetAcrossKeyOrder()
    {
        using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var tree = new TempTree();
        var firstPath = WriteKey(tree, "first", first);
        var secondPath = WriteKey(tree, "second", second);

        var forward = new ModuleTrustPolicy
        {
            Keys =
            [
                ModuleTrustKey.FromPath("first", firstPath),
                ModuleTrustKey.FromPath("second", secondPath),
            ],
        };
        var reverse = new ModuleTrustPolicy
        {
            Keys =
            [
                ModuleTrustKey.FromPath("second", secondPath),
                ModuleTrustKey.FromPath("first", firstPath),
            ],
        };

        var signers = ModuleTrustStore.ComputeSigners(forward);
        signers.Should().HaveCount(2).And.BeInAscendingOrder(StringComparer.OrdinalIgnoreCase);
        ModuleTrustStore.ComputeSigner(forward).Should().Be(string.Join(",", signers));
        ModuleTrustStore.ComputeSigner(reverse).Should().Be(ModuleTrustStore.ComputeSigner(forward));
    }

    private static void CopySampleAssembly(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        File.Copy(source, Path.Combine(directory, Path.GetFileName(source)), overwrite: true);
    }

    private static void WriteSignedManifest(string directory, ECDsa key)
    {
        const string assembly = "Re.Sample.ExternalModule.dll";
        var digest = ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, assembly));
        var files = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
            .Where(path => !string.Equals(path, "module.json", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new ModuleSignedFile(
                path,
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, path))))
            .ToArray();
        var payload = new ModuleSignaturePayload(
            "external-sample",
            "1.0.0",
            digest,
            ModuleContract.Version,
            [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = files,
            Declarations = new ModuleSignatureDeclarations(
                1,
                Kind: null,
                Distribution: null,
                assembly,
                "Re.Sample.ExternalModule.ExternalModule",
                Execution: null,
                ContractVersion: null,
                After: [],
                AfterOptional: [],
                Settings: [],
                Capabilities: []),
        };
        var signature = Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                id = "external-sample",
                version = "1.0.0",
                assembly,
                entry = "Re.Sample.ExternalModule.ExternalModule",
                minHostApi = ModuleContract.Version,
                permissions = Array.Empty<string>(),
                sha256 = digest,
                signature,
                signatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
                signatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
                files,
            }));
    }

    private static string WriteKey(TempTree tree, string name, ECDsa key)
    {
        var path = tree.PathFor($"keys/{name}.pem");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private static string WriteRevocation(TempTree tree, ECDsa signer)
    {
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRevocationDocument(
            IssuedAt: now.AddHours(-1),
            ExpiresAt: now.AddDays(30));
        var signed = document with
        {
            Signature = Convert.ToBase64String(signer.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        };
        var path = tree.PathFor("revocations.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(signed));
        return path;
    }

    private static string Sign(ECDsa key, string id, string digest)
    {
        var payload = new ModuleSignaturePayload(id, "1.0.0", digest, 1, Permissions);
        return Convert.ToBase64String(
            key.SignData(
                payload.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }
}
