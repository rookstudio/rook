using System.Collections.Concurrent;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

public sealed class BarrierConcurrencyTests
{
    [Fact]
    public async Task BarrierPersistsEveryIntentBeforeRunningAtBoundedConcurrency()
    {
        var journal = new RecordingJournal();
        var world = new ConcurrentDictionary<string, string>();
        var executor = new RecordingExecutor(journal, world, blockAt: 3);
        var reconciler = new Reconciler(
            journal,
            new DictionaryObserver(world),
            executor,
            new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["world"],
            }),
            new BarrierPolicy(Steps: 8, MaxConcurrency: 3));
        var (plan, expected) = Plan(8);

        var applying = reconciler.ApplyAsync(new OperationId("parallel"), plan, expected, CancellationToken.None);
        await executor.AllWorkersEntered;

        executor.MaximumActive.Should().Be(3);
        executor.SawDurableIntents.Should().BeTrue();
        journal.Intents.Should().HaveCount(8);
        executor.Release();

        var outcome = await applying;
        outcome.Kind.Should().Be(OutcomeKind.Complete);
        outcome.Applied.Should().Equal(plan.Select(step => step.Id));
        journal.Outcomes.Should().HaveCount(8);
    }

    [Fact]
    public async Task CancellationStopsIssuingAndClosesCompletedInFlightSteps()
    {
        var journal = new RecordingJournal();
        var world = new ConcurrentDictionary<string, string>();
        var executor = new RecordingExecutor(journal, world, blockAt: 2);
        var reconciler = new Reconciler(
            journal,
            new DictionaryObserver(world),
            executor,
            new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["world"],
            }),
            new BarrierPolicy(Steps: 10, MaxConcurrency: 2));
        var (plan, expected) = Plan(10);
        using var cancellation = new CancellationTokenSource();

        var applying = reconciler.ApplyAsync(
            new OperationId("cancel"), plan, expected, cancellation.Token);
        await executor.AllWorkersEntered;
        cancellation.Cancel();
        executor.Release();

        var outcome = await applying;
        outcome.Kind.Should().Be(OutcomeKind.Partial);
        outcome.Applied.Should().HaveCount(2);
        executor.Executed.Should().HaveCount(2, "cancellation stops workers from claiming more intents");
        outcome.Failed.Should().HaveCount(8)
            .And.OnlyContain(item => item.Reason.Code == "operation.cancelled");
        journal.Outcomes.Should().HaveCount(2);
        journal.OutcomeTokens.Should().OnlyContain(token => !token.IsCancellationRequested,
            "closing completed effects is non-cancellable cleanup");
    }

    [Fact]
    public async Task ApplyStreamsOneSettleReportPerStepWithMonotonicTotals()
    {
        var journal = new RecordingJournal();
        var world = new ConcurrentDictionary<string, string>();
        var executor = new RecordingExecutor(journal, world, blockAt: 4);
        var reconciler = new Reconciler(
            journal,
            new DictionaryObserver(world),
            executor,
            new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["world"],
            }),
            new BarrierPolicy(Steps: 4, MaxConcurrency: 4));
        var (plan, expected) = Plan(4);
        var progress = new RecordingProgress();

        var applying = reconciler.ApplyAsync(
            new OperationId("streamed"), plan, expected, CancellationToken.None, progress);
        await executor.AllWorkersEntered;
        executor.Release();
        var outcome = await applying;

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        var reports = progress.Reports;
        reports.Should().HaveCount(4, "each of the four steps settles exactly once");
        reports.Select(report => report.CompletedSteps).OrderBy(value => value)
            .Should().Equal(1, 2, 3, 4);
        // Each step declares one payload byte, so declared bytes track the step count.
        reports.Select(report => report.CompletedBytes).OrderBy(value => value)
            .Should().Equal(1, 2, 3, 4);
        reports.Should().OnlyContain(report => report.TotalSteps == 4 && report.TotalBytes == 4);
        reports.Select(report => report.CurrentStep).Should()
            .BeEquivalentTo(plan.Select(step => step.Id.Value));
    }

    [Fact]
    public async Task AlreadySatisfiedStepsSettleWithoutExecuting()
    {
        var journal = new RecordingJournal();
        var world = new ConcurrentDictionary<string, string>();
        var executor = new RecordingExecutor(journal, world, blockAt: 1);
        var reconciler = new Reconciler(
            journal,
            new DictionaryObserver(world),
            executor,
            new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
            {
                ["fs"] = ["world"],
            }),
            new BarrierPolicy(Steps: 4, MaxConcurrency: 2));
        var (plan, expected) = Plan(3);
        // Seed the world so every promise already holds: the steps are skipped, never executed.
        foreach (var step in plan)
            world[step.Effects.Single().Target] = expected[step.Id][step.Effects.Single().Target];
        var progress = new RecordingProgress();

        var outcome = await reconciler.ApplyAsync(
            new OperationId("satisfied"), plan, expected, CancellationToken.None, progress);

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        outcome.Skipped.Should().HaveCount(3);
        executor.Executed.Should().BeEmpty();
        progress.Reports.Should().HaveCount(3, "a skipped step still settles for the progress view");
        progress.Reports.Select(report => report.CompletedSteps).Should().Equal(1, 2, 3);
    }

    private static (IReadOnlyList<StepEnvelope> Plan,
        IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> Expected) Plan(int count)
    {
        var steps = Enumerable.Range(0, count)
            .Select(index => new StepEnvelope(
                new StepId($"step:{index:D2}"),
                [new Effect("fs", $"world/{index:D2}", Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("test/write@1", new byte[] { checked((byte)index) })))
            .ToArray();
        var expected = steps.ToDictionary(
            step => step.Id,
            step => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
            {
                [step.Effects.Single().Target] = $"value:{step.Id.Value}",
            });
        return (steps, expected);
    }

    private sealed class RecordingProgress : IProgress<ReconcileProgress>
    {
        private readonly object _gate = new();
        private readonly List<ReconcileProgress> _reports = [];

        public IReadOnlyList<ReconcileProgress> Reports
        {
            get
            {
                lock (_gate)
                    return _reports.ToArray();
            }
        }

        public void Report(ReconcileProgress value)
        {
            lock (_gate)
                _reports.Add(value);
        }
    }

    private sealed class RecordingJournal : IJournal
    {
        private readonly object _gate = new();

        public List<StepId> Intents { get; } = [];
        public List<StepId> Outcomes { get; } = [];
        public List<CancellationToken> OutcomeTokens { get; } = [];
        public bool IntentsWritten { get; private set; }

        public Task WriteIntentsAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            lock (_gate)
            {
                Intents.AddRange(steps.Select(item => item.Step.Id));
                IntentsWritten = true;
            }
            return Task.CompletedTask;
        }

        public Task WriteOutcomesAsync(
            OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            lock (_gate)
            {
                Outcomes.AddRange(steps.Select(item => item.Step.Id));
                OutcomeTokens.Add(ct);
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);

        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingExecutor(
        RecordingJournal journal,
        ConcurrentDictionary<string, string> world,
        int blockAt) : IStepExecutor
    {
        private readonly TaskCompletionSource _entered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _active;
        private int _maximumActive;
        private int _enteredCount;

        public ConcurrentBag<StepId> Executed { get; } = [];
        public Task AllWorkersEntered => _entered.Task;
        public int MaximumActive => Volatile.Read(ref _maximumActive);
        public bool SawDurableIntents { get; private set; } = true;

        public void Release() => _release.TrySetResult();

        public async Task ExecuteAsync(
            StepEnvelope step,
            ICapability capability,
            IReadOnlyDictionary<string, string> expected,
            CancellationToken ct)
        {
            SawDurableIntents &= journal.IntentsWritten;
            var active = Interlocked.Increment(ref _active);
            UpdateMaximum(active);
            if (Interlocked.Increment(ref _enteredCount) == blockAt)
                _entered.TrySetResult();

            try
            {
                await _release.Task;
                Executed.Add(step.Id);
                foreach (var effect in step.Effects.Where(effect => effect.Write))
                    world[effect.Target] = expected[effect.Target];
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        private void UpdateMaximum(int candidate)
        {
            int observed;
            do
            {
                observed = Volatile.Read(ref _maximumActive);
                if (candidate <= observed)
                    return;
            }
            while (Interlocked.CompareExchange(ref _maximumActive, candidate, observed) != observed);
        }
    }

    private sealed class DictionaryObserver(ConcurrentDictionary<string, string> world) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(
            Effect effect,
            Fingerprint? promised,
            CancellationToken ct) =>
            Task.FromResult(world.TryGetValue(effect.Target, out var value)
                ? (Fingerprint?)new Fingerprint(value)
                : null);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) => Task.FromResult(false);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) => Task.CompletedTask;
    }
}
