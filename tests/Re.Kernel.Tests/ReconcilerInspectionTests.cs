using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

public sealed class ReconcilerInspectionTests
{
    [Theory]
    [InlineData("foreign/file", "no grant covers")]
    [InlineData("world/../foreign/file", "relative path components")]
    [InlineData("world/user-data/save", "sealed")]
    public async Task InspectionRefusesUnauthorizedTargetsBeforeObservation(string target, string reason)
    {
        var fixture = new Fixture();
        var step = Step("test/write@1", [new Effect("fs", target, Write: true)]);
        var expected = Expected(step, target, "value:present");

        var unsatisfied = await fixture.Reconciler.UnsatisfiedAsync([step], expected, CancellationToken.None);

        unsatisfied.Should().ContainSingle().Which.Should().Contain(reason);
        fixture.AssertNoObservationOrExecution();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectionReadsMustBeDeclaredBeforeInspection(bool tree)
    {
        var fixture = new Fixture();
        var (step, expected) = Projection(tree, "world/source", declareRead: false);

        var unsatisfied = await fixture.Reconciler.UnsatisfiedAsync([step], expected, CancellationToken.None);

        unsatisfied.Should().ContainSingle().Which.Should().Contain("recipe sources differ");
        fixture.AssertNoObservationOrExecution();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclaredProjectionReadsMustStayWithinTheGrantedArea(bool tree)
    {
        var fixture = new Fixture();
        var (step, expected) = Projection(tree, "foreign/source", declareRead: true);

        var unsatisfied = await fixture.Reconciler.UnsatisfiedAsync([step], expected, CancellationToken.None);

        unsatisfied.Should().ContainSingle().Which.Should().Contain("no grant covers fs 'foreign/source'");
        fixture.AssertNoObservationOrExecution();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryStepsCannotSmuggleProjectionPromises(bool tree)
    {
        var fixture = new Fixture();
        var (step, expected) = Projection(tree, "world/source", declareRead: false);
        step = step with { Body = new Payload("test/write@1", default) };

        var unsatisfied = await fixture.Reconciler.UnsatisfiedAsync([step], expected, CancellationToken.None);

        unsatisfied.Should().ContainSingle().Which.Should().Contain("declared projection step");
        fixture.AssertNoObservationOrExecution();
    }

    [Theory]
    [InlineData(false, "archive.shape")]
    [InlineData(true, "artifact-tree.shape")]
    public async Task ApplyRejectsHiddenProjectionReadsBeforeObservationOrIntent(bool tree, string code)
    {
        var fixture = new Fixture();
        var (step, expected) = Projection(tree, "world/source", declareRead: false);

        var applied = await fixture.Reconciler.ApplyAsync(
            new OperationId("invalid-projection"), [step], expected, CancellationToken.None);

        applied.Kind.Should().Be(OutcomeKind.Refused);
        applied.Failed.Should().ContainSingle(item => item.Reason.Code == code);
        fixture.AssertNoObservationOrExecution();
    }

    [Fact]
    public async Task CanceledInspectionDoesNotReachTheObserver()
    {
        var fixture = new Fixture();
        var step = Step("test/write@1", [new Effect("fs", "world/file", Write: true)]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var inspect = () => fixture.Reconciler.UnsatisfiedAsync(
            [step], Expected(step, "world/file", "value:present"), cancellation.Token);

        await inspect.Should().ThrowAsync<OperationCanceledException>();
        fixture.AssertNoObservationOrExecution();
    }

    private static StepEnvelope Step(string schema, IReadOnlyList<Effect> effects) => new(
        new StepId("inspect:one"), effects, Reversibility.Compensable, Interruptible: true,
        new Payload(schema, default));

    private static IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> Expected(
        StepEnvelope step, string target, string promise) =>
        new Dictionary<StepId, IReadOnlyDictionary<string, string>>
        {
            [step.Id] = new Dictionary<string, string> { [target] = promise },
        };

    private static (StepEnvelope Step,
        IReadOnlyDictionary<StepId, IReadOnlyDictionary<string, string>> Expected) Projection(
        bool tree, string source, bool declareRead)
    {
        const string target = "world/tree";
        var digest = "sha256:" + new string('0', 64);
        var promise = tree
            ? ArtifactTreeProjectionProtocol.Encode(new ArtifactTreeProjectionRecipe(
                ArtifactTreeProjectionKind.Files,
                [new ArtifactTreeProjectionSource(source, digest, 1, "bin/java", 0x1A4)],
                0, "bin/java", 0x1ED))
            : ArchiveProjectionProtocol.Encode(new ArchiveProjectionRecipe(
                [new ArchiveProjectionSource(source, digest, [])], [".so"], true, true));
        var effects = new List<Effect> { new("fs", target, Write: true) };
        if (declareRead)
            effects.Add(new Effect("fs", source, Write: false, ExactBytes: 1));
        var step = Step(tree ? ArtifactTreeProjectionProtocol.SchemaId : ArchiveProjectionProtocol.SchemaId,
            effects);
        return (step, Expected(step, target, promise));
    }

    private sealed class Fixture
    {
        private readonly RecordingObserver _observer = new();
        private readonly RecordingJournal _journal = new();
        private readonly RecordingExecutor _executor = new();

        public Fixture() => Reconciler = new Reconciler(
            _journal, _observer, _executor,
            new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>> { ["fs"] = ["world"] },
                [new Seal("fs", "world/user-data", "user-owned")]));

        public Reconciler Reconciler { get; }

        public void AssertNoObservationOrExecution()
        {
            _observer.Calls.Should().Be(0);
            _executor.Calls.Should().Be(0);
            _journal.Intents.Should().Be(0);
            _journal.Outcomes.Should().Be(0);
        }
    }

    private sealed class RecordingObserver : IWorldObserver
    {
        public int Calls { get; private set; }

        public Task<Fingerprint?> ObserveAsync(Effect effect, Fingerprint? promised, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(promised);
        }

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) => Task.FromResult(false);
        public Task DiscardStagedAsync(StepId step, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingExecutor : IStepExecutor
    {
        public int Calls { get; private set; }

        public Task ExecuteAsync(StepEnvelope step, ICapability capability,
            IReadOnlyDictionary<string, string> expected, CancellationToken ct)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingJournal : IJournal
    {
        public int Intents { get; private set; }
        public int Outcomes { get; private set; }

        public Task WriteIntentsAsync(OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Intents += steps.Count;
            return Task.CompletedTask;
        }

        public Task WriteOutcomesAsync(OperationId operation,
            IReadOnlyList<(StepEnvelope Step, IReadOnlyDictionary<string, string> Expected)> steps,
            CancellationToken ct)
        {
            Outcomes += steps.Count;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<JournalEntry>> UnclosedAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);
        public Task<IReadOnlyList<JournalEntry>> ReadAllAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<JournalEntry>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
