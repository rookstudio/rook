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
    public void SoftMissingReferencesWarnWhileMissingMastersConflict()
    {
        var missing = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", Masters: ["absent"]),
            new ContentSortEntry("b", After: ["ghost"]),
            new ContentSortEntry("c", Before: ["phantom"]),
        ]);

        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentSortConflictKinds.MissingMaster);
        missing.Warnings.Should().Contain(warning => warning.Contains("ghost", StringComparison.Ordinal));
        missing.Warnings.Should().Contain(warning => warning.Contains("phantom", StringComparison.Ordinal));
        missing.Order.Should().Equal("a", "b", "c");
    }

    [Fact]
    public void CyclesReportTheConflictAndReturnTheCompleteDeterministicOrder()
    {
        var cycle = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", After: ["b"]),
            new ContentSortEntry("b", After: ["a"]),
        ]);

        cycle.CanApply.Should().BeFalse();
        cycle.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentSortConflictKinds.Cycle);
        cycle.Order.Should().Equal("a", "b");

        var tiered = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a", After: ["b"]) { Tier = 2 },
            new ContentSortEntry("b", After: ["a"]) { Tier = 0 },
        ]);
        tiered.Order.Should().Equal("b", "a");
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

    [Fact]
    public void ForcedEdgesOrderAndMissingTargetsAreBlocking()
    {
        var after = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("app") { ForceAfter = ["lib"] },
            new ContentSortEntry("lib"),
        ]);
        after.CanApply.Should().BeTrue();
        after.Order.Should().Equal("lib", "app");

        var before = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("app") { ForceBefore = ["lib"] },
            new ContentSortEntry("lib"),
        ]);
        before.CanApply.Should().BeTrue();
        before.Order.Should().Equal("app", "lib");

        var missing = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("a")
            {
                ForceAfter = ["ghost"],
                ForceBefore = ["spirit"],
            },
        ]);
        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Should().HaveCount(2)
            .And.OnlyContain(conflict =>
                conflict.Kind == ContentSortConflictKinds.MissingReference);
        missing.Conflicts.Should().Contain(conflict =>
            conflict.Message.Contains("ghost", StringComparison.Ordinal));
        missing.Conflicts.Should().Contain(conflict =>
            conflict.Message.Contains("spirit", StringComparison.Ordinal));
        missing.Order.Should().Equal("a");
    }

    [Fact]
    public void IncompatibilitiesAreDeduplicatedSortedAndDoNotReorder()
    {
        var plan = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("zeta") { IncompatibleWith = ["alpha"] },
            new ContentSortEntry("alpha") { IncompatibleWith = ["zeta"] },
            new ContentSortEntry("mid") { IncompatibleWith = ["alpha"] },
        ]);

        plan.CanApply.Should().BeFalse();
        plan.Order.Should().Equal("zeta", "alpha", "mid");
        var conflicts = plan.Conflicts
            .Where(conflict => conflict.Kind == ContentSortConflictKinds.Incompatible)
            .ToArray();
        conflicts.Should().HaveCount(2);
        conflicts[0].EntryIds.Should().Equal("alpha", "mid");
        conflicts[1].EntryIds.Should().Equal("alpha", "zeta");
    }

    [Fact]
    public void TiersOrderReadyEntriesAndDependenciesStillDominate()
    {
        var tiers = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("high") { Tier = 2 },
            new ContentSortEntry("low") { Tier = 0 },
            new ContentSortEntry("mid") { Tier = 1 },
            new ContentSortEntry("low-second") { Tier = 0 },
        ]);
        tiers.CanApply.Should().BeTrue();
        tiers.Order.Should().Equal("low", "low-second", "mid", "high");

        var dependency = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("low", Masters: ["late"]) { Tier = 0 },
            new ContentSortEntry("late") { Framework = true, Tier = 5 },
        ]);
        dependency.CanApply.Should().BeTrue();
        dependency.Order.Should().Equal("late", "low");

        var framework = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry("plugin"),
            new ContentSortEntry("framework") { Framework = true },
        ]);
        framework.Order.Should().Equal("plugin", "framework");
    }

    [Fact]
    public void UnnamedEntriesWarnAndAreSkipped()
    {
        var plan = ContentSortPlanner.Plan("main",
        [
            new ContentSortEntry(" "),
            new ContentSortEntry("off", Enabled: false),
            new ContentSortEntry("on"),
        ]);

        plan.Warnings.Should().ContainSingle()
            .Which.Should().Be("A disabled or unnamed entry was skipped.");
        plan.Order.Should().Equal("on");
    }
}
