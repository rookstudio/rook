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

    private sealed class NewService;
}
