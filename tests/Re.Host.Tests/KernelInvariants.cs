using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

/// <summary>The ten kernel invariants (docs/app-invariants.md 7.1) as executable facts: 1, 2, 5 live in
/// <c>Re.Kernel.Tests.EnforcementTests</c>, 3, 4, 7 in <c>Re.Kernel.Tests.RecoveryHarnessTests</c>,
/// 6, 8 in <c>Re.Kernel.Tests.SurfaceContractTests</c>, 8b in
/// <c>Re.Cli.Tests.ContributedCodeIsSurfaceAgnosticTests</c>, and 9, 10 and the permission half
/// of 5 here - an invariant is never deleted to make the suite green, and <c>gate.sh</c> holds
/// the suite's skip count to a recorded baseline in both directions.</summary>
public class KernelInvariants
{
    // ---- Invariant 9: any failure is machine-attributable ----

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

    /// <summary>Invariant 9: every refusal names its point, its source and a reason.</summary>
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

    // ---- Invariant 10: the kernel holds no domain ----

    /// <summary>Invariant 10, runtime half: the host ships no built-in point, so every point in
    /// existence was declared by a plugin; the compile-time half is the domain-word grep over
    /// Re.Abi and Re.Kernel.Contracts (rook-core approval tests).</summary>
    [Fact]
    public async Task Inv10_HostShipsNoBuiltInExtensionPoint()
    {
        var host = await HostWith();

        foreach (var probe in new[] { "re.games/definitions", "re.content/sources", "test/foo" })
            host.TryExtensionPoint<object>(new ExtensionPointId(probe), out _)
                .Should().BeFalse($"'{probe}' must come from a plugin, never from the host");
    }

    // ---- Invariant 5, activation half: a permission is granted, never assumed ----

    private sealed class AsksForPermission : TestPlugin
    {
        public static readonly PluginId Id = new("inv.asks-for-permission");
        public static readonly PermissionId Spawn = new("re.process.spawn");

        public bool Held { get; private set; }

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Held = context.HasPermission(Spawn);
            return Task.CompletedTask;
        }
    }

    /// <summary>Invariant 5 at the activation boundary: nothing is granted unless a user granted
    /// it - the tier is <see cref="TrustLevel.Trusted"/> because a right derives from neither
    /// signature nor identity.</summary>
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
