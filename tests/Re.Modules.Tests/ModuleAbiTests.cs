using System.Text.Json;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Modules.Tests;

internal sealed class TempTree : IDisposable
{
    public TempTree()
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "re-modules-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathFor(string relative) => Path.Combine(Root, relative);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
                TestDirectory.Delete(Root);
        }
        catch (IOException)
        {
            // A leftover temp directory must not fail a test assertion.
        }
    }
}

/// <summary>The PE reference is the authority: an assembly built against another contract major,
/// or against no contract at all, is refused by name before the loader maps it.</summary>
public sealed class ModuleAbiTests
{
    [Fact]
    public void Inspect_AdmitsTheHostMajor()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("matching/Tiny.dll");
        TinyAssembly.Write(path, new Version(ModuleContract.Version, 7, 3, 1));

        var check = ModuleAbi.Inspect(path);

        check.Admitted.Should().BeTrue();
        check.ActualVersion.Should().Be(new Version(ModuleContract.Version, 7, 3, 1));
        check.Describe("matching").Should().BeNull();
    }

    [Fact]
    public void Inspect_RefusesAnOlderMajorWithTheNamedDiagnostic()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("old/Tiny.dll");
        TinyAssembly.Write(path, new Version(1, 0, 0, 0));

        var check = ModuleAbi.Inspect(path);

        check.Admitted.Should().BeFalse();
        check.Code.Should().Be("MODULE_ABI_MISMATCH");
        check.DiagnosticCode.Should().Be("module.abi-mismatch");
        var text = check.Describe("old-module");
        text.Should().Contain("MODULE_ABI_MISMATCH")
            .And.Contain("module.abi-mismatch")
            .And.Contain("1.0.0.0")
            .And.Contain($"{ModuleContract.Version}.0.0");
    }

    [Fact]
    public void Inspect_RefusesANewerMajor()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("future/Tiny.dll");
        TinyAssembly.Write(path, new Version(ModuleContract.Version + 1, 0, 0, 0));

        var check = ModuleAbi.Inspect(path);

        check.Admitted.Should().BeFalse();
        check.Code.Should().Be("MODULE_ABI_MISMATCH");
        check.Describe("future").Should().Contain($"{ModuleContract.Version + 1}.0.0.0");
    }

    [Fact]
    public void Inspect_RefusesAnAssemblyWithNoContractReference()
    {
        using var tree = new TempTree();
        var path = tree.PathFor("native/Tiny.dll");
        TinyAssembly.Write(path, contractVersion: null);

        var check = ModuleAbi.Inspect(path);

        check.Admitted.Should().BeFalse();
        check.Code.Should().Be("MODULE_ABI_MISMATCH");
        check.Describe("unmanaged").Should().Contain("actual none")
            .And.Contain("no Re.Module.Contracts reference")
            .And.Contain($"major {ModuleContract.Version}");
    }


    [Fact]
    public void InspectDependencies_RefusesAManagedDependencyBuiltAgainstAnotherContract()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("deps");
        Directory.CreateDirectory(directory);
        var entry = Path.Combine(directory, "Entry.dll");
        var dependency = Path.Combine(directory, "Shared.dll");
        TinyAssembly.Write(entry, new Version(ModuleContract.Version, 0, 0, 0));
        TinyAssembly.Write(dependency, new Version(1, 0, 0, 0));

        var errors = ModuleAbi.InspectDependencies(directory, entry);

        errors.Should().ContainSingle();
        errors[0].Path.Should().Be(dependency);
        errors[0].Error.Should().Contain("Re.Module.Contracts")
            .And.Contain("1.0.0.0");
    }

    [Fact]
    public void InspectDependencies_AcceptsAManagedDependencyWithoutAContractReference()
    {
        using var tree = new TempTree();
        var directory = tree.PathFor("helpers");
        Directory.CreateDirectory(directory);
        var entry = Path.Combine(directory, "Entry.dll");
        TinyAssembly.Write(entry, new Version(ModuleContract.Version, 0, 0, 0));
        TinyAssembly.Write(Path.Combine(directory, "Helper.dll"), contractVersion: null);

        ModuleAbi.InspectDependencies(directory, entry).Should().BeEmpty();
    }

    [Fact]
    public void Loader_RefusesAnOldAbiBeforeSnapshottingTheModule()
    {
        if (OperatingSystem.IsWindows())
            return; // Creating a directory symlink needs a privilege the test runner may not have.

        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/old-module");
        Directory.CreateDirectory(moduleDirectory);
        TinyAssembly.Write(Path.Combine(moduleDirectory, "Old.dll"), new Version(1, 0, 0, 0));
        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                id = "old-module",
                version = "1.0.0",
                assembly = "Old.dll",
                entry = "Missing.Entry",
                minHostApi = 1,
            }));

        // Snapshotting this tree would fail. Reaching the ABI error instead proves the entry was
        // rejected before the copy, which is what keeps a 500 MB portable module from stalling
        // every command behind a pointless snapshot.
        Directory.CreateDirectory(tree.PathFor("outside"));
        Directory.CreateSymbolicLink(
            Path.Combine(moduleDirectory, "payload"),
            tree.PathFor("outside"));

        var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"),
            new ModuleServices());

        loaded.Errors.Should().Contain(error =>
            error.Contains("MODULE_ABI_MISMATCH", StringComparison.Ordinal)
            && error.Contains("old-module", StringComparison.Ordinal));
        loaded.Errors.Should().NotContain(error =>
            error.Contains("snapshotted", StringComparison.Ordinal));
    }

    [Fact]
    public void Loader_RefusesAnOldAbiBeforeLoadAndNamesTheDiagnostic()
    {
        using var tree = new TempTree();
        var moduleDirectory = tree.PathFor("modules/old-module");
        Directory.CreateDirectory(moduleDirectory);
        TinyAssembly.Write(Path.Combine(moduleDirectory, "Old.dll"), new Version(1, 0, 0, 0));
        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            JsonSerializer.Serialize(new
            {
                schemaVersion = 5,
                id = "old-module",
                version = "1.0.0",
                assembly = "Old.dll",
                entry = "Missing.Entry",
                minHostApi = 1,
            }));

        var loaded = LauncherModuleLoader.Load(
            tree.PathFor("modules"),
            new ModuleServices());

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("MODULE_ABI_MISMATCH", StringComparison.Ordinal)
            && error.Contains("module.abi-mismatch", StringComparison.Ordinal)
            && error.Contains("old-module", StringComparison.Ordinal));
        loaded.Errors.Should().NotContain(error =>
            error.Contains("constructible", StringComparison.Ordinal));
    }
}
