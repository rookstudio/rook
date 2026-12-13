using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Invariant 4 (docs/app-invariants.md 7.1): an intent is closed only by an outcome recorded
/// after it - same step id, later sequence - otherwise an interrupted re-application of an
/// already-completed step would be closed by the step's old outcome.</summary>
public class JournalClosureTests : IAsyncLifetime
{
    private readonly string _path =
        Path.Combine(Path.GetTempPath(), $"re-journal-closure-{Guid.NewGuid():N}.db");

    private SqliteJournal _journal = null!;

    public Task InitializeAsync()
    {
        _journal = new SqliteJournal(_path);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _journal.DisposeAsync();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(_path + suffix);
    }

    private static (StepEnvelope, IReadOnlyDictionary<string, string>) Step(string id) => (
        new StepEnvelope(
            new StepId(id),
            new[] { new Effect("fs", $"{id}/target", Write: true) },
            Reversibility.Compensable,
            Interruptible: true,
            new Payload("test/step@1", new byte[] { 1 })),
        new Dictionary<string, string> { [$"{id}/target"] = "deadbeef" });

    [Fact]
    public async Task ADuplicateStepIdInOneBarrierIsRefusedBeforeAnyRow()
    {
        var write = () => _journal.WriteIntentsAsync(
            new OperationId("op"), new[] { Step("same"), Step("same") }, CancellationToken.None);

        await write.Should().ThrowAsync<ArgumentException>();
        (await _journal.ReadAllAsync(CancellationToken.None)).Should().BeEmpty(
            "the barrier is refused before its first row, so recovery never sees an ambiguous pair");
    }

    [Fact]
    public async Task ACompletedStepClosesItsIntent()
    {
        await _journal.WriteIntentsAsync(new OperationId("op"), new[] { Step("s") }, CancellationToken.None);
        await _journal.WriteOutcomesAsync(new OperationId("op"), new[] { Step("s") }, CancellationToken.None);

        (await _journal.UnclosedAsync(CancellationToken.None)).Should().BeEmpty(
            "the step ran to its outcome, so nothing is open");
    }

    [Fact]
    public async Task AnInterruptedStepStaysOpen()
    {
        await _journal.WriteIntentsAsync(new OperationId("op"), new[] { Step("s") }, CancellationToken.None);

        var unclosed = await _journal.UnclosedAsync(CancellationToken.None);
        unclosed.Should().ContainSingle("the outcome never came").Which.Step.Value.Should().Be("s");
    }

    [Fact]
    public async Task ARetryOutcomeClosesTheIntentTheCrashLeftOpen()
    {
        // The re-run's outcome must close the original intent: the rule is "outcome after
        // intent", not "outcome of this operation".
        await _journal.WriteIntentsAsync(new OperationId("apply:1"), new[] { Step("s") }, CancellationToken.None);

        await _journal.WriteOutcomesAsync(new OperationId("apply:2"), new[] { Step("s") }, CancellationToken.None);

        (await _journal.UnclosedAsync(CancellationToken.None)).Should().BeEmpty(
            "the later run's outcome closed the interrupted intent");
    }

    [Fact]
    public async Task AnOldOutcomeDoesNotCloseAReApplicationsIntent()
    {
        var operation = new OperationId("apply:profile");

        await _journal.WriteIntentsAsync(operation, new[] { Step("profile:config") }, CancellationToken.None);
        await _journal.WriteOutcomesAsync(operation, new[] { Step("profile:config") }, CancellationToken.None);

        // Apply #2 re-plans the same stable id and dies between intent and effect; the old
        // outcome (seq 2) predates this intent (seq 3).
        await _journal.WriteIntentsAsync(operation, new[] { Step("profile:config") }, CancellationToken.None);

        var unclosed = await _journal.UnclosedAsync(CancellationToken.None);
        unclosed.Should().ContainSingle(
            "a step id that already has an outcome can be interrupted again: the old outcome " +
            "predates the new intent and must not close it");
        unclosed[0].Sequence.Should().BeGreaterThan(2,
            "what is open is the NEW intent, not the already-closed old one");
        unclosed[0].Step.Value.Should().Be("profile:config");
    }
}
