using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>Contract 5 accepts only signature version 6 and refuses every pre-cut version and
/// manifest schema.</summary>
public sealed class ModuleSignatureVersionTests
{
    [Fact]
    public void NonV6CanonicalIsRefused()
    {
        var payload = new ModuleSignaturePayload("fake", "1.0.0", new string('a', 64), 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.DependencyGraphVersion,
            Files = [new ModuleSignedFile("fake.dll", new string('a', 64), 1)],
        };

        var act = () => payload.Canonical();
        act.Should().Throw<InvalidOperationException>().WithMessage("*signature version 6*");
    }

    [Fact]
    public void V6CanonicalStartsWithTheDomainPrefix()
    {
        var payload = new ModuleSignaturePayload("fake", "1.0.0", new string('a', 64), 1, [])
        {
            Files = [new ModuleSignedFile("fake.dll", new string('a', 64), 1)],
            Declarations = Declarations("fake.dll"),
        };

        payload.Canonical().Should().StartWith(ModuleSignaturePayload.JsonDescriptorDomain);
    }

    [Fact]
    public void V6SignedModuleLoadsAndReportsSignedEvidence()
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var keyPath = WritePublicKey(root, key);
            WriteSampleManifest(directory, key);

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

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void LegacySignatureVersionsAreRefusedAtManifestLoad(int version)
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            var digest = ModuleTrustVerifier.ComputeSha256(
                Path.Combine(directory, "Re.Sample.ExternalModule.dll"));
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    packageFormat = 2,
                    id = "external-sample",
                    version = "1.0.0",
                    assembly = "Re.Sample.ExternalModule.dll",
                    entry = "Re.Sample.ExternalModule.ExternalModule",
                    minHostApi = ModuleContract.Version,
                    sha256 = digest,
                    signature = "AAAA",
                    signatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
                    signatureVersion = version,
                }));

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("signature version", StringComparison.Ordinal)
                && error.Contains("only signature version 6", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void LegacyManifestSchemasAreRefused(int schemaVersion)
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            var manifestPath = Path.Combine(directory, "module.json");
            var node = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
            node["schemaVersion"] = schemaVersion;
            File.WriteAllText(manifestPath, node.ToJsonString());

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("manifest schema", StringComparison.Ordinal)
                && error.Contains("schema 5", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void LegacyIsolatedExecutionManifestIsRefused()
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                """
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "execution": "isolated",
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule",
                  "minHostApi": 5
                }
                """);

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("execution 'isolated'", StringComparison.Ordinal)
                && error.Contains("'in-process' only", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void UnsupportedPackageFormatIsRefused()
    {
        var root = TempRoot();
        try
        {
            var directory = Path.Combine(root, "external-sample");
            CopySampleModule(directory);
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                """
                {
                  "schemaVersion": 5,
                  "packageFormat": 1,
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule",
                  "minHostApi": 5
                }
                """);

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("package format 1", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    private static ModuleSignatureDeclarations Declarations(string assembly) => new(
        5,
        Kind: null,
        Distribution: null,
        assembly,
        "Re.Sample.ExternalModule.ExternalModule",
        Execution: null,
        ContractVersion: null,
        After: [],
        AfterOptional: [],
        Settings: [],
        Capabilities: []);

    private static void WriteSampleManifest(string directory, ECDsa key)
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
                ModuleTrustVerifier.ComputeSha256(Path.Combine(directory, path)),
                new FileInfo(Path.Combine(directory, path)).Length))
            .ToArray();
        var declarations = Declarations(assembly);
        var payload = new ModuleSignaturePayload(
            "external-sample",
            "1.0.0",
            digest,
            ModuleContract.Version,
            [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Declarations = declarations,
        };
        var signature = Convert.ToBase64String(key.SignData(
            payload.CanonicalBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                packageFormat = 2,
                id = "external-sample",
                version = "1.0.0",
                assembly,
                entry = "Re.Sample.ExternalModule.ExternalModule",
                minHostApi = ModuleContract.Version,
                sha256 = digest,
                signature,
                signatureAlgorithm = ModuleTrustVerifier.SignatureAlgorithm,
                signatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                files,
            }));
    }

    private static string WritePublicKey(string root, ECDsa key)
    {
        var path = Path.Combine(root, "public.pem");
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private static void CopySampleModule(string directory)
    {
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    }

    private static string TempRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-sdk-signature-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Delete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
