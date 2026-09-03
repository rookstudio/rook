using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The one-outcome contract (docs/architecture.md §7.1, invariant 4's sibling):
/// <see cref="OutcomeKind.Refused"/> means "before any external effect". A run whose executor
/// placed bytes that then failed their post-check is Partial — the world changed, and telling a
/// surface "nothing happened" when something did is the one lie the four outcomes exist to
/// prevent. Surfaced by the adversarial review panel.</summary>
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
        _realm = new LocalRealm(Path.Combine(_root, "world"), Path.Combine(_root, "stage"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _journal.DisposeAsync();
        Directory.Delete(_root, recursive: true);
    }

    private static string Digest(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes))[..16];

    private static StepEnvelope Step(string target, byte[] bytes) => new(
        new StepId("s:one"),
        new[] { new Effect("fs", target, Write: true) },
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/write@1", bytes));

    /// <summary>Writes bytes the step did NOT promise, so the executor succeeds and the post-check
    /// is the thing that fails — the exact shape the mislabelled outcome hid.</summary>
    private sealed class WrongWritingExecutor(LocalRealm realm) : IStepExecutor
    {
        public async Task ExecuteAsync(StepEnvelope step, ICapability capability, CancellationToken ct)
        {
            foreach (var effect in step.Effects.Where(e => e.Write))
                await realm.WriteAsync(
                    capability, step.Id, effect.Target, Encoding.UTF8.GetBytes("wrong bytes"), ct);
        }
    }

    private sealed class RealmObserver(LocalRealm realm) : IWorldObserver
    {
        public Task<Fingerprint?> ObserveAsync(Effect effect, CancellationToken ct) =>
            realm.FingerprintAsync(effect.Target, ct);

        public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
            realm.HasStagedAsync(step, ct);

        public Task DiscardStagedAsync(StepId step, CancellationToken ct) =>
            realm.DiscardAsync(step, ct);
    }

    private Reconciler Reconciler(CapabilityBroker broker) => new(
        _journal, new RealmObserver(_realm), new WrongWritingExecutor(_realm), broker);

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
        // Nothing granted for this area: the handle is refused before the executor ever runs, and
        // the honest label for that stays Refused.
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
