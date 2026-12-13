using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public sealed class ExtensionPointTypeTests
{
    private interface IBar
    {
    }

    private sealed class Bar : IBar
    {
    }

    private sealed class DeclaresMany : TestPlugin
    {
        public static readonly PluginId Id = new("test.declares-many");

        public override void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint<IFoo>(
                Points.Foo,
                new ExtensionPointPolicy(
                    Cardinality.Many,
                    MinimumTrust: TrustLevel.Signed,
                    Wire: WireMode.InProcessOnly));
    }

    private sealed class WrongType : TestPlugin
    {
        public static readonly PluginId Id = new("test.wrong-type");

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute<IBar>(Points.Foo, new Bar());
    }

    private sealed class ValidFoo : TestPlugin
    {
        public static readonly PluginId Id = new("test.valid-foo");

        public override void Configure(IPluginBuilder builder) =>
            builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task WrongContributionType_IsDiagnosedWithoutRollingBackThePoint()
    {
        var host = await HostWith(
            (DeclaresMany.Id, new DeclaresMany(), TrustLevel.Signed),
            (ValidFoo.Id, new ValidFoo(), TrustLevel.Signed),
            (WrongType.Id, new WrongType(), TrustLevel.Signed));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().ContainSingle();
        point.Status.Should().Be(ExtensionPointStatus.Misconfigured);
        host.State(WrongType.Id).Should().Be(PluginState.Active);
        host.Diagnostics(WrongType.Id).Should().Contain(status =>
            status.Verdict == ContributionVerdict.Misconfigured
            && status.ReasonCode == "type-mismatch");
    }

    [Fact]
    public async Task ManyPointKeepsTheHonoredContributionWhenOneCandidateIsDeniedByTrust()
    {
        var host = await HostWith(
            (DeclaresMany.Id, new DeclaresMany(), TrustLevel.Signed),
            (ValidFoo.Id, new ValidFoo(), TrustLevel.Signed),
            (new PluginId("test.unsigned-foo"), new ValidFoo(), TrustLevel.Unsigned));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().ContainSingle();
        point.Status.Should().Be(ExtensionPointStatus.DeniedByTrust);
        host.Diagnostics(new PluginId("test.unsigned-foo")).Should().Contain(status =>
            status.Verdict == ContributionVerdict.DeniedByTrust);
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
