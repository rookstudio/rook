using FluentAssertions;

namespace Re.Module.Sdk.Tests;

public sealed class ModuleServicesTests
{
    [Fact]
    public void SealedServicesRefuseAReplacementButAllowANewKey()
    {
        var services = new ModuleServices();
        var host = new object();
        services.Provide(host);
        services.Seal();

        services.Provide(new NewService());
        var replace = () => services.Provide(new object());
        replace.Should().Throw<InvalidOperationException>()
            .WithMessage("*host-sealed*");
    }

    [Fact]
    public void StagingForkKeepsHostKeysAndDoesNotLeakNewOnes()
    {
        var services = new ModuleServices();
        var host = new HostService();
        services.Provide(host);
        services.Seal();
        var fork = services.Fork();

        fork.Provide(new StagedService());

        fork.Find<HostService>().Should().BeSameAs(host);
        fork.Find<StagedService>().Should().NotBeNull();
        services.Find<StagedService>().Should().BeNull(
            "package validation must not mutate the live composition");
        services.Find<HostService>().Should().BeSameAs(host);
    }

    private sealed class NewService;

    private sealed class HostService;

    private sealed class StagedService;
}
