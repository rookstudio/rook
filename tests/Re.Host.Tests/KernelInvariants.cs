using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The ten kernel invariants (docs/architecture.md §7.1) as executable facts. An invariant
/// is a promise the platform keeps for its whole life; prose cannot hold one, so each lives here as a
/// test. All ten are closed today and none is skipped. A skip here reads as green while proving
/// nothing, which is why <c>gate.sh</c> holds the suite's skip count to a recorded baseline in both
/// directions: parking a promise is a decision, and so is deleting one.
///
/// <para>An invariant is kept next to its proof, never copied. The map:
/// 1, 2, 5 → <c>Re.Kernel.Tests.EnforcementTests</c>; 3, 4, 7 →
/// <c>Re.Kernel.Tests.RecoveryHarnessTests</c>; 6, 8 → <c>Re.Kernel.Tests.SurfaceContractTests</c>;
/// 8b → <c>Re.Cli.Tests.ContributedCodeIsSurfaceAgnosticTests</c>; 9, 10 and the permission half of 5
/// are here.</para>
///
/// <para>Rule for editing this file: an invariant is never deleted to make the suite green. Either it
/// turns green because the mechanism arrived, or it is rewritten because the invariant itself was
/// wrong — and rewriting one requires changing §7.1 first.</para></summary>
public class KernelInvariants
{
    // ---- Invariant 9: any failure is machine-attributable (GREEN) ----

    private sealed class DeclaresTrustedOnly : TestPlugin
    {
        public static readonly PluginId Id = new("inv.declares-trusted-only");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(
                Points.Foo, new ExtensionPointPolicy(MinimumTrust: TrustLevel.Trusted));
    }

    private sealed class UnsignedContributor : TestPlugin
    {
        public static readonly PluginId Id = new("inv.unsigned-contributor");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    private sealed class ContributesNowhere : TestPlugin
    {
        public static readonly PluginId Id = new("inv.contributes-nowhere");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Undeclared, new Foo());
    }

    /// <summary>Invariant 9. Every refusal names its point, its source and a reason. Without this,
    /// "why does this not work" is unanswerable, which is the single most expensive failure mode a
    /// plugin platform has.</summary>
    [Fact]
    public async Task Inv09_EveryRefusalCarriesPointSourceAndReason()
    {
        var host = await HostWith(
            (DeclaresTrustedOnly.Id, new DeclaresTrustedOnly(), TrustLevel.Trusted),
            (UnsignedContributor.Id, new UnsignedContributor(), TrustLevel.Unsigned),
            (ContributesNowhere.Id, new ContributesNowhere(), TrustLevel.Trusted));

        var refusals = new[] { UnsignedContributor.Id, ContributesNowhere.Id }
            .SelectMany(host.Diagnostics)
            .Where(s => s.Verdict != ContributionVerdict.Honored)
            .ToArray();

        refusals.Should().NotBeEmpty("both plugins were refused, so both must be able to say why");
        refusals.Should().OnlyContain(s =>
            !string.IsNullOrWhiteSpace(s.Reason)
            && !string.IsNullOrWhiteSpace(s.Point.Value)
            && !string.IsNullOrWhiteSpace(s.Source.Value));
    }

    // ---- Invariant 10: the kernel holds no domain (GREEN) ----

    /// <summary>Invariant 10, runtime half. The compile-time half is the domain-word grep over
    /// Re.Abi and Re.Kernel.Contracts (launcher-core approval tests). This is the other half: the
    /// host ships no built-in point, so every point in existence was declared by a plugin. The day
    /// the platform gains a built-in domain point, this turns red.</summary>
    [Fact]
    public async Task Inv10_HostShipsNoBuiltInExtensionPoint()
    {
        var host = await HostWith();

        foreach (var probe in new[] { "re.games/definitions", "re.content/sources", "test/foo" })
            host.TryExtensionPoint<object>(new ExtensionPointId(probe), out _)
                .Should().BeFalse($"'{probe}' must come from a plugin, never from the host");
    }

    // ---- Invariants 2, 3, 4 and 7: closed, and living where their proof lives ----
    //
    // Re.Kernel.Tests.RecoveryHarnessTests kills a real reconcile with SIGKILL 100 times and requires
    // every trial to converge with zero quarantine. Those three facts are not duplicated here: an
    // invariant belongs next to the evidence for it, and a copy in this file could only ever go stale.

    // ---- Invariants 1, 2 and 5: closed, and living where their proof lives ----
    //
    // Re.Kernel.Tests.EnforcementTests holds them: a step reaching outside every grant is refused
    // before it runs, a handle authorizes only what its own step declared, a forged ICapability
    // authorizes nothing, a seal refuses a write the grant would have allowed, revocation bites
    // immediately, attenuation only narrows, and a read right never becomes a write right.

    // ---- Invariant 5, activation half: a permission is granted, never assumed ----

    private sealed class AsksForPermission : TestPlugin
    {
        public static readonly PluginId Id = new("inv.asks-for-permission");
        public static readonly PermissionId Spawn = new("re.process.spawn");

        public bool Held { get; private set; }

        public override void Configure(IPluginBuilder builder)
        {
            // nothing to declare: this plugin exists to ask a question at activation
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Held = context.HasPermission(Spawn);
            return Task.CompletedTask;
        }
    }

    /// <summary>Invariant 5 at the activation boundary. <c>HasPermission</c> used to return literal
    /// <c>true</c>, which made every check a formality and taught plugin authors that the question is
    /// decoration. A capability system whose default answer is yes has no default at all — and note
    /// the trust tier here is <see cref="TrustLevel.Trusted"/>, because a right is derived from
    /// neither signature nor identity.</summary>
    [Fact]
    public async Task Inv05_APermissionIsDeniedUntilTheUserGrantsIt()
    {
        var denied = new AsksForPermission();
        await HostWith((AsksForPermission.Id, denied, TrustLevel.Trusted));
        denied.Held.Should().BeFalse("nothing is granted by being installed, signed, or asking");

        var allowed = new AsksForPermission();
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(AsksForPermission.Id, allowed, TrustLevel.Unsigned);
        host.Grant(AsksForPermission.Id, AsksForPermission.Spawn);
        await host.BuildAsync();

        allowed.Held.Should().BeTrue("a user decision, and only a user decision, grants a right");

        host.Revoke(AsksForPermission.Id, AsksForPermission.Spawn);
        host.IsGranted(AsksForPermission.Id, AsksForPermission.Spawn).Should().BeFalse(
            "a right that cannot be taken back is not a right, it is a transfer");
    }

    // ---- Invariants 6 and 8: closed, and living where their proof lives ----
    //
    // Re.Kernel.Tests.SurfaceContractTests holds them. Invariant 6: a QuestionChannel is the only path
    // from contributed code to a person, an unanswered question ends with a stated reason instead of
    // hanging, and it survives for a surface that attaches later. Invariant 8: a Proposal is cut into
    // stages at irreversibility boundaries, nothing runs until its stage is approved, and the kernel
    // authors the consent text — a plugin that wrote its own could describe an irreversible overwrite
    // as a routine update.

    private static async Task<Re.Host.PluginHost> HostWith(
        params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var h = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            h.AddPlugin(id, plugin, trust);
        await h.BuildAsync();
        return h;
    }
}
