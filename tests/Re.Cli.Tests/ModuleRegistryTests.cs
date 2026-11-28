using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli.App;
using Re.Module.Sdk;
using Re.Modules;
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
            Path.Combine("packages", "external-sample-1.0.0.tar.gz"));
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
                "relauncher-registry-tests",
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

        public string WritePackage(string id, string version)
        {
            var source = Path.Combine(Base, "source-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(source);
            var assembly = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            File.Copy(assembly, Path.Combine(source, Path.GetFileName(assembly)));
            var manifest = File.ReadAllText(SampleManifest())
                .Replace("\"schemaVersion\": 2,",
                    "\"schemaVersion\": 2,\n  \"version\": \"" + version + "\",");
            File.WriteAllText(Path.Combine(source, "module.json"), manifest);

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

        public ModuleRegistryEntry Entry(
            string id,
            string version,
            bool optional = false,
            bool defaults = false,
            IReadOnlyList<string>? tags = null,
            string? packageId = null,
            string? sha256Override = null)
        {
            var package = Path.Combine(
                Packages,
                $"{packageId ?? id}-{version}.tar.gz");
            var sha = sha256Override ?? ModuleTrustVerifier.ComputeSha256(package);
            return new ModuleRegistryEntry(
                id,
                version,
                ModuleKinds.Extension,
                id == "external-sample" ? "External Sample" : id,
                "A test package.",
                new ModuleRegistryPackage($"packages/{Path.GetFileName(package)}", sha),
                Optional: optional,
                Default: defaults,
                Tags: tags,
                License: "MIT",
                Source: "https://example.invalid/source");
        }

        public string WriteRegistry(
            bool signed,
            params ModuleRegistryEntry[] entries)
        {
            var now = DateTimeOffset.UtcNow;
            var document = new ModuleRegistryDocument(
                Name: "Test registry",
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

            var path = Path.Combine(Base, "registry.json");
            File.WriteAllText(path, JsonSerializer.Serialize(document));
            return path;
        }

        public async Task<SurfaceFixture.CliHarness> HarnessAsync(string registry)
        {
            var services = new ModuleServices();
            services.Provide(new ProductPaths(Base, Base, Base));
            var plugin = new ModuleManagementPlugin(
                new ModuleDeployment(
                    Root,
                    new ModuleTrustPolicy(ModuleTrustMode.Permissive, KeyPath)),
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
                    Directory.Delete(Base, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        private static string SampleManifest()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                var candidate = Path.Combine(
                    directory.FullName,
                    "samples",
                    "Re.Sample.ExternalModule",
                    "module.json");
                if (File.Exists(candidate))
                    return candidate;
                directory = directory.Parent;
            }

            throw new FileNotFoundException(
                "The external sample module's module.json was not found above the test output.");
        }
    }
}
