using System.Diagnostics;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Guards the barrier design's budget: one fsync per step measured ~247 steps/s against
/// ~511 fsync/s (a 100 000-step plan would spend ~407 s journalling), batched at 128 ~3.3 s - the
/// regression is silent because correctness is unaffected.</summary>
public class JournalBudgetTests
{
    private const int Steps = 2_000;

    [Fact]
    public async Task BarrierBatching_BeatsPerStepJournalling_ByAnOrderOfMagnitude()
    {
        var perStep = await MeasureAsync(barrier: 1);
        var batched = await MeasureAsync(barrier: 128);

        batched.Should().BeLessThan(perStep,
            "batching a barrier into one commit must cost less than one commit per step");

        var speedup = perStep.TotalMilliseconds / batched.TotalMilliseconds;
        speedup.Should().BeGreaterThan(5,
            $"measured design expects roughly two orders of magnitude; got {speedup:F1}x. " +
            "Below 5x means the barrier is no longer one fsync — check that WriteIntentsAsync still " +
            "commits the whole window in a single transaction.");
    }

    [Fact]
    public async Task ProjectedHundredThousandStepPlan_StaysWithinBudget()
    {
        var batched = await MeasureAsync(barrier: 128);
        var perStepCost = batched.TotalSeconds / Steps;
        var projected = perStepCost * 100_000;

        // The design target is ~3s and per-step fsync is ~407s. A 30s bound keeps the
        // regression signal while leaving room for a loaded CI runner.
        projected.Should().BeLessThan(30,
            $"a 100 000-step plan projects to {projected:F1}s of journalling; the barrier design was " +
            "adopted to keep this near 3s, against ~407s for per-step fsync");
    }

    private static async Task<TimeSpan> MeasureAsync(int barrier)
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-journal-bench-{barrier}-{Steps}.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            TestDirectory.DeleteFile(path + suffix);

        var stopwatch = Stopwatch.StartNew();
        // Windows keeps the database and its WAL/SHM files locked until the journal is disposed,
        // so the measurement owns the journal and the cleanup runs after that scope.
        await using (var journal = new SqliteJournal(path))
        {
            var operation = new OperationId("bench");
            var batch = new List<(StepEnvelope, IReadOnlyDictionary<string, string>)>();

            for (var i = 0; i < Steps; i++)
            {
                batch.Add((Step(i), new Dictionary<string, string> { [$"f{i}"] = "deadbeef" }));
                if (batch.Count < barrier)
                    continue;

                await journal.WriteIntentsAsync(operation, batch, CancellationToken.None);
                await journal.WriteOutcomesAsync(operation, batch, CancellationToken.None);
                batch.Clear();
            }

            if (batch.Count > 0)
            {
                await journal.WriteIntentsAsync(operation, batch, CancellationToken.None);
                await journal.WriteOutcomesAsync(operation, batch, CancellationToken.None);
            }
        }

        stopwatch.Stop();

        foreach (var suffix in new[] { "", "-wal", "-shm" })
            TestDirectory.DeleteFile(path + suffix);

        return stopwatch.Elapsed;
    }

    private static StepEnvelope Step(int i) => new(
        new StepId($"s{i}"),
        new[] { new Effect("fs", $"f{i}", Write: true) },
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("bench/write@1", new byte[] { 1, 2, 3 }));
}
