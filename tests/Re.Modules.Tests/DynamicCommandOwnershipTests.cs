using FluentAssertions;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Sample.DynamicModule;

namespace Re.Modules.Tests;

/// <summary>A dynamic command source is admitted only when the verified module that contributed it
/// declared that command root in its groups, and only one module may own a root in one generation.
/// The tests load the fixture through the real loader, including rollback and a fresh generation.</summary>
public sealed class DynamicCommandOwnershipTests
{
    [Fact]
    public void AuthorizedSourceIsGrantedToTheDeclaringModule()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Modules.Should().ContainSingle();
        loaded.AdmittedDynamicSources.Should().ContainSingle().Which.Id.Should().Be("dyn.authorized");
        services.Require<DynamicCommandSourceRegistry>().Sources.Should().ContainSingle();
    }

    [Fact]
    public void SourceOutsideTheModulesDeclaredGroupsIsRefused()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-unowned", "dynamic-unowned", typeof(UnauthorizedDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("outside its command groups", StringComparison.Ordinal));
        services.Require<DynamicCommandSourceRegistry>().Sources.Should().BeEmpty();
        loaded.AdmittedDynamicSources.Should().BeEmpty();
    }

    [Fact]
    public void ASecondModuleCannotClaimAnOwnedRoot()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        WriteModule(tree, "b-competing", "dynamic-competing", typeof(CompetingDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().ContainSingle()
            .Which.Module.Id.Should().Be("dynamic-authorized");
        loaded.Errors.Should().Contain(error =>
            error.Contains("already owns", StringComparison.Ordinal)
            && error.Contains("dynamic-competing", StringComparison.Ordinal));
        loaded.AdmittedDynamicSources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
        services.Require<DynamicCommandSourceRegistry>().Sources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
    }

    [Fact]
    public void ReplacingAnotherModulesSourceIsRefusedAndTheOriginalIsRestored()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        WriteModule(tree, "b-takeover", "dynamic-takeover", typeof(TakingOverDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().ContainSingle()
            .Which.Module.Id.Should().Be("dynamic-authorized");
        loaded.Errors.Should().Contain(error =>
            error.Contains("removes another module's dynamic command source", StringComparison.Ordinal));
        var registry = services.Require<DynamicCommandSourceRegistry>();
        registry.Sources.Should().ContainSingle().Which.Id.Should().Be("dyn.authorized");
        loaded.AdmittedDynamicSources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
    }

    [Fact]
    public void AThrowingTakeoverStillRestoresTheVictimsSource()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        WriteModule(tree, "b-throwing", "dynamic-throwing-takeover", typeof(ThrowingTakeoverDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().ContainSingle()
            .Which.Module.Id.Should().Be("dynamic-authorized");
        loaded.Errors.Should().Contain(error =>
            error.Contains("registration failed", StringComparison.Ordinal));
        services.Require<DynamicCommandSourceRegistry>().Sources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
        loaded.AdmittedDynamicSources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
    }

    [Fact]
    public void FailedRegistrationReleasesTheRootForALaterModule()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-throwing", "dynamic-throwing", typeof(ThrowingDynamicModule));
        var services = Services();

        using (var rejected = LauncherModuleLoader.Load(tree.PathFor("modules"), services))
        {
            rejected.Modules.Should().BeEmpty();
            rejected.Errors.Should().Contain(error =>
                error.Contains("registration failed", StringComparison.Ordinal));
            rejected.AdmittedDynamicSources.Should().BeEmpty();
            services.Require<DynamicCommandSourceRegistry>().Sources.Should().BeEmpty();
        }

        using var secondTree = new TempTree();
        WriteModule(secondTree, "b-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));

        using var loaded = LauncherModuleLoader.Load(secondTree.PathFor("modules"), services);
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.AdmittedDynamicSources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
    }

    [Fact]
    public void UnloadRevokesTheSourceAndAFreshGenerationCanReuseTheRoot()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        var services = Services();

        using (var first = LauncherModuleLoader.Load(tree.PathFor("modules"), services))
        {
            first.AdmittedDynamicSources.Should().ContainSingle();
            first.Unload().Should().BeTrue();
            first.AdmittedDynamicSources.Should().BeEmpty();
            services.Require<DynamicCommandSourceRegistry>().Sources.Should().BeEmpty();
        }

        using var reloaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);
        reloaded.Errors.Should().BeEmpty(string.Join("; ", reloaded.Errors));
        reloaded.AdmittedDynamicSources.Should().ContainSingle()
            .Which.Id.Should().Be("dyn.authorized");
    }

    [Fact]
    public void MutatingTheRootAfterTheGrantWithdrawsAdmission()
    {
        using var tree = new TempTree();
        WriteModule(tree, "a-authorized", "dynamic-authorized", typeof(AuthorizedDynamicModule));
        var services = Services();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);
        var source = loaded.AdmittedDynamicSources.Should().ContainSingle().Subject;
        var root = source.GetType().GetProperty("CommandRoot")!;

        root.SetValue(source, "other");
        loaded.AdmittedDynamicSources.Should().BeEmpty(
            "the grant names the root the loader issued, not whatever the source reports later");

        root.SetValue(source, "dyn");
        loaded.AdmittedDynamicSources.Should().ContainSingle();
    }

    [Fact]
    public void ARetainedServiceBagDoesNotExposeUnfilteredSettings()
    {
        using var tree = new TempTree();
        WriteModule(
            tree,
            "a-probe",
            "settings-probe",
            typeof(SettingsProbeModule),
            ["RL_ALLOWED"]);
        var services = Services();
        services.Provide(new ModuleOptions(
            false,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["RL_ALLOWED"] = "allowed",
                ["RL_SECRET"] = "must-not-leak",
            }));

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);
        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        var module = loaded.Modules.Should().ContainSingle().Subject.Module;
        var keys = (IReadOnlyList<string>)module.GetType()
            .GetMethod("ReadBagKeys")!
            .Invoke(module, null)!;

        keys.Should().BeEmpty(
            "the bag a module retained must not expose the host's unfiltered options");
    }

    private static ModuleServices Services()
    {
        var services = new ModuleServices();
        services.Provide(new DynamicCommandSourceRegistry());
        return services;
    }

    private static void WriteModule(
        TempTree tree,
        string directory,
        string id,
        Type entry,
        IReadOnlyList<string>? settings = null)
    {
        var moduleDirectory = tree.PathFor($"modules/{directory}");
        Directory.CreateDirectory(moduleDirectory);
        var sample = Path.GetDirectoryName(typeof(AuthorizedDynamicModule).Assembly.Location)!;
        foreach (var file in Directory.GetFiles(sample))
        {
            File.Copy(
                file,
                Path.Combine(moduleDirectory, Path.GetFileName(file)),
                overwrite: true);
        }
        var settingsJson = settings is null
            ? string.Empty
            : ",\n  \"settings\": ["
                + string.Join(", ", settings.Select(name => $"\"{name}\""))
                + "]";
        File.WriteAllText(
            Path.Combine(moduleDirectory, "module.json"),
            $$"""
            {
              "schemaVersion": 1,
              "id": "{{id}}",
              "assembly": "Re.Sample.DynamicModule.dll",
              "entry": "{{entry.FullName}}"{{settingsJson}}
            }
            """);
    }
}
