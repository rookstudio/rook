using FluentAssertions;
using Re.Application.Product;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class GameInstanceResolverTests
{
    [Fact]
    public void SelectedInstanceWinsOverSingleAndExplicitRequestWinsOverSelected()
    {
        var status = Status("selected", Instance("selected"), Instance("other"));

        GameInstanceResolver.ResolveDefault(status).Should().Be("selected");
        GameInstanceResolver.Resolve(status, null).Should().Be("selected");
        GameInstanceResolver.Resolve(status, "explicit").Should().Be("explicit");
        GameInstanceResolver.Resolve(status, "  ").Should().Be("selected");
    }

    [Fact]
    public void SingleInstanceResolvesWhenNothingIsSelected()
    {
        var status = Status(null, Instance("only"));

        GameInstanceResolver.ResolveDefault(status).Should().Be("only");
        GameInstanceResolver.Resolve(status, null).Should().Be("only");
    }

    [Fact]
    public void NoInstancesResolveToTheSharedSingleInstallId()
    {
        var status = Status(null);

        GameInstanceResolver.ResolveDefault(status).Should().Be(ContentInstanceIds.Single);
        GameInstanceResolver.Resolve(status, null).Should().Be(ContentInstanceIds.Single);
    }

    [Fact]
    public void MultipleInstancesWithoutSelectionAreAmbiguous()
    {
        var status = Status(null, Instance("one"), Instance("two"));

        GameInstanceResolver.ResolveDefault(status).Should().BeNull();
        var action = () => GameInstanceResolver.Resolve(status, null);
        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*none is selected*");
    }

    private static GameStatus Status(string? selected, params LauncherInstanceView[] instances) =>
        new("eco:test", "Test", true, "ready", [])
        {
            SelectedInstanceId = selected,
            Instances = instances,
        };

    private static LauncherInstanceView Instance(string id) => new(
        id, id, "eco:test", null,
        Selected: false, Installed: true, PendingInstall: false, AccountId: null);
}
