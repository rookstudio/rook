using System.Text.Json;
using FluentAssertions;

namespace Re.Modules.Tests;

public sealed class ModuleManifestValidationTests
{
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
                schemaVersion = 3,
                id = "test-module",
                version = "1.0.0\nforged",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 1,
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("invalid version");
    }

    [Fact]
    public void ControlCharactersInSignedFilePathsAreRefused()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        var digest = new string('a', 64);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 3,
                id = "test-module",
                version = "1.0.0",
                assembly = "Test.dll",
                entry = "Test.Module",
                minHostApi = 1,
                signatureVersion = 2,
                files = new[]
                {
                    new { path = "Test.dll", sha256 = digest },
                    new { path = "bad\tpath", sha256 = digest },
                },
            }));

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain("control-bearing");
    }

    [Theory]
    [InlineData("settings", "[\"A,B\"]")]
    [InlineData("settings", "[\"A\",\"A\"]")]
    [InlineData("permissions", "[\"A,B\"]")]
    [InlineData("permissions", "[\"A\",\"A\"]")]
    public void CanonicalDelimitersAndDuplicatesAreRefusedInSignedLists(
        string field, string value)
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            $$"""
            {
              "schemaVersion": 3,
              "id": "test-module",
              "version": "1.0.0",
              "assembly": "Test.dll",
              "entry": "Test.Module",
              "minHostApi": 1,
              "{{field}}": {{value}}
            }
            """);

        ModuleManifestReader.TryRead(directory, out _, out var error).Should().BeFalse();
        error.Should().Contain(field == "settings" ? "settings" : "permissions");
    }
}
