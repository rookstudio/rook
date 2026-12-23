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

    [Theory]
    [InlineData("Re.Module.Contracts")]
    [InlineData("Microsoft.Extensions.Logging.Abstractions")]
    [InlineData("SQLitePCLRaw.core")]
    [InlineData("BouncyCastle.Cryptography")]
    [InlineData("SharpCompress")]
    [InlineData("System.IO.Hashing")]
    [InlineData("Re.GameKit")]
    [InlineData("Re.Sharing")]
    public void HostProvidedIncludesContractsHostDependenciesAndSharedLibraries(string name) =>
        ModulePackagingPolicy.IsHostProvided(name).Should().BeTrue();

    [Theory]
    [InlineData("Re.Module.Accounts")]
    [InlineData("Re.Eco.Forest")]
    [InlineData("Acme.Private")]
    public void HostProvidedLeavesModuleOwnedAndPrivateAssemblies(string name) =>
        ModulePackagingPolicy.IsHostProvided(name).Should().BeFalse();

    [Theory]
    [InlineData("e_sqlite3.a")]
    [InlineData("e_sqlite3.dll")]
    [InlineData("libe_sqlite3.so")]
    [InlineData("libSkiaSharp.dylib")]
    [InlineData("SkiaSharp.dll")]
    [InlineData("HarfBuzzSharp.dll")]
    [InlineData("libHarfBuzzSharp.so")]
    [InlineData("libAvaloniaNative.dylib")]
    [InlineData("av_libglesv2.dll")]
    [InlineData("SQLitePCLRaw.provider.e_sqlite3.dll")]
    public void HostNativeIncludesHostShippedAssets(string name) =>
        ModulePackagingPolicy.IsHostNative(name).Should().BeTrue();

    [Theory]
    [InlineData("Sample.Controls.dll")]
    [InlineData("Re.Module.Accounts.dll")]
    [InlineData("libprivate.so")]
    public void HostNativeLeavesPrivateAssets(string name) =>
        ModulePackagingPolicy.IsHostNative(name).Should().BeFalse();

    [Fact]
    public void StripPackageRemovesHostProvidedAssembliesBuildMetadataAndRecursiveNativeAssets()
    {
        var root = Path.Combine(Path.GetTempPath(), "pack-strip-test-" + Guid.NewGuid().ToString("N"));
        var module = Path.Combine(root, "acme");
        var browserNative = Path.Combine(
            module, "runtimes", "browser-wasm", "nativeassets", "net9.0");
        var linuxNative = Path.Combine(module, "runtimes", "linux-x64", "native");
        Directory.CreateDirectory(browserNative);
        Directory.CreateDirectory(linuxNative);
        try
        {
            string[] removed =
            [
                "BouncyCastle.Cryptography.dll",
                "SharpCompress.dll",
                "System.IO.Hashing.dll",
                "Re.GameKit.dll",
                "Re.Sharing.dll",
                "Re.Module.Contracts.dll",
                "SQLitePCLRaw.core.dll",
                "SkiaSharp.dll",
                "SkiaSharp.HarfBuzz.dll",
                "HarfBuzzSharp.dll",
                "libe_sqlite3.so",
                "libAvaloniaNative.dylib",
                "Re.Module.Acme.pdb",
                "Re.Module.Acme.xml",
                "runtimes/browser-wasm/nativeassets/net9.0/e_sqlite3.a",
                "runtimes/linux-x64/native/libSkiaSharp.so",
            ];
            string[] kept =
            [
                "Re.Module.Acme.dll",
                "Re.Module.Acme.deps.json",
                "Acme.Private.dll",
                "module.json",
                "runtimes/linux-x64/native/libprivate.so",
            ];
            foreach (var relative in removed.Concat(kept))
            {
                var path = Path.Combine(module, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [0x4d, 0x5a]);
            }

            ModuleManagementOperations.StripPackage(module);

            var remaining = Directory.EnumerateFiles(module, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(module, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            remaining.Should().Equal(kept.OrderBy(path => path, StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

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
