using System.IO.Compression;
using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ModManifestTests
{
    [Fact]
    public void ParsesFieldsDependenciesAndAuthorFallback()
    {
        const string json = """
            {
              "Group": "acme",
              "Name": "core",
              "Version": "1.2.0",
              "Authors": [ { "Name": "Ada" }, { "Name": "Grace" } ],
              "Release": "beta",
              "Dependencies": { "lib": ">=1.0 <2.0", "shared": "*" },
              "OptionalDependencies": { "extras": "2" }
            }
            """;

        var manifest = ModManifestReader.TryParse(json);

        manifest.Should().NotBeNull();
        manifest!.Id.Should().Be("acme:core");
        manifest.Author.Should().Be("Ada, Grace");
        manifest.ReleaseType.Should().Be("beta");
        manifest.Dependencies.Should().HaveCount(3);
        manifest.Dependencies[0].Should().Be(
            new ModDependency("lib", ">=1.0 <2.0", ModDependencyKind.Required));
        manifest.Dependencies[1].Should().Be(
            new ModDependency("shared", "*", ModDependencyKind.Required));
        manifest.Dependencies[2].Should().Be(
            new ModDependency("extras", "2", ModDependencyKind.Optional));
    }

    [Fact]
    public void PreservesUnknownFieldsAndPlatformDependencySections()
    {
        const string json = """
            {
              "Name": "variant",
              "Authors": [ "Ada" ],
              "Description": "platform-specific",
              "Website": "https://example.test/mod",
              "Custom": { "nested": [ 1, 2 ] },
              "LoadBefore": [ "later", "later", "last" ],
              "IncompatibleDependencies": { "bad": "*" },
              "EmbeddedDependencies": { "bundled": "1.0" }
            }
            """;

        var manifest = ModManifestReader.TryParse(json);

        manifest!.Author.Should().Be("Ada");
        manifest.LoadBefore.Should().Equal("later", "last");
        manifest.Dependencies.Should().Contain(
            new ModDependency("bad", "*", ModDependencyKind.Incompatible));
        manifest.Dependencies.Should().Contain(
            new ModDependency("bundled", "1.0", ModDependencyKind.Embedded));
        manifest.Extra.Should().ContainKeys("Authors", "Description", "Website", "Custom");
        manifest.Extra["Description"].GetString().Should().Be("platform-specific");
        manifest.Extra["Custom"].GetProperty("nested")[1].GetInt32().Should().Be(2);
    }

    [Fact]
    public void KeepsRequiredWhenTheSameIdAppearsInBothSections()
    {
        const string json = """
            {
              "Name": "core",
              "Dependencies": { "lib": "1" },
              "OptionalDependencies": { "lib": "2", "extra": "3" }
            }
            """;

        var manifest = ModManifestReader.TryParse(json);

        manifest!.Dependencies.Should().Equal(
            new ModDependency("lib", "1", ModDependencyKind.Required),
            new ModDependency("extra", "3", ModDependencyKind.Optional));
        manifest.DependencyIds.Should().Equal("lib", "extra");
    }

    [Fact]
    public void ReadsAnArchiveRootManifest()
    {
        using var tree = new TempTree();
        var path = tree.PathOf("mod.jar");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("manifest.json");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("""{"Group":"acme","Name":"archive","Version":"7"}""");
        }

        var manifest = ModManifestReader.TryReadArchive(path);

        manifest.Should().NotBeNull();
        manifest!.Id.Should().Be("acme:archive");
        manifest.Version.Should().Be("7");
    }

    [Fact]
    public async Task ReadsAFolderManifestCaseInsensitively()
    {
        using var tree = new TempTree();
        var directory = tree.PathOf("mod");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "Manifest.JSON"),
            """{"Name":"folder","Dependencies":{"lib":"1"}}""");

        var manifest = ModManifestReader.TryReadDirectory(directory);

        manifest.Should().NotBeNull();
        manifest!.Id.Should().Be("folder");
        manifest.Dependencies.Should().ContainSingle();
        ModManifestReader.HasManifest(directory).Should().BeTrue();
    }

    [Fact]
    public async Task MalformedJsonReturnsNullButHasManifestStaysTrue()
    {
        using var tree = new TempTree();
        var directory = tree.PathOf("broken");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "manifest.json"), "{not json");

        ModManifestReader.TryParse("{not json").Should().BeNull();
        ModManifestReader.TryReadDirectory(directory).Should().BeNull();
        ModManifestReader.HasManifest(directory).Should().BeTrue();
    }
}
