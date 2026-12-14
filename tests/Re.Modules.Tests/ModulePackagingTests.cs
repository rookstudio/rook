using FluentAssertions;
using Re.Modules.Management;

namespace Re.Modules.Tests;

/// <summary>The package policy is independent of loader assembly sharing, and the archive writer
/// must be byte-deterministic for an identical input tree.</summary>
public sealed class ModulePackagingTests
{
    [Theory]
    [InlineData("Re.Module.Contracts", "platform-contract")]
    [InlineData("Re.Abi", "platform-contract")]
    [InlineData("Microsoft.Extensions.Logging.Abstractions", "platform-contract")]
    [InlineData("Respect.CommandLine", "platform-contract")]
    [InlineData("Respect.CommandLine.Process", "platform-contract")]
    [InlineData("SkiaSharp", "platform-contract")]
    [InlineData("Re.Module.Accounts", "module")]
    [InlineData("Re.GameKit", "shared-game-library")]
    [InlineData("Re.GameFamilies.Loaders", "shared-game-library")]
    [InlineData("ReLib", "game-library")]
    [InlineData("Acme.Private", "dependency")]
    public void ClassifierMatchesThePackagingPolicy(string name, string expected) =>
        ModulePackagingPolicy.Classify(name).Should().Be(expected);

    [Fact]
    public void ArchiveIsByteDeterministic()
    {
        var root = Path.Combine(Path.GetTempPath(), "pack-test-" + Guid.NewGuid().ToString("N"));
        var module = Path.Combine(root, "modules", "acme");
        Directory.CreateDirectory(Path.Combine(module, "nested"));
        File.WriteAllText(Path.Combine(module, "module.json"), "{}");
        File.WriteAllText(Path.Combine(module, "nested", "data.txt"), "hello");
        try
        {
            var first = Path.Combine(root, "first.tar.gz");
            var second = Path.Combine(root, "second.tar.gz");
            ModuleManagementOperations.CreateArchive(first, Path.Combine(root, "modules"), "acme");
            ModuleManagementOperations.CreateArchive(second, Path.Combine(root, "modules"), "acme");
            File.ReadAllBytes(first).Should().Equal(File.ReadAllBytes(second));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
