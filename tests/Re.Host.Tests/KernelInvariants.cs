using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The ten kernel invariants (docs/architecture.md §7.1) as executable facts. An invariant
/// is a promise the platform keeps for its whole life; prose cannot hold one, so each lives here as a
/// test. Two are green today. The other eight are real <c>[Fact]</c>s marked Skip, each naming the
/// slice that closes it — the same discipline as <see cref="PendingInvariants"/>: a gap stays in test
/// output and greppable rather than living only in a comment. Invariants 3, 4 and 7 have moved to
/// <c>Re.Kernel.Tests.RecoveryHarnessTests</c>, where their evidence is; an invariant is kept next to
/// its proof, never copied.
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

    // ---- Invariants 3, 4 and 7: closed, and living where their proof lives ----
    //
    // Re.Kernel.Tests.RecoveryHarnessTests kills a real reconcile with SIGKILL 100 times and requires
    // every trial to converge with zero quarantine. Those three facts are not duplicated here: an
    // invariant belongs next to the evidence for it, and a copy in this file could only ever go stale.

    [Fact(Skip = "K3: the harness broker grants what a step declared, but nothing yet REFUSES a wider reach. Closes when a realm handle rejects a write outside the declared effect set at the moment of the call.")]
    public void Inv02_NoEffectWithoutADeclaredEffectSet() => Assert.Fail("not implemented");

    // ---- Invariants closed by K3 (realms, handles, seals, enforcement) ----

    [Fact(Skip = "K3: ActivationContext.HasPermission returns literal true and contributed code reaches System.IO directly. Closes when an effect is unreachable without a handle — measured on Linux via bubblewrap: write outside the granted area, read of foreign data, and use after revocation all refused.")]
    public void Inv01_NoPathToAnEffectWithoutAHandle() => Assert.Fail("not implemented");

    [Fact(Skip = "K3: no broker issues capabilities yet. Closes when a right is revocable and attenuable and is derived from neither package name, signature, nor history.")]
    public void Inv05_RightIsRevocableAttenuableAndNotDerivedFromIdentity() => Assert.Fail("not implemented");

    // ---- Invariants closed by K4 (vocabularies and the first ecosystem) ----

    [Fact(Skip = "K4: IPrompt is a NotSupportedException stub in the CLI (see PendingInvariants) and Question has no channel behind it. Closes when contributed code can ask only through Question, with no stdin, console or window of its own.")]
    public void Inv06_TheOnlyChannelToAHumanIsAQuestion() => Assert.Fail("not implemented");

    [Fact(Skip = "K4: there is no Propose/Approve path, so a surface still calls the host directly. Closes when changing the world requires a proposal and a consent whose text the kernel authors.")]
    public void Inv08_ASurfaceChangesTheWorldOnlyByProposeThenApprove() => Assert.Fail("not implemented");

    /// <summary>Enforcement of the decision recorded in ADR 0007: contributed code contributes a
    /// presentation SCHEMA, and surfaces render it. Today Re.Sample.Mods registers a renderer in
    /// RendererRegistry.Default and pulls Spectre through Re.Cli.UiKit, which ties a plugin to one
    /// surface and makes a GUI-only feature expressible — the thing invariant 8 forbids. Kept here as
    /// a red fact so the decision is enforceable rather than merely written down.</summary>
    [Fact(Skip = "K4: moves to Re.Cli.Tests once Re.Vocab.Presentable exists — asserts Re.Sample.Mods references no surface assembly (ADR 0007).")]
    public void Inv08b_ContributedCodeReferencesNoSurfaceAssembly() => Assert.Fail("not implemented");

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
