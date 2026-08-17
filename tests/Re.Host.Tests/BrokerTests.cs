using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public class BrokerTests
{
    // ---- 1. Contribution and resolve ----

    private sealed class DeclaresFoo : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy());
    }

    private sealed class ContributesFoo : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task Contribution_IsHonored_AndVisibleInPoint()
    {
        var host = await HostWith(new DeclaresFoo(), new ContributesFoo());

        var point = host.ExtensionPoint<IFoo>(Points.Foo);

        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Value.Should().BeOfType<Foo>();
        point.Contributions[0].Source.Should().Be(TestPlugin.Id<ContributesFoo>());

        host.Diagnostics(TestPlugin.Id<ContributesFoo>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Honored && s.Point == Points.Foo);
    }

    // ---- 2. Priority ordering ----

    private sealed class ContributorLow : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 0));
    }

    private sealed class ContributorHigh : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 10));
    }

    [Fact]
    public async Task Contributions_AreOrderedByPriorityDescending()
    {
        var host = await HostWith(new DeclaresFoo(), new ContributorLow(), new ContributorHigh());

        var point = host.ExtensionPoint<IFoo>(Points.Foo);

        point.Contributions.Should().HaveCount(2);
        point.Contributions[0].Meta.Priority.Should().Be(10);
        point.Contributions[1].Meta.Priority.Should().Be(0);
    }

    // ---- 3. Cardinality.One + Fail ----

    private sealed class DeclaresSingletonFail : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(Cardinality: Cardinality.One, Conflict: OnConflict.Fail));
    }

    private sealed class ContributorA : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    private sealed class ContributorB : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task SingletonConflict_WithFail_YieldsNothingAndConflictsBoth()
    {
        var host = await HostWith(new DeclaresSingletonFail(), new ContributorA(), new ContributorB());

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().BeEmpty();
        point.TryGetSingle(out _).Should().BeFalse();

        host.Diagnostics(TestPlugin.Id<ContributorA>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);
        host.Diagnostics(TestPlugin.Id<ContributorB>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);
    }

    // ---- 4. Cardinality.One + AllHonored ----

    private sealed class DeclaresSingletonHonored : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(Cardinality: Cardinality.One, Conflict: OnConflict.AllHonored));
    }

    private sealed class TopPriority : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 10));
    }

    private sealed class LowPriority : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 0));
    }

    [Fact]
    public async Task SingletonConflict_WithAllHonored_PicksTopAndSupersedesRest()
    {
        var host = await HostWith(new DeclaresSingletonHonored(), new LowPriority(), new TopPriority());

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Source.Should().Be(TestPlugin.Id<TopPriority>());
        point.TryGetSingle(out var only).Should().BeTrue();
        only!.Source.Should().Be(TestPlugin.Id<TopPriority>());

        host.Diagnostics(TestPlugin.Id<TopPriority>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Honored);
        host.Diagnostics(TestPlugin.Id<LowPriority>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Superseded);
    }

    // ---- 5. Trust gate ----

    private sealed class DeclaresSignedOnly : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(MinimumTrust: TrustLevel.Signed));
    }

    private sealed class UnsignedContributor : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task Contribution_BelowMinimumTrust_IsDeniedAndExcluded()
    {
        var host = await HostWithTrust(
            (new DeclaresSignedOnly(), TrustLevel.Trusted),
            (new UnsignedContributor(), TrustLevel.Unsigned),
            (new ContributesFoo(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Source.Should().Be(TestPlugin.Id<ContributesFoo>());

        host.Diagnostics(TestPlugin.Id<UnsignedContributor>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.DeniedByTrust && s.Point == Points.Foo);
    }

    // ---- 6. UnknownToHost ----

    private sealed class UnknownContributor : TestPlugin
    {
        public bool Activated;

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Undeclared, new Foo());

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Activated = true;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Contribution_ToUndeclaredPoint_IsUnknownToHost_AndPluginStaysActive()
    {
        var unknown = new UnknownContributor();
        var host = await HostWith(new DeclaresFoo(), unknown);

        host.Diagnostics(TestPlugin.Id<UnknownContributor>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.UnknownToHost && s.Point == Points.Undeclared);
        unknown.Activated.Should().BeTrue();
    }

    // ---- 7. Import Required ----

    private sealed class ImportingPlugin : TestPlugin
    {
        public IImport<IService>? Import;
        public bool Activated;

        public override void Configure(IPluginBuilder builder)
            => Import = builder.Import<IService>(ImportPolicy.Required);

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Activated = true;
            return Task.CompletedTask;
        }
    }

    private sealed class ExportingPlugin : TestPlugin
    {
        public override void Configure(IPluginBuilder builder)
            => builder.Export<IService>(_ => new Service());
    }

    [Fact]
    public async Task RequiredImport_Missing_FailsPlugin_AndExported_ActivatesIt()
    {
        // No exporter -> plugin fails at resolve; activation never runs.
        var lonely = new ImportingPlugin();
        var lonelyHost = await HostWith(lonely);
        lonely.Activated.Should().BeFalse();
        lonelyHost.Diagnostics(TestPlugin.Id<ImportingPlugin>())
            .Should().Contain(s => s.Verdict == ContributionVerdict.Misconfigured
                                   && s.Reason!.Contains("required import of Re.Host.Tests.IService"));

        // Exporter present -> plugin activates and the import resolves.
        var paired = new ImportingPlugin();
        await HostWith(new ExportingPlugin(), paired);
        paired.Activated.Should().BeTrue();
        paired.Import!.IsAvailable.Should().BeTrue();
        paired.Import.Value.Should().BeOfType<Service>();
    }

    // ---- 8. Lifecycle: deactivation ----

    private sealed class StaticAndDynamicContributor : TestPlugin
    {
        public bool Deactivated;

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Contribute<IFoo>(Points.Foo, new Foo());
            return Task.CompletedTask;
        }

        public override Task DeactivateAsync(CancellationToken ct)
        {
            Deactivated = true;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Deactivate_RunsPluginHook_AndWithdrawsContributions()
    {
        var contributor = new StaticAndDynamicContributor();
        var host = await HostWith(new DeclaresFoo(), contributor);

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().HaveCount(2);

        await host.DeactivateAsync();

        contributor.Deactivated.Should().BeTrue();
        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().BeEmpty();
    }

    // ---- 9. Dynamic contribution lifecycle ----

    private sealed class DynamicContributor : TestPlugin
    {
        public IDisposable? DynamicHandle;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            DynamicHandle = context.Contribute<IFoo>(Points.Foo, new Foo());
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task DynamicContribution_VisibleUntilDisposed()
    {
        var contributor = new DynamicContributor();
        var host = await HostWith(new DeclaresFoo(), contributor);

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().HaveCount(1);

        contributor.DynamicHandle!.Dispose();

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().BeEmpty();
    }

    // ---- helpers ----

    private static async Task<TestHost> HostWith(params IPlugin[] plugins)
    {
        var builder = TestHost.CreateBuilder();
        foreach (var plugin in plugins)
            builder.AddPlugin(plugin, TrustLevel.Trusted);
        return await builder.BuildAsync();
    }

    private static async Task<TestHost> HostWithTrust(params (IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var builder = TestHost.CreateBuilder();
        foreach (var (plugin, trust) in plugins)
            builder.AddPlugin(plugin, trust);
        return await builder.BuildAsync();
    }
}