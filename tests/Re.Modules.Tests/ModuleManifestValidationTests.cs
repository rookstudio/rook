using System.Text.Json;
using FluentAssertions;

namespace Re.Modules.Tests;

public sealed class ModuleManifestValidationTests
{
    [Fact]
    public void MissingOrLegacySchemaVersionIsRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        foreach (var json in new[]
        {
            """
            {"id":"test-module","version":"1.0.0","assembly":"Test.dll","entry":"Test.Module","minHostApi":5}
            """,
            """
            {"schemaVersion":4,"id":"test-module","version":"1.0.0","assembly":"Test.dll","entry":"Test.Module","minHostApi":5}
            """,
        })
        {
            File.WriteAllText(Path.Combine(directory, "module.json"), json);
            ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
            error.Should().Contain("manifest schema")
                .And.Contain("schema 5");
        }
    }

    [Fact]
    public void SchemaFiveRequiresAreReadAndNormalized()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "test-module",
              "version": "1.0.0",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5,
              "requires": [
                { "id": "core", "range": "^1.0.0" },
                { "id": "optional", "optional": true }
              ]
            }
            """);

        ModuleManifestReader.TryRead(directory, out var manifest, out var error)
            .Should().BeTrue(error);
        manifest.Requirements().Should().BeEquivalentTo(
        [
            new ModuleRequirement("core", "^1.0.0", Optional: false),
            new ModuleRequirement("optional", "*", Optional: true),
        ]);
        manifest.SignatureDeclarations().Requires.Should().BeEquivalentTo(
            manifest.Requirements());
    }

    [Fact]
    public void DuplicateDependencyAcrossLegacyAndRequiresIsRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "test-module",
              "version": "1.0.0",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5,
              "after": ["core"],
              "requires": [{ "id": "core", "range": "^1.0.0" }]
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("more than once");
    }

    [Fact]
    public void SignatureVersion6RequiresFileByteSizes()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var digest = new string('a', 64);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                packageFormat = 2,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 5,
                signatureVersion = 6,
                files = new[] { new { path = "Test.dll", sha256 = digest } },
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("no byte size");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void LegacySignatureVersionsAreRefused(int signatureVersion)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var digest = new string('a', 64);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                packageFormat = 2,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 5,
                signature = "AAAA",
                signatureVersion,
                files = new[] { new { path = "Test.dll", sha256 = digest, bytes = 1 } },
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain($"signature version {signatureVersion}")
            .And.Contain("only signature version 6");
    }

    [Theory]
    [InlineData("settings", "[\"A,B\"]")]
    [InlineData("settings", "[\"A\",\"A\"]")]
    [InlineData("permissions", "[\"A,B\"]")]
    [InlineData("permissions", "[\"A\",\"A\"]")]
    public void CanonicalDelimitersAndDuplicatesAreRefusedInLists(
        string field, string value)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            $$"""
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "test-module",
              "version": "1.0.0",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5,
              "{{field}}": {{value}}
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain(field == "settings" ? "settings" : "permissions");
    }

    [Fact]
    public void MissingPackageFormatDefaultsToTwoAndMismatchesAreRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "id": "test-module",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5
            }
            """);
        ModuleManifestReader.TryRead(directory, out var ok, out var okError)
            .Should().BeTrue(okError);
        ok.PackageFormat.Should().Be(2);

        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 3,
              "id": "test-module",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5
            }
            """);
        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("package format 3")
            .And.Contain("package format 2");
    }

    [Theory]
    [InlineData("isolated")]
    [InlineData("sandbox")]
    public void LegacyOrUnknownExecutionIsRefused(string execution)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            $$"""
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "test-module",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5,
              "execution": "{{execution}}"
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain($"execution '{execution}'")
            .And.Contain("'in-process' only");
    }

    [Fact]
    public void ControlCharactersInVersionAreRefused()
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
                version = "1.0.0\nforged",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 5,
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("invalid version");
    }
    [Fact]
    public void ExplicitZeroSignatureVersionIsRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "test-module",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5,
              "signatureVersion": 0
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("signature version 0");
    }

    [Fact]
    public void DuplicateJsonPropertiesAreRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            """
            {
              "schemaVersion": 5,
              "schemaVersion": 5,
              "id": "test-module",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 5
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("duplicate JSON property 'schemaVersion'");
    }

    [Fact]
    public void CanonicalDescriptorRejectsIsolatedExecution()
    {
        var document = new ModuleDescriptorDocument(
            "acme",
            "test-module",
            "1.0.0",
            new string('a', 64),
            5,
            6,
            2,
            [],
            new ModuleDescriptorDeclarations(
                5,
                "extension",
                "registry",
                "Test.dll",
                "Test.Module",
                "isolated",
                5,
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                []),
            [new ModuleDescriptorTarget("managed", "Test.dll")],
            [],
            [],
            [],
            ModuleDescriptorCanonical.DefaultLimits,
            []);
        using var tree = new TempTree();
        _ = tree;
        // Build a valid descriptor shape with every declaration present, then prove execution is
        // the field refused rather than a missing-list check.
        var documentWithLists = document with
        {
            Declarations = document.Declarations with
            {
                After = [],
                AfterOptional = [],
                Requires = [],
                Settings = [],
                Capabilities = [],
                Platforms = [],
                Games = [],
                CommandRoots = [],
            },
        };
        ModuleDescriptorCanonical.Validate(documentWithLists)
            .Should().Contain("execution 'isolated' is unsupported")
            .And.Contain("in-process");
    }

}
