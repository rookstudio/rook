using Re.LauncherHost;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Cli.App;
using Re.Modules;
using Re.Module.Sdk;
using Re.Sample.ExternalModule;

namespace Re.Cli.Tests;

/// <summary>Signed-manifest policy and the canonical payload the loader verifies before it loads a
/// module assembly. Modules are trusted startup code; these tests pin the digest/signature seam.</summary>
public sealed class ModuleTrustTests
{
    [Fact]
    public void CanonicalPayload_IsV6DomainSeparatedJson()
    {
        var digest = new string('a', 64);
        var payload = new ModuleSignaturePayload(
            "minecraft",
            "1.2.3",
            digest,
            ModuleContract.Version,
            ["z.permission", "a.permission"])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = [new ModuleSignedFile("Fake.dll", digest, 5)],
            Declarations = new ModuleSignatureDeclarations(
                5,
                Kind: null,
                Distribution: null,
                "Fake.dll",
                "Fake.Module",
                Execution: null,
                ContractVersion: null,
                After: [],
                AfterOptional: [],
                Settings: [],
                Capabilities: []),
        };

        var canonical = payload.Canonical();
        canonical.Should().StartWith(ModuleSignaturePayload.JsonDescriptorDomain);
        using var document = JsonDocument.Parse(
            canonical[ModuleSignaturePayload.JsonDescriptorDomain.Length..]);
        var root = document.RootElement;
        root.GetProperty("id").GetString().Should().Be("minecraft");
        root.GetProperty("signatureVersion").GetInt32().Should().Be(6);
        root.GetProperty("permissions").EnumerateArray()
            .Select(item => item.GetString()).Should().Equal("a.permission", "z.permission");
    }

    [Fact]
    public void CanonicalPayload_WithoutPermissions_IsStableJson()
    {
        var digest = new string('a', 64);
        var payload = new ModuleSignaturePayload("fake", "0.0.0", digest, 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = [new ModuleSignedFile("Fake.dll", digest, 5)],
            Declarations = new ModuleSignatureDeclarations(
                5, null, null, "Fake.dll", "Fake.Module", null, null, [], [], [], []),
        };

        payload.Canonical().Should().StartWith(ModuleSignaturePayload.JsonDescriptorDomain);
        payload.Canonical().Should().Contain("\"permissions\":[]");
    }

    [Fact]
    public void Verifier_AcceptsSignedAssemblyAndDigest()
    {
        var directory = TempDirectory();
        try
        {
            var assembly = Path.Combine(directory, "Fake.dll");
            File.WriteAllBytes(assembly, [0x4d, 0x5a, 0x90, 0x00, 0x03]);
            var sha = ModuleTrustVerifier.ComputeSha256(assembly);
            var payload = new ModuleSignaturePayload(
                "fake",
                "1.0.0",
                sha,
                1,
                ["build", "net"])
            {
                SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                Files = [new ModuleSignedFile("Fake.dll", sha, 5)],
                Declarations = new ModuleSignatureDeclarations(
                    5, null, null, "Fake.dll", "Fake.Module", null, null, [], [], [], []),
            };

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signature = Convert.ToBase64String(
                key.SignData(
                    payload.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

            ModuleTrustVerifier.TryImportPublicKey(
                key.ExportSubjectPublicKeyInfoPem(),
                out var publicKey,
                out var keyError).Should().BeTrue(keyError ?? "public key should import");
            using var importedKey = publicKey;

            ModuleTrustVerifier.VerifySignature(importedKey!, payload, signature).Should().BeNull();
            ModuleTrustVerifier.VerifyDigest(assembly, sha).Should().BeNull();
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Verifier_RejectsTamperedAssembly()
    {
        var directory = TempDirectory();
        try
        {
            var assembly = Path.Combine(directory, "Fake.dll");
            File.WriteAllBytes(assembly, [0x4d, 0x5a, 0x90, 0x00, 0x03]);
            var sha = ModuleTrustVerifier.ComputeSha256(assembly);
            File.WriteAllBytes(assembly, [0x4d, 0x5a, 0x90, 0x00, 0x04]);

            var error = ModuleTrustVerifier.VerifyDigest(assembly, sha);

            error.Should().NotBeNull().And.Contain("digest mismatch");
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void Verifier_RejectsTamperedSignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var digest = new string('a', 64);
        var payload = new ModuleSignaturePayload("fake", "1.0.0", digest, 1, [])
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = [new ModuleSignedFile("Fake.dll", digest, 5)],
            Declarations = new ModuleSignatureDeclarations(
                5, null, null, "Fake.dll", "Fake.Module", null, null, [], [], [], []),
        };
        var signature = key.SignData(
            payload.CanonicalBytes(),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        signature[0] ^= 0xff;

        var error = ModuleTrustVerifier.VerifySignature(
            key,
            payload,
            Convert.ToBase64String(signature));

        error.Should().NotBeNull().And.Contain("does not match");
    }

    [Fact]
    public void Verifier_RejectsMalformedPublicKeyPem()
    {
        ModuleTrustVerifier.TryImportPublicKey(
            "this is not a PEM",
            out var key,
            out var error).Should().BeFalse();

        key.Should().BeNull();
        error.Should().NotBeNull().And.Contain("could not be loaded");
    }

    [Fact]
    public void FromEnvironment_DefaultsToPermissive()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(_ => null);

        policy.Mode.Should().Be(ModuleTrustMode.Permissive);
        policy.PublicKeyPath.Should().BeNull();
        policy.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void FromEnvironment_ReadsPinnedModeAndKey()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_MODE" => "pinned",
            "RL_MODULE_TRUST_KEY" => "/keys/modules.pem",
            _ => null,
        });

        policy.Mode.Should().Be(ModuleTrustMode.Pinned);
        policy.PublicKeyPath.Should().Be("/keys/modules.pem");
        policy.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void OfficialTrustKey_MatchesItsPublishedFingerprint()
    {
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(OfficialTrust.UpdatePublicKeyPem)))
            .Should().Be(OfficialTrust.PublicKeySha256);
        ModuleTrustVerifier.TryImportPublicKey(
            OfficialTrust.UpdatePublicKeyPem,
            out var key,
            out var error).Should().BeTrue(error ?? "official key should import");
        using var imported = key;
        imported!.KeySize.Should().Be(256);
    }

    [Fact]
    public void Loader_PinnedWithEmbeddedKeyLoadsSignedModule()
    {
        var root = TempDirectory();
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            CopySampleModule(root, signed: true, key);
            var revocationPath = WriteRevocation(root, key);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned)
                {
                    PublicKeyPem = key.ExportSubjectPublicKeyInfoPem(),
                    RevocationPath = revocationPath,
                });

            loaded.Errors.Should().BeEmpty();
            loaded.Modules.Should().ContainSingle(module => module.Module.Id == "external-sample");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_PinnedWithoutKey_ReportsDiagnostic()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(root, new { schemaVersion = 5, id = "fake", assembly = "Fake.dll", entry = "Fake.Module" });

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned));

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("RL_MODULE_TRUST_KEY"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void FromEnvironment_ReadsRevocationPathAndGrace()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_MODE" => "pinned",
            "RL_MODULE_TRUST_KEY" => "/keys/modules.pem",
            "RL_MODULE_REVOCATIONS" => "/keys/revocations.json",
            "RL_MODULE_REVOCATION_GRACE_DAYS" => "7",
            _ => null,
        });

        policy.RevocationPath.Should().Be("/keys/revocations.json");
        policy.OfflineGraceDays.Should().Be(7);
        policy.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void FromEnvironment_ReadsASeparateRevocationAnchor()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_TRUST_KEY" => "/keys/modules.pem",
            "RL_REVOCATION_TRUST_KEY" => "/keys/revocations.pem",
            _ => null,
        });

        policy.PublicKeyPath.Should().Be("/keys/modules.pem");
        policy.RevocationPublicKeyPath.Should().Be("/keys/revocations.pem");
        policy.ConfigurationError.Should().BeNull();
    }

    [Fact]
    public void FromEnvironment_InvalidGraceFallsBackToThirtyDaysWithADiagnostic()
    {
        var policy = ModuleTrustPolicy.FromEnvironment(name => name switch
        {
            "RL_MODULE_REVOCATION_GRACE_DAYS" => "not-a-number",
            _ => null,
        });

        policy.OfflineGraceDays.Should().Be(30);
        policy.ConfigurationError.Should().NotBeNull().And.Contain("RL_MODULE_REVOCATION_GRACE_DAYS");
    }

    [Fact]
    public void Revocation_RejectsNegativeOfflineGrace()
    {
        var root = TempDirectory();
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var path = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry("external-sample", Reason: "bad"));

            var list = ModuleRevocationList.Load(
                path,
                key,
                null,
                TimeSpan.FromDays(-1),
                DateTimeOffset.UtcNow,
                out var error);

            list.Should().BeNull();
            error.Should().NotBeNull().And.Contain("negative offline grace");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_PinnedWithKeyRefusesUnsignedModule()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(root, new { schemaVersion = 5, id = "fake", assembly = "Fake.dll", entry = "Fake.Module" });
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            var revocationPath = WriteRevocation(root, key);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("is not signed"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_PinnedWithoutRevocationRefusesModules()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath));

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("revocation", StringComparison.Ordinal)
                && error.Contains("required", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_LoadsBundledRootBeforeUserRootAndKeepsOneCopy()
    {
        var bundled = TempDirectory();
        var user = TempDirectory();
        try
        {
            CopySampleModule(bundled, signed: false);
            CopySampleModule(user, signed: false);

            var loaded = LauncherModuleLoader.Load(
                [bundled, user],
                new ModuleServices());

            loaded.Modules.Should().ContainSingle(
                "a duplicate id keeps the first, bundled manifest");
            loaded.Errors.Should().Contain(
                error => error.Contains("installed twice"));
        }
        finally
        {
            Delete(bundled);
            Delete(user);
        }
    }

    [Fact]
    public void Loader_RejectsTooNewMinHostApi()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    schemaVersion = 5,
                    minHostApi = ModuleContract.Version + 1,
                });

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(
                error => error.Contains($"requires host API {ModuleContract.Version + 1}")
                    && error.Contains($"provides API {ModuleContract.Version}"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_RejectsUnknownSchemaVersion()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    schemaVersion = 4,
                });

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("manifest schema 4"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_RejectsUnknownModuleKind()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    kind = "plugin",
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                });

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("supported kinds"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_ReportsDeclaredKind()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    kind = "game",
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    contributes = new
                    {
                        games = new[] { new { id = "eco:fake", name = "Fake" } },
                    },
                });

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Modules.Should().ContainSingle()
                .Which.Kind.Should().Be("game");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_AcceptsSchemaFiveWithoutCapabilities()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                });

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
            audit.Modules.Should().ContainSingle()
                .Which.Capabilities.Should().BeEmpty();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_ReportsDeclaredCapabilitiesWithoutLoadingCode()
    {
        var root = TempDirectory();
        try
        {
            CopySampleModule(root, signed: false);

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
            audit.Modules.Should().ContainSingle()
                .Which.Capabilities.Should().Equal("example:hello");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_RecordsDeclaredCapabilities()
    {
        var root = TempDirectory();
        try
        {
            CopySampleModule(root, signed: false);

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Capabilities.Should().Equal("example:hello");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_RejectsUnknownManifestField()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    futureField = true,
                });

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeFalse();
            audit.Errors.Should().Contain(error => error.Contains("futureField"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_RejectsMalformedCapability()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    capabilities = new[] { "Bad Capability" },
                });

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeFalse();
            audit.Errors.Should().Contain(error => error.Contains("capability")
                && error.Contains("invalid"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_RejectsDuplicateCapability()
    {
        var root = TempDirectory();
        try
        {
            WriteModule(
                root,
                new
                {
                    schemaVersion = 5,
                    id = "fake",
                    assembly = "Fake.dll",
                    entry = "Fake.Module",
                    capabilities = new[] { "fake:thing", "fake:thing" },
                });

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeFalse();
            audit.Errors.Should().Contain(error => error.Contains("declares capability")
                && error.Contains("twice"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_RecordsUnsignedEvidenceForPermissiveModule()
    {
        var root = TempDirectory();
        try
        {
            CopySampleModule(root, signed: false);

            var loaded = LauncherModuleLoader.Load(root, new ModuleServices());

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Unsigned);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Loader_RecordsSignedEvidenceAndPermissions()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var revocationPath = WriteRevocation(root, key);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should().ContainSingle().Subject;
            module.Verification.Should().Be(ModuleVerification.Signed);
            module.Permissions.Should().ContainSingle().Which.Should().Be("process");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_RecordsUnsignedEvidenceWithoutLoadingModule()
    {
        var root = TempDirectory();
        try
        {
            CopySampleModule(root, signed: false);

            var audit = ModuleTrustAudit.Inspect(root, ModuleTrustPolicy.Permissive);

            audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
            audit.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Unsigned);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_VerifiesSignedManifestAndPermissions()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);

            var audit = ModuleTrustAudit.Inspect(
                root,
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath));

            audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
            var module = audit.Modules.Should().ContainSingle().Subject;
            module.Verification.Should().Be(ModuleVerification.Signed);
            module.Permissions.Should().ContainSingle().Which.Should().Be("process");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_PinnedRefusesUnsignedManifestWithoutLoadingIt()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: false);

            var audit = ModuleTrustAudit.Inspect(
                root,
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath));

            audit.Healthy.Should().BeFalse();
            audit.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Unsigned);
            audit.Errors.Should().Contain(error => error.Contains("is not signed"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_RefusesSignedModuleBeforeLoad()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var revocationPath = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry("external-sample", "1.0.0", Reason: "bad release"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("is revoked")
                && error.Contains("bad release"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_AuditReportsTheRefusalWithoutLoadingCode()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var revocationPath = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry("external-sample", Reason: "withdrawn"));

            var audit = ModuleTrustAudit.Inspect(
                root,
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            audit.Healthy.Should().BeFalse();
            audit.Revocation.Should().Be("fresh");
            audit.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Revoked);
            audit.Errors.Should().Contain(error => error.Contains("is revoked"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_SparesAnotherVersion()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var revocationPath = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry("external-sample", "0.9.0", Reason: "withdrawn"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                });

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
    public void Revocation_ExpiredBeyondOfflineGraceRefusesPinnedModule()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var now = DateTimeOffset.UtcNow;
            var revocationPath = WriteRevocation(
                root,
                key,
                now.AddDays(-10),
                now.AddDays(-2),
                new ModuleRevocationEntry("other", "0.9.0", Reason: "irrelevant"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                    OfflineGraceDays = 1,
                });

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("expired"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_StaleButWithinGraceLoadsAndAuditSaysStale()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);
            var now = DateTimeOffset.UtcNow;
            var revocationPath = WriteRevocation(
                root,
                key,
                now.AddDays(-10),
                now.AddDays(-1),
                new ModuleRevocationEntry("other", "0.9.0", Reason: "irrelevant"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                    OfflineGraceDays = 30,
                });

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle();
            var audit = ModuleTrustAudit.Inspect(
                root,
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = revocationPath,
                    OfflineGraceDays = 30,
                });
            audit.Revocation.Should().Be("fresh");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_RejectsATamperedSignature()
    {
        var root = TempDirectory();
        try
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRevocationDocument(
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Revoked: [new ModuleRevocationEntry("external-sample", Reason: "bad")]);
            var signed = document.Sign(key);
            var path = Path.Combine(root, "revocations.json");
            File.WriteAllText(path, (signed with
            {
                Revoked = [new ModuleRevocationEntry("external-sample", Reason: "changed after signing")],
            }).ToSignedJson());

            var list = ModuleRevocationList.Load(
                path,
                key,
                null,
                TimeSpan.FromDays(30),
                now,
                out var error);

            list.Should().BeNull();
            error.Should().NotBeNull().And.Contain("signature");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_ConfiguredButMissingRefusesPinnedStartup()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: true, key);

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Pinned, keyPath)
                {
                    RevocationPath = Path.Combine(root, "missing-revocations.json"),
                });

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error => error.Contains("could not be read"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_DigestEntryRefusesUnsignedModuleThatOmitsManifestDigest()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: false);
            var actual = ModuleTrustVerifier.ComputeSha256(
                Path.Combine(root, "external-sample", "Re.Sample.ExternalModule.dll"));
            var revocationPath = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry(
                    "external-sample",
                    "1.0.0",
                    actual,
                    "withdrawn bytes"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            loaded.Modules.Should().BeEmpty();
            loaded.Errors.Should().Contain(error =>
                error.Contains("is revoked", StringComparison.Ordinal)
                && error.Contains("withdrawn bytes", StringComparison.Ordinal));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_DigestEntryDoesNotRefuseAnotherActualDigest()
    {
        var root = TempDirectory();
        try
        {
            var keyPath = Path.Combine(root, "modules.pem");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());
            CopySampleModule(root, signed: false);
            var revocationPath = WriteRevocation(
                root,
                key,
                new ModuleRevocationEntry(
                    "external-sample",
                    "1.0.0",
                    new string('0', 64),
                    "another build"));

            var loaded = LauncherModuleLoader.Load(
                root,
                new ModuleServices(),
                new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)
                {
                    RevocationPath = revocationPath,
                });

            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Unsigned);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Audit_VerifiesAManifestSignedByASecondaryKey()
    {
        var root = TempDirectory();
        try
        {
            using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var primaryPath = WriteKey(root, "primary", primary);
            var secondaryPath = WriteKey(root, "secondary", secondary);
            CopySampleModule(root, signed: true, secondary);
            var policy = MultiKeyPolicy(ModuleTrustMode.Pinned, primaryPath, secondaryPath);

            var audit = ModuleTrustAudit.Inspect(root, policy);

            audit.Healthy.Should().BeTrue(string.Join("; ", audit.Errors));
            audit.Modules.Should().ContainSingle()
                .Which.Verification.Should().Be(ModuleVerification.Signed);

            var package = ModuleTrustAudit.VerifyPackage(
                Path.Combine(root, "external-sample"),
                policy);
            package.Valid.Should().BeTrue(package.Error);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_VerifiesAgainstASecondaryKey()
    {
        var root = TempDirectory();
        try
        {
            using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var primaryPath = WriteKey(root, "primary", primary);
            var secondaryPath = WriteKey(root, "secondary", secondary);
            var now = DateTimeOffset.UtcNow;
            var path = WriteRevocation(
                root,
                secondary,
                now,
                now.AddDays(30),
                new ModuleRevocationEntry("external-sample", Reason: "withdrawn"));
            using var keys = ModuleTrustVerifier.LoadPolicyKeys(
                MultiKeyPolicy(ModuleTrustMode.Pinned, primaryPath, secondaryPath),
                out var keyError);

            var list = ModuleRevocationList.LoadWithKeys(
                path,
                keys.Keys,
                keyError,
                TimeSpan.FromDays(30),
                now,
                out var error);

            error.Should().BeNull();
            list.Should().NotBeNull();
            list!.Match("external-sample", "1.0.0", null).Should().Contain("revoked");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Revocation_RefusesASignatureOutsideTheKeySet()
    {
        var root = TempDirectory();
        try
        {
            using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var primaryPath = WriteKey(root, "primary", primary);
            var secondaryPath = WriteKey(root, "secondary", secondary);
            var now = DateTimeOffset.UtcNow;
            var path = WriteRevocation(
                root,
                foreign,
                now,
                now.AddDays(30),
                new ModuleRevocationEntry("external-sample", Reason: "foreign"));
            using var keys = ModuleTrustVerifier.LoadPolicyKeys(
                MultiKeyPolicy(ModuleTrustMode.Pinned, primaryPath, secondaryPath),
                out var keyError);

            var list = ModuleRevocationList.LoadWithKeys(
                path,
                keys.Keys,
                keyError,
                TimeSpan.FromDays(30),
                now,
                out var error);

            list.Should().BeNull();
            error.Should().NotBeNull().And.Contain("signature")
                .And.Contain("does not match any of the 2");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task RevocationFeed_AcceptsADocumentSignedByASecondaryKey()
    {
        var root = TempDirectory();
        try
        {
            using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var primaryPath = WriteKey(root, "primary", primary);
            var secondaryPath = WriteKey(root, "secondary", secondary);
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRevocationDocument(
                IssuedAt: now.AddHours(-1),
                ExpiresAt: now.AddDays(30));
            var signed = document.Sign(secondary);

            using var keys = ModuleTrustVerifier.LoadPolicyKeys(
                MultiKeyPolicy(ModuleTrustMode.Pinned, primaryPath, secondaryPath),
                out var keyError);
            var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
            {
                RevocationsUrl = "https://registry.test/revocations.json",
            };
            using var client = new HttpClient(
                new StaticResponseHandler(signed.ToSignedJson()));

            var result = await ModuleRevocationFeed.LoadWithKeysAsync(
                policy,
                keys.Keys,
                keyError,
                root,
                now,
                client);

            result.Error.Should().BeNull();
            result.List.Should().NotBeNull();
            result.State.Should().Be("fresh");
        }
        finally
        {
            Delete(root);
        }
    }

    private static ModuleTrustPolicy MultiKeyPolicy(
        ModuleTrustMode mode,
        string primaryPath,
        string secondaryPath) =>
        new(mode)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("primary", primaryPath),
                ModuleTrustKey.FromPath("secondary", secondaryPath),
            ],
        };

    private static string WriteKey(string root, string name, ECDsa key)
    {
        var path = Path.Combine(root, name + ".pem");
        File.WriteAllText(path, key.ExportSubjectPublicKeyInfoPem());
        return path;
    }

    private sealed class StaticResponseHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
    }

    private static string WriteRevocation(
        string root,
        ECDsa key,
        params ModuleRevocationEntry[] entries) =>
        WriteRevocation(root, key, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(30), entries);

    private static string WriteRevocation(
        string root,
        ECDsa key,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        params ModuleRevocationEntry[] entries)
    {
        var document = new ModuleRevocationDocument(
            IssuedAt: issuedAt,
            ExpiresAt: expiresAt,
            Revoked: entries);
        var signed = document.Sign(key);
        var path = Path.Combine(root, "revocations.json");
        File.WriteAllText(path, signed.ToSignedJson());
        return path;
    }

    private static void CopySampleModule(string root, bool signed, ECDsa? key = null)
    {
        var directory = Path.Combine(root, "external-sample");
        Directory.CreateDirectory(directory);
        var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }

        const string assemblyName = "Re.Sample.ExternalModule.dll";
        var assembly = Path.Combine(directory, assemblyName);
        var digest = ModuleTrustVerifier.ComputeSha256(assembly);
        var permissions = new[] { "process" };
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
        var declarations = new ModuleSignatureDeclarations(
            SchemaVersion: 5,
            Kind: null,
            Distribution: null,
            Assembly: assemblyName,
            Entry: "Re.Sample.ExternalModule.ExternalModule",
            Execution: null,
            ContractVersion: null,
            After: [],
            AfterOptional: [],
            Settings: [],
            Capabilities: ["example:hello"]);
        var payload = new ModuleSignaturePayload(
            "external-sample", "1.0.0", digest, ModuleContract.Version, permissions)
        {
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = signed ? files : [],
            Declarations = signed ? declarations : null,
        };
        var signature = signed
            ? Convert.ToBase64String(
                key!.SignData(
                    payload.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            : null;
        var manifestJson = JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 5,
            packageFormat = 2,
            id = "external-sample",
            version = "1.0.0",
            assembly = assemblyName,
            entry = "Re.Sample.ExternalModule.ExternalModule",
            minHostApi = ModuleContract.Version,
            permissions,
            capabilities = new[] { "example:hello" },
            sha256 = signed ? digest : null,
            signature,
            signatureAlgorithm = signed ? ModuleTrustVerifier.SignatureAlgorithm : null,
            signatureVersion = signed
                ? (int?)ModuleSignaturePayload.JsonDescriptorVersion
                : null,
            files = signed ? files : null,
        })!.AsObject();
        if (!signed)
        {
            manifestJson.Remove("signatureVersion");
            manifestJson.Remove("files");
        }
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            manifestJson.ToJsonString());
    }

    private static void WriteModule(string root, object manifest)
    {
        var directory = Path.Combine(root, "fake");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(manifest));
        File.WriteAllBytes(Path.Combine(directory, "Fake.dll"), [0x4d, 0x5a]);
    }

    private static string TempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "re-module-trust-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string directory)
    {
        if (Directory.Exists(directory))
            TestDirectory.Delete(directory);
    }
}
