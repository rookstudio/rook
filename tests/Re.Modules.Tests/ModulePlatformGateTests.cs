using System.Text.Json;
using FluentAssertions;

namespace Re.Modules.Tests;

public sealed class ModulePlatformGateTests
{
    [Fact]
    public void ManifestRejectsAForeignPlatform()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var foreign = ModulePlatforms.Current == ModulePlatforms.Linux
            ? ModulePlatforms.Windows
            : ModulePlatforms.Linux;
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 1,
                platforms = new[] { foreign },
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("supports");
        error.Should().Contain(foreign);
    }

    [Fact]
    public void ManifestRejectsUnknownAndDuplicatePlatforms()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 1,
                platforms = new[] { "linxu" },
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("unknown platform");

        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 1,
                platforms = new[] { ModulePlatforms.Current, ModulePlatforms.Current },
            }));

        ModuleManifestReader.TryRead(directory, out _, out error).Should().BeFalse();
        error.Should().Contain("twice");
    }

    [Fact]
    public void SchemaThreeCanonicalTextSignsPlatformsAndTriggers()
    {
        var document = new ModuleRegistryDocument(
            SchemaVersion: 3,
            Name: "Test registry",
            IssuedAt: DateTimeOffset.UnixEpoch,
            ExpiresAt: DateTimeOffset.UnixEpoch.AddDays(1),
            Modules:
            [
                new ModuleRegistryEntry(
                    "test.mod",
                    "1.0.0",
                    "extension",
                    "Test module",
                    "A test module.",
                    new ModuleRegistryPackage(
                        "packages/test.mod-1.0.0.tar.gz", new string('a', 64)),
                    Platforms: ["linux"],
                    Triggers: ["app-installed:steam"]),
            ]);

        document.Canonical().Should().EndWith("\tlinux\tapp-installed:steam\n");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RegistryRefusesOlderSchemasWithoutAMigrationShim(int schema)
    {
        var json = RegistryJson(schema: schema, platforms: new[] { "linux" });

        var registry = ModuleRegistry.Load(
            json,
            "test-registry.json",
            keys: null,
            allowUnsigned: true,
            offlineGraceDays: 0,
            DateTimeOffset.UtcNow,
            out var error);

        registry.Should().BeNull();
        error.Should().Contain("requires 're.module-registry' schema 3 exactly");
    }

    [Fact]
    public void ResolverRefusesAForeignPlatformAndAcceptsTheCurrentOne()
    {
        var foreign = ModulePlatforms.Current == ModulePlatforms.Linux
            ? ModulePlatforms.Windows
            : ModulePlatforms.Linux;
        var foreignRegistry = Load(RegistryJson(schema: 3, platforms: new[] { foreign }));
        var currentRegistry = Load(RegistryJson(schema: 3, platforms: new[] { ModulePlatforms.Current }));

        foreignRegistry.Resolve("test.mod", "*", null, out var foreignError)
            .Should().BeNull();
        foreignError.Should().Contain("this host is " + ModulePlatforms.Current);
        currentRegistry.Resolve("test.mod", "*", null, out var currentError)
            .Should().NotBeNull(currentError);
    }

    [Fact]
    public void AnEmptyPlatformListStaysUniversal()
    {
        var registry = Load(RegistryJson(schema: 3, platforms: []));

        registry.Resolve("test.mod", "*", null, out var error)
            .Should().NotBeNull(error);
    }

    private static ModuleRegistry Load(string json) =>
        ModuleRegistry.Load(
            json,
            "test-registry.json",
            keys: null,
            allowUnsigned: true,
            offlineGraceDays: 0,
            DateTimeOffset.UtcNow,
            out var error) ?? throw new InvalidOperationException(error);

    private static string RegistryJson(int schema, string[] platforms) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = schema,
            kind = ModuleRegistry.Kind,
            name = "Test registry",
            issuedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            expiresAt = DateTimeOffset.UtcNow.AddDays(1),
            signatureAlgorithm = "ecdsa-p256-sha256",
            modules = new[]
            {
                new
                {
                    id = "test.mod",
                    version = "1.0.0",
                    kind = "extension",
                    displayName = "Test module",
                    summary = "A test module.",
                    package = new
                    {
                        url = "packages/test.mod-1.0.0.tar.gz",
                        sha256 = new string('a', 64),
                    },
                    minHostApi = 1,
                    platforms,
                },
            },
        });
}
