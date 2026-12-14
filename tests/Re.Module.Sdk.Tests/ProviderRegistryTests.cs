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
    public void SuspendingHidesTheEntryAndResumingRestoresTheSameInstance()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var provider = new Provider("one");
        var changes = 0;
        registry.Changed += (_, _) => changes++;
        var handle = registry.Register("one", provider);

        handle.Suspend();

        handle.IsActive.Should().BeFalse();
        handle.IsSuspended.Should().BeTrue();
        registry.Find("one").Should().BeNull();
        registry.TryGet("one", out _).Should().BeFalse();
        registry.Entries().Should().BeEmpty();
        registry.Revision.Should().Be(2);
        changes.Should().Be(2, "the registration and the suspension each fired once");

        handle.Suspend();
        registry.Revision.Should().Be(2, "suspending twice is one mutation");
        changes.Should().Be(2);

        handle.Resume();

        handle.IsActive.Should().BeTrue();
        handle.IsSuspended.Should().BeFalse();
        registry.Find("one").Should().BeSameAs(provider, "the retained entry is restored, not rebuilt");
        registry.Revision.Should().Be(3);
        changes.Should().Be(3);

        handle.Resume();
        registry.Revision.Should().Be(3, "resuming twice is one mutation");
    }

    [Fact]
    public void RegisteringUnderASuspendedKeyDisplacesTheOldHandleAndItsResumeIsANoOp()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var first = registry.Register("one", new Provider("first"));
        first.Suspend();

        var second = registry.Register("one", new Provider("second"));

        first.IsActive.Should().BeFalse();
        first.IsSuspended.Should().BeFalse("displacement discards the suspended handle");
        second.IsActive.Should().BeTrue();
        registry.Find("one")!.Id.Should().Be("second");

        first.Resume();
        first.Dispose();
        registry.Find("one")!.Id.Should().Be("second", "a stale handle never withdraws the replacement");
        registry.Conflicts.Should().BeEmpty("a suspended key was free, so this was not a duplicate");
    }

    [Fact]
    public void StaleHandlesIgnoreSuspendResumeAndDispose()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var handle = registry.Register("one", new Provider("one"));
        handle.Dispose();

        handle.Suspend();
        handle.Resume();
        handle.Dispose();

        handle.IsActive.Should().BeFalse();
        handle.IsSuspended.Should().BeFalse();
        registry.Find("one").Should().BeNull();
        registry.Revision.Should().Be(2, "register and dispose were the only real mutations");
    }

    [Fact]
    public void RemoveOwnerWithdrawsSuspendedEntriesToo()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var handle = registry.Register("one", new Provider("one"), owner: "module.a");
        handle.Suspend();

        registry.RemoveOwner("module.a").Should().Be(1);

        handle.IsSuspended.Should().BeFalse("owner removal discards the entry outright");
        handle.Resume();
        registry.Find("one").Should().BeNull();
        registry.Revision.Should().Be(3);
    }

    [Fact]
    public void EntrySnapshotIsCachedAndInvalidatedByEveryMutation()
    {
        var registry = new ProviderRegistry<string, Provider>();
        var handle = registry.Register(
            "one", new Provider("one"), new ProviderMetadata(Priority: 1), owner: "module.a");
        var initial = registry.Entries();
        initial.Select(entry => entry.Key).Should().Equal("one");
        registry.Entries().Should().BeSameAs(initial, "an unchanged revision reuses the snapshot");

        var beforeSuspend = initial;
        handle.Suspend();
        registry.Entries().Should().BeEmpty();
        beforeSuspend.Select(entry => entry.Key).Should().Equal(["one"],
            "a captured snapshot is immutable across later mutations");

        handle.Resume();
        var resumed = registry.Entries();
        resumed.Select(entry => entry.Key).Should().Equal("one");
        registry.Entries().Should().BeSameAs(resumed);

        using var second = registry.Register(
            "two", new Provider("two"), new ProviderMetadata(Priority: 9));
        registry.Entries().Select(entry => entry.Key).Should().Equal("two", "one");
        var afterSecond = registry.Entries();
        registry.Entries().Should().BeSameAs(afterSecond);
        afterSecond.Select(entry => entry.Key).Should().Equal("two", "one");

        second.Dispose();
        registry.Entries().Select(entry => entry.Key).Should().Equal("one");
        registry.RemoveOwner("module.a").Should().Be(1);
        registry.Entries().Should().BeEmpty();
    }

    [Fact]
    public void ConflictSnapshotIsInvalidatedWhenADuplicateIsReported()
    {
        var registry = new ProviderRegistry<string, Provider>(
            conflictPolicy: ProviderConflictPolicy.FirstWins);
        registry.Register("one", new Provider("winner"));
        var initial = registry.Conflicts;
        initial.Should().BeEmpty();
        registry.Conflicts.Should().BeSameAs(initial);

        using var duplicate = registry.Register("one", new Provider("loser"));

        var conflicts = registry.Conflicts;
        conflicts.Should().ContainSingle().Which.Key.Should().Be("one");
        registry.Conflicts.Should().BeSameAs(conflicts);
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
