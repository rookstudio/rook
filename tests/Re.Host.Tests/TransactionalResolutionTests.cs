using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>Resolution is transactional per plugin: one module's configure or import failure
/// withdraws its whole declaration set and cannot poison a healthy sibling.</summary>
public class TransactionalResolutionTests
{
    public interface IMissingService
    {
    }

    private sealed class ThrowingConfigurer : TestPlugin
    {
        public static readonly PluginId Id = new("test.throws-configure");

        public override void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
            builder.Contribute<IFoo>(Points.Foo, new Foo());
            throw new InvalidOperationException("configure exploded");
        }
    }

    private sealed class OnlyFailedDeclarer : TestPlugin
    {
        public static readonly PluginId Id = new("test.only-failed-declarer");

        public override void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
            throw new InvalidOperationException("declaration only");
        }
    }

    private sealed class DeclaresAndContributes : TestPlugin
    {
        public static readonly PluginId Id = new("test.healthy-declares");

        public override void Configure(IPluginBuilder builder)
        {
            builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
            builder.Contribute<IFoo>(Points.Foo, new Foo());
        }
    }

    private sealed class MissingImportContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.missing-import");

        public override void Configure(IPluginBuilder builder)
        {
            builder.Import<IService>(ImportPolicy.Required);
            builder.Contribute<IFoo>(Points.Foo, new Foo());
        }
    }

    private sealed class Importer : TestPlugin
    {
        public static readonly PluginId Id = new("test.importer-first");
        public IImport<IService>? Import;

        public override void Configure(IPluginBuilder builder)
            => Import = builder.Import<IService>(ImportPolicy.Required);
    }

    private sealed class Exporter : TestPlugin
    {
        public static readonly PluginId Id = new("test.exporter-second");

        public override void Configure(IPluginBuilder builder)
            => builder.Export<IService>(_ => new Service());
    }

    private sealed class BrokenExporter : TestPlugin
    {
        public static readonly PluginId Id = new("test.broken-exporter");

        public override void Configure(IPluginBuilder builder)
        {
            builder.Export<IService>(_ => new Service());
            builder.Import<IMissingService>(ImportPolicy.Required);
        }
    }

    [Fact]
    public async Task ConfigureFailure_WithdrawsOnlyThatPluginsDeclarations()
    {
        var host = await HostWith(
            (ThrowingConfigurer.Id, new ThrowingConfigurer(), TrustLevel.Trusted),
            (DeclaresAndContributes.Id, new DeclaresAndContributes(), TrustLevel.Trusted));

        host.State(ThrowingConfigurer.Id).Should().Be(PluginState.Failed);
        host.State(DeclaresAndContributes.Id).Should().Be(PluginState.Active);
        host.Diagnostics(ThrowingConfigurer.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Misconfigured
                                   && s.Reason!.Contains("configure exploded"));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().ContainSingle();
        point.Contributions[0].Source.Should().Be(DeclaresAndContributes.Id);
    }

    [Fact]
    public async Task ConfigureFailure_DoesNotLeaveItsDeclaredPointBehind()
    {
        var host = await HostWith((OnlyFailedDeclarer.Id, new OnlyFailedDeclarer(), TrustLevel.Trusted));

        host.TryExtensionPoint<IFoo>(Points.Foo, out _).Should().BeFalse();
    }

    [Fact]
    public async Task MissingRequiredImport_WithdrawsContributions()
    {
        var host = await HostWith(
            (DeclaresAndContributes.Id, new DeclaresAndContributes(), TrustLevel.Trusted),
            (MissingImportContributor.Id, new MissingImportContributor(), TrustLevel.Trusted));

        host.State(MissingImportContributor.Id).Should().Be(PluginState.Failed);
        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().ContainSingle()
            .Which.Source.Should().Be(DeclaresAndContributes.Id);
    }

    [Fact]
    public async Task ImporterBeforeExporter_ResolvesRegardlessOfRegistrationOrder()
    {
        var importer = new Importer();
        var host = await HostWith(
            (Importer.Id, importer, TrustLevel.Trusted),
            (Exporter.Id, new Exporter(), TrustLevel.Trusted));

        host.State(Importer.Id).Should().Be(PluginState.Active);
        importer.Import!.IsAvailable.Should().BeTrue();
        importer.Import.Value.Should().BeOfType<Service>();
    }

    [Fact]
    public async Task FailedExporter_CascadesToDependants()
    {
        var importer = new Importer();
        var host = await HostWith(
            (BrokenExporter.Id, new BrokenExporter(), TrustLevel.Trusted),
            (Importer.Id, importer, TrustLevel.Trusted));

        host.State(BrokenExporter.Id).Should().Be(PluginState.Failed);
        host.State(Importer.Id).Should().Be(PluginState.Failed);
        importer.Import!.IsAvailable.Should().BeFalse();
    }

    private static async Task<Re.Host.PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            host.AddPlugin(id, plugin, trust);
        await host.BuildAsync();
        return host;
    }
}
