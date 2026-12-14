using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The lightweight plugin container resolves exports with the same precedence and
/// lifetime semantics the previous per-plugin DI provider supplied, without building a
/// ServiceProvider for plugins that declare no services.</summary>
public sealed class PluginHostHotPathTests
{
    public interface IExportedService
    {
        int Id { get; }

        IServiceProvider Provider { get; }
    }

    private sealed class ExportedService(int id, IServiceProvider provider) : IExportedService
    {
        public int Id { get; } = id;

        public IServiceProvider Provider { get; } = provider;
    }

    private sealed class ExportingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.export-container");

        public IServiceProvider? Services;
        public IExportedService? First;
        public IExportedService? Second;
        public IReadOnlyList<IExportedService> All = [];
        public List<IServiceProvider> FactoryProviders { get; } = [];

        public override void Configure(IPluginBuilder builder)
        {
            builder.Export<IExportedService>(services =>
            {
                FactoryProviders.Add(services);
                return new ExportedService(1, services);
            });
            builder.Export<IExportedService>(services =>
            {
                FactoryProviders.Add(services);
                return new ExportedService(2, services);
            });
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Services = context.Services;
            First = (IExportedService?)context.Services.GetService(typeof(IExportedService));
            Second = (IExportedService?)context.Services.GetService(typeof(IExportedService));
            All = ((IEnumerable<IExportedService>?)context.Services.GetService(
                typeof(IEnumerable<IExportedService>)) ?? Array.Empty<IExportedService>()).ToList();
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.empty-container");

        public IServiceProvider? Services;
        public object? Resolved;
        public object? Enumerated;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Services = context.Services;
            Resolved = context.Services.GetService(typeof(IExportedService));
            Enumerated = context.Services.GetService(typeof(IEnumerable<IExportedService>));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PluginContainerResolvesTransientExportsLastWinsAndPassesItselfToFactories()
    {
        var plugin = new ExportingPlugin();
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(ExportingPlugin.Id, plugin, TrustLevel.Trusted);

        await host.BuildAsync();

        plugin.Services.Should().NotBeNull();
        plugin.First.Should().BeOfType<ExportedService>().Which.Id.Should().Be(2,
            "the last registered export wins a single-type resolution");
        plugin.Second.Should().NotBeSameAs(plugin.First, "an export factory is transient");
        plugin.First!.Provider.Should().BeSameAs(plugin.Services,
            "the factory receives the owner container");
        plugin.All.Select(service => service.Id).Should().Equal([1, 2],
            "multiple exports remain enumerable in registration order");
        plugin.All.Should().OnlyContain(service =>
            ReferenceEquals(service.Provider, plugin.Services));
    }

    [Fact]
    public async Task EmptyPluginContainerResolvesNothing()
    {
        var plugin = new EmptyPlugin();
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(EmptyPlugin.Id, plugin, TrustLevel.Trusted);

        await host.BuildAsync();

        plugin.Services.Should().NotBeNull();
        plugin.Resolved.Should().BeNull();
        ((IEnumerable<IExportedService>)plugin.Enumerated!).Should().BeEmpty();
    }
}
