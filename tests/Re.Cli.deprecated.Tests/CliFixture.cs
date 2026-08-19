using Re.Abi;
using Re.Contracts.Games;
using Re.Host;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>Fixture plugins and helpers for CLI tests.</summary>
public static class CliFixture
{
    /// <summary>Builds a live PluginHost over in-memory services with the given plugins already
    /// registered and activated.</summary>
    public static async Task<PluginHost> BuildHostAsync(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
        => await BuildHostCoreAsync(plugins, build: true);

    /// <summary>Creates a PluginHost with the given plugins registered but NOT built — the caller
    /// (CliApp) drives the build after adding the built-in CLI plugin, so the CLI commands land in
    /// the registry. Use for CLI end-to-end tests.</summary>
    public static PluginHost NewHost(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
        => BuildHostCoreAsync(plugins, build: false).GetAwaiter().GetResult();

    private static async Task<PluginHost> BuildHostCoreAsync(
        (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins, bool build)
    {
        var host = new PluginHost(new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            host.AddPlugin(id, plugin, trust);
        if (build)
            await host.BuildAsync();
        return host;
    }

    /// <summary>A game plugin that declares <c>re.games/definitions</c> and contributes a
    /// <see cref="GameDefinition"/> for <see cref="GameId"/>.</summary>
    public sealed class GamePlugin(GameId id, string displayName) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<GameDefinition>(GameExtensionPoints.Definitions, new ExtensionPointPolicy());
            builder.Contribute<GameDefinition>(GameExtensionPoints.Definitions, new GameDefinition(id, displayName));
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>A bare plugin with no contributions — the "registered but defines no game" case.</summary>
    public sealed class EmptyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}