using System.Text;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules;

namespace Re.Modules.Tests;

public sealed class ModuleSandboxGrantsTests
{
    private const string ValidGrants =
        """
        {
          "schemaVersion": 1,
          "roots": [
            {"name": "game", "role": "game", "access": "read"}
          ]
        }
        """;

    [Fact]
    public void ReaderAcceptsAbsentFile()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeTrue(error);
        grants.Should().BeNull();
        error.Should().BeNull();
    }

    [Fact]
    public void ReaderAcceptsAbsentFileInMissingDirectory()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("missing-module");

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeTrue(error);
        grants.Should().BeNull();
        error.Should().BeNull();
    }

    [Fact]
    public void ReaderReadsAndValidatesPresentFile()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ModuleSandboxGrantsFile.FileName), ValidGrants);

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeTrue(error);
        grants.Should().NotBeNull();
        grants!.Count.Should().Be(1);
        grants.Roots.Should().ContainSingle()
            .Which.Should().Be(new SandboxRootGrant("game", "game", "read"));
    }

    [Fact]
    public void ReaderRejectsInvalidDocument()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
            """{"schemaVersion":2}""");

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeFalse();
        grants.Should().BeNull();
        error.Should().Contain("schemaVersion");
    }

    [Fact]
    public void ReaderRejectsOversizeFile()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(
            Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
            new byte[ModuleSandboxGrantsFile.MaxFileBytes + 1]);

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeFalse();
        grants.Should().BeNull();
        error.Should().Contain("exceeds");
    }

    [Fact]
    public void ReaderRejectsInvalidUtf8()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(
            Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
            [0x7b, 0xff, 0x7d]);

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeFalse();
        grants.Should().BeNull();
        error.Should().Contain("UTF-8");
    }

    [Fact]
    public void ReaderRejectsNonRegularPath()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(Path.Combine(directory, ModuleSandboxGrantsFile.FileName));

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeFalse();
        grants.Should().BeNull();
        error.Should().Contain("regular file");
    }

    [Fact]
    public void ReaderRejectsSymlink()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        var outside = tree.PathFor("outside.json");
        Directory.CreateDirectory(directory);
        File.WriteAllText(outside, ValidGrants);
        try
        {
            File.CreateSymbolicLink(
                Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
                outside);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return;
        }

        ModuleSandboxGrantsReader.TryRead(directory, out var grants, out var error)
            .Should().BeFalse();
        grants.Should().BeNull();
        error.Should().Contain("symbolic link");
    }

    [Fact]
    public void ManifestReaderAcceptsAbsentAndValidGrants()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ModuleManifest.FileName), ManifestJson());

        ModuleManifestReader.TryRead(directory, out _, out var absentError)
            .Should().BeTrue(absentError);

        File.WriteAllText(Path.Combine(directory, ModuleSandboxGrantsFile.FileName), ValidGrants);
        ModuleManifestReader.TryRead(directory, out _, out var validError)
            .Should().BeTrue(validError);
    }

    [Fact]
    public void ManifestReaderRejectsInvalidGrants()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("module");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, ModuleManifest.FileName), ManifestJson());
        File.WriteAllText(
            Path.Combine(directory, ModuleSandboxGrantsFile.FileName),
            """{"schemaVersion":1,"roots":[{"name":"bad name"}]}""");

        ModuleManifestReader.TryRead(directory, out _, out var error)
            .Should().BeFalse();
        error.Should().Contain("has invalid sandbox grants");
    }

    [Fact]
    public void InspectorExposesValidatedSandboxGrants()
    {
        using var tree = new TempTree();
        var module = tree.PathFor("module");
        Directory.CreateDirectory(module);
        var assembly = Path.Combine(module, "Re.Sample.ExternalModule.dll");
        File.Copy(typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location, assembly);
        File.WriteAllText(Path.Combine(module, ModuleManifest.FileName), ManifestJson());
        File.WriteAllText(
            Path.Combine(module, ModuleSandboxGrantsFile.FileName),
            ValidGrants);

        var inspection = ModulePackageInspector.InspectDirectory(module);

        inspection.Valid.Should().BeTrue(inspection.Error);
        inspection.SandboxGrants.Should().NotBeNull();
        inspection.SandboxGrants!.Count.Should().Be(1);
        inspection.SandboxGrants.Roots.Should().ContainSingle()
            .Which.Name.Should().Be("game");
    }

    [Fact]
    public void InspectorRejectsInvalidSandboxGrants()
    {
        using var tree = new TempTree();
        var module = tree.PathFor("module");
        Directory.CreateDirectory(module);
        var assembly = Path.Combine(module, "Re.Sample.ExternalModule.dll");
        File.Copy(typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location, assembly);
        File.WriteAllText(Path.Combine(module, ModuleManifest.FileName), ManifestJson());
        File.WriteAllText(
            Path.Combine(module, ModuleSandboxGrantsFile.FileName),
            """{"schemaVersion":2}""");

        var inspection = ModulePackageInspector.InspectDirectory(module);

        inspection.Valid.Should().BeFalse();
        inspection.Error.Should().Contain("sandbox grants");
        inspection.SandboxGrants.Should().BeNull();
    }

    private static string ManifestJson() =>
        """
        {
          "schemaVersion": 5,
          "packageFormat": 2,
          "id": "external-sample",
          "version": "1.0.0",
          "assembly": "Re.Sample.ExternalModule.dll",
          "entry": "Re.Sample.ExternalModule.ExternalModule",
          "minHostApi": 5
        }
        """;
}
