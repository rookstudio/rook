using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.ContractGen.Tests;

/// <summary>Signature version 6 signs one canonical descriptor document. The shell signer calls
/// the ContractGen signing-payload command, while the host verifier builds the same document from
/// manifest declarations; both must emit identical bytes for the same package fields.</summary>
public sealed class ContractSigningPayloadTests
{
    private const string EntryDigest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string DataDigest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private const string ManifestJson = """
        {
          "schemaVersion": 5,
          "id": "fixture-catalog",
          "version": "1.2.3",
          "kind": "Extension",
          "distribution": "Registry",
          "assembly": "Fixture.Module.dll",
          "entry": "Fixture.Module.Entry",
          "execution": "in-process",
          "contractVersion": 5,
          "minHostApi": 5,
          "packageFormat": 2,
          "permissions": ["network", "filesystem"],
          "requires": [{ "id": "base", "range": "^1.0.0" }],
          "after": ["legacy"],
          "afterOptional": ["extra"],
          "settings": ["RL_FIXTURE"],
          "capabilities": ["fixture:read"],
          "platforms": ["linux"],
          "contributes": {
            "commandRoots": ["catalog"],
            "games": [{
              "id": "eco:fixture",
              "name": "Fixture Game",
              "storeIds": { "steam": "42" },
              "executable": "Fixture.exe",
              "roots": ["data"],
              "tools": ["tool"]
            }]
          }
        }
        """;

    private const string FilesJson = """
        {
          "files": [
            { "path": "Fixture.Module.dll", "sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "bytes": 21 },
            { "path": "notes.txt", "sha256": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "bytes": 14 }
          ]
        }
        """;

    [Fact]
    public void SigningPayloadCommandMatchesTheModuleSignaturePayload()
    {
        var root = CreateTempRoot();
        try
        {
            var manifestPath = Path.Combine(root, "module.json");
            var filesPath = Path.Combine(root, "files.json");
            File.WriteAllText(manifestPath, ManifestJson, new UTF8Encoding(false));
            File.WriteAllText(filesPath, FilesJson, new UTF8Encoding(false));
            var document = ContractSigningPayload.Build(manifestPath, filesPath, string.Empty);
            var expected = ModuleDescriptorCanonical.EmitSignedBytes(document);

            var declarations = new ModuleSignatureDeclarations(
                SchemaVersion: 5,
                Kind: "Extension",
                Distribution: "Registry",
                Assembly: "Fixture.Module.dll",
                Entry: "Fixture.Module.Entry",
                Execution: "in-process",
                ContractVersion: 5,
                After: ["legacy"],
                AfterOptional: ["extra"],
                Settings: ["RL_FIXTURE"],
                Capabilities: ["fixture:read"])
            {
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
                Requires =
                [
                    new ModuleRequirement("base", "^1.0.0"),
                    new ModuleRequirement("extra", "*", Optional: true),
                    new ModuleRequirement("legacy", "*"),
                ],
            };
            var payload = new ModuleSignaturePayload(
                "fixture-catalog",
                "1.2.3",
                EntryDigest,
                5,
                ["network", "filesystem"])
            {
                SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                PackageFormat = 2,
                Files =
                [
                    new ModuleSignedFile("Fixture.Module.dll", EntryDigest, 21),
                    new ModuleSignedFile("notes.txt", DataDigest, 14),
                ],
                Declarations = declarations,
            };

            payload.CanonicalBytes().Should().Equal(expected);
            Encoding.UTF8.GetString(expected).Should().StartWith(
                ModuleSignaturePayload.JsonDescriptorDomain);
            using (var parsed = JsonDocument.Parse(
                       Encoding.UTF8.GetString(expected)[
                           ModuleSignaturePayload.JsonDescriptorDomain.Length..]))
            {
                var rootElement = parsed.RootElement;
                rootElement.GetProperty("publisher").GetString().Should().BeEmpty();
                rootElement.GetProperty("packageFormat").GetInt32().Should().Be(2);
                rootElement.GetProperty("signatureVersion").GetInt32().Should().Be(6);
                rootElement.GetProperty("declarations").GetProperty("requires")
                    .EnumerateArray().Select(item => item.GetProperty("id").GetString())
                    .Should().Equal("base", "extra", "legacy");
                rootElement.GetProperty("declarations").GetProperty("games")
                    .EnumerateArray().Single().GetProperty("id").GetString()
                    .Should().Be("eco:fixture");
            }

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signature = Convert.ToBase64String(
                key.SignData(
                    payload.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            ModuleTrustVerifier.VerifySignature(key, payload, signature).Should().BeNull();
            ModuleTrustVerifier.VerifySignature(key, expected, signature).Should().BeNull();

            var tamperedManifest = ManifestJson.Replace(
                "\"permissions\": [\"network\", \"filesystem\"]",
                "\"permissions\": [\"network\", \"filesystem\", \"secret\"]");
            File.WriteAllText(manifestPath, tamperedManifest, new UTF8Encoding(false));
            var tampered = ModuleDescriptorCanonical.EmitSignedBytes(
                ContractSigningPayload.Build(manifestPath, filesPath, string.Empty));
            tampered.Should().NotEqual(expected);
            ModuleTrustVerifier.VerifySignature(key, tampered, signature)
                .Should().Contain("does not match");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void SigningPayloadCliWritesExactBytesAndRefusesLegacyVersions()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            var manifestPath = Path.Combine(root, "module.json");
            var filesPath = Path.Combine(root, "files.json");
            var outputPath = Path.Combine(root, "payload");
            File.WriteAllText(manifestPath, ManifestJson, new UTF8Encoding(false));
            File.WriteAllText(filesPath, FilesJson, new UTF8Encoding(false));

            var output = new StringWriter();
            var error = new StringWriter();
            ContractCli.Run(
                ["signing-payload", manifestPath, filesPath, "--output", outputPath],
                output,
                error).Should().Be(0);
            error.ToString().Should().BeEmpty();
            File.ReadAllBytes(outputPath).Should().Equal(
                ModuleDescriptorCanonical.EmitSignedBytes(
                    ContractSigningPayload.Build(manifestPath, filesPath, string.Empty)));

            var refusedOutput = new StringWriter();
            var refusedError = new StringWriter();
            ContractCli.Run(
                [
                    "signing-payload", manifestPath, filesPath,
                    "--signature-version", "5",
                ],
                refusedOutput,
                refusedError).Should().Be(1);
            refusedError.ToString().Should().Contain("signature version 6 only");

            var missingBytesPath = Path.Combine(root, "files-no-bytes.json");
            File.WriteAllText(
                missingBytesPath,
                """{"files":[{"path":"Fixture.Module.dll","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}]}""",
                new UTF8Encoding(false));
            var missingOutput = new StringWriter();
            var missingError = new StringWriter();
            ContractCli.Run(
                ["signing-payload", manifestPath, missingBytesPath],
                missingOutput,
                missingError).Should().Be(1);
            missingError.ToString().Should().Contain("bytes");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void SigningPayloadRejectsUnknownManifestFieldsAndUnsupportedPackageFormat()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            var filesPath = Path.Combine(root, "files.json");
            File.WriteAllText(filesPath, FilesJson, new UTF8Encoding(false));

            var extraManifest = Path.Combine(root, "extra.json");
            File.WriteAllText(
                extraManifest,
                ManifestJson.Replace(
                    "\"minHostApi\": 5,",
                    "\"minHostApi\": 5, \"unknown\": true,"),
                new UTF8Encoding(false));
            Action unknown = () => ContractSigningPayload.Build(
                extraManifest, filesPath, string.Empty);
            unknown.Should().Throw<ContractSchemaException>().WithMessage("*unknown field 'unknown'*");

            var badFormat = Path.Combine(root, "format.json");
            File.WriteAllText(
                badFormat,
                ManifestJson.Replace("\"packageFormat\": 2,", "\"packageFormat\": 3,"),
                new UTF8Encoding(false));
            Action format = () => ContractSigningPayload.Build(badFormat, filesPath, string.Empty);
            format.Should().Throw<ContractSchemaException>().WithMessage("*package format 3*");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void SigningPayloadRejectsDuplicateStoreKeysCleanly()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            var filesPath = Path.Combine(root, "files.json");
            File.WriteAllText(filesPath, FilesJson, new UTF8Encoding(false));
            var duplicateManifest = Path.Combine(root, "duplicate-store.json");
            File.WriteAllText(
                duplicateManifest,
                ManifestJson.Replace(
                    "\"storeIds\": { \"steam\": \"42\" }",
                    "\"storeIds\": { \"steam\": \"42\", \"steam\": \"43\" }"),
                new UTF8Encoding(false));

            Action build = () => ContractSigningPayload.Build(
                duplicateManifest, filesPath, string.Empty);
            build.Should().Throw<ContractSchemaException>()
                .WithMessage("*duplicate key 'steam'*");

            var output = new StringWriter();
            var error = new StringWriter();
            ContractCli.Run(
                ["signing-payload", duplicateManifest, filesPath],
                output,
                error).Should().Be(1);
            output.ToString().Should().BeEmpty();
            error.ToString().Should().Contain("duplicate key 'steam'");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void UppercaseManifestSha256ProducesTheSamePayloadAsTheLowercaseSignedManifest()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            var filesPath = Path.Combine(root, "files.json");
            File.WriteAllText(filesPath, FilesJson, new UTF8Encoding(false));
            var uppercaseDigest = EntryDigest.ToUpperInvariant();
            var uppercaseManifest = Path.Combine(root, "uppercase-sha.json");
            File.WriteAllText(
                uppercaseManifest,
                ManifestJson.Replace(
                    "\"minHostApi\": 5,",
                    $"\"minHostApi\": 5, \"sha256\": \"{uppercaseDigest}\","),
                new UTF8Encoding(false));

            var document = ContractSigningPayload.Build(
                uppercaseManifest, filesPath, string.Empty);
            var expected = ModuleDescriptorCanonical.EmitSignedBytes(document);
            using (var parsed = JsonDocument.Parse(
                       Encoding.UTF8.GetString(expected)[
                           ModuleSignaturePayload.JsonDescriptorDomain.Length..]))
            {
                parsed.RootElement.GetProperty("entrySha256").GetString()
                    .Should().Be(EntryDigest);
            }

            var declarations = new ModuleSignatureDeclarations(
                SchemaVersion: 5,
                Kind: "Extension",
                Distribution: "Registry",
                Assembly: "Fixture.Module.dll",
                Entry: "Fixture.Module.Entry",
                Execution: "in-process",
                ContractVersion: 5,
                After: ["legacy"],
                AfterOptional: ["extra"],
                Settings: ["RL_FIXTURE"],
                Capabilities: ["fixture:read"])
            {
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
                Requires =
                [
                    new ModuleRequirement("base", "^1.0.0"),
                    new ModuleRequirement("extra", "*", Optional: true),
                    new ModuleRequirement("legacy", "*"),
                ],
            };
            var signedManifestPayload = new ModuleSignaturePayload(
                "fixture-catalog",
                "1.2.3",
                EntryDigest,
                5,
                ["network", "filesystem"])
            {
                SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                PackageFormat = 2,
                Files =
                [
                    new ModuleSignedFile("Fixture.Module.dll", EntryDigest, 21),
                    new ModuleSignedFile("notes.txt", DataDigest, 14),
                ],
                Declarations = declarations,
            };

            signedManifestPayload.CanonicalBytes().Should().Equal(expected);

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signature = Convert.ToBase64String(
                key.SignData(
                    expected,
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            ModuleTrustVerifier.VerifySignature(key, signedManifestPayload, signature)
                .Should().BeNull();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void ExplicitFilesWinOverManifestFilesAfterAFileChange()
    {
        var root = CreateTempRoot();
        try
        {
            Directory.CreateDirectory(root);
            var changedFiles = Path.Combine(root, "files.json");
            File.WriteAllText(
                changedFiles,
                FilesJson.Replace(DataDigest, new string('c', 64), StringComparison.Ordinal),
                new UTF8Encoding(false));
            var signedManifest = ManifestJson.Replace(
                "\"packageFormat\": 2,",
                "\"packageFormat\": 2,\n  \"files\": [{ \"path\": \"Fixture.Module.dll\", \"sha256\": \""
                + EntryDigest + "\", \"bytes\": 21 }],",
                StringComparison.Ordinal);
            var manifestPath = Path.Combine(root, "module.json");
            File.WriteAllText(manifestPath, signedManifest, new UTF8Encoding(false));

            var document = ContractSigningPayload.Build(manifestPath, changedFiles, string.Empty);

            document.Files.Should().Contain(file =>
                file.Path == "notes.txt" && file.Sha256 == new string('c', 64));
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    private static string CreateTempRoot()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "re-contractgen-signing-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }
}
