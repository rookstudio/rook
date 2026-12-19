using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Modules;
using Re.Sample.ExternalModule;

namespace Re.Module.Sdk.Tests;

/// <summary>Dependency admission is shared by the loader and the non-executing package verifier:
/// an unsatisfied <c>after</c> is an error, and the module is not loaded.</summary>
public sealed class ModuleLoaderDependencyTests
{
    [Fact]
    public void UnsatisfiedAfterIsReportedAndTheModuleIsSkipped()
    {
        const string missing = "not-installed-base";
        using var package = new TemporaryModule(missing);

        var loaded = LauncherModuleLoader.Load(package.Root, new ModuleServices());

        loaded.Errors.Should().Contain(error =>
            error.Contains($"requires '{missing}'", StringComparison.Ordinal));
        loaded.Modules.Should().BeEmpty();
        loaded.Plugins.Should().BeEmpty();
    }

    [Fact]
    public void AvailableDependencySatisfiesAfterAndTrustMapsToUnsigned()
    {
        const string dependency = "bundled-base";
        using var package = new TemporaryModule(dependency);

        var loaded = LauncherModuleLoader.Load(
            package.Root,
            new ModuleServices(),
            availableModuleIds: new HashSet<string> { dependency });

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle()
            .Which.Module.Id.Should().Be("external-sample");
        var plugin = loaded.Plugins.Should().ContainSingle().Subject;
        loaded.VerificationOf(plugin.Id).Should().Be(ModuleVerification.Unsigned);
        loaded.TrustLevelOf(plugin.Id).Should().Be(TrustLevel.Unsigned);
    }

    [Fact]
    public void LoadedAssemblyRunsFromAPrivateSnapshotNotTheMutableInstallPath()
    {
        using var package = new TemporaryModule(null);
        var loaded = LauncherModuleLoader.Load(package.Root, new ModuleServices());
        try
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            var module = loaded.Modules.Should().ContainSingle().Subject.Module;
            var location = Path.GetFullPath(module.GetType().Assembly.Location);
            location.Should().NotStartWith(
                Path.GetFullPath(package.ModuleDirectory) + Path.DirectorySeparatorChar,
                "the loader must execute the verified snapshot, not the mutable install tree");

            // Corrupting the install copy after admission cannot change the snapshot that runs.
            File.WriteAllBytes(
                Path.Combine(package.ModuleDirectory, "Re.Sample.ExternalModule.dll"),
                [0x4d, 0x5a]);
            module.GetType().Assembly.GetName().Name.Should().Be("Re.Sample.ExternalModule");
            File.Exists(location).Should().BeTrue();
        }
        finally
        {
            loaded.Dispose();
        }
    }

    [Fact]
    public void PackageVerificationReportsAnUnsatisfiedDependencyWithoutLoadingCode()
    {
        const string missing = "missing-base";
        using var package = new TemporaryModule(missing);

        var verification = ModuleTrustAudit.VerifyPackage(
            package.ModuleDirectory,
            availableModuleIds: new HashSet<string> { "external-sample" });

        verification.Valid.Should().BeFalse();
        verification.Error.Should().Contain($"requires '{missing}'");
        verification.Dependencies.Should().Equal(missing);
        verification.Verification.Should().Be(ModuleVerification.Unsigned);
    }

    [Fact]
    public void PackageVerificationAcceptsAnInstalledDependency()
    {
        const string dependency = "installed-base";
        using var package = new TemporaryModule(dependency);

        var verification = ModuleTrustAudit.VerifyPackage(
            package.ModuleDirectory,
            availableModuleIds: new HashSet<string> { dependency });

        verification.Valid.Should().BeTrue(verification.Error);
        verification.Id.Should().Be("external-sample");
        verification.Dependencies.Should().Equal(dependency);
        verification.Sha256.Should().HaveLength(64);
    }

    [Fact]
    public void DependentsReportsInstalledModulesThatRequireTheTarget()
    {
        var basePath = Path.Combine(
            Path.GetTempPath(),
            "re-sdk-dependency-tests",
            Guid.NewGuid().ToString("n"));
        var root = Path.Combine(basePath, "modules");
        try
        {
            WriteManifest(Path.Combine(root, "base"), "base", after: null);
            WriteManifest(Path.Combine(root, "needs-base"), "needs-base", after: "base");
            WriteManifest(Path.Combine(root, "independent"), "independent", after: null);

            var dependents = ModuleTrustAudit.Dependents("base", [root]);

            dependents.Should().Equal("needs-base");
        }
        finally
        {
            if (Directory.Exists(basePath))
                TestDirectory.Delete(basePath);
        }
    }

    private static void WriteManifest(string directory, string id, string? after)
    {
        Directory.CreateDirectory(directory);
        var afterField = after is null ? string.Empty : $",\n  \"after\": [\"{after}\"]";
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            $$"""
            {
              "schemaVersion": 5,
              "packageFormat": 2,
              "id": "{{id}}",
              "assembly": "{{id}}.dll",
              "entry": "Example.Module"{{afterField}}
            }
            """);
    }

    private sealed class TemporaryModule : IDisposable
    {
        public TemporaryModule(string? after)
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "re-sdk-dependency-tests",
                Guid.NewGuid().ToString("n"));
            Root = Path.Combine(Base, "modules");
            ModuleDirectory = Path.Combine(Root, "external-sample");
            Directory.CreateDirectory(ModuleDirectory);

            var source = Path.GetDirectoryName(typeof(ExternalModule).Assembly.Location)!;
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(ModuleDirectory, Path.GetFileName(file)));

            var afterField = after is null ? string.Empty : $",\n  \"after\": [\"{after}\"]";
            File.WriteAllText(
                Path.Combine(ModuleDirectory, "module.json"),
                $$"""
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "id": "external-sample",
                  "assembly": "Re.Sample.ExternalModule.dll",
                  "entry": "Re.Sample.ExternalModule.ExternalModule"{{afterField}}
                }
                """);
        }

        public string Base { get; }

        public string Root { get; }

        public string ModuleDirectory { get; }

        public void Dispose()
        {
            if (Directory.Exists(Base))
                TestDirectory.Delete(Base);
        }
    }
}
