using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public sealed class PluginRegistrationTests
{
    [Fact]
    public void DuplicatePluginIdsAreRefused()
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        var id = new PluginId("test.duplicate");
        host.AddPlugin(id, new EmptyPlugin(), TrustLevel.Trusted);

        var add = () => host.AddPlugin(id, new EmptyPlugin(), TrustLevel.Trusted);

        add.Should().Throw<InvalidOperationException>().WithMessage("*already registered*");
        host.InstalledPlugins.Should().ContainSingle().Which.Id.Should().Be(id);
    }

    private sealed class EmptyPlugin : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
        {
        }
    }
}
