using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Cli.Tests;

/// <summary>A dependency-free fixture module used by signed-index install tests. It contributes no
/// plugin, so loading it proves the staging/dependency path without starting product services.</summary>
public sealed class IndexCoreModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "index-core";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
    }
}

/// <summary>The dependent fixture module. Its manifest also contains an <c>after</c> edge, so the
/// real loader orders it after the core package while the signed index carries its version range.</summary>
public sealed class IndexAppModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "index-app";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
    }
}
