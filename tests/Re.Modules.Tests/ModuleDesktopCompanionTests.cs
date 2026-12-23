using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Platform.Local;

namespace Re.Modules.Tests;

public sealed class ModuleDesktopCompanionTests
{
    private static readonly string EntryAssembly = "Sample.Desktop.dll";
    private static readonly string Dependency = "Sample.Controls.dll";
    private static readonly string Entry = "Sample.Desktop.Page";

    [Fact]
    public void ValidSignedSidecarProducesCompanionAndAuthorizedProjection()
    {
        using var tree = new TempTree();
        var fixture = CreateFixture(tree, out var error);
        error.Should().BeNull();
        var companion = fixture.Companion;
        companion.Should().NotBeNull();
        companion!.SurfaceId.Should().Be("external-sample.page");
        companion.Entry.Should().Be(Entry);
        companion.Assembly.Should().Be(EntryAssembly);
        companion.Files.Keys.Should().Equal(Dependency, EntryAssembly);
        companion.Files[EntryAssembly].Should().Be(FileDigest(fixture.Directory, EntryAssembly));
        companion.Files[Dependency].Should().Be(FileDigest(fixture.Directory, Dependency));

        var snapshot = ModuleInventoryProjection.Build(
            fixture.Paths,
            new ModuleDeployment(fixture.Paths.UserModules, ModuleTrustPolicy.Permissive),
            fixture.Modules,
            fixture.Catalog,
            revocations: null,
            revocationError: null);

        var projected = snapshot.Modules.Should().ContainSingle().Subject;
        projected.DesktopCompanion.Should().NotBeNull();
        projected.DesktopCompanion!.Signer.Should().Be("publisher");
        projected.DesktopCompanion.Files.Should().Equal(companion!.Files);
    }

    [Fact]
    public void ProjectionRefusesGuestUnsignedMismatchedAndRevokedCompanions()
    {
        using var tree = new TempTree();
        var fixture = CreateFixture(tree, out var error);
        error.Should().BeNull();
        var loaded = fixture.Modules.Modules.Single();

        fixture.Modules.Modules[0] = loaded with { Guest = true };
        Projected(fixture).DesktopCompanion.Should().BeNull();

        fixture.Modules.Modules[0] = loaded with { Verification = ModuleVerification.Unsigned };
        Projected(fixture).DesktopCompanion.Should().BeNull();

        fixture.Modules.Modules[0] = loaded with { GenerationId = "other-generation" };
        Projected(fixture).DesktopCompanion.Should().BeNull();

        fixture.Modules.Modules[0] = loaded with { ManifestVersion = "2.0.0" };
        Projected(fixture).DesktopCompanion.Should().BeNull();

        fixture.Modules.Modules[0] = loaded with { SignerId = "other" };
        Projected(fixture).DesktopCompanion.Should().BeNull();

        fixture.Modules.Modules[0] = loaded;
        var revoked = new ModuleRevocationList(
            new ModuleRevocationDocument(Revoked:
            [
                new ModuleRevocationEntry("external-sample", "1.0.0", Reason: "withdrawn"),
            ]),
            "test",
            false);
        var snapshot = ModuleInventoryProjection.Build(
            fixture.Paths,
            new ModuleDeployment(fixture.Paths.UserModules, ModuleTrustPolicy.Permissive),
            fixture.Modules,
            fixture.Catalog,
            revoked,
            revocationError: null);
        snapshot.Modules.Single().DesktopCompanion.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Controls.dll"]}""", "schemaVersion")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"other.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Controls.dll"]}""", "namespace")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"../Sample.Desktop.dll","dependencies":["Sample.Controls.dll"]}""", "assembly")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Avalonia.Controls.dll","dependencies":["Sample.Controls.dll"]}""", "host-owned")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["BouncyCastle.Cryptography.dll"]}""", "host-owned")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Desktop.dll"]}""", "duplicate")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Missing.dll"]}""", "signed files")]
    [InlineData("""{"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Controls.dll"],"extra":1}""", "unknown property")]
    public void MalformedOrUnsafeSidecarIsRefused(string json, string expected)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("modules/external-sample");
        Directory.CreateDirectory(directory);
        TinyAssembly.Write(Path.Combine(directory, EntryAssembly), null, "Sample.Desktop");
        TinyAssembly.Write(Path.Combine(directory, Dependency), null, "Sample.Controls");
        File.WriteAllText(Path.Combine(directory, ModuleDesktopCompanionReader.FileName), json);
        var manifest = Manifest(directory, File.ReadAllBytes(Path.Combine(directory, ModuleDesktopCompanionReader.FileName)));

        var read = ModuleDesktopCompanionReader.TryRead(directory, manifest, out var companion, out var error);

        read.Should().BeFalse();
        companion.Should().BeNull();
        error.Should().Contain(expected);
    }

    [Fact]
    public void ChangedDescriptorDoesNotAuthorizeAnotherView()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("modules/external-sample");
        Directory.CreateDirectory(directory);
        TinyAssembly.Write(Path.Combine(directory, EntryAssembly), null, "Sample.Desktop");
        TinyAssembly.Write(Path.Combine(directory, Dependency), null, "Sample.Controls");
        var sidecar = Encoding.UTF8.GetBytes("""
            {"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Controls.dll"]}
            """);
        File.WriteAllBytes(Path.Combine(directory, ModuleDesktopCompanionReader.FileName), sidecar);
        var manifest = Manifest(directory, sidecar);
        File.AppendAllText(Path.Combine(directory, ModuleDesktopCompanionReader.FileName), " ");

        ModuleDesktopCompanionReader.TryRead(directory, manifest, out var companion, out var error)
            .Should().BeFalse();
        companion.Should().BeNull();
        error.Should().Contain("signed digest");
    }

    private static ModuleInventoryModule Projected(Fixture fixture) =>
        ModuleInventoryProjection.Build(
                fixture.Paths,
                new ModuleDeployment(fixture.Paths.UserModules, ModuleTrustPolicy.Permissive),
                fixture.Modules,
                fixture.Catalog,
                revocations: null,
                revocationError: null)
            .Modules.Should().ContainSingle().Subject;

    private static Fixture CreateFixture(TempTree tree, out string? error)
    {
        var paths = new ProductPaths(
            tree.PathFor("profile/data"),
            tree.PathFor("profile/config"),
            tree.PathFor("profile/cache"));
        var directory = tree.PathFor("profile/data/user-modules/external-sample");
        Directory.CreateDirectory(directory);
        TinyAssembly.Write(Path.Combine(directory, EntryAssembly), null, "Sample.Desktop");
        TinyAssembly.Write(Path.Combine(directory, Dependency), null, "Sample.Controls");
        var sidecar = Encoding.UTF8.GetBytes("""
            {"schemaVersion":1,"surfaceId":"external-sample.page","entry":"Sample.Desktop.Page","assembly":"Sample.Desktop.dll","dependencies":["Sample.Controls.dll"]}
            """);
        File.WriteAllBytes(Path.Combine(directory, ModuleDesktopCompanionReader.FileName), sidecar);
        var manifest = Manifest(directory, sidecar);
        ModuleDesktopCompanionReader.TryRead(directory, manifest, out var companion, out error)
            .Should().BeTrue(error);
        var modules = new LauncherModuleSet { GenerationId = "generation-1" };
        modules.Modules.Add(new LoadedModule(new Re.Sample.ExternalModule.ExternalModule(), [])
        {
            Verification = ModuleVerification.Signed,
            Execution = ModuleExecution.InProcess,
            GenerationId = "generation-1",
            SnapshotPath = directory,
            ManifestVersion = manifest.Version,
            ManifestAssembly = manifest.Assembly,
            ManifestEntry = manifest.Entry,
            ManifestKind = ModuleKinds.Extension,
            ManifestSha256 = manifest.Files!.Single(file => file.Path == "Entry.dll").Sha256,
            SignerId = "publisher",
            DesktopCompanion = companion! with { Signer = "publisher" },
        });
        var descriptor = ModuleDescriptor.FromManifest(manifest);
        var catalog = new ModuleCatalogSnapshot(
            1,
            "catalog-1",
            DateTimeOffset.UtcNow.ToString("O"),
            [descriptor],
            "digest");
        return new Fixture(paths, directory, companion, modules, catalog);
    }

    private static ModuleManifest Manifest(string directory, byte[] sidecar)
    {
        var entry = File.ReadAllBytes(Path.Combine(directory, EntryAssembly));
        var dependency = File.ReadAllBytes(Path.Combine(directory, Dependency));
        var files = new[]
        {
            new ModuleSignedFile(ModuleDesktopCompanionReader.FileName, Digest(sidecar), sidecar.Length),
            new ModuleSignedFile(EntryAssembly, Digest(entry), entry.Length),
            new ModuleSignedFile(Dependency, Digest(dependency), dependency.Length),
            new ModuleSignedFile("Entry.dll", new string('a', 64), 1),
        };
        return new ModuleManifest
        {
            SchemaVersion = 5,
            PackageFormat = 2,
            Id = "external-sample",
            Version = "1.0.0",
            Assembly = "Entry.dll",
            Entry = "Sample.Entry",
            MinHostApi = 5,
            SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
            Files = files,
            Directory = directory,
        };
    }

    private static string FileDigest(string directory, string name) =>
        Digest(File.ReadAllBytes(Path.Combine(directory, name)));

    private static string Digest(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record Fixture(
        ProductPaths Paths,
        string Directory,
        ModuleDesktopCompanion? Companion,
        LauncherModuleSet Modules,
        ModuleCatalogSnapshot Catalog);
}
