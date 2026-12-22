using System.Text.Json;
using FluentAssertions;

namespace Re.Modules.Tests;

public sealed class ModulePackageComponentsTests
{
    [Fact]
    public void AbsentComponentFileMeansNoComponents()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);

        ModulePackageComponents.TryRead(directory, out var components, out var error)
            .Should().BeTrue(error);
        components.Should().BeEmpty();
    }

    [Fact]
    public void ValidComponentDeclarationAndAssemblyPassValidation()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var source = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        File.Copy(source, Path.Combine(directory, Path.GetFileName(source)));
        File.WriteAllText(
            Path.Combine(directory, ModulePackageComponents.FileName),
            """
            {
              "schemaVersion": 1,
              "components": [
                {
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule",
                  "placement": "host-trusted"
                }
              ]
            }
            """);
        var manifest = new ModuleManifest
        {
            Id = "parent",
            Assembly = "Parent.dll",
            Entry = "Re.Parent.ParentModule",
        };

        ModulePackageComponents.ValidateDirectory(directory, manifest, out var components, out var error)
            .Should().BeTrue(error);
        components.Should().ContainSingle().Which.Should().Be(new ModulePackageComponent(
            "external-sample",
            "Re.Sample.ExternalModule.dll",
            "Re.Sample.ExternalModule.ExternalModule",
            ModulePackageComponents.HostTrustedPlacement));
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"components":[]}""", "schemaVersion")]
    [InlineData("""{"schemaVersion":1,"components":[]}""", "between 1")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"bad id","assembly":"a.dll","entry":"A.B","placement":"host-trusted"}]}""", "invalid component id")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"a","assembly":"../a.dll","entry":"A.B","placement":"host-trusted"}]}""", "unsafe")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"a","assembly":"a.dll","entry":"A.B","placement":"guest"}]}""", "unsupported placement")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"a","assembly":"a.dll","entry":"A.B","placement":"host-trusted","extra":1}]}""", "unknown property")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"a","assembly":"a.dll","entry":"A.B","placement":"host-trusted"},{"id":"a","assembly":"b.dll","entry":"A.B","placement":"host-trusted"}]}""", "duplicates")]
    [InlineData("""{"schemaVersion":1,"components":[{"id":"a","assembly":"module.json","entry":"A.B","placement":"host-trusted"}]}""", "reserved")]
    public void MalformedOrUnsafeComponentDeclarationsAreRefused(string json, string expected)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ModulePackageComponents.FileName), json);

        ModulePackageComponents.TryRead(directory, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain(expected);
    }

    [Fact]
    public void ComponentAssemblyMustExistAndPassMetadataAdmission()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, ModulePackageComponents.FileName),
            """
            {
              "schemaVersion": 1,
              "components": [
                {
                  "id": "helper",
                  "assembly": "helper.dll",
                  "entry": "Re.Helper.HelperModule",
                  "placement": "host-trusted"
                }
              ]
            }
            """);
        var manifest = new ModuleManifest
        {
            Id = "parent",
            Assembly = "Parent.dll",
            Entry = "Re.Parent.ParentModule",
        };

        ModulePackageComponents.ValidateDirectory(directory, manifest, out _, out var missing)
            .Should().BeFalse();
        missing.Should().Contain("missing or escapes");

        TinyAssembly.Write(Path.Combine(directory, "helper.dll"), new Version(5, 0, 0, 0));
        ModulePackageComponents.ValidateDirectory(directory, manifest, out _, out var metadata)
            .Should().BeFalse();
        metadata.Should().Contain("speaks contract");
    }

    [Fact]
    public void ParentAssemblyCannotBeDeclaredAsItsOwnComponent()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var source = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
        var name = Path.GetFileName(source);
        File.Copy(source, Path.Combine(directory, name));
        File.WriteAllText(
            Path.Combine(directory, ModulePackageComponents.FileName),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                components = new[]
                {
                    new
                    {
                        id = "external-sample",
                        assembly = name,
                        entry = "Re.Sample.ExternalModule.ExternalModule",
                        placement = "host-trusted",
                    },
                },
            }));

        ModulePackageComponents.ValidateDirectory(
                directory,
                new ModuleManifest
                {
                    Id = "external-sample",
                    Assembly = name,
                    Entry = "Re.Sample.ExternalModule.ExternalModule",
                },
                out _,
                out var error)
            .Should().BeFalse();
        error.Should().Contain("reuses the parent");
    }
}
