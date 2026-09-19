using System.Collections.Concurrent;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

public sealed class BarrierDependencyTests
{
    [Theory]
    [InlineData("world/tree", true, "world/tree", true)]
    [InlineData("world/tree", true, "world/tree/file", true)]
    [InlineData("world/tree/file", true, "world/tree", true)]
    [InlineData("world/tree", true, "world/tree/file", false)]
    [InlineData("world/tree/file", false, "world/tree", true)]
    public async Task OverlappingAccessWithAWriterIsSerialized(
        string firstTarget, bool firstWrite, string secondTarget, bool secondWrite)
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var witnessEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture(async step =>
        {
            if (step.Id.Value == "first")
                await released.Task;
            if (step.Id.Value == "witness")
                witnessEntered.TrySetResult();
        });
        var plan = new[]
        {
            Access("first", firstTarget, firstWrite),
            Access("second", secondTarget, secondWrite),
            Access("witness", "world/witness", true),
        };

        var applying = fixture.ApplyAsync(plan);
        try
        {
            await witnessEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Entered.Should().NotContain(new StepId("second"));
        }
        finally
        {
            released.TrySetResult();
        }

        var result = await applying;
        result.Kind.Should().Be(OutcomeKind.Complete);
        fixture.Entered.Should().Contain(new StepId("second"));
        fixture.Journal.Outcomes.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task FailedWriterBlocksDescendantConsumerWithinAndAcrossBarriers(int barrierSize)
    {
        var fixture = new Fixture(step => step.Id.Value == "first"
            ? Task.FromException(new IOException("source failed"))
            : Task.CompletedTask, barrierSize);
        var first = Access("first", "world/tree", true);
        var consumer = Access("consumer", "world/tree/file", false);
        var witness = Access("witness", "world/witness", true);

        var result = await fixture.ApplyAsync([first, consumer, witness]);

        result.Kind.Should().Be(OutcomeKind.Partial);
        result.Applied.Should().Equal(witness.Id);
        result.Failed.Should().Contain(item => item.Step == first.Id && item.Reason.Code == "step.failed");
        result.Failed.Should().Contain(item =>
            item.Step == consumer.Id && item.Reason.Code == "step.dependency-failed");
        fixture.Entered.Should().NotContain(consumer.Id);
        fixture.Journal.Outcomes.Should().Equal(witness.Id);
    }

    [Fact]
    public async Task RefusedWriterCannotLeaveItsConsumerUsingStaleData()
    {
        var fixture = new Fixture(_ => Task.CompletedTask);
        var writer = Access("first", "world/source", true) with
        {
            Effects =
            [
                new Effect("net", "https://example.invalid/source", Write: false, ExactBytes: 1),
                new Effect("fs", "world/source", Write: true),
            ],
        };
        var consumer = Access("consumer", "world/source", false);
        fixture.World["world/source"] = "old-source";
        var witness = Access("witness", "world/witness", true);

        var result = await fixture.ApplyAsync([writer, consumer, witness]);

        result.Failed.Should().Contain(item =>
            item.Step == writer.Id && item.Reason.Code == "capability.ungranted");
        result.Failed.Should().Contain(item =>
            item.Step == consumer.Id && item.Reason.Code == "step.dependency-failed");
        fixture.Entered.Should().Equal(witness.Id);
        fixture.Journal.Intents.Should().Equal(witness.Id);
    }

    [Fact]
    public async Task ACurrentlySatisfiedDependentIsNotSkippedBeforeItsWriterRuns()
    {
        var fixture = new Fixture(_ => Task.CompletedTask);
        var first = Access("first", "world/value", true);
        var second = Access("second", "world/value", true);
        fixture.World["world/value"] = "value:second";

        var result = await fixture.ApplyAsync([first, second]);

        result.Kind.Should().Be(OutcomeKind.Complete);
        result.Skipped.Should().BeEmpty();
        result.Applied.Should().Equal(first.Id, second.Id);
        fixture.World["world/value"].Should().Be("value:second");
    }

    [Fact]
    public async Task CancellationStopsWaitingDependentsAndLaterBarriers()
    {
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var witnessEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = new Fixture(async step =>
        {
            if (step.Id.Value == "first")
                await released.Task;
            if (step.Id.Value == "witness")
                witnessEntered.TrySetResult();
        }, barrierSize: 3);
        var first = Access("first", "world/tree", true);
        var dependent = Access("dependent", "world/tree/file", false);
        var witness = Access("witness", "world/witness", true);
        var later = Access("later", "world/later", true);
        using var cancellation = new CancellationTokenSource();

        var applying = fixture.ApplyAsync([first, dependent, witness, later], cancellation.Token);
        try
        {
            await witnessEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
        }
        finally
        {
            released.TrySetResult();
        }

        var result = await applying;
        result.Kind.Should().Be(OutcomeKind.Partial);
        result.Failed.Should().HaveCount(2).And.OnlyContain(item => item.Reason.Code == "operation.cancelled");
        fixture.Entered.Should().NotContain(dependent.Id).And.NotContain(later.Id);
        fixture.Journal.Outcomes.Should().BeEquivalentTo([first.Id, witness.Id]);
        fixture.Journal.Intents.Should().NotContain(later.Id);
    }

    [Fact]
    public async Task AnExecutorThatMutatesThenThrowsCannotReportRefused()
    {
        Fixture? fixture = null;
        fixture = new Fixture(_ =>
        {
            fixture!.World["world/value"] = "partial-bytes";
            throw new IOException("failed after mutation");
        });

        var result = await fixture.ApplyAsync([Access("first", "world/value", true)]);

        result.Kind.Should().Be(OutcomeKind.Partial);
        result.Failed.Should().ContainSingle(item => item.Reason.Code == "step.failed");
        fixture.World["world/value"].Should().Be("partial-bytes");
        fixture.Journal.Outcomes.Should().BeEmpty();
    }

    private static StepEnvelope Access(string id, string target, bool write) => new(
        new StepId(id),
        write
            ? [new Effect("fs", target, Write: true)]
            : [new Effect("fs", target, Write: false), new Effect("fs", $"world/{id}-result", Write: true)],
        Reversibility.Compensable, Interruptible: true, new Payload("test/write@1", default));

    private sealed class Fixture : IWorldObserver, IStepExecutor
    {
        private readonly Reconciler _reconciler;
        private readonly Func<StepEnvelope, Task> _execute;
        public ConcurrentDictionary<string, string> World { get; } = new();
        public ConcurrentBag<StepId> Entered { get; } = [];
        public RecordingJournal Journal { get; } = new();

        public Fixture(Func<StepEnvelope, Task> execute, int barrierSize = 8)
        {
            _execute = execute;
            _reconciler = new Reconciler(Journal, this, this,
                new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>> { ["fs"] = ["world"] }),
                new BarrierPolicy(barrierSize, MaxConcurrency: 3));
        }

        public Task<ApplyOutcome> ApplyAsync(IReadOnlyList<StepEnvelope> plan, CancellationToken ct = default) =>
            _reconciler.ApplyAsync(new OperationId("dependency-test"), plan,
                plan.ToDictionary(step => step.Id,
                    step => (IReadOnlyDictionary<string, string>)step.Effects.Where(effect => effect.Write)
                        .ToDictionary(effect => effect.Target, _ => $"value:{step.Id.Value}")), ct);

        public async Task ExecuteAsync(StepEnvelope step, ICapability capability,
            IReadOnlyDictionary<string, string> expected, CancellationToken ct)
        {
            Entered.Add(step.Id);
            await _execute(step);
            foreach (var effect in step.Effects.Where(effect => effect.Write))
                World[effect.Target] = expected[effect.Target];
        }

        public Task<Fingerprint?> ObserveAsync(Effect effect, Fingerprint? promised, CancellationToken ct) =>
            Task.FromResult(World.TryGetValue(effect.Target, out var value) ? (Fingerprint?)new(value) : null);
        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) => Task.FromResult(false);
        public Task DiscardStagedAsync(StepId step, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingJournal : IJournal
    {
        public List<StepId> Intents { get; } = [];
        public List<StepId> Outcomes { get; } = [];

        public Task WriteIntentsAsync(OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Intents.AddRange(steps.Select(step => step.Step.Id));
            return Task.CompletedTask;
        }

        public Task WriteOutcomesAsync(OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Outcomes.AddRange(steps.Select(step => step.Step.Id));
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);
        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
