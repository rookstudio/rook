using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Invariants 1 and 5 (docs/architecture.md §7.1): an effect is unreachable without a handle,
/// and a right is revocable, attenuable and derived from nothing but what was granted.
///
/// <para>These are the tests that make the platform's central security claim more than a wish. Each
/// mirrors an attack measured against a real OS sandbox during design (bubblewrap: writing outside the
/// granted area refused, foreign data unreadable, network absent) and holds the same line in-process,
/// where most of the platform's own executors will actually run.</para></summary>
public class EnforcementTests
{
    private const string Kind = "fs";

    private static CapabilityBroker Broker(
        string[] granted, Seal[]? seals = null) =>
        new(new Dictionary<string, IReadOnlyList<string>> { [Kind] = granted }, seals);

    private static StepEnvelope Step(params Effect[] effects) => new(
        new StepId("s1"), effects, Reversibility.Compensable, Interruptible: true,
        new Payload("test/step@1", default));

    [Fact]
    public void Inv01_AStepReachingOutsideEveryGrantIsRefusedBeforeItRuns()
    {
        var broker = Broker(new[] { "area/mine" });

        var refusal = broker.Validate(Step(new Effect(Kind, "area/theirs/x", Write: true)));

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be("capability.ungranted",
            "a plan is refused before the first byte, not discovered afterwards in a log");
    }

    [Fact]
    public async Task Inv01_AHandleAuthorizesOnlyWhatItsStepDeclared()
    {
        var broker = Broker(new[] { "area/mine" });
        using var handle = await broker.IssueAsync(
            Step(new Effect(Kind, "area/mine/one", Write: true)), CancellationToken.None);

        var reach = () => CapabilityGuard.Demand(handle, Kind, "area/mine/two", write: true);

        reach.Should().Throw<CapabilityRefusedException>(
            "the grant covers area/mine, but this step declared only area/mine/one — a handle is " +
            "scoped to the step, not to the grant");
    }

    [Fact]
    public async Task Inv01_AForgedHandleAuthorizesNothing()
    {
        // A plugin can implement ICapability and declare every effect it likes. It gains nothing:
        // authorization is answered by the kernel's own handle type, and this is not it.
        var forged = new ForgedCapability();

        var reach = () => CapabilityGuard.Demand(forged, Kind, "anything/at/all", write: true);

        reach.Should().Throw<CapabilityRefusedException>()
            .WithMessage("*not issued by the kernel*");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv01_ASealRefusesAWriteEvenWhenTheGrantCoversIt()
    {
        // The grant is wide on purpose: this is the "one install, N profiles" shape, where a step must
        // reach across the install but must never touch saves.
        var broker = Broker(
            new[] { "install" },
            new[] { new Seal(Kind, "install/saves", "user-data") });

        var refusal = broker.Validate(Step(new Effect(Kind, "install/saves/world.dat", Write: true)));

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be("capability.sealed");
        refusal.JournalRef.Should().Contain("user-data", "a refusal states its reason verbatim");

        // And the same grant still works everywhere else, which is the whole point of a seal over a
        // narrower grant: the allow-list would have to be extended for every new operation.
        broker.Validate(Step(new Effect(Kind, "install/mods/a.bin", Write: true))).Should().BeNull();
        broker.Validate(Step(new Effect(Kind, "install/config/b.cfg", Write: true))).Should().BeNull();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv01_ASealedAreaStaysReadable()
    {
        // A seal forbids writing, not knowing. A backup plugin must be able to read what it may not
        // change, or "snapshot before something risky" is impossible.
        var broker = Broker(
            new[] { "install" }, new[] { new Seal(Kind, "install/saves", "user-data") });

        broker.Validate(Step(new Effect(Kind, "install/saves/world.dat", Write: false)))
            .Should().BeNull();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv05_RevocationEndsAuthorizationImmediately()
    {
        var broker = Broker(new[] { "area/mine" });
        var handle = await broker.IssueAsync(
            Step(new Effect(Kind, "area/mine/one", Write: true)), CancellationToken.None);

        CapabilityGuard.Demand(handle, Kind, "area/mine/one", write: true); // allowed while live

        handle.Dispose();

        handle.IsRevoked.Should().BeTrue();
        var afterRevoke = () => CapabilityGuard.Demand(handle, Kind, "area/mine/one", write: true);
        afterRevoke.Should().Throw<CapabilityRefusedException>().WithMessage("*revoked*",
            "cancelling an uncooperative step means revoking its handle, so revocation must bite");
    }

    [Fact]
    public async Task Inv05_AttenuationOnlyNarrows()
    {
        var broker = Broker(new[] { "area/mine" });
        using var handle = await broker.IssueAsync(
            Step(new Effect(Kind, "area/mine", Write: true)), CancellationToken.None);

        using var narrowed = handle.Attenuate(new[] { new Effect(Kind, "area/mine/one", Write: true) });
        CapabilityGuard.Demand(narrowed, Kind, "area/mine/one", write: true);

        var reachSibling = () => CapabilityGuard.Demand(narrowed, Kind, "area/mine/two", write: true);
        reachSibling.Should().Throw<CapabilityRefusedException>();

        var widen = () => handle.Attenuate(new[] { new Effect(Kind, "area/elsewhere", Write: true) });
        widen.Should().Throw<InvalidOperationException>()
            .WithMessage("*may only narrow*", "two rights never combine into a broader one");
    }

    [Fact]
    public async Task Inv05_ReadRightDoesNotBecomeWriteRight()
    {
        var broker = Broker(new[] { "area/mine" });
        using var handle = await broker.IssueAsync(
            Step(new Effect(Kind, "area/mine/one", Write: false)), CancellationToken.None);

        CapabilityGuard.Demand(handle, Kind, "area/mine/one", write: false);

        var write = () => CapabilityGuard.Demand(handle, Kind, "area/mine/one", write: true);
        write.Should().Throw<CapabilityRefusedException>();
    }

    [Theory]
    [InlineData("area/one", "area/oneother", false)] // prefix string match must not be enough
    [InlineData("area/one", "area/one", true)]
    [InlineData("area/one", "area/one/deep/er", true)]
    [InlineData("area/one", "area", false)]
    [InlineData("area/", "area/x", true)]
    public void PrefixContainmentRespectsBoundaries(string prefix, string target, bool covered) =>
        CapabilityBroker.Covers(prefix, target).Should().Be(covered,
            "prefix containment is the kernel's only spatial reasoning, so 'area/one' covering " +
            "'area/oneother' would be a silent breach rather than a bug");

    [Fact]
    public void Realm_RefusesATargetThatEscapesItsRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        var realm = new LocalRealm(Path.Combine(root, "world"), Path.Combine(root, "stage"));
        var broker = Broker(new[] { ".." });

        try
        {
            var handle = broker.IssueAsync(
                Step(new Effect(Kind, "../escaped.txt", Write: true)), CancellationToken.None)
                .GetAwaiter().GetResult();

            var escape = () => realm.WriteAsync(
                handle, new StepId("s1"), "../escaped.txt", new byte[] { 1 }, CancellationToken.None)
                .GetAwaiter().GetResult();

            escape.Should().Throw<CapabilityRefusedException>()
                .WithMessage("*outside the realm root*",
                    "even a handle that nominally covers it cannot make a realm write outside itself");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Realm_DeclaresWhatItCanActuallyDo()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        try
        {
            var realm = new LocalRealm(Path.Combine(root, "world"), Path.Combine(root, "stage"));

            realm.Features.AtomicSwap.Should().BeTrue("commit is a rename");

            // Reflink is probed, not assumed: on btrfs/XFS it is true and deduplication is real, on
            // exFAT or a network share it is false and the platform must degrade honestly.
            realm.Features.Should().NotBeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A plugin's own capability, declaring the world. Exists to prove it buys nothing.</summary>
    private sealed class ForgedCapability : ICapability
    {
        public IReadOnlyList<Effect> Effects { get; } =
            new[] { new Effect("fs", "/", Write: true), new Effect("net", "*", Write: true) };

        public bool IsRevoked => false;

        public ICapability Attenuate(IReadOnlyList<Effect> subset) => this;

        public void Dispose()
        {
            // nothing to release: it never held anything
        }
    }
}
