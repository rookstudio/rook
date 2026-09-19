using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The one-outcome contract (docs/canon.md 7.1): <see cref="OutcomeKind.Refused"/> means
/// "before any external effect" - a run whose executor placed bytes that then failed the
/// post-check is Partial, the one lie the four outcomes exist to prevent.</summary>
public class ReconcilerOutcomeTests : IAsyncLifetime
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"re-outcome-{Guid.NewGuid():N}");

    private SqliteJournal _journal = null!;
    private LocalRealm _realm = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        _journal = new SqliteJournal(Path.Combine(_root, "journal.db"));
        _realm = new LocalRealm(
            Path.Combine(_root, "world"), Path.Combine(_root, "stage"), Path.Combine(_root, "store"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _journal.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    /// <summary>The promise a step makes, in the realm's own currency: a content address, so the
    /// post-check is the same comparison the store's dedup already relies on.</summary>
    private static string Digest(byte[] bytes) =>
        $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";

    private static StepEnvelope Step(string target, byte[] bytes) => new(
        new StepId("s:one"),
        new[] { new Effect("fs", target, Write: true) },
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/write@1", bytes));

    /// <summary>Writes bytes the step did not promise, and commits them unverified by passing no
    /// promise, so the post-check is proven to bite on its own rather than only behind the realm's
    /// pre-commit check.</summary>
    private sealed class WrongWritingExecutor(LocalRealm realm) : IStepExecutor
    {
        public async Task ExecuteAsync(
            StepEnvelope step,
            ICapability capability,
            IReadOnlyDictionary<string, string> expected,
            CancellationToken ct)
        {
            foreach (var effect in step.Effects.Where(e => e.Write))
                await realm.WriteAsync(
                    capability, step.Id, effect.Target, Encoding.UTF8.GetBytes("wrong bytes"),
                    promised: null, ct);
        }
    }

    private sealed class RealmObserver(LocalRealm realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(
            Effect effect, Fingerprint? promised, CancellationToken ct) =>
            realm.FingerprintAsync(effect.Target, BlobId.AlgorithmOf(promised), ct);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm.HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm.DiscardAsync(step, ct);
    }

    private Reconciler Reconciler(CapabilityBroker broker) => new(
        _journal, new RealmObserver(_realm), new WrongWritingExecutor(_realm), broker);

    [Fact]
    public void ADeclaredByteBoundIsPartOfTheIdempotencyKey()
    {
        var body = new Payload("test/fetch@1", default);
        var first = new StepEnvelope(
            new StepId("fetch"),
            [new Effect("net", "https://example.invalid/a", false, ExactBytes: 10)],
            Reversibility.Compensable,
            Interruptible: true,
            body);
        var second = first with
        {
            Effects = [new Effect("net", "https://example.invalid/a", false, ExactBytes: 11)],
        };

        Re.Kernel.Reconciler.IdempotencyKey(first, new Dictionary<string, string>()).Should().NotBe(
            Re.Kernel.Reconciler.IdempotencyKey(second, new Dictionary<string, string>()));
    }

    [Fact]
    public async Task InspectionObservesPromisesWithoutRequiringExecutionAuthority()
    {
        var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>>
        {
            ["fs"] = ["area"],
        });
        var right = Encoding.UTF8.GetBytes("right bytes");
        var step = Step("area/file.bin", right) with
        {
            Effects =
            [
                new Effect("net", "https://example.invalid/file.bin", Write: false),
                new Effect("fs", "area/file.bin", Write: true),
            ],
        };
        Directory.CreateDirectory(Path.Combine(_root, "world", "area"));
        await File.WriteAllBytesAsync(Path.Combine(_root, "world", "area", "file.bin"), right);

        var expected = new Dictionary<StepId, IReadOnlyDictionary<string, string>>
        {
            [step.Id] = new Dictionary<string, string> { ["area/file.bin"] = Digest(right) },
        };
        var reconciler = Reconciler(broker);
        var unsatisfied = await reconciler.UnsatisfiedAsync([step], expected, CancellationToken.None);

        unsatisfied.Should().BeEmpty(
            "inspection observes the promised write target and never executes the ungranted read");
        (await _journal.ReadAllAsync(CancellationToken.None)).Should().BeEmpty();

        var applied = await reconciler.ApplyAsync(
            new OperationId("unconsented-apply"), [step], expected, CancellationToken.None);

        applied.Kind.Should().Be(OutcomeKind.Refused);
        applied.Failed.Should().ContainSingle(item => item.Reason.Code == "capability.ungranted");
        applied.Skipped.Should().BeEmpty("apply validates all effects even for materialized targets");
        (await _journal.ReadAllAsync(CancellationToken.None)).Should().BeEmpty();
        (await File.ReadAllBytesAsync(Path.Combine(_root, "world", "area", "file.bin")))
            .Should().Equal(right);
    }

    [Fact]
    public async Task ARunWhoseExecutorWroteAndFailedItsPostCheckIsPartial()
    {
        var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>> { ["fs"] = new[] { "area" } });
        var right = Encoding.UTF8.GetBytes("right bytes");
        var step = Step("area/file.bin", right);

        var outcome = await Reconciler(broker).ApplyAsync(
            new OperationId("op"), new[] { step },
            new Dictionary<StepId, IReadOnlyDictionary<string, string>>
            {
                [step.Id] = new Dictionary<string, string> { ["area/file.bin"] = Digest(right) },
            }, CancellationToken.None);

        outcome.Kind.Should().Be(OutcomeKind.Partial,
            "the executor placed bytes and the post-check caught them — the world changed, so " +
            "'refused before any external effect' would be the one lie the outcomes exist to prevent");
        outcome.Failed.Should().ContainSingle(f => f.Reason.Code == "step.postcheck");

        File.Exists(Path.Combine(_root, "world", "area", "file.bin"))
            .Should().BeTrue("the wrong bytes are IN the world — which is exactly why the run is Partial");
    }

    [Fact]
    public async Task ARunRefusedBeforeAnyEffectIsStillRefused()
    {
        var broker = new CapabilityBroker(new Dictionary<string, IReadOnlyList<string>> { ["fs"] = new[] { "elsewhere" } });
        var right = Encoding.UTF8.GetBytes("right bytes");
        var step = Step("area/file.bin", right);

        var outcome = await Reconciler(broker).ApplyAsync(
            new OperationId("op"), new[] { step },
            new Dictionary<StepId, IReadOnlyDictionary<string, string>>
            {
                [step.Id] = new Dictionary<string, string> { ["area/file.bin"] = Digest(right) },
            }, CancellationToken.None);

        outcome.Kind.Should().Be(OutcomeKind.Refused,
            "no step reached its executor, so nothing outside the journal changed");
        File.Exists(Path.Combine(_root, "world", "area", "file.bin"))
            .Should().BeFalse("a refusal happens before the first byte");
    }
}
