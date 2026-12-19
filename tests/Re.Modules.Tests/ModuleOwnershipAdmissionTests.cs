using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Abi;
using Re.Module.Sdk;
using Re.Product;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Modules.Tests;

/// <summary>The loader accepts a game-status owner or attachment only when the named plugin was
/// declared by the same module. These fixtures are loaded from this test assembly's own DLL, so
/// the real admission path runs without changing a shipped sample.</summary>
public sealed class ModuleOwnershipAdmissionTests
{
    [Fact]
    public void UndeclaredGameOwnerIsReportedAndKeptGenerationScoped()
    {
        using var tree = new TempTree();

        var loaded = LoadFixture<UndeclaredOwnerFixtureModule>(tree, "ownership-undeclared-owner");

        loaded.Errors.Should().Contain(error =>
            error.Contains("ownership-undeclared-owner", StringComparison.Ordinal)
            && error.Contains("eco:ownership", StringComparison.Ordinal)
            && error.Contains("re.ownership.missing", StringComparison.Ordinal));
        loaded.GameOwners.Should().BeEmpty();
        loaded.Games.Should().ContainSingle().Which.Id.Should().Be("eco:ownership");
        loaded.Modules.Should().ContainSingle();
    }

    [Fact]
    public void UndeclaredAttachmentPluginIsReportedAndDropped()
    {
        using var tree = new TempTree();

        var loaded = LoadFixture<UndeclaredAttachmentFixtureModule>(
            tree, "ownership-undeclared-attachment");

        loaded.Errors.Should().Contain(error =>
            error.Contains("ownership-undeclared-attachment", StringComparison.Ordinal)
            && error.Contains("re.ownership.missing", StringComparison.Ordinal));
        loaded.Attachments.Should().BeEmpty();
        loaded.Modules.Should().ContainSingle();
        loaded.Plugins.Should().ContainSingle();
    }

    [Fact]
    public void DeclaredOwnerAndAttachmentAreAdmitted()
    {
        using var tree = new TempTree();

        var loaded = LoadFixture<ValidOwnerFixtureModule>(tree, "ownership-valid");

        loaded.Errors.Should().BeEmpty(string.Join("; ", loaded.Errors));
        loaded.Games.Should().ContainSingle();
        loaded.GameOwners.Should().ContainKey(loaded.Games[0])
            .WhoseValue.Value.Should().Be("re.ownership.fixture");
        loaded.Attachments.Should().ContainSingle()
            .Which.Plugin.Value.Should().Be("re.ownership.fixture");
    }

    private static LauncherModuleSet LoadFixture<T>(TempTree tree, string moduleId)
        where T : ILauncherModule
    {
        var directory = tree.PathFor("modules/" + moduleId);
        Directory.CreateDirectory(directory);
        var assembly = typeof(T).Assembly;
        File.Copy(
            assembly.Location,
            Path.Combine(directory, Path.GetFileName(assembly.Location)),
            overwrite: true);
        var deps = Path.ChangeExtension(assembly.Location, ".deps.json");
        if (File.Exists(deps))
            File.Copy(deps, Path.Combine(directory, Path.GetFileName(deps)), overwrite: true);
        File.WriteAllText(
            Path.Combine(directory, "module.json"),
            new JsonObject
            {
                ["schemaVersion"] = 5,
                ["id"] = moduleId,
                ["assembly"] = Path.GetFileName(assembly.Location),
                ["minHostApi"] = 5,
                ["entry"] = typeof(T).FullName,
            }.ToJsonString());
        return LauncherModuleLoader.Load(tree.PathFor("modules"), new ModuleServices());
    }
}

public sealed class UndeclaredOwnerFixtureModule : ILauncherModule
{
    public string Id => "ownership-undeclared-owner";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.AddPlugin(new PluginId("re.ownership.fixture"), new FixturePlugin());
        builder.AddGame(new FixtureGame("eco:ownership"), new PluginId("re.ownership.missing"));
    }
}

public sealed class UndeclaredAttachmentFixtureModule : ILauncherModule
{
    public string Id => "ownership-undeclared-attachment";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.AddPlugin(new PluginId("re.ownership.fixture"), new FixturePlugin());
        builder.Attach(new PluginId("re.ownership.missing"), new FixtureAttachment());
    }
}

public sealed class ValidOwnerFixtureModule : ILauncherModule
{
    public string Id => "ownership-valid";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        builder.AddPlugin(new PluginId("re.ownership.fixture"), new FixturePlugin());
        builder.AddGame(new FixtureGame("eco:ownership"), new PluginId("re.ownership.fixture"));
        builder.Attach(new PluginId("re.ownership.fixture"), new FixtureAttachment());
    }
}

internal sealed class FixturePlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) => _ = builder;

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FixtureGame(string id) : IGameStatus
{
    public string Id => id;

    public string DisplayName => id;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(id, id, false, string.Empty, []));
}

internal sealed class FixtureAttachment : IPluginAttachment
{
    public bool IsSuspended { get; private set; }

    public void Suspend() => IsSuspended = true;

    public void Resume() => IsSuspended = false;

    public void Dispose() { }
}
