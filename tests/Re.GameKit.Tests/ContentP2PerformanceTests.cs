using System.Diagnostics;
using FluentAssertions;
using Re.Product;

namespace Re.GameKit.Tests;

/// <summary>Bounded smoke benchmarks for the P2 planning surfaces. They are generous enough for a
/// loaded CI runner but catch accidental quadratic work on a normal catalog.</summary>
public sealed class ContentP2PerformanceTests
{
    [Fact]
    public void SortsTenThousandEntriesWithinTwoSeconds()
    {
        var entries = Enumerable.Range(0, 10_000)
            .Select(index => new ContentSortEntry(
                $"mod-{index}",
                Masters: index == 0 ? null : [$"mod-{index - 1}"])
            )
            .ToArray();
        var stopwatch = Stopwatch.StartNew();

        var plan = ContentSortPlanner.Plan("main", entries);

        stopwatch.Stop();
        plan.CanApply.Should().BeTrue();
        plan.Order.Should().HaveCount(10_000);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void CyclicTenThousandEntriesReturnACompleteOrderWithinTwoSeconds()
    {
        var entries = Enumerable.Range(0, 10_000)
            .Select(index => new ContentSortEntry(
                $"mod-{index}",
                After: [$"mod-{(index + 1) % 10_000}"]))
            .ToArray();
        var stopwatch = Stopwatch.StartNew();

        var plan = ContentSortPlanner.Plan("main", entries);

        stopwatch.Stop();
        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().ContainSingle()
            .Which.Kind.Should().Be(ContentSortConflictKinds.Cycle);
        plan.Order.Should().HaveCount(10_000);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void PlansTenThousandCollectionEntriesWithinTwoSeconds()
    {
        var entries = Enumerable.Range(0, 10_000)
            .Select(index => new ContentCollectionEntry(
                $"entry-{index}",
                $"provider:{index}",
                DependsOn: index == 0 ? null : [$"entry-{index - 1}"],
                Patches: [new ContentCollectionPatch($"config/{index}.json")]))
            .ToArray();
        var collection = new ContentCollection(
            3, "bench", "eco:test", "Bench", ["install"], entries);
        var stopwatch = Stopwatch.StartNew();

        var plan = ContentCollectionPlanner.Plan(collection);

        stopwatch.Stop();
        plan.CanApply.Should().BeTrue();
        plan.Phases.Single().EntryIds.Should().HaveCount(10_000);
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void KnownFileLookupDoesNotHashAnUnrelatedSize()
    {
        var index = new ContentKnownFileIndex();
        for (var i = 0; i < 20_000; i++)
        {
            index.Add(new ContentKnownFile(
                $"known-{i}",
                i,
                new Dictionary<string, string>
                {
                    [ContentHashAlgorithms.Sha256] = new string('a', 64),
                }));
        }
        var stopwatch = Stopwatch.StartNew();

        var matches = index.FindBySize(19_999);
        var missing = index.FindBySize(50_000);

        stopwatch.Stop();
        matches.Should().ContainSingle();
        missing.Should().BeEmpty();
        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1));
    }
}
