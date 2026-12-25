using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Platform.Local;

namespace Re.Cli.Tests;

/// <summary>The signed registry is the discovery seam: a discover surface can show games and
/// optional modules before downloading anything, and an install verifies the whole archive digest
/// before handing the package to the normal staging loader.</summary>
public sealed class ModuleRegistryTests
{
    [Fact]
    public void SignedRegistry_VerifiesAndExposesOptionalMetadata()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry(
                "external-sample",
                "1.0.0",
                optional: false,
                defaults: true,
                ["java", "sample"]));

        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        registry!.Document.Name.Should().Be("Test registry");
        var entry = registry.Document.Modules!.Single();
        entry.DisplayName.Should().Be("External Sample");
        entry.Optional.Should().BeFalse();
        entry.Default.Should().BeTrue();
        entry.Tags.Should().Equal("java", "sample");
        registry.ResolvePackageUrl(entry).Should().EndWith(
            "packages/external-sample-1.0.0.tar.gz");
    }

    [Fact]
    public void SignedRegistry_AcceptsDataOnlyAssetOffers()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("theme-night", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("theme-night", "1.0.0") with { Kind = "assets" });

        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        registry!.Document.Modules!.Should().ContainSingle()
            .Which.Kind.Should().Be("assets");
    }

    [Fact]
    public void SignedRegistry_VerifiesAgainstASecondaryTrustKey()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        var path = fixture.WriteRegistrySignedBy(
            secondary,
            fixture.Entry("external-sample", "1.0.0"));

        using var keys = ModuleTrustVerifier.LoadPolicyKeys(
            new ModuleTrustPolicy
            {
                Keys =
                [
                    ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                    ModuleTrustKey.FromPath("secondary", secondaryPath),
                ],
            },
            out var keyError);
        keyError.Should().BeNull();

        var registry = ModuleRegistry.LoadFile(
            path,
            keys.Keys,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        registry.Should().NotBeNull();
        registry!.Document.Modules!.Should().ContainSingle();
    }

    [Fact]
    public void SignedRegistry_RefusesAKeyOutsideTheConfiguredSet()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreign = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        var path = fixture.WriteRegistrySignedBy(
            foreign,
            fixture.Entry("external-sample", "1.0.0"));

        using var keys = ModuleTrustVerifier.LoadPolicyKeys(
            new ModuleTrustPolicy
            {
                Keys =
                [
                    ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                    ModuleTrustKey.FromPath("secondary", secondaryPath),
                ],
            },
            out _);

        var registry = ModuleRegistry.LoadFile(
            path,
            keys.Keys,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        registry.Should().BeNull();
        error.Should().NotBeNull().And.Contain("signature")
            .And.Contain("does not match any of the 2");
    }

    [Fact]
    public void SignedIndex_VerifiesAgainstASecondaryTrustKey()
    {
        using var fixture = new RegistryFixture();
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        var document = fixture.IndexDocument(
            "https://example.invalid/registries/minecraft/registry.json");
        var path = Path.Combine(fixture.Base, "secondary-index.json");
        File.WriteAllText(path, JsonSerializer.Serialize(document with
        {
            Signature = Convert.ToBase64String(secondary.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
        }));

        using var keys = ModuleTrustVerifier.LoadPolicyKeys(
            new ModuleTrustPolicy
            {
                Keys =
                [
                    ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                    ModuleTrustKey.FromPath("secondary", secondaryPath),
                ],
            },
            out var keyError);

        var index = ModuleRegistryIndex.LoadFile(
            path,
            keys.Keys,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        error.Should().BeNull();
        index.Should().NotBeNull();
        keyError.Should().BeNull();
    }

    [Fact]
    public async Task RegistryLoader_UsesThePolicyKeySet()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        var path = fixture.WriteRegistrySignedBy(
            secondary,
            fixture.Entry("external-sample", "1.0.0"));

        var loader = new ModuleRegistryLoader(
            new ModuleDeployment(
                fixture.Root,
                new ModuleTrustPolicy(ModuleTrustMode.Pinned)
                {
                    Keys =
                    [
                        ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                        ModuleTrustKey.FromPath("secondary", secondaryPath),
                    ],
                }),
            new ModuleServices());

        var loaded = await loader.LoadAsync(path, refresh: true, CancellationToken.None);

        loaded.Error.Should().BeNull();
        loaded.Registry.Should().NotBeNull();
    }

    [Fact]
    public async Task RegistryLoader_UsesASeparateRegistryAnchorFromTheModuleAnchor()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var registryKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = fixture.WriteRegistrySignedBy(
            registryKey,
            fixture.Entry("external-sample", "1.0.0"));
        var deployment = new ModuleDeployment(
            fixture.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Permissive, fixture.KeyPath))
        {
            RegistryTrustKeyPem = registryKey.ExportSubjectPublicKeyInfoPem(),
        };
        var loader = new ModuleRegistryLoader(deployment, new ModuleServices());

        var accepted = await loader.LoadAsync(path, refresh: true, CancellationToken.None);

        accepted.Error.Should().BeNull();
        accepted.Registry.Should().NotBeNull();

        var moduleSigned = fixture.WriteRegistrySignedBy(
            fixture.Key,
            fixture.Entry("external-sample", "1.0.0"));
        var refused = await loader.LoadAsync(moduleSigned, refresh: true, CancellationToken.None);

        refused.Registry.Should().BeNull();
        refused.Error.Should().Contain("signature");
    }

    [Fact]
    public async Task RegistryLoader_RegistryAnchorNeverMixesWithModulePolicyKeys()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        using var registryKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var deployment = new ModuleDeployment(
            fixture.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned)
            {
                Keys =
                [
                    ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                    ModuleTrustKey.FromPath("secondary", secondaryPath),
                ],
            })
        {
            RegistryTrustKeyPem = registryKey.ExportSubjectPublicKeyInfoPem(),
        };
        var loader = new ModuleRegistryLoader(deployment, new ModuleServices());

        var acceptedPath = fixture.WriteRegistrySignedBy(
            registryKey,
            fixture.Entry("external-sample", "1.0.0"));
        var accepted = await loader.LoadAsync(acceptedPath, refresh: true, CancellationToken.None);
        accepted.Error.Should().BeNull();
        accepted.Registry.Should().NotBeNull();

        foreach (var moduleKey in new[] { fixture.Key, secondary })
        {
            var refusedPath = fixture.WriteRegistrySignedBy(
                moduleKey,
                fixture.Entry("external-sample", "1.0.0"));
            var refused = await loader.LoadAsync(
                refusedPath,
                refresh: true,
                CancellationToken.None);
            refused.Registry.Should().BeNull();
            refused.Error.Should().Contain("signature");
        }
    }

    [Fact]
    public async Task RegistryLoader_EnvironmentRegistryAnchorReplacesDefaultAndModuleKeys()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        using var secondary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondaryPath = Path.Combine(fixture.Base, "secondary.pem");
        File.WriteAllText(secondaryPath, secondary.ExportSubjectPublicKeyInfoPem());
        using var deploymentRegistryKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var environmentRegistryKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var environmentKeyPath = Path.Combine(fixture.Base, "environment-registry.pem");
        File.WriteAllText(
            environmentKeyPath,
            environmentRegistryKey.ExportSubjectPublicKeyInfoPem());
        var deployment = new ModuleDeployment(
            fixture.Root,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned)
            {
                Keys =
                [
                    ModuleTrustKey.FromPath("primary", fixture.KeyPath),
                    ModuleTrustKey.FromPath("secondary", secondaryPath),
                ],
            })
        {
            RegistryTrustKeyPem = deploymentRegistryKey.ExportSubjectPublicKeyInfoPem(),
        };
        var loader = new ModuleRegistryLoader(deployment, new ModuleServices());

        var previous = Environment.GetEnvironmentVariable("RL_REGISTRY_TRUST_KEY");
        Environment.SetEnvironmentVariable("RL_REGISTRY_TRUST_KEY", environmentKeyPath);
        try
        {
            var acceptedPath = fixture.WriteRegistrySignedBy(
                environmentRegistryKey,
                fixture.Entry("external-sample", "1.0.0"));
            var accepted = await loader.LoadAsync(
                acceptedPath,
                refresh: true,
                CancellationToken.None);
            accepted.Error.Should().BeNull();
            accepted.Registry.Should().NotBeNull();

            foreach (var refusedKey in new[]
                     {
                         deploymentRegistryKey,
                         fixture.Key,
                         secondary,
                     })
            {
                var refusedPath = fixture.WriteRegistrySignedBy(
                    refusedKey,
                    fixture.Entry("external-sample", "1.0.0"));
                var refused = await loader.LoadAsync(
                    refusedPath,
                    refresh: true,
                    CancellationToken.None);
                refused.Registry.Should().BeNull();
                refused.Error.Should().Contain("signature");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("RL_REGISTRY_TRUST_KEY", previous);
        }
    }

    [Fact]
    public void UnsignedRegistry_IsAcceptedOnlyWhenPermissive()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("external-sample", "1.0.0"));

        var permissive = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out _);
        var pinned = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var pinnedError);

        permissive.Should().NotBeNull();
        pinned.Should().BeNull();
        pinnedError.Should().Contain("pinned trust");
    }

    [Fact]
    public void Resolve_DoesNotPullOptionalModulesWithoutAnExplicitRequest()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("external-sample", "1.0.0"),
            fixture.Entry("optional-tool", "1.0.0", optional: true, packageId: "external-sample"));

        var registry = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out _)!;

        var required = registry.Resolve("external-sample", null, null, out var requiredError);
        var withOptional = registry.Resolve(
            "external-sample",
            null,
            ["optional-tool"],
            out var optionalError);

        requiredError.Should().BeNull();
        optionalError.Should().BeNull();
        required!.Packages.Select(package => package.Id).Should().Equal("external-sample");
        withOptional!.Packages.Select(package => package.Id)
            .Should().BeEquivalentTo("external-sample", "optional-tool");
    }

    [Fact]
    public void Resolve_TreatsInstalledOrBundledModulesAsPresent()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("provider", "1.0.0");
        fixture.WritePackage("accounts", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("provider", "1.0.0") with
            {
                Dependencies = [new ModuleRegistryDependency("accounts", ">=1.0.0")],
            });

        var registry = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out _)!;

        var resolution = registry.Resolve(
            "provider",
            null,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["accounts"] = "1.0.0" },
            out var error);

        error.Should().BeNull();
        resolution!.Packages.Select(package => package.Id).Should().Equal("provider");
    }

    [Fact]
    public async Task RegistryInstall_DownloadsAndInstallsTheVerifiedArchive()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "external-sample", "--registry", path);

        installed.Exit.Should().Be(0, Because(installed));
        File.Exists(Path.Combine(fixture.Root, "external-sample", "module.json"))
            .Should().BeTrue();
        (await rl.RunAsync(
                "module", "registry", "list", "--registry", path))
            .Written.Should().Contain("External Sample");
    }

    [Fact]
    public async Task RegistryInstall_InstallsAnAssetOnlyOfferWithTypedPayload()
    {
        using var fixture = new RegistryFixture();
        var source = Path.Combine(fixture.Base, "asset-source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "assets.json"), """
            {"schemaVersion":1,"id":"theme-night","version":"1.0.0","kind":"theme",
             "displayName":"Night","entry":"theme.json"}
            """);
        File.WriteAllText(Path.Combine(source, "theme.json"), """{"colors":{"primary":"#7CE7A0"}}""");
        var archive = Path.Combine(fixture.Packages, "theme-night-1.0.0.tar.gz");
        var tar = archive + ".tar";
        TarFile.CreateFromDirectory(source, tar, includeBaseDirectory: true);
        using (var input = File.OpenRead(tar))
        using (var output = File.Create(archive))
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
        {
            input.CopyTo(gzip);
        }
        File.Delete(tar);
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("theme-night", "1.0.0", packageId: "theme-night") with { Kind = "assets" });
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "--json", "module", "registry", "install", "theme-night", "--registry", path);

        installed.Exit.Should().Be(0, Because(installed));
        using var document = JsonDocument.Parse(installed.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        var asset = data.GetProperty("assets").EnumerateArray().Single();
        asset.GetProperty("id").GetString().Should().Be("theme-night");
        asset.GetProperty("kind").GetString().Should().Be("theme");
        data.GetProperty("packages").GetArrayLength().Should().Be(0);
        data.GetProperty("revocation").GetString().Should().Be("not-configured");
        var warnings = data.GetProperty("warnings").EnumerateArray()
            .Select(item => item.GetString())
            .ToArray();
        warnings.Should().Contain(item =>
            item!.Contains("revocation feed", StringComparison.OrdinalIgnoreCase));
        warnings.Should().Contain(item =>
            item!.Contains("unsigned", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RegistryInstall_InstallsSignedDiagnosticsAssetWithVerifiedRevocation()
    {
        using var fixture = new RegistryFixture();
        var archive = fixture.WriteAssetPackage(
            "library.diagnostics",
            "1.0.0",
            "library.diagnostics",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.diagnostics"));
        var entry = fixture.Entry(
            "library.diagnostics",
            "1.0.0",
            packageId: "library.diagnostics") with
        { Kind = "assets" };
        var path = fixture.WriteRegistry(signed: true, entry);
        var revocationPath = WriteRevocation(fixture);
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, fixture.KeyPath)
        {
            RevocationPath = revocationPath,
        };
        var rl = await fixture.HarnessAsync(path, trustPolicy: policy);

        var installed = await rl.RunAsync(
            "--json", "module", "registry", "install", "library.diagnostics", "--registry", path);

        installed.Exit.Should().Be(0, Because(installed));
        using var document = JsonDocument.Parse(installed.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        var asset = data.GetProperty("assets").EnumerateArray().Single();
        asset.GetProperty("id").GetString().Should().Be("library.diagnostics");
        asset.GetProperty("kind").GetString().Should().Be("diagnostics");
        data.GetProperty("revocation").GetString().Should().Be("fresh");

        var assetRoot = Path.Combine(fixture.Base, "assets");
        File.Exists(Path.Combine(
                assetRoot, "library.diagnostics", "1.0.0", "rules.json"))
            .Should().BeTrue();
        var receiptPath = Path.Combine(assetRoot, ".receipts", "library.diagnostics.json");
        File.Exists(receiptPath).Should().BeTrue();
        using var receipt = JsonDocument.Parse(File.ReadAllText(receiptPath));
        receipt.RootElement.GetProperty("origin").GetString().Should().Be("registry");
        receipt.RootElement.GetProperty("registrySigned").GetBoolean().Should().BeTrue();
        receipt.RootElement.GetProperty("sha256").GetString()
            .Should().Be(entry.Package.Sha256.ToLowerInvariant());
        receipt.RootElement.GetProperty("sha256").GetString()
            .Should().Be(ModuleTrustVerifier.ComputeSha256(archive));
    }

    [Fact]
    public async Task RegistryInstall_SignedIndexSignedChildAssetFailsClosedWithoutRevocationEvidence()
    {
        using var fixture = new RegistryFixture();
        fixture.WriteAssetPackage(
            "library.diagnostics",
            "1.0.0",
            "library.diagnostics",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.diagnostics"));
        var child = fixture.WriteRegistry(
            signed: true,
            fixture.Entry(
                "library.diagnostics",
                "1.0.0",
                packageId: "library.diagnostics") with
            { Kind = "assets" });
        var index = fixture.WriteSignedIndex(("child", "Child registry", child));
        var rl = await fixture.HarnessAsync(index);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "library.diagnostics", "--registry", index);

        installed.Exit.Should().NotBe(0);
        installed.Written.Should().Contain("verified revocation");
        var assetRoot = Path.Combine(fixture.Base, "assets");
        Directory.Exists(Path.Combine(assetRoot, "library.diagnostics")).Should().BeFalse();
        File.Exists(Path.Combine(assetRoot, ".receipts", "library.diagnostics.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RegistryInstall_SignedIndexSignedChildAssetRecordsRegistrySignedReceipt()
    {
        using var fixture = new RegistryFixture();
        fixture.WriteAssetPackage(
            "library.diagnostics",
            "1.0.0",
            "library.diagnostics",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.diagnostics"));
        var entry = fixture.Entry(
            "library.diagnostics",
            "1.0.0",
            packageId: "library.diagnostics") with
        { Kind = "assets" };
        var child = fixture.WriteRegistry(signed: true, entry);
        var index = fixture.WriteSignedIndex(("child", "Child registry", child));
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, fixture.KeyPath)
        {
            RevocationPath = WriteRevocation(fixture),
        };
        var rl = await fixture.HarnessAsync(index, trustPolicy: policy);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "library.diagnostics", "--registry", index);

        installed.Exit.Should().Be(0, Because(installed));
        var assetRoot = Path.Combine(fixture.Base, "assets");
        var receiptPath = Path.Combine(assetRoot, ".receipts", "library.diagnostics.json");
        File.Exists(receiptPath).Should().BeTrue();
        using var receipt = JsonDocument.Parse(File.ReadAllText(receiptPath));
        receipt.RootElement.GetProperty("registrySigned").GetBoolean().Should().BeTrue();
        receipt.RootElement.GetProperty("origin").GetString().Should().Be("registry");
        receipt.RootElement.GetProperty("sha256").GetString()
            .Should().Be(entry.Package.Sha256.ToLowerInvariant());
    }

    [Fact]
    public async Task RegistryInstall_RefusesDiagnosticsAssetWithMismatchedManifestIdentity()
    {
        using var fixture = new RegistryFixture();
        fixture.WriteAssetPackage(
            "library.expected",
            "1.0.0",
            "library.other",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.other"));
        var entry = fixture.Entry(
            "library.expected",
            "1.0.0",
            packageId: "library.expected") with
        { Kind = "assets" };
        var path = fixture.WriteRegistry(signed: true, entry);
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, fixture.KeyPath)
        {
            RevocationPath = WriteRevocation(fixture),
        };
        var rl = await fixture.HarnessAsync(path, trustPolicy: policy);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "library.expected", "--registry", path);

        installed.Exit.Should().NotBe(0);
        installed.Written.Should().Contain("identifies");
        var assetRoot = Path.Combine(fixture.Base, "assets");
        Directory.Exists(Path.Combine(assetRoot, "library.other")).Should().BeFalse();
        Directory.Exists(Path.Combine(assetRoot, "library.expected")).Should().BeFalse();
        File.Exists(Path.Combine(assetRoot, ".receipts", "library.expected.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RegistryInstall_RefusesRevokedDiagnosticsAsset()
    {
        using var fixture = new RegistryFixture();
        fixture.WriteAssetPackage(
            "library.diagnostics",
            "1.0.0",
            "library.diagnostics",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.diagnostics"));
        var entry = fixture.Entry(
            "library.diagnostics",
            "1.0.0",
            packageId: "library.diagnostics") with
        { Kind = "assets" };
        var path = fixture.WriteRegistry(signed: true, entry);
        var revocationPath = WriteRevocation(
            fixture,
            new ModuleRevocationEntry(
                "library.diagnostics",
                "1.0.0",
                entry.Package.Sha256,
                "withdrawn"));
        var policy = new ModuleTrustPolicy(ModuleTrustMode.Permissive, fixture.KeyPath)
        {
            RevocationPath = revocationPath,
        };
        var rl = await fixture.HarnessAsync(path, trustPolicy: policy);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "library.diagnostics", "--registry", path);

        installed.Exit.Should().NotBe(0);
        installed.Written.Should().Contain("revoked");
        var assetRoot = Path.Combine(fixture.Base, "assets");
        Directory.Exists(Path.Combine(assetRoot, "library.diagnostics")).Should().BeFalse();
        File.Exists(Path.Combine(assetRoot, ".receipts", "library.diagnostics.json")).Should().BeFalse();
    }

    [Fact]
    public async Task RegistryInstall_SignedAssetFailsClosedWithoutRevocationEvidence()
    {
        using var fixture = new RegistryFixture();
        fixture.WriteAssetPackage(
            "library.diagnostics",
            "1.0.0",
            "library.diagnostics",
            "1.0.0",
            "diagnostics",
            "rules.json",
            DiagnosticsRules("library.diagnostics"));
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry(
                "library.diagnostics",
                "1.0.0",
                packageId: "library.diagnostics") with
            { Kind = "assets" });
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "library.diagnostics", "--registry", path);

        installed.Exit.Should().NotBe(0);
        installed.Written.Should().Contain("verified revocation");
        var assetRoot = Path.Combine(fixture.Base, "assets");
        Directory.Exists(Path.Combine(assetRoot, "library.diagnostics")).Should().BeFalse();
    }

    [Fact]
    public async Task RegistryInstall_RefusesAPackageWhoseArchiveDigestDoesNotMatch()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry(
                "external-sample",
                "1.0.0",
                sha256Override: new string('0', 64)));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "external-sample", "--registry", path);

        installed.Exit.Should().Be(1);
        installed.Written.Should().Contain("sha256");
        Directory.Exists(Path.Combine(fixture.Root, "external-sample")).Should().BeFalse();
    }

    [Fact]
    public void SignedIndex_RejectsATamperedRegistryUrl()
    {
        using var fixture = new RegistryFixture();
        var document = fixture.IndexDocument(
            "https://example.invalid/registries/minecraft/registry.json");
        var json = JsonSerializer.Serialize(document with
        {
            Signature = fixture.SignIndex(document),
        });

        var valid = ModuleRegistryIndex.Load(
            json,
            fixture.Base + "/index.json",
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var validError);
        var tampered = ModuleRegistryIndex.Load(
            json.Replace(
                "https://example.invalid/registries/minecraft/registry.json",
                "https://evil.invalid/registry.json",
                StringComparison.Ordinal),
            fixture.Base + "/index.json",
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var tamperedError);

        validError.Should().BeNull();
        valid.Should().NotBeNull();
        tampered.Should().BeNull();
        tamperedError.Should().Contain("signature");
    }

    [Fact]
    public void Catalog_ResolvesEachPackageAgainstItsOwnChildRegistry()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("alpha", "1.0.0");
        fixture.WritePackage("beta", "1.0.0");
        var alpha = fixture.WriteRegistryAt(
            "alpha",
            signed: false,
            fixture.Entry("alpha", "1.0.0", packageId: "alpha"));
        var beta = fixture.WriteRegistryAt(
            "beta",
            signed: false,
            fixture.Entry("beta", "1.0.0", packageId: "beta"));
        var alphaRegistry = ModuleRegistry.LoadFile(
            alpha,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out _)!;
        var betaRegistry = ModuleRegistry.LoadFile(
            beta,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out _)!;

        var catalog = ModuleRegistry.Combine(
            [alphaRegistry, betaRegistry],
            fixture.Base + "/index.json",
            out var error);

        error.Should().BeNull();
        catalog!.Document.Modules!.Select(entry => entry.Id)
            .Should().BeEquivalentTo("alpha", "beta");
        catalog.ResolvePackageUrl(catalog.Document.Modules!.Single(entry => entry.Id == "alpha"))
            .Should().Contain("alpha/packages/alpha-1.0.0.tar.gz");
        catalog.ResolvePackageUrl(catalog.Document.Modules!.Single(entry => entry.Id == "beta"))
            .Should().Contain("beta/packages/beta-1.0.0.tar.gz");
    }

    [Fact]
    public async Task IndexCatalog_ListsEntriesFromEveryChildRegistry()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("alpha", "1.0.0");
        fixture.WritePackage("beta", "1.0.0");
        var alpha = fixture.WriteRegistryAt(
            "alpha",
            signed: false,
            fixture.Entry("alpha", "1.0.0"));
        var beta = fixture.WriteRegistryAt(
            "beta",
            signed: false,
            fixture.Entry("beta", "1.0.0"));
        var index = fixture.WriteIndex(
            ("alpha", "Alpha registry", alpha),
            ("beta", "Beta registry", beta));
        var rl = await fixture.HarnessAsync(index);

        var listed = await rl.RunAsync(
            "module", "registry", "list", "--registry", index);

        listed.Exit.Should().Be(0, Because(listed));
        listed.Written.Should().Contain("Alpha")
            .And.Contain("Beta")
            .And.Contain("Registries:")
            .And.Contain("2");
    }

    [Fact]
    public void Registry_RefusesAnUnsafeModuleId()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("../../escape", "1.0.0", packageId: "external-sample"));

        var registry = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var error);

        registry.Should().BeNull();
        error.Should().Contain("safe module id");
    }

    [Fact]
    public async Task RegistryUpdate_UpdatesAnInstalledRegistryModuleToANewerSignedOffer()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "external-sample", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));

        fixture.WritePackage("external-sample", "2.0.0");
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"),
            fixture.Entry("external-sample", "2.0.0"));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "external-sample", "--registry", path);

        updated.Exit.Should().Be(0, Because(updated));
        VersionAt(fixture.Root, "external-sample").Should().Be("2.0.0");
        updated.Written.Should().Contain("1.0.0 -> 2.0.0").And.Contain("updated");
        Directory.EnumerateDirectories(
                Path.Combine(fixture.Root, ".backups", "external-sample"))
            .Should().ContainSingle();
    }

    [Fact]
    public async Task RegistryUpdatePayloadCarriesRegistryWarningOnSuccessAndFailure()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        fixture.WritePackage("external-sample", "2.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("external-sample", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync(
                "module", "registry", "install", "external-sample", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WriteRegistry(
            signed: false,
            fixture.Entry("external-sample", "1.0.0"),
            fixture.Entry("external-sample", "2.0.0", sha256Override: new string('0', 64)));
        var failed = await rl.RunAsync(
            "--json", "module", "registry", "update", "external-sample", "--registry", path);
        failed.Exit.Should().Be(1);
        using (var document = JsonDocument.Parse(failed.Written.Trim()))
        {
            document.RootElement.GetProperty("diagnostics").EnumerateArray().First()
                .GetProperty("code").GetString().Should().Be("module.registry.update-failed");
            document.RootElement.GetProperty("data").GetProperty("warnings").EnumerateArray()
                .Select(item => item.GetString()).Should().Contain(item =>
                    item!.Contains("unsigned", StringComparison.OrdinalIgnoreCase));
        }

        fixture.WriteRegistry(
            signed: false,
            fixture.Entry("external-sample", "1.0.0"),
            fixture.Entry("external-sample", "2.0.0"));
        var updated = await rl.RunAsync(
            "--json", "module", "registry", "update", "external-sample", "--registry", path);
        updated.Exit.Should().Be(0, Because(updated));
        using (var document = JsonDocument.Parse(updated.Written.Trim()))
        {
            var data = document.RootElement.GetProperty("data");
            data.GetProperty("revocation").GetString().Should().Be("not-configured");
            var warnings = data.GetProperty("warnings").EnumerateArray()
                .Select(item => item.GetString()).ToArray();
            warnings.Should().Contain(item =>
                item!.Contains("unsigned", StringComparison.OrdinalIgnoreCase));
            warnings.Should().Contain(item =>
                item!.Contains("revocation feed", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task RegistryUpdate_SkipsAModuleAlreadyAtTheNewestOffer()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "2.0.0"));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "external-sample", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "external-sample", "--registry", path);

        updated.Exit.Should().Be(0, Because(updated));
        VersionAt(fixture.Root, "external-sample").Should().Be("2.0.0");
        updated.Written.Should().Contain("up-to-date");
        Directory.Exists(Path.Combine(fixture.Root, ".backups", "external-sample"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task RegistryUpdateAll_UpdatesRegistryModulesAndSkipsLocalAndBundledOnes()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var dependency = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));
        var bundledRoot = fixture.WriteBundledModule("bundled-tool", "1.0.0");
        var local = fixture.WriteSourceDirectory("external-sample", "1.0.0");
        var rl = await fixture.HarnessAsync(path, bundledRoot);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));
        var localInstall = await rl.RunAsync("module", "install", local);
        localInstall.Exit.Should().Be(0, Because(localInstall));

        fixture.WritePackage(
            "index-core", "1.1.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.1.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-core", "1.1.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]),
            fixture.Entry("index-app", "1.1.0", dependencies: [dependency]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "--all", "--registry", path);

        updated.Exit.Should().Be(0, Because(updated));
        VersionAt(fixture.Root, "index-core").Should().Be("1.1.0");
        VersionAt(fixture.Root, "index-app").Should().Be("1.1.0");
        VersionAt(fixture.Root, "external-sample").Should().Be("1.0.0");
        VersionAt(bundledRoot, "bundled-tool").Should().Be("1.0.0");
        updated.Written.Should().Contain("external-sample").And.Contain("skipped");
    }

    [Fact]
    public async Task RegistryUpdateAll_FailsAtomicallyAndNamesTheFailedId()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var dependency = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));

        fixture.WritePackage(
            "index-core", "1.1.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.1.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry(
                "index-core",
                "1.1.0",
                sha256Override: new string('0', 64)),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]),
            fixture.Entry("index-app", "1.1.0", dependencies: [dependency]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "--all", "--registry", path);

        updated.Exit.Should().Be(1);
        VersionAt(fixture.Root, "index-app").Should().Be("1.0.0");
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
        updated.Written.Should().Contain("index-core")
            .And.Contain("failed")
            .And.Contain("index-app")
            .And.Contain("no module changed");

        var failedJson = await rl.RunAsync(
            "--json", "module", "registry", "update", "--all", "--registry", path);
        failedJson.Exit.Should().Be(1);
        using var failedDocument = JsonDocument.Parse(failedJson.Written.Trim());
        failedDocument.RootElement.GetProperty("diagnostics").EnumerateArray().First()
            .GetProperty("code").GetString().Should().Be("module.registry.update-failed");
    }

    [Fact]
    public async Task RegistryUpdateAll_RejectsAnUpdateThatBreaksAnUpToDateDependent()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var dependency = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync(
                "module", "registry", "install", "index-app", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WritePackage(
            "index-core", "2.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "--all", "--registry", path);

        updated.Exit.Should().Be(1);
        updated.Written.Should().Contain("index-core")
            .And.Contain("index-app")
            .And.Contain(">=1.0.0 <2.0.0");
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("1.0.0");
        ModuleReceiptStore.Read(fixture.Root, "index-app")!.Dependencies
            .Should().ContainSingle().Which.Version.Should().Be("1.0.0");
    }

    [Fact]
    public async Task RegistryUpdate_RejectsAnUpdateThatBreaksAnInstalledDependent()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var dependency = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync(
                "module", "registry", "install", "index-app", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WritePackage(
            "index-core", "2.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [dependency]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "index-core", "--registry", path);

        updated.Exit.Should().Be(1);
        updated.Written.Should().Contain("index-core")
            .And.Contain("index-app")
            .And.Contain(">=1.0.0 <2.0.0");
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("1.0.0");
        ModuleReceiptStore.Read(fixture.Root, "index-app")!.Dependencies
            .Should().ContainSingle().Which.Version.Should().Be("1.0.0");
    }

    [Fact]
    public async Task RegistryUpdate_RefusesALocalDistributionAndAMissingId()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "2.0.0"));
        var local = fixture.WriteSourceDirectory("external-sample", "1.0.0");
        var rl = await fixture.HarnessAsync(path);

        var localInstall = await rl.RunAsync("module", "install", local);
        localInstall.Exit.Should().Be(0, Because(localInstall));

        var refused = await rl.RunAsync(
            "module", "registry", "update", "external-sample", "--registry", path);

        refused.Exit.Should().Be(1);
        refused.Written.Should().Contain("distribution").And.Contain("registry");
        VersionAt(fixture.Root, "external-sample").Should().Be("1.0.0");

        var missing = await rl.RunAsync(
            "module", "registry", "update", "absent-module", "--registry", path);

        missing.Exit.Should().Be(1);
        missing.Written.Should().Contain("not installed");
    }

    [Fact]
    public async Task RegistryInstall_WritesDependencyReceiptsAndRemoveHonoursThem()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule));
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));

        var receipt = ModuleReceiptStore.Read(fixture.Root, "index-app");
        receipt.Should().NotBeNull();
        receipt!.Version.Should().Be("1.0.0");
        receipt.Dependencies.Should().ContainSingle()
            .Which.Should().Be(new ModuleReceiptDependency(
                "index-core", ">=1.0.0 <2.0.0", "1.0.0"));

        var blocked = await rl.RunAsync("module", "remove", "index-core", "--yes");

        blocked.Exit.Should().Be(1);
        blocked.Written.Should().Contain("index-app");
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
    }

    [Fact]
    public async Task RegistryAudit_FlagsAMissingRecordedDependency()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule));
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "index-app", "--registry", path))
            .Exit.Should().Be(0);
        TestDirectory.Delete(Path.Combine(fixture.Root, "index-core"));

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(1);
        audited.Written.Should().Contain("requires 'index-core'");
    }

    [Fact]
    public async Task RegistryInstallJsonReportsAlreadyCurrentSkippedModules()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "external-sample", "--registry", path))
            .Exit.Should().Be(0);

        var again = await rl.RunAsync(
            "--json", "module", "registry", "install", "external-sample", "--registry", path);

        again.Exit.Should().Be(0, Because(again));
        using var document = JsonDocument.Parse(again.Written.Trim());
        var data = document.RootElement.GetProperty("data");
        data.GetProperty("packages").GetArrayLength().Should().Be(0);
        data.GetProperty("skipped").EnumerateArray().Select(item => item.GetString())
            .Should().Contain("external-sample: already installed at 1.0.0");
    }

    [Fact]
    public async Task RegistryInstall_RefusesASilentDowngrade()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "external-sample", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WritePackage("external-sample", "2.0.0");
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "2.0.0"));
        (await rl.RunAsync("module", "registry", "install", "external-sample", "--registry", path))
            .Exit.Should().Be(0);
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("external-sample", "1.0.0"));

        var downgraded = await rl.RunAsync(
            "module", "registry", "install", "external-sample", "--registry", path);

        downgraded.Exit.Should().Be(1);
        downgraded.Written.Should().Contain("older");
        VersionAt(fixture.Root, "external-sample").Should().Be("2.0.0");
    }

    [Fact]
    public async Task RegistryUpdate_UpgradesAnOutOfRangeDependencyInOneTransaction()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range1 = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [range1]));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "index-app", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WritePackage(
            "index-core", "2.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "2.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range2 = new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0");
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry("index-app", "2.0.0", dependencies: [range2]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "index-app", "--registry", path);

        updated.Exit.Should().Be(0, Because(updated));
        VersionAt(fixture.Root, "index-core").Should().Be("2.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("2.0.0");
        ModuleReceiptStore.Read(fixture.Root, "index-core")!.Version.Should().Be("2.0.0");
        ModuleReceiptStore.Read(fixture.Root, "index-app")!.Dependencies.Should()
            .ContainSingle().Which.Version.Should().Be("2.0.0");
        Directory.EnumerateDirectories(
                Path.Combine(fixture.Root, ".backups", "index-core"))
            .Should().ContainSingle();
    }

    [Fact]
    public async Task RegistryMutationInvalidatesPassiveReadModelsOnlyWhenPackagesCommit()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range1 = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [range1]));
        var rl = await fixture.HarnessAsync(path);
        var paths = new ProductPaths(fixture.Base, fixture.Base, fixture.Base);
        ProductCatalogRevision.Read(paths).Should().BeNull();

        var installed = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);
        installed.Exit.Should().Be(0, Because(installed));
        var afterInstall = ProductCatalogRevision.Read(paths);
        afterInstall.Should().NotBeNull(
            "a committed registry install makes the previous passive inventory stale");

        var noOp = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);
        noOp.Exit.Should().Be(0, Because(noOp));
        ProductCatalogRevision.Read(paths).Should().Be(
            afterInstall,
            "an already-current install commits no package and must not invalidate fresh snapshots");

        fixture.WritePackage(
            "index-core", "2.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "2.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range2 = new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0");
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry("index-app", "2.0.0", dependencies: [range2]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "index-app", "--registry", path);
        updated.Exit.Should().Be(0, Because(updated));
        VersionAt(fixture.Root, "index-core").Should().Be("2.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("2.0.0");
        var afterUpdate = ProductCatalogRevision.Read(paths);
        afterUpdate.Should().NotBeNull().And.NotBe(afterInstall);

        var noOpUpdate = await rl.RunAsync(
            "module", "registry", "update", "index-app", "--registry", path);
        noOpUpdate.Exit.Should().Be(0, Because(noOpUpdate));
        ProductCatalogRevision.Read(paths).Should().Be(
            afterUpdate,
            "an already-current update commits no package and must not invalidate fresh snapshots");

        var removed = await rl.RunAsync("module", "remove", "index-app", "--yes");
        removed.Exit.Should().Be(0, Because(removed));
        ProductCatalogRevision.Read(paths).Should().NotBe(afterUpdate);
    }

    [Fact]
    public async Task RegistryUpdate_LeavesTheResolutionUntouchedWhenADependencyDownloadFails()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range1 = new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-app", "1.0.0", dependencies: [range1]));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "index-app", "--registry", path))
            .Exit.Should().Be(0);

        fixture.WritePackage(
            "index-core", "2.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "2.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var range2 = new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0");
        fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "2.0.0", sha256Override: new string('0', 64)),
            fixture.Entry("index-app", "2.0.0", dependencies: [range2]));

        var updated = await rl.RunAsync(
            "module", "registry", "update", "index-app", "--registry", path);

        updated.Exit.Should().Be(1);
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("1.0.0");
        Directory.Exists(Path.Combine(fixture.Root, ".backups", "index-core"))
            .Should().BeFalse();
        Directory.Exists(Path.Combine(fixture.Root, ".backups", "index-app"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task RegistryInstallWritesLockAndRestoreReinstallsTheExactSet()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        fixture.WritePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            typeof(IndexAppModule),
            ["index-core"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", "^1.0.0")]));
        var rl = await fixture.HarnessAsync(path);

        var installed = await rl.RunAsync(
            "module", "registry", "install", "index-app", "--registry", path);

        installed.Exit.Should().Be(0, Because(installed));
        var lockPath = Path.Combine(fixture.Root, ModuleLockStore.FileName);
        File.Exists(lockPath).Should().BeTrue("a registry install writes the exact receipt set");
        var document = ModuleLockStore.Read(fixture.Root, out var lockError);
        lockError.Should().BeNull();
        document!.Modules.Select(entry => (entry.Id, entry.Version))
            .Should().Equal(("index-core", "1.0.0"), ("index-app", "1.0.0"));
        document.Modules.Should().OnlyContain(entry =>
            entry.Archive != null && entry.ArchiveSha256 != null);
        var saved = Path.Combine(fixture.Base, "saved.lock.json");
        File.Copy(lockPath, saved);

        (await rl.RunAsync("module", "remove", "index-app", "--yes")).Exit.Should().Be(0);
        (await rl.RunAsync("module", "remove", "index-core", "--yes")).Exit.Should().Be(0);
        Directory.Exists(Path.Combine(fixture.Root, "index-app")).Should().BeFalse();

        var restored = await rl.RunAsync("module", "restore", "--lock", saved);

        restored.Exit.Should().Be(0, Because(restored));
        VersionAt(fixture.Root, "index-core").Should().Be("1.0.0");
        VersionAt(fixture.Root, "index-app").Should().Be("1.0.0");
    }

    [Fact]
    public async Task Audit_ReportsAMalformedLockfile()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage(
            "index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule", typeof(IndexCoreModule));
        var path = fixture.WriteRegistry(signed: true, fixture.Entry("index-core", "1.0.0"));
        var rl = await fixture.HarnessAsync(path);
        (await rl.RunAsync("module", "registry", "install", "index-core", "--registry", path))
            .Exit.Should().Be(0);
        File.WriteAllText(
            Path.Combine(fixture.Root, ModuleLockStore.FileName),
            "{}");

        var audited = await rl.RunAsync("module", "audit");

        audited.Exit.Should().Be(1);
        audited.Written.Should().Contain("lockfile");
    }

    [Fact]
    public void Resolve_UpgradesAnInstalledDependencyOutsideTheRequiredRange()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-core", "1.0.0");
        fixture.WritePackage("index-core", "2.0.0");
        fixture.WritePackage("index-app", "2.0.0", after: ["index-core"]);
        var dependency = new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0");
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry("index-app", "2.0.0", dependencies: [dependency]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.Resolve(
            "index-app",
            null,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["index-core"] = "1.0.0" },
            out var error);

        error.Should().BeNull();
        resolution.Should().NotBeNull();
        resolution!.Packages.Select(package => (package.Id, package.Version))
            .Should().Equal(("index-core", "2.0.0"), ("index-app", "2.0.0"));
    }

    [Fact]
    public void Resolve_BacktracksToAVersionSatisfyingEveryRootRange()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-core", "1.0.0");
        fixture.WritePackage("index-core", "2.0.0");
        fixture.WritePackage("index-app", "1.0.0", after: ["index-core"]);
        fixture.WritePackage("index-app-b", "1.0.0", after: ["index-core"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0")]),
            fixture.Entry(
                "index-app-b",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.Resolve("index-app", null, ["index-app-b"], out var error);

        error.Should().BeNull();
        resolution.Should().NotBeNull();
        resolution!.Packages.Select(package => (package.Id, package.Version))
            .Should().Equal(
                ("index-core", "1.0.0"),
                ("index-app", "1.0.0"),
                ("index-app-b", "1.0.0"));
    }

    [Fact]
    public void Resolve_RejectsAProvidedVersionConflictingWithALaterRange()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-core", "1.0.0");
        fixture.WritePackage("index-core", "2.0.0");
        fixture.WritePackage("index-app", "1.0.0", after: ["index-core"]);
        fixture.WritePackage("index-app-b", "1.0.0", after: ["index-core"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]),
            fixture.Entry(
                "index-app-b",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0")]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.Resolve(
            "index-app",
            null,
            ["index-app-b"],
            new Dictionary<string, string>(StringComparer.Ordinal) { ["index-core"] = "1.0.0" },
            out var error);

        resolution.Should().BeNull();
        error.Should().Contain("index-core").And.Contain("does not satisfy");
    }

    [Fact]
    public void Registry_LoadsFutureMinHostApiOffersAndSkipsThemPerCandidate()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("future-module", "1.0.0");
        fixture.WritePackage("future-module", "2.0.0");
        var path = fixture.WriteRegistry(
            signed: false,
            fixture.Entry("future-module", "1.0.0"),
            fixture.Entry(
                "future-module",
                "2.0.0",
                minHostApi: ModuleContract.Version + 1));

        var registry = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();
        registry.Should().NotBeNull();
        registry!.Sources.Should().ContainSingle()
            .Which.Warning.Should().Contain("host API");

        var resolution = registry.Resolve("future-module", null, null, out var error);

        error.Should().BeNull();
        resolution.Should().NotBeNull();
        resolution!.Packages.Should().ContainSingle()
            .Which.Version.Should().Be("1.0.0");

        fixture.WritePackage("future-only", "3.0.0");
        fixture.WriteRegistry(
            signed: false,
            fixture.Entry(
                "future-only",
                "3.0.0",
                minHostApi: ModuleContract.Version + 1));
        var futureOnly = ModuleRegistry.LoadFile(
            path,
            key: null,
            allowUnsigned: true,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out loadError);
        loadError.Should().BeNull();
        futureOnly.Should().NotBeNull();

        var refused = futureOnly!.Resolve("future-only", null, null, out var errorMessage);

        refused.Should().BeNull();
        errorMessage.Should().Contain("host API")
            .And.Contain((ModuleContract.Version + 1).ToString());
    }

    [Fact]
    public void Resolve_RejectsADiamondWhenTheAlreadySelectedVersionMissesARange()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-core", "1.5.0");
        fixture.WritePackage("index-core", "2.0.0");
        fixture.WritePackage("index-app", "1.0.0", after: ["index-core"]);
        fixture.WritePackage("index-app-b", "1.0.0", after: ["index-core"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.5.0"),
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0")]),
            fixture.Entry(
                "index-app-b",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.Resolve("index-app", null, ["index-app-b"], out var error);

        resolution.Should().BeNull();
        error.Should().Contain("index-core").And.Contain("does not satisfy");
    }

    [Fact]
    public void ResolveAll_RejectsCrossRootDependencyConflictBeforeAnyChange()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-core", "1.0.0");
        fixture.WritePackage("index-core", "2.0.0");
        fixture.WritePackage("index-app", "2.0.0", after: ["index-core"]);
        fixture.WritePackage("index-app-b", "2.0.0", after: ["index-core"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry("index-core", "1.0.0"),
            fixture.Entry("index-core", "2.0.0"),
            fixture.Entry(
                "index-app",
                "2.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=2.0.0 <3.0.0")]),
            fixture.Entry(
                "index-app-b",
                "2.0.0",
                dependencies: [new ModuleRegistryDependency("index-core", ">=1.0.0 <2.0.0")]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.ResolveAll(
            [
                new ModuleRegistryDependency("index-app", "*"),
                new ModuleRegistryDependency("index-app-b", "*"),
            ],
            provided: new Dictionary<string, string>(StringComparer.Ordinal),
            out var error);

        resolution.Should().BeNull();
        error.Should().Contain("index-core").And.Contain("does not satisfy");
    }

    [Fact]
    public void Resolve_RejectsADependencyCycle()
    {
        using var fixture = new RegistryFixture();
        fixture.WritePackage("index-app", "1.0.0", after: ["index-app-b"]);
        fixture.WritePackage("index-app-b", "1.0.0", after: ["index-app"]);
        var path = fixture.WriteRegistry(
            signed: true,
            fixture.Entry(
                "index-app",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-app-b", "*")]),
            fixture.Entry(
                "index-app-b",
                "1.0.0",
                dependencies: [new ModuleRegistryDependency("index-app", "*")]));
        var registry = ModuleRegistry.LoadFile(
            path,
            fixture.Key,
            allowUnsigned: false,
            offlineGraceDays: 30,
            DateTimeOffset.UtcNow,
            out var loadError);
        loadError.Should().BeNull();

        var resolution = registry!.Resolve("index-app", null, null, out var error);

        resolution.Should().BeNull();
        error.Should().Contain("cycle");
    }

    private static string VersionAt(string root, string id)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, id, "module.json")));
        return document.RootElement.GetProperty("version").GetString()!;
    }

    private static string DiagnosticsRules(string id) =>
        $$"""
        {"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"{{id}}","version":"1.0.0",
         "displayName":"Library rules","namespace":"library","gameIds":["eco:example"],
         "rules":[{"id":"log.boom","severity":"error","title":"Boom","detail":"Boom detail",
           "match":[{"all":[{"literal":"BOOM"}]}]}]}
        """;

    private static string WriteRevocation(
        RegistryFixture fixture,
        params ModuleRevocationEntry[] entries)
    {
        var now = DateTimeOffset.UtcNow;
        var document = new ModuleRevocationDocument(
            IssuedAt: now,
            ExpiresAt: now.AddDays(30),
            Revoked: entries);
        var path = Path.Combine(fixture.Base, "revocations.json");
        File.WriteAllText(path, document.Sign(fixture.Key).ToSignedJson());
        return path;
    }

    private static string Because(SurfaceFixture.Captured captured) =>
        captured.Exit == 0
            ? string.Empty
            : $"stdout:{Environment.NewLine}{captured.Written}"
              + $"{Environment.NewLine}stderr:{Environment.NewLine}{captured.Error}";

    private sealed class RegistryFixture : IDisposable
    {
        public RegistryFixture()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "rook-registry-tests",
                Guid.NewGuid().ToString("N"));
            Root = Path.Combine(Base, "modules");
            Packages = Path.Combine(Base, "packages");
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Packages);
            Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyPath = Path.Combine(Base, "registry-public.pem");
            File.WriteAllText(KeyPath, Key.ExportSubjectPublicKeyInfoPem());
        }

        public string Base { get; }

        public string Root { get; }

        public string Packages { get; }

        public ECDsa Key { get; }

        public string KeyPath { get; }

        public string WritePackage(
            string id,
            string version,
            string entry = "Re.Sample.ExternalModule.ExternalModule",
            Type? assemblyType = null,
            IReadOnlyList<string>? after = null,
            bool registryDistribution = true)
        {
            var source = WriteSource(
                id, version, entry, assemblyType, after, registryDistribution);
            var archive = Path.Combine(Packages, $"{id}-{version}.tar.gz");
            var tar = archive + ".tar";
            TarFile.CreateFromDirectory(source, tar, includeBaseDirectory: true);
            using (var input = File.OpenRead(tar))
            using (var output = File.Create(archive))
            using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
            {
                input.CopyTo(gzip);
            }
            File.Delete(tar);
            return archive;
        }

        /// <summary>An unpacked package directory, so a test can install the same module from a
        /// local directory and prove the registry leaves that distribution alone.</summary>
        public string WriteSourceDirectory(
            string id,
            string version,
            string entry = "Re.Sample.ExternalModule.ExternalModule",
            Type? assemblyType = null,
            IReadOnlyList<string>? after = null) =>
            WriteSource(
                id, version, entry, assemblyType, after, registryDistribution: false);

        public string WriteAssetPackage(
            string id,
            string version,
            string manifestId,
            string manifestVersion,
            string kind,
            string entry,
            string payload,
            string? extraName = null)
        {
            var source = Path.Combine(Base, "asset-source-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(source);
            File.WriteAllText(
                Path.Combine(source, "assets.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    id = manifestId,
                    version = manifestVersion,
                    kind,
                    displayName = "Asset package",
                    entry,
                }));
            File.WriteAllText(Path.Combine(source, entry), payload);
            if (extraName is not null)
                File.WriteAllText(Path.Combine(source, extraName), "extra");
            var archive = Path.Combine(Packages, $"{id}-{version}.tar.gz");
            var tar = archive + ".tar";
            TarFile.CreateFromDirectory(source, tar, includeBaseDirectory: true);
            using (var input = File.OpenRead(tar))
            using (var output = File.Create(archive))
            using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize))
            {
                input.CopyTo(gzip);
            }
            File.Delete(tar);
            return archive;
        }

        public string WriteBundledModule(string id, string version)
        {
            var root = Path.Combine(Base, "bundled");
            var directory = Path.Combine(root, id);
            Directory.CreateDirectory(directory);
            var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(directory, Path.GetFileName(assembly)));
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    id,
                    version,
                    distribution = "bundled",
                    assembly = Path.GetFileName(assembly),
                    entry = "Re.Sample.ExternalModule.ExternalModule",
                }));
            return root;
        }

        private string WriteSource(
            string id,
            string version,
            string entry,
            Type? assemblyType,
            IReadOnlyList<string>? after,
            bool registryDistribution)
        {
            var source = Path.Combine(Base, "source-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(source);
            var assembly = (assemblyType
                    ?? typeof(Re.Sample.ExternalModule.ExternalModule))
                .Assembly.Location;
            File.Copy(assembly, Path.Combine(source, Path.GetFileName(assembly)));
            var deps = Path.ChangeExtension(assembly, ".deps.json");
            if (File.Exists(deps))
                File.Copy(deps, Path.Combine(source, Path.GetFileName(deps)));
            File.WriteAllText(
                Path.Combine(source, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    id,
                    version,
                    distribution = registryDistribution ? "registry" : "bundled",
                    assembly = Path.GetFileName(assembly),
                    entry,
                    after,
                }));
            return source;
        }

        public ModuleRegistryEntry Entry(
            string id,
            string version,
            bool optional = false,
            bool defaults = false,
            IReadOnlyList<string>? tags = null,
            string? packageId = null,
            string? sha256Override = null,
            IReadOnlyList<ModuleRegistryDependency>? dependencies = null,
            int minHostApi = 1)
        {
            var package = Path.Combine(
                Packages,
                $"{packageId ?? id}-{version}.tar.gz");
            var sha = sha256Override ?? ModuleTrustVerifier.ComputeSha256(package);
            var display = id == "external-sample"
                ? "External Sample"
                : char.ToUpperInvariant(id[0]) + id[1..];
            return new ModuleRegistryEntry(
                id,
                version,
                ModuleKinds.Extension,
                display,
                "A test package.",
                new ModuleRegistryPackage($"packages/{Path.GetFileName(package)}", sha),
                Optional: optional,
                Default: defaults,
                Tags: tags,
                License: "MPL-2.0",
                Source: "https://example.invalid/source",
                MinHostApi: minHostApi,
                Dependencies: dependencies);
        }

        public string WriteRegistry(
            bool signed,
            params ModuleRegistryEntry[] entries) =>
            WriteDocument(Base, "Test registry", signed, entries);

        /// <summary>Writes a registry document signed by an arbitrary key, for multi-key tests.</summary>
        public string WriteRegistrySignedBy(ECDsa key, params ModuleRegistryEntry[] entries)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryDocument(
                Name: "Test registry",
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Modules: entries);
            var signed = document with
            {
                Signature = Convert.ToBase64String(key.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
            var path = Path.Combine(Base, "registry-secondary.json");
            File.WriteAllText(path, JsonSerializer.Serialize(signed));
            return path;
        }

        public string WriteRegistryAt(
            string directory,
            bool signed,
            params ModuleRegistryEntry[] entries)
        {
            var root = Path.Combine(Base, directory);
            Directory.CreateDirectory(root);
            return WriteDocument(root, "Test registry " + directory, signed, entries);
        }

        public ModuleRegistryIndexDocument IndexDocument(string url) =>
            IndexDocument(("test", "Test registry", url));

        public string SignIndex(ModuleRegistryIndexDocument document) =>
            Convert.ToBase64String(Key.SignData(
                document.CanonicalBytes(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        public ModuleRegistryIndexDocument IndexDocument(
            params (string Id, string Name, string Url)[] registries)
        {
            var now = DateTimeOffset.UtcNow;
            return new ModuleRegistryIndexDocument(
                Name: "Test index",
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Registries: registries
                    .Select(registry => new ModuleRegistryIndexEntry(
                        registry.Id,
                        registry.Name,
                        registry.Url,
                        "Test publisher",
                        Sha256: new string('a', 64)))
                    .ToArray());
        }

        public string WriteSignedIndex(
            params (string Id, string Name, string RegistryPath)[] registries)
        {
            var now = DateTimeOffset.UtcNow;
            var entries = registries
                .Select(registry => new ModuleRegistryIndexEntry(
                    registry.Id,
                    registry.Name,
                    Path.GetRelativePath(Base, registry.RegistryPath)
                        .Replace(Path.DirectorySeparatorChar, '/'),
                    "Test publisher",
                    Sha256: Convert.ToHexStringLower(
                        SHA256.HashData(File.ReadAllBytes(registry.RegistryPath)))))
                .ToArray();
            var document = new ModuleRegistryIndexDocument(
                Name: "Test signed index",
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Registries: entries);
            var signed = document with { Signature = SignIndex(document) };
            var path = Path.Combine(Base, "signed-index.json");
            File.WriteAllText(path, JsonSerializer.Serialize(signed));
            return path;
        }

        public string WriteIndex(
            params (string Id, string Name, string RegistryPath)[] registries)
        {
            var now = DateTimeOffset.UtcNow;
            var entries = registries
                .Select(registry => new ModuleRegistryIndexEntry(
                    registry.Id,
                    registry.Name,
                    Path.GetRelativePath(Base, registry.RegistryPath)
                        .Replace(Path.DirectorySeparatorChar, '/'),
                    "Test publisher",
                    Sha256: Convert.ToHexStringLower(
                        SHA256.HashData(File.ReadAllBytes(registry.RegistryPath)))))
                .ToArray();
            var document = new ModuleRegistryIndexDocument(
                Name: "Test index",
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Registries: entries);
            var path = Path.Combine(Base, "index.json");
            File.WriteAllText(path, JsonSerializer.Serialize(document));
            return path;
        }

        private string WriteDocument(
            string directory,
            string name,
            bool signed,
            params ModuleRegistryEntry[] entries)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryDocument(
                Name: name,
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Modules: entries);
            if (signed)
            {
                document = document with
                {
                    Signature = Convert.ToBase64String(Key.SignData(
                        document.CanonicalBytes(),
                        HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
                };
            }

            var path = Path.Combine(directory, "registry.json");
            File.WriteAllText(path, JsonSerializer.Serialize(document));
            return path;
        }

        public async Task<SurfaceFixture.CliHarness> HarnessAsync(
            string registry,
            string? bundledRoot = null,
            ModuleTrustPolicy? trustPolicy = null)
        {
            var services = new ModuleServices();
            services.Provide(new ProductPaths(Base, Base, Base));
            var plugin = new ModuleManagementPlugin(
                new ModuleDeployment(
                    Root,
                    trustPolicy ?? new ModuleTrustPolicy(ModuleTrustMode.Permissive, KeyPath),
                    bundledRoot is null ? null : [bundledRoot]),
                services);
            return await SurfaceFixture.BuildCliAsync(
                SurfaceFixture.ConfigDir(),
                (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));
        }

        public void Dispose()
        {
            Key.Dispose();
            try
            {
                if (Directory.Exists(Base))
                    TestDirectory.Delete(Base);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
