using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

public sealed class ContentSortPlannerTests
{
    [Fact]
    public void MastersAndStableTieBreaksProduceADeterministicOrder()
    {
        var plan = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("patch"),
            new ContentSortEntry("plugin", Masters: ["framework"]),
            new ContentSortEntry("framework"),
            new ContentSortEntry("disabled", Enabled: false),
        ]);

        plan.CanApply.Should().BeTrue();
        plan.Order.Should().Equal("patch", "framework", "plugin");
        plan.Conflicts.Should().BeEmpty();
    }

    [Fact]
    public void AfterBeforeAndMastersCombine()
    {
        var plan = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", Before: ["c"]),
            new ContentSortEntry("b", After: ["a"]),
            new ContentSortEntry("c", Masters: ["b"]),
        ]);

        plan.CanApply.Should().BeTrue();
        plan.Order.Should().Equal("a", "b", "c");
    }

    [Fact]
    public void MissingReferencesAndCyclesAreTypedConflicts()
    {
        var missing = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", Masters: ["absent"]),
            new ContentSortEntry("b", After: ["ghost"]),
        ]);
        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Select(conflict => conflict.Kind).Should().BeEquivalentTo(
            [ContentSortConflictKinds.MissingMaster, ContentSortConflictKinds.MissingReference]);

        var cycle = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", After: ["b"]),
            new ContentSortEntry("b", After: ["a"]),
        ]);
        cycle.CanApply.Should().BeFalse();
        cycle.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentSortConflictKinds.Cycle);
        cycle.Order.Should().BeEmpty();
    }

    [Fact]
    public void DuplicateActiveIdsAreRefused()
    {
        var plan = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("same"),
            new ContentSortEntry("same"),
        ]);

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentSortConflictKinds.Duplicate);
    }
}
