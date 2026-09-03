using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The journal's closure rule (invariant 4, docs/architecture.md §7.1): an intent is
/// closed only by an outcome recorded AFTER it — same step id, later sequence. Matched on the step
/// id alone, an interrupted re-application of an already-completed step would be closed by the
/// step's old outcome, and the one operation the journal exists to catch would be the one it
/// cannot see. Reproduced by the adversarial review panel with these real components.</summary>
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
        // The recovery contract: recovery itself writes no outcome, and the re-run's outcome must
        // close the original intent — which is why the rule is "outcome after intent", not
        // "outcome of this operation".
        await _journal.WriteIntentsAsync(new OperationId("apply:1"), new[] { Step("s") }, CancellationToken.None);

        // The crash happens here; the re-run completes the step under a new operation.
        await _journal.WriteOutcomesAsync(new OperationId("apply:2"), new[] { Step("s") }, CancellationToken.None);

        (await _journal.UnclosedAsync(CancellationToken.None)).Should().BeEmpty(
            "the later run's outcome closed the interrupted intent");
    }

    [Fact]
    public async Task AnOldOutcomeDoesNotCloseAReApplicationsIntent()
    {
        var operation = new OperationId("apply:profile");

        // Apply #1: the step completes. Its intent is closed by its own outcome.
        await _journal.WriteIntentsAsync(operation, new[] { Step("profile:config") }, CancellationToken.None);
        await _journal.WriteOutcomesAsync(operation, new[] { Step("profile:config") }, CancellationToken.None);

        // Apply #2, after the desired content changed: the world no longer matches the promise, so
        // the step is re-planned under the same stable id, journalled — and the run dies right
        // here, between the intent and the effect. This is exactly the window the journal exists
        // for, and the old outcome (seq 2) predates this intent (seq 3).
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
