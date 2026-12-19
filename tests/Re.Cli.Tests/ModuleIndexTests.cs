using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Sample.ExternalModule;

namespace Re.Cli.Tests;

/// <summary>The signed index is the discovery/dependency seam: it binds package manifest digests and
/// dependency ranges, and resolution is deterministic before the existing staging loader runs.</summary>
public sealed class ModuleIndexTests
{
    [Fact]
    public void SemanticVersionRange_AcceptsComparisonsCaretAndTilde()
    {
        ModuleVersionRange.TryParse(">=1.2.0 <2.0.0", out var comparisons, out _).Should().BeTrue();
        comparisons!.Contains(Parse("1.9.9")).Should().BeTrue();
        comparisons.Contains(Parse("2.0.0")).Should().BeFalse();

        ModuleVersionRange.TryParse("^1.2.3", out var caret, out _).Should().BeTrue();
        caret!.Contains(Parse("1.9.0")).Should().BeTrue();
        caret.Contains(Parse("2.0.0")).Should().BeFalse();

        ModuleVersionRange.TryParse("~1.2.3", out var tilde, out _).Should().BeTrue();
        tilde!.Contains(Parse("1.2.9")).Should().BeTrue();
        tilde.Contains(Parse("1.3.0")).Should().BeFalse();
    }

    [Fact]
    public void SignedIndex_ResolvesDependenciesFirstAndPicksTheHighestCompatibleVersion()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("app", "2.0.0");
        fixture.WritePackage("core", "1.5.0");
        fixture.WritePackage("core", "2.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "app", "2.0.0", "packages/app-2.0.0", fixture.Digest("app", "2.0.0"),
                [new ModuleIndexDependency("core", ">=1.0.0 <2.0.0")]),
            new ModuleIndexEntry("core", "1.5.0", "packages/core-1.5.0", fixture.Digest("core", "1.5.0")),
            new ModuleIndexEntry("core", "2.0.0", "packages/core-2.0.0", fixture.Digest("core", "2.0.0")));

        var index = fixture.Load();
        var resolution = index!.Resolve("app", null, out var error);

        error.Should().BeNull();
        resolution!.Packages.Select(package => package.Id).Should().Equal("core", "app");
        resolution.Packages[0].Version.Should().Be("1.5.0");
    }

    [Fact]
    public void SignedIndex_RefusesADiamondWithIncompatibleRanges()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("app", "1.0.0");
        fixture.WritePackage("left", "1.0.0");
        fixture.WritePackage("right", "1.0.0");
        fixture.WritePackage("core", "1.0.0");
        fixture.WritePackage("core", "2.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "app", "1.0.0", "packages/app-1.0.0", fixture.Digest("app", "1.0.0"),
                [
                    new ModuleIndexDependency("left", "*"),
                    new ModuleIndexDependency("right", "*"),
                ]),
            new ModuleIndexEntry(
                "left", "1.0.0", "packages/left-1.0.0", fixture.Digest("left", "1.0.0"),
                [new ModuleIndexDependency("core", "1.0.0")]),
            new ModuleIndexEntry(
                "right", "1.0.0", "packages/right-1.0.0", fixture.Digest("right", "1.0.0"),
                [new ModuleIndexDependency("core", "2.0.0")]),
            new ModuleIndexEntry("core", "1.0.0", "packages/core-1.0.0", fixture.Digest("core", "1.0.0")),
            new ModuleIndexEntry("core", "2.0.0", "packages/core-2.0.0", fixture.Digest("core", "2.0.0")));

        var index = fixture.Load();
        var resolution = index!.Resolve("app", null, out var error);

        resolution.Should().BeNull();
        error.Should().NotBeNull().And.Contain("does not satisfy");
    }

    [Fact]
    public void SignedIndex_RefusesATamperedPackageManifest()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("app", "1.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry("app", "1.0.0", "packages/app-1.0.0", fixture.Digest("app", "1.0.0")));
        var manifest = Path.Combine(fixture.Base, "packages", "app-1.0.0", "module.json");
        File.AppendAllText(manifest, " ");

        var index = fixture.Load();
        var resolution = index!.Resolve("app", null, out var error);

        resolution.Should().BeNull();
        error.Should().NotBeNull().And.Contain("digest does not match");
    }

    [Fact]
    public async Task IndexInstall_InstallsOnePackageThroughTheStagingGate()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "external-sample",
                "1.0.0",
                "packages/external-sample-1.0.0",
                fixture.Digest("external-sample", "1.0.0")));
        var keyPath = Path.Combine(fixture.Base, "modules.pem");
        File.WriteAllText(keyPath, fixture.Key.ExportSubjectPublicKeyInfoPem());
        var root = Path.Combine(fixture.Base, "installed");
        var plugin = new ModuleManagementPlugin(
            new ModuleDeployment(root, new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)),
            new ModuleServices());
        var rl = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));

        var installed = await rl.RunAsync(
            "--json", "module", "index", "install", "external-sample",
            "--index", Path.Combine(fixture.Base, "index.json"));

        installed.Exit.Should().Be(0, installed.Written + installed.Error);
        using (var document = JsonDocument.Parse(installed.Written.Trim()))
        {
            document.RootElement.GetProperty("data").GetProperty("warnings").EnumerateArray()
                .Select(item => item.GetString())
                .Should().Contain(item => item!.Contains("trusted code"));
        }
        File.Exists(Path.Combine(root, "external-sample", "module.json")).Should().BeTrue();
        File.Exists(Path.Combine(root, ".trust", "modules.json")).Should().BeTrue();
    }

    [Fact]
    public async Task IndexInstall_InstallsTheResolvedDependencySet()
    {
        using var fixture = new IndexFixture();
        fixture.WriteFixturePackage("index-core", "1.0.0", "Re.Cli.Tests.IndexCoreModule");
        fixture.WriteFixturePackage(
            "index-app",
            "1.0.0",
            "Re.Cli.Tests.IndexAppModule",
            ["index-core"]);
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "index-app",
                "1.0.0",
                "packages/index-app-1.0.0",
                fixture.Digest("index-app", "1.0.0"),
                [new ModuleIndexDependency("index-core", ">=1.0.0 <2.0.0")]),
            new ModuleIndexEntry(
                "index-core",
                "1.0.0",
                "packages/index-core-1.0.0",
                fixture.Digest("index-core", "1.0.0")));
        var keyPath = Path.Combine(fixture.Base, "modules.pem");
        File.WriteAllText(keyPath, fixture.Key.ExportSubjectPublicKeyInfoPem());
        var root = Path.Combine(fixture.Base, "installed");
        var plugin = new ModuleManagementPlugin(
            new ModuleDeployment(root, new ModuleTrustPolicy(ModuleTrustMode.Permissive, keyPath)),
            new ModuleServices());
        var rl = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            (ModuleManagementPlugin.Id, plugin, TrustLevel.Trusted));

        var installed = await rl.RunAsync(
            "module", "index", "install", "index-app",
            "--index", Path.Combine(fixture.Base, "index.json"));

        installed.Exit.Should().Be(0, installed.Written + installed.Error);
        File.Exists(Path.Combine(root, "index-core", "module.json")).Should().BeTrue();
        File.Exists(Path.Combine(root, "index-app", "module.json")).Should().BeTrue();
        installed.Written.Should().Contain("index-core").And.Contain("index-app");
    }

    [Fact]
    public void SignedIndex_RefusesAModuleIdThatCouldEscapeTheModuleRoot()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "../../escape",
                "1.0.0",
                "packages/external-sample-1.0.0",
                fixture.Digest("external-sample", "1.0.0")));

        var index = ModuleIndex.Load(
            Path.Combine(fixture.Base, "index.json"),
            fixture.Key,
            30,
            DateTimeOffset.UtcNow,
            out var error);

        index.Should().BeNull("an index id becomes a directory name");
        error.Should().NotBeNull().And.Contain("safe id");
    }

    [Fact]
    public void SignedIndex_RefusesATamperedSignature()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "external-sample",
                "1.0.0",
                "packages/external-sample-1.0.0",
                fixture.Digest("external-sample", "1.0.0")));
        var path = Path.Combine(fixture.Base, "index.json");
        var document = JsonSerializer.Deserialize<ModuleIndexDocument>(File.ReadAllText(path))!;
        File.WriteAllText(path, JsonSerializer.Serialize(document with
        {
            Modules =
            [
                new ModuleIndexEntry(
                    "external-sample",
                    "1.0.1",
                    "packages/external-sample-1.0.0",
                    fixture.Digest("external-sample", "1.0.0")),
            ],
        }));

        var index = ModuleIndex.Load(
            path,
            fixture.Key,
            30,
            DateTimeOffset.UtcNow,
            out var error);

        index.Should().BeNull();
        error.Should().NotBeNull().And.Contain("signature");
    }

    [Fact]
    public void SignedIndex_VerifiesAgainstAnyConfiguredKey()
    {
        using var fixture = new IndexFixture();
        fixture.WritePackage("external-sample", "1.0.0");
        fixture.WriteIndex(
            new ModuleIndexEntry(
                "external-sample",
                "1.0.0",
                "packages/external-sample-1.0.0",
                fixture.Digest("external-sample", "1.0.0")));
        var signingPath = Path.Combine(fixture.Base, "signing.pem");
        File.WriteAllText(signingPath, fixture.Key.ExportSubjectPublicKeyInfoPem());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherPath = Path.Combine(fixture.Base, "other.pem");
        File.WriteAllText(otherPath, other.ExportSubjectPublicKeyInfoPem());

        var policy = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
        {
            Keys =
            [
                ModuleTrustKey.FromPath("other", otherPath),
                ModuleTrustKey.FromPath("signing", signingPath),
            ],
        };
        var index = ModuleIndex.Load(
            Path.Combine(fixture.Base, "index.json"),
            policy,
            DateTimeOffset.UtcNow,
            out var error);

        index.Should().NotBeNull(error);
        error.Should().BeNull();

        var onlyOther = new ModuleTrustPolicy(ModuleTrustMode.Pinned)
        {
            Keys = [ModuleTrustKey.FromPath("other", otherPath)],
        };
        var refused = ModuleIndex.Load(
            Path.Combine(fixture.Base, "index.json"),
            onlyOther,
            DateTimeOffset.UtcNow,
            out var refusedError);

        refused.Should().BeNull();
        refusedError.Should().NotBeNull().And.Contain("signature");
    }

    private static ModuleVersion Parse(string text) =>
        ModuleVersion.TryParse(text, out var version, out _) ? version : default;

    private sealed class IndexFixture : IDisposable
    {
        public IndexFixture()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "rook-index-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Base);
            Key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        }

        public string Base { get; }

        public ECDsa Key { get; }

        public void WritePackage(string id, string version)
        {
            var directory = Path.Combine(Base, "packages", $"{id}-{version}");
            Directory.CreateDirectory(directory);
            var assembly = typeof(ExternalModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(directory, Path.GetFileName(assembly)));
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    id,
                    version,
                    assembly = Path.GetFileName(assembly),
                    entry = "Re.Sample.ExternalModule.ExternalModule",
                }));
        }

        public void WriteFixturePackage(
            string id,
            string version,
            string entry,
            IReadOnlyList<string>? after = null)
        {
            var directory = Path.Combine(Base, "packages", $"{id}-{version}");
            Directory.CreateDirectory(directory);
            var assembly = typeof(IndexAppModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(directory, Path.GetFileName(assembly)));
            var deps = Path.ChangeExtension(assembly, ".deps.json");
            if (File.Exists(deps))
                File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)));
            File.WriteAllText(
                Path.Combine(directory, "module.json"),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 5,
                    id,
                    version,
                    assembly = Path.GetFileName(assembly),
                    entry,
                    after,
                }));
        }

        public string Digest(string id, string version) =>
            ModuleTrustVerifier.ComputeSha256(
                Path.Combine(Base, "packages", $"{id}-{version}", "module.json"));

        public void WriteIndex(params ModuleIndexEntry[] entries)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleIndexDocument(
                IssuedAt: now,
                ExpiresAt: now.AddDays(30),
                Modules: entries);
            var signed = document with
            {
                Signature = Convert.ToBase64String(Key.SignData(
                    document.CanonicalBytes(),
                    HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)),
            };
            File.WriteAllText(Path.Combine(Base, "index.json"), JsonSerializer.Serialize(signed));
        }

        public ModuleIndex? Load() =>
            ModuleIndex.Load(
                Path.Combine(Base, "index.json"),
                Key,
                30,
                DateTimeOffset.UtcNow,
                out _);

        public void Dispose()
        {
            Key.Dispose();
            if (Directory.Exists(Base))
                TestDirectory.Delete(Base);
        }
    }
}
