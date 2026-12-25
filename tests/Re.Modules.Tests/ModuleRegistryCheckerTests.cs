using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;
using Re.Modules.Management;

namespace Re.Modules.Tests;

/// <summary>A source registry is publishable only when every central entry agrees with the exact
/// archive beside it. These tests run the real checker over generated packages, so a metadata or
/// package-policy regression fails before the release pipeline can upload it.</summary>
public sealed class ModuleRegistryCheckerTests
{
    [Fact]
    public void Catalog_selects_newest_usable_release_before_paging()
    {
        var entry = new ModuleRegistryEntry("sample", "1.9.0", "game", "A", "Sample",
            new ModuleRegistryPackage("sample.tar.gz", new string('a', 64)));
        var latest = entry with { Version = "1.10.0", DisplayName = "Z" };
        var offers = ModuleRegistry.CatalogReleases([
            entry, latest, entry with { Version = "1.10.0-pre" },
            entry with { Version = "2.0.0", MinHostApi = ModuleContract.Version + 1 },
            entry with { Version = "3.0.0", Platforms = [OperatingSystem.IsWindows() ? "linux" : "windows"] },
        ], out var hidden);
        offers.Single().Should().Equal(latest, entry with { Version = "1.10.0-pre" }, entry);
        hidden.Should().Be(1);
    }

    [Fact]
    public void AcceptsAMatchingUnsignedDraft()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeTrue(result.Error);
        result.Entries.Should().Be(1);
        result.Packages.Should().Be(1);
        result.Modules.Should().ContainSingle().Which.Signature.Should().Be("DigestOnly");
    }

    [Fact]
    public void RefusesAnEntryVersionThatDiffersFromTheManifest()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree, entryVersion: "2.0.0");

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("version");
    }

    [Fact]
    public void RefusesAHostOwnedAssemblyInsideTheArchive()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree, addHostOwnedAssembly: true);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("host-owned");
    }

    [Fact]
    public void RefusesAHostProvidedDependencyInsideTheArchive()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(
            tree,
            extraFiles: ["BouncyCastle.Cryptography.dll"]);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("host-owned");
    }

    [Fact]
    public void RefusesARecursiveHostNativeAssetInsideTheArchive()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(
            tree,
            extraFiles: ["runtimes/browser-wasm/nativeassets/net9.0/e_sqlite3.a"]);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("host native asset");
    }

    [Fact]
    public void RefusesAnUnreferencedArchive()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree);
        var packages = Path.Combine(registry, "packages");
        File.Copy(
            Directory.EnumerateFiles(packages, "*.tar.gz").Single(),
            Path.Combine(packages, "old-0.9.0.tar.gz"));

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("not referenced");
    }

    [Fact]
    public void RefusesADeclaredOrderingEdgeWithNoRegistryDependency()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree, after: ["accounts"]);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("does not offer a dependency range");
    }

    [Fact]
    public void RefusesAnUnsignedPackageWhenTheOfficialPolicyIsPinned()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree);
        var keyPath = tree.PathFor("publisher-public.pem");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(keyPath, key.ExportSubjectPublicKeyInfoPem());

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(ModuleTrustMode.Pinned) { PublicKeyPath = keyPath },
            requireSignature: true);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("signature");
    }

    [Fact]
    public void RefusesAnAssemblyBuiltAgainstAnotherContract()
    {
        using var tree = new TempTree();
        var registry = WriteRegistry(tree, contractVersion: 1);

        var result = ModuleRegistryChecker.Check(
            registry,
            new ModuleTrustPolicy(),
            requireSignature: false);

        result.Valid.Should().BeFalse();
        result.Error.Should().Contain("ABI mismatch");
    }

    private static string WriteRegistry(
        TempTree tree,
        string entryVersion = "1.0.0",
        bool addHostOwnedAssembly = false,
        string[]? after = null,
        int contractVersion = ModuleContract.Version,
        string[]? extraFiles = null)
    {
        const string id = "acme.extension";
        var registry = tree.PathFor("registry");
        var modules = Path.Combine(registry, "modules");
        var packages = Path.Combine(registry, "packages");
        var stage = tree.PathFor("stage");
        var module = Path.Combine(stage, id);
        Directory.CreateDirectory(modules);
        Directory.CreateDirectory(packages);
        Directory.CreateDirectory(module);

        var assembly = Path.Combine(module, "Acme.Extension.dll");
        var entry = "Acme.Extension.Entry";
        if (contractVersion == ModuleContract.Version)
        {
            var sample = typeof(Re.Sample.ExternalModule.ExternalModule).Assembly.Location;
            File.Copy(sample, assembly, overwrite: true);
            entry = typeof(Re.Sample.ExternalModule.ExternalModule).FullName!;
        }
        else
        {
            TinyAssembly.Write(assembly, new Version(contractVersion, 0, 0, 0));
        }
        File.WriteAllText(
            Path.Combine(module, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                packageFormat = 2,
                id,
                version = "1.0.0",
                kind = "extension",
                distribution = "registry",
                assembly = Path.GetFileName(assembly),
                entry,
                minHostApi = ModuleContract.Version,
                after,
                sha256 = ModuleTrustVerifier.ComputeSha256(assembly),
            }));
        File.WriteAllText(
            Path.Combine(module, "provenance.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                moduleId = id,
                assemblies = new[]
                {
                    new
                    {
                        name = Path.GetFileName(assembly),
                        sha256 = ModuleTrustVerifier.ComputeSha256(assembly),
                        kind = "module",
                    },
                },
            }));
        if (addHostOwnedAssembly)
            File.WriteAllBytes(Path.Combine(module, "Re.Module.Contracts.dll"), [0x4d, 0x5a]);
        foreach (var extra in extraFiles ?? [])
        {
            var path = Path.Combine(module, extra.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [0x4d, 0x5a]);
        }

        var archive = Path.Combine(packages, $"{id}-1.0.0.tar.gz");
        ModuleManagementOperations.CreateArchive(archive, stage, id);
        File.WriteAllText(
            Path.Combine(modules, $"{id}.json"),
            JsonSerializer.Serialize(new
            {
                id,
                version = entryVersion,
                kind = "extension",
                displayName = "Acme extension",
                summary = "A test extension.",
                package = new { url = $"packages/{Path.GetFileName(archive)}" },
                dependencies = Array.Empty<object>(),
                minHostApi = ModuleContract.Version,
            }));
        return registry;
    }
}
