using FluentAssertions;
using Re.Product;

namespace Re.Module.Sdk.Tests;

public sealed class ProviderRegistryTests
{
    private sealed record Provider(string Id);

    [Fact]
    public void RejectPolicyKeepsTheFirstProvider()
    {
        var registry = new ProviderRegistry<string, Provider>();
        registry.Register("one", new Provider("one"));

        var act = () => registry.Register("one", new Provider("duplicate"));

        act.Should().Throw<InvalidOperationException>();
        registry.Find("one")!.Id.Should().Be("one");
        registry.Revision.Should().Be(1);
    }

    [Fact]
    public void FirstWinsReturnsAnInactiveHandleThatCannotRemoveTheWinner()
    {
        var registry = new ProviderRegistry<string, Provider>(
            conflictPolicy: ProviderConflictPolicy.FirstWins);
        registry.Register("one", new Provider("winner"));
        using var later = registry.Register("one", new Provider("loser"));

        later.IsActive.Should().BeFalse();
        later.Dispose();
        registry.Find("one")!.Id.Should().Be("winner");
        registry.Conflicts.Should().ContainSingle();
    }

    [Fact]
    public void ReplaceDeactivatesTheOldHandleAndTheOldHandleDisposeIsANoOp()
    {
        var registry = new ProviderRegistry<string, Provider>(
            conflictPolicy: ProviderConflictPolicy.Replace);
        var first = registry.Register("one", new Provider("first"));
        var second = registry.Register("one", new Provider("second"));

        first.IsActive.Should().BeFalse();
        second.IsActive.Should().BeTrue();
        first.Dispose();
        registry.Find("one")!.Id.Should().Be("second");
    }

    [Fact]
    public void EntriesAreOrderedByPriorityAndDisposeRemovesOnlyItsOwnEntry()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var low = registry.Register("low", new Provider("low"), new ProviderMetadata(Priority: 1));
        using var high = registry.Register("high", new Provider("high"), new ProviderMetadata(Priority: 9));

        registry.Entries().Select(entry => entry.Key).Should().Equal("high", "low");
        low.Dispose();
        registry.Entries().Select(entry => entry.Key).Should().Equal("high");
        registry.Revision.Should().Be(3);
    }

    [Fact]
    public void RemoveOwnerWithdrawsOnlyThatGeneration()
    {
        var registry = new ProviderRegistry<string, Provider>();
        registry.Register("module-a", new Provider("a"), owner: "module.a");
        registry.Register("module-b", new Provider("b"), owner: "module.b");

        registry.RemoveOwner("module.a").Should().Be(1);
        registry.Find("module-a").Should().BeNull();
        registry.Find("module-b").Should().NotBeNull();
        registry.RemoveOwner("module.a").Should().Be(0);
    }

    [Fact]
    public void RevisionAndChangedFireOnlyForRealMutations()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var changes = 0;
        registry.Changed += (_, _) => changes++;
        var handle = registry.Register("one", new Provider("one"));
        handle.Dispose();
        handle.Dispose();

        registry.Revision.Should().Be(2);
        changes.Should().Be(2);
    }
}
