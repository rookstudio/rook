using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Invariants 1 and 5 (docs/app-invariants.md 7.1): an effect is unreachable without a handle,
/// and a right is revocable, attenuable and derived from nothing but what was granted.</summary>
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
        // A plugin can implement ICapability and declare anything; authorization is answered
        // only by the kernel's own handle type.
        var forged = new ForgedCapability();

        var reach = () => CapabilityGuard.Demand(forged, Kind, "anything/at/all", write: true);

        reach.Should().Throw<CapabilityRefusedException>()
            .WithMessage("*not issued by the kernel*");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv01_ASealRefusesAWriteEvenWhenTheGrantCoversIt()
    {
        // The grant is wide on purpose: a step may reach across the install but never touch saves.
        var broker = Broker(
            new[] { "install" },
            new[] { new Seal(Kind, "install/saves", "user-data") });

        var refusal = broker.Validate(Step(new Effect(Kind, "install/saves/world.dat", Write: true)));

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be("capability.sealed");
        refusal.JournalRef.Should().Contain("user-data", "a refusal states its reason verbatim");

        // The same grant still works elsewhere - the point of a seal over a narrower grant.
        broker.Validate(Step(new Effect(Kind, "install/mods/a.bin", Write: true))).Should().BeNull();
        broker.Validate(Step(new Effect(Kind, "install/config/b.cfg", Write: true))).Should().BeNull();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv01_ASealCoversDifferentlyCasedFilesystemTargets()
    {
        var broker = Broker(
            new[] { "install" },
            new[] { new Seal(Kind, "install/saves", "user-data") });

        var refusal = broker.Validate(
            Step(new Effect(Kind, "INSTALL/SAVES/world.dat", Write: true)));

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be("capability.sealed");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Inv01_ASealedAreaStaysReadable()
    {
        // A seal forbids writing, not knowing: backup must be able to read what it may not change.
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

        CapabilityGuard.Demand(handle, Kind, "area/mine/one", write: true);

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
    public async Task Inv05_AttenuationCannotChangeADeclaredByteBound()
    {
        const string source = "https://example.invalid/file";
        var broker = new CapabilityBroker(
            new Dictionary<string, IReadOnlyList<string>> { ["net"] = [source] });
        using var handle = await broker.IssueAsync(
            Step(new Effect("net", source, Write: false, ExactBytes: 10)),
            CancellationToken.None);

        var change = () => handle.Attenuate(
            [new Effect("net", source, Write: false, ExactBytes: 11)]);
        var drop = () => handle.Attenuate(
            [new Effect("net", source, Write: false)]);

        change.Should().Throw<InvalidOperationException>().WithMessage("*may only narrow*");
        drop.Should().Throw<InvalidOperationException>().WithMessage("*may only narrow*");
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
    [InlineData("area/one", "area/one/../two", false)] // a relative component is covered by nothing
    [InlineData("area/one", "area/./one", false)]
    public void PrefixContainmentRespectsBoundaries(string prefix, string target, bool covered) =>
        CapabilityBroker.Covers(prefix, target).Should().Be(covered,
            "prefix containment is the kernel's only spatial reasoning, so 'area/one' covering " +
            "'area/oneother' would be a silent breach rather than a bug");

    [Fact]
    public void Inv01_ATraversalTargetIsRefusedBeforeItRuns()
    {
        // A target like 'mygame/x/../user-data' is prefix-wise inside the grant and outside the
        // seal while the resolved path sits in the sealed area; refusing non-canonical targets
        // outright closes the whole class.
        var broker = Broker(
            new[] { "mygame" },
            new[] { new Seal(Kind, "mygame/user-data", "user-data") });

        var intoTheSeal = broker.Validate(
            Step(new Effect(Kind, "mygame/x/../user-data/saves.dat", Write: true)));

        intoTheSeal.Should().NotBeNull("a non-canonical target is not a place, so it cannot be granted");
        intoTheSeal!.Code.Should().Be("capability.relative-target");

        var intoAnotherSubject = broker.Validate(
            Step(new Effect(Kind, "mygame/../othergame/shared.cfg", Write: true)));

        intoAnotherSubject.Should().NotBeNull(
            "crossing into another subject's area through '..' is the same class of target");
        intoAnotherSubject!.Code.Should().Be("capability.relative-target");
    }

    [Fact]
    public async Task Inv01_AHandleCannotDetourThroughRelativeComponents()
    {
        // The second half of the same attack: a wide handle must neither honor nor attenuate to
        // a relative target whose raw string is inside what it holds.
        var broker = Broker(new[] { "area/mine" });
        using var handle = await broker.IssueAsync(
            Step(new Effect(Kind, "area/mine", Write: true)), CancellationToken.None);

        var demand = () => CapabilityGuard.Demand(handle, Kind, "area/mine/../theirs", write: true);
        demand.Should().Throw<CapabilityRefusedException>(
            "authorization compares the same opaque strings validation did, so a target validation " +
            "would not issue must be one authorization will not honor");

        var attenuate = () => handle.Attenuate(
            new[] { new Effect(Kind, "area/mine/../theirs", Write: true) });
        attenuate.Should().Throw<InvalidOperationException>(
            "a relative target is not inside what the handle holds, whatever its raw prefix says");
    }

    [Fact]
    public void Realm_RefusesARelativeTargetOutright()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        var realm = new LocalRealm(
            Path.Combine(root, "world"), Path.Combine(root, "stage"),
            Path.Combine(root, "store"));
        try
        {
            // Through the realm's own commit seam, no handle involved: the second refusal layer
            // must hold even if the first did not.
            var commit = () => realm.CommitAsync(
                new StepId("s1"), "world/x/../saves.dat", promised: null, CancellationToken.None)
                .GetAwaiter().GetResult();

            commit.Should().Throw<CapabilityRefusedException>()
                .WithMessage("*relative path components*",
                    "GetFullPath would collapse the '..' after every check has run; the realm " +
                    "refuses the component instead of resolving it");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public async Task Realm_RefusesASymbolicLinkEscape()
    {
        if (OperatingSystem.IsWindows())
            return;

        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        var outside = Path.Combine(root, "outside");
        var realm = new LocalRealm(
            Path.Combine(root, "world"), Path.Combine(root, "stage"),
            Path.Combine(root, "store"));
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "world", "link"), outside);
        try
        {
            using var handle = await Broker(["link"]).IssueAsync(
                Step(new Effect(Kind, "link/escaped.txt", Write: true)), CancellationToken.None);

            var write = async () => await realm.WriteAsync(
                handle, new StepId("s1"), "link/escaped.txt", new byte[] { 1 }, promised: null,
                CancellationToken.None);

            await write.Should().ThrowAsync<CapabilityRefusedException>()
                .WithMessage("*outside the realm root*");
            File.Exists(Path.Combine(outside, "escaped.txt")).Should().BeFalse();
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void Realm_RefusesATargetThatEscapesItsRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        var realm = new LocalRealm(
            Path.Combine(root, "world"), Path.Combine(root, "stage"),
            Path.Combine(root, "store"));
        try
        {
            // A rooted target escapes without any '..' (Path.Combine discards the root); the
            // realm check backs up the broker's earlier refusal.
            var commit = () => realm.CommitAsync(
                new StepId("s1"), "/escaped.txt", promised: null, CancellationToken.None)
                .GetAwaiter().GetResult();

            commit.Should().Throw<CapabilityRefusedException>()
                .WithMessage("*outside the realm root*",
                    "even a handle that nominally covers it cannot make a realm write outside itself");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void Realm_DeclaresWhatItCanActuallyDo()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        try
        {
            var realm = new LocalRealm(
                Path.Combine(root, "world"), Path.Combine(root, "stage"),
                Path.Combine(root, "store"));

            realm.Features.AtomicSwap.Should().BeTrue("commit is a rename");

            // Reflink is probed, not assumed - the platform must degrade honestly where the
            // filesystem lacks it.
            realm.Features.Should().NotBeNull();

            // Hard links need no privilege on every supported platform, so the probe is true
            // everywhere the platform runs.
            realm.Features.Hardlink.Should().BeTrue(
                "probed by creating a real hard link, which every supported filesystem allows");
        }
        finally
        {
            TestDirectory.Delete(root);
        }
    }

    [Fact]
    public void Realm_ProbesHardlinkWithARealHardLink()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-realm-{Guid.NewGuid():N}");
        try
        {
            var dir = Path.Combine(root, "world");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "target.bin");
            var link = Path.Combine(dir, "link.bin");
            File.WriteAllBytes(target, new byte[] { 1, 2, 3 });

            FileLinks.CreateHardLink(link, target);

            File.Exists(link).Should().BeTrue("the link was created");
            new FileInfo(link).LinkTarget.Should().BeNull(
                "a hard link shares an inode and records no target; a symbolic link records one. " +
                "The Hardlink flag claims to have probed one and must not have probed the other.");

            File.WriteAllBytes(link, new byte[] { 9 });
            File.ReadAllBytes(target).Should().Equal(new byte[] { 9 },
                "one inode, many names — the property the journal records rather than remembers");
        }
        finally
        {
            TestDirectory.Delete(root);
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
        }
    }
}
