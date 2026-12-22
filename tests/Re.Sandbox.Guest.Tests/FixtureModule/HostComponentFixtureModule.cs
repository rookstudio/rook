using Re.Abi;
using Re.Module.Sdk;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A host-trusted package component fixture: it contributes one plugin and one account
/// provider, matching a game-specific package component with a trusted host provider.</summary>
public sealed class HostComponentFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-host-component";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlugin(new PluginId("fixture.host-component"), new HostComponentPlugin());
        builder.AddAccountProvider(new FixtureAccountProvider());
    }
}

internal sealed class HostComponentPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
