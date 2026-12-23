using FluentAssertions;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Modules.Tests;

public sealed class SurfaceRegistryTests
{
    [Fact]
    public void Admitted_module_commits_provider_with_admitted_owner_and_unload_withdraws_it()
    {
        using var tree = new TempTree();
        WriteModule(tree, "surface-sample", typeof(SurfaceProviderModule));
        var services = new ModuleServices();
        services.Require<IModuleSurfaceRegistry>().Snapshot().Should().BeEmpty();

        using (var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services))
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            loaded.Modules.Should().ContainSingle().Which.Module.Id.Should().Be("surface-sample");
            var registry = services.Require<IModuleSurfaceRegistry>();
            var registration = registry.Snapshot().Should().ContainSingle().Subject;
            registration.Owner.Should().Be("surface-sample");
            registration.CanOrganizeCatalog.Should().BeFalse();
            registration.Provider.Should().BeAssignableTo<IModuleSurfaceProvider>();
            registration.Provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult().Id
                .Should().Be("surface-sample.catalog");
        }

        services.Require<IModuleSurfaceRegistry>().Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Absent_module_generation_still_seeds_an_empty_surface_registry()
    {
        using var tree = new TempTree();
        Directory.CreateDirectory(tree.PathFor("modules"));
        var services = new ModuleServices();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().BeEmpty();
        services.Require<IModuleSurfaceRegistry>().Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Seeded_registry_is_reused_and_not_replaced_by_the_staged_wrapper()
    {
        using var tree = new TempTree();
        WriteModule(tree, "surface-sample", typeof(SurfaceProviderModule));
        var services = new ModuleServices();
        var existing = new ModuleSurfaceRegistry();
        services.Provide<IModuleSurfaceRegistry>(existing);

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        services.Require<IModuleSurfaceRegistry>().Should().BeSameAs(existing);
        existing.Snapshot().Should().ContainSingle().Which.Owner.Should().Be("surface-sample");
    }

    [Fact]
    public void Rejected_module_leaves_no_surface_provider_in_the_live_registry()
    {
        using var tree = new TempTree();
        WriteModule(tree, "surface-rejected", typeof(RejectedSurfaceModule));
        var services = new ModuleServices();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("registration failed", StringComparison.Ordinal));
        services.Require<IModuleSurfaceRegistry>().Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Module_cannot_register_a_surface_provider_for_another_owner()
    {
        using var tree = new TempTree();
        WriteModule(tree, "surface-wrong-owner", typeof(WrongOwnerSurfaceModule));
        var services = new ModuleServices();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Modules.Should().BeEmpty();
        loaded.Errors.Should().Contain(error =>
            error.Contains("cannot register a surface provider for owner", StringComparison.Ordinal));
        services.Require<IModuleSurfaceRegistry>().Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void Organizer_metadata_stamps_catalog_role_for_one_admitted_organizer()
    {
        using var tree = new TempTree();
        WriteModule(
            tree,
            "surface-organizer",
            typeof(SurfaceOrganizerModule),
            capabilities: ["library:catalog", "library:organize"],
            commandRoots: ["library"]);
        var services = new ModuleServices();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Warnings.Should().NotContain(warning =>
            warning.Contains("organizer role is ambiguous", StringComparison.Ordinal));
        var registration = services.Require<IModuleSurfaceRegistry>()
            .Snapshot().Should().ContainSingle().Subject;
        registration.Owner.Should().Be("surface-organizer");
        registration.CanOrganizeCatalog.Should().BeTrue();
    }

    [Fact]
    public void Organizer_role_requires_both_capabilities_command_root_and_runtime_group()
    {
        using var missingCapabilityTree = new TempTree();
        WriteModule(
            missingCapabilityTree,
            "surface-incomplete-organizer",
            typeof(SurfaceIncompleteOrganizerModule),
            capabilities: ["library:catalog"],
            commandRoots: ["library"]);
        var missingCapabilityServices = new ModuleServices();
        using (var loaded = LauncherModuleLoader.Load(
            missingCapabilityTree.PathFor("modules"), missingCapabilityServices))
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            missingCapabilityServices.Require<IModuleSurfaceRegistry>()
                .Snapshot().Should().ContainSingle().Which.CanOrganizeCatalog.Should().BeFalse();
        }

        using var missingRootTree = new TempTree();
        WriteModule(
            missingRootTree,
            "surface-incomplete-organizer",
            typeof(SurfaceIncompleteOrganizerModule),
            capabilities: ["library:catalog", "library:organize"]);
        var missingRootServices = new ModuleServices();
        using (var loaded = LauncherModuleLoader.Load(
            missingRootTree.PathFor("modules"), missingRootServices))
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            missingRootServices.Require<IModuleSurfaceRegistry>()
                .Snapshot().Should().ContainSingle().Which.CanOrganizeCatalog.Should().BeFalse();
        }

        using var rootlessTree = new TempTree();
        WriteModule(
            rootlessTree,
            "surface-rootless-organizer",
            typeof(SurfaceRootlessOrganizerModule),
            capabilities: ["library:catalog", "library:organize"],
            commandRoots: ["library"]);
        var rootlessServices = new ModuleServices();
        using (var loaded = LauncherModuleLoader.Load(
            rootlessTree.PathFor("modules"), rootlessServices))
        {
            loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
            rootlessServices.Require<IModuleSurfaceRegistry>()
                .Snapshot().Should().ContainSingle().Which.CanOrganizeCatalog.Should().BeFalse();
        }
    }

    [Fact]
    public void Two_admitted_organizers_receive_no_catalog_role()
    {
        using var tree = new TempTree();
        WriteModule(
            tree,
            "surface-organizer",
            typeof(SurfaceOrganizerModule),
            capabilities: ["library:catalog", "library:organize"],
            commandRoots: ["library"]);
        WriteModule(
            tree,
            "surface-second-organizer",
            typeof(SurfaceSecondOrganizerModule),
            capabilities: ["library:catalog", "library:organize"],
            commandRoots: ["library"]);
        var services = new ModuleServices();

        using var loaded = LauncherModuleLoader.Load(tree.PathFor("modules"), services);

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Warnings.Should().Contain(warning =>
            warning.Contains("Catalog organizer role is ambiguous", StringComparison.Ordinal));
        var registrations = services.Require<IModuleSurfaceRegistry>().Snapshot();
        registrations.Should().HaveCount(2);
        registrations.Should().OnlyContain(entry => !entry.CanOrganizeCatalog);
    }

    private static void WriteModule(
        TempTree tree,
        string id,
        Type entry,
        IReadOnlyList<string>? capabilities = null,
        IReadOnlyList<string>? commandRoots = null)
    {
        var directory = tree.PathFor($"modules/{id}");
        Directory.CreateDirectory(directory);
        var assembly = entry.Assembly;
        File.Copy(
            assembly.Location,
            Path.Combine(directory, Path.GetFileName(assembly.Location)),
            overwrite: true);
        var deps = Path.ChangeExtension(assembly.Location, ".deps.json");
        if (File.Exists(deps))
        {
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
        }
        var capabilitiesJson = capabilities is null
            ? string.Empty
            : ",\n  \"capabilities\": ["
                + string.Join(", ", capabilities.Select(value => $"\"{value}\""))
                + "]";
        var commandRootsJson = commandRoots is null
            ? string.Empty
            : ",\n  \"contributes\": {\"commandRoots\": ["
                + string.Join(", ", commandRoots.Select(value => $"\"{value}\""))
                + "]}";
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            $$"""
            {
              "schemaVersion": 5,
              "id": "{{id}}",
              "assembly": "{{Path.GetFileName(assembly.Location)}}",
              "entry": "{{entry.FullName}}",
              "minHostApi": 5{{capabilitiesJson}}{{commandRootsJson}}
            }
            """);
    }
}

public sealed class SurfaceProviderModule : ILauncherModule
{
    public string Id => "surface-sample";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        var registry = builder.Services.Find<IModuleSurfaceRegistry>();
        registry?.Register(new StaticSurfaceProvider("surface-sample.catalog"));
    }
}

public sealed class RejectedSurfaceModule : ILauncherModule
{
    public string Id => "surface-rejected";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-rejected.catalog"));
        throw new InvalidOperationException("registration failed after surface");
    }
}

public sealed class WrongOwnerSurfaceModule : ILauncherModule
{
    public string Id => "surface-wrong-owner";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-wrong-owner.catalog"),
            "library");
    }
}

public sealed class SurfaceOrganizerModule : ILauncherModule
{
    public string Id => "surface-organizer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("library", "Fixture library surface", 35),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-organizer.catalog"));
    }
}

public sealed class SurfaceSecondOrganizerModule : ILauncherModule
{
    public string Id => "surface-second-organizer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("library", "Second fixture library surface", 35),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-second-organizer.catalog"));
    }
}

public sealed class SurfaceIncompleteOrganizerModule : ILauncherModule
{
    public string Id => "surface-incomplete-organizer";

    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("library", "Incomplete fixture library surface", 35),
    ];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-incomplete-organizer.catalog"));
    }
}

public sealed class SurfaceRootlessOrganizerModule : ILauncherModule
{
    public string Id => "surface-rootless-organizer";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.Services.Find<IModuleSurfaceRegistry>()?.Register(
            new StaticSurfaceProvider("surface-rootless-organizer.catalog"));
    }
}

internal sealed class StaticSurfaceProvider(string id) : IModuleSurfaceProvider
{
    public Task<ModuleSurface> ReadAsync(CancellationToken ct) =>
        Task.FromResult(new ModuleSurface(id, "Sample", []));

    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct) =>
        throw new NotSupportedException("read-only");
}
