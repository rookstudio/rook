using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Host.Tests;

public class BrokerTests
{

    private sealed class DeclaresFoo : TestPlugin
    {
        public static readonly PluginId Id = new("test.declares-foo");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
    }

    private sealed class ContributesFoo : TestPlugin
    {
        public static readonly PluginId Id = new("test.contributes-foo");
        public bool Activated;
        public ModuleOrigin? Origin;

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Activated = true;
            Origin = context.Origin;
            return Task.CompletedTask;
        }
    }

    private sealed class DeclaresFooAgain : TestPlugin
    {
        public static readonly PluginId Id = new("test.declares-foo-again");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo, new ExtensionPointPolicy(Wire: WireMode.InProcessOnly));
    }

    [Fact]
    public async Task DuplicatePointDeclaration_FailsTheLaterOwner()
    {
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (DeclaresFooAgain.Id, new DeclaresFooAgain(), TrustLevel.Trusted));

        host.State(DeclaresFoo.Id).Should().Be(PluginState.Active);
        host.State(DeclaresFooAgain.Id).Should().Be(PluginState.Failed);
        host.Diagnostics(DeclaresFooAgain.Id)
            .Should().Contain(status => status.Reason != null
                && status.Reason.Contains("already declared", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Contribution_IsHonored_AndVisibleInPoint()
    {
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (ContributesFoo.Id, new ContributesFoo(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);

        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Value.Should().BeOfType<Foo>();
        point.Contributions[0].Source.Should().Be(ContributesFoo.Id);

        host.Diagnostics(ContributesFoo.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Honored && s.Point == Points.Foo);
    }

    [Fact]
    public async Task ModuleOrigin_IsVisibleAtActivationAndInDiagnostics()
    {
        var origin = new ModuleOrigin(
            "sample-module", "1.2.3", 3, "generation-7", "/modules/sample", "Signed");
        var contributor = new ContributesFoo();
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted, origin);
        host.AddPlugin(ContributesFoo.Id, contributor, TrustLevel.Trusted, origin);

        await host.BuildAsync();

        contributor.Origin.Should().Be(origin);
        var status = host.Diagnostics(ContributesFoo.Id)
            .Single(s => s.Verdict == ContributionVerdict.Honored);
        status.ModuleId.Should().Be("sample-module");
        status.ModuleVersion.Should().Be("1.2.3");
        status.ContributionId.Should().NotBeNullOrEmpty();
        status.ReasonCode.Should().Be("honored");
    }

    private sealed class ContributorLow : TestPlugin
    {
        public static readonly PluginId Id = new("test.contrib-low");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 0));
    }

    private sealed class ContributorHigh : TestPlugin
    {
        public static readonly PluginId Id = new("test.contrib-high");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 10));
    }

    [Fact]
    public async Task Contributions_AreOrderedByPriorityDescending()
    {
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (ContributorLow.Id, new ContributorLow(), TrustLevel.Trusted),
            (ContributorHigh.Id, new ContributorHigh(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);

        point.Contributions.Should().HaveCount(2);
        point.Contributions[0].Meta.Priority.Should().Be(10);
        point.Contributions[1].Meta.Priority.Should().Be(0);
    }

    private sealed class DeclaresSingletonFail : TestPlugin
    {
        public static readonly PluginId Id = new("test.singleton-fail");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(Cardinality: Cardinality.One, Conflict: OnConflict.Fail, Wire: WireMode.InProcessOnly));
    }

    private sealed class ContributorA : TestPlugin
    {
        public static readonly PluginId Id = new("test.contrib-a");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    private sealed class ContributorB : TestPlugin
    {
        public static readonly PluginId Id = new("test.contrib-b");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task SingletonConflict_WithFail_YieldsNothingAndConflictsBoth()
    {
        var host = await HostWith(
            (DeclaresSingletonFail.Id, new DeclaresSingletonFail(), TrustLevel.Trusted),
            (ContributorA.Id, new ContributorA(), TrustLevel.Trusted),
            (ContributorB.Id, new ContributorB(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().BeEmpty();
        point.TryGetSingle(out _).Should().BeFalse();
        point.Status.Should().Be(ExtensionPointStatus.Conflicted);
        point.Verdicts.Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);

        host.Diagnostics(ContributorA.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);
        host.Diagnostics(ContributorB.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);
    }

    private sealed class DeclaresSingletonHonored : TestPlugin
    {
        public static readonly PluginId Id = new("test.singleton-honored");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(Cardinality: Cardinality.One, Conflict: OnConflict.AllHonored, Wire: WireMode.InProcessOnly));
    }

    private sealed class TopPriority : TestPlugin
    {
        public static readonly PluginId Id = new("test.top");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 10));
    }

    private sealed class LowPriority : TestPlugin
    {
        public static readonly PluginId Id = new("test.low");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo(), new ContributionMeta(Priority: 0));
    }

    [Fact]
    public async Task SingletonConflict_WithAllHonored_PicksTopAndSupersedesRest()
    {
        var host = await HostWith(
            (DeclaresSingletonHonored.Id, new DeclaresSingletonHonored(), TrustLevel.Trusted),
            (LowPriority.Id, new LowPriority(), TrustLevel.Trusted),
            (TopPriority.Id, new TopPriority(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Source.Should().Be(TopPriority.Id);
        point.TryGetSingle(out var only).Should().BeTrue();
        only!.Source.Should().Be(TopPriority.Id);

        host.Diagnostics(TopPriority.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Honored);
        host.Diagnostics(LowPriority.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Superseded);
    }

    private sealed class DeclaresSignedOnly : TestPlugin
    {
        public static readonly PluginId Id = new("test.signed-only");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(Points.Foo,
                new ExtensionPointPolicy(MinimumTrust: TrustLevel.Signed));
    }

    private sealed class UnsignedContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.unsigned");

        public override void Configure(IPluginBuilder builder)
            => builder.Contribute<IFoo>(Points.Foo, new Foo());
    }

    [Fact]
    public async Task Contribution_BelowMinimumTrust_IsDeniedAndExcluded()
    {
        var host = await HostWith(
            (DeclaresSignedOnly.Id, new DeclaresSignedOnly(), TrustLevel.Trusted),
            (UnsignedContributor.Id, new UnsignedContributor(), TrustLevel.Unsigned),
            (ContributesFoo.Id, new ContributesFoo(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().HaveCount(1);
        point.Contributions[0].Source.Should().Be(ContributesFoo.Id);
        point.Status.Should().Be(ExtensionPointStatus.DeniedByTrust);
        point.Verdicts.Should().Contain(s => s.Verdict == ContributionVerdict.DeniedByTrust);

        host.Diagnostics(UnsignedContributor.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.DeniedByTrust && s.Point == Points.Foo);
    }

    private sealed class UnknownContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.unknown");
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
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (UnknownContributor.Id, unknown, TrustLevel.Trusted));

        host.Diagnostics(UnknownContributor.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.UnknownToHost && s.Point == Points.Undeclared);
        unknown.Activated.Should().BeTrue();
    }

    private sealed class ImportingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.importer");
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
        public static readonly PluginId Id = new("test.exporter");

        public override void Configure(IPluginBuilder builder)
            => builder.Export<IService>(_ => new Service());
    }

    [Fact]
    public async Task RequiredImport_Missing_FailsPlugin_AndExported_ActivatesIt()
    {
        var lonely = new ImportingPlugin();
        var lonelyHost = await HostWith((ImportingPlugin.Id, lonely, TrustLevel.Trusted));
        lonely.Activated.Should().BeFalse();
        lonelyHost.State(ImportingPlugin.Id).Should().Be(PluginState.Failed);
        lonelyHost.Diagnostics(ImportingPlugin.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Misconfigured
                                   && s.Reason!.Contains("required import of Re.Host.Tests.IService"));

        var paired = new ImportingPlugin();
        var pairedHost = await HostWith(
            (ExportingPlugin.Id, new ExportingPlugin(), TrustLevel.Trusted),
            (ImportingPlugin.Id, paired, TrustLevel.Trusted));
        paired.Activated.Should().BeTrue();
        paired.Import!.IsAvailable.Should().BeTrue();
        paired.Import.Value.Should().BeOfType<Service>();
    }

    public interface IOwnerMarker
    {
    }

    private sealed class OwnerMarker : IOwnerMarker
    {
    }

    public sealed class OwnedService
    {
        public OwnedService(bool fromOwner) => FromOwner = fromOwner;

        public bool FromOwner { get; }
    }

    private sealed class OwnerExportingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.owner-exporter");

        public override void Configure(IPluginBuilder builder)
        {
            builder.Export<IOwnerMarker>(_ => new OwnerMarker());
            builder.Export<OwnedService>(services =>
                new OwnedService(services.GetService(typeof(IOwnerMarker)) is not null));
        }
    }

    private sealed class OwnedImportingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.owner-importer");
        public IImport<OwnedService>? Import;

        public override void Configure(IPluginBuilder builder)
            => Import = builder.Import<OwnedService>(ImportPolicy.Required);
    }

    [Fact]
    public async Task ExportFactoryRunsInOwnerContainer_AndDisableCascades()
    {
        var importer = new OwnedImportingPlugin();
        var host = await HostWith(
            (OwnedImportingPlugin.Id, importer, TrustLevel.Trusted),
            (OwnerExportingPlugin.Id, new OwnerExportingPlugin(), TrustLevel.Trusted));

        host.State(OwnerExportingPlugin.Id).Should().Be(PluginState.Active);
        host.State(OwnedImportingPlugin.Id).Should().Be(PluginState.Active);
        importer.Import!.IsAvailable.Should().BeTrue();
        importer.Import.Value.FromOwner.Should().BeTrue(
            "the export factory closes over the owner's container, not the importer's");

        await host.ApplyAsync([OwnedImportingPlugin.Id]);

        host.State(OwnerExportingPlugin.Id).Should().Be(PluginState.Disabled);
        host.State(OwnedImportingPlugin.Id).Should().Be(
            PluginState.Disabled,
            "a required importer cannot stay active when its only provider is disabled");
        importer.Import.IsAvailable.Should().BeFalse();

        await host.ApplyAsync([OwnerExportingPlugin.Id, OwnedImportingPlugin.Id]);

        host.State(OwnerExportingPlugin.Id).Should().Be(PluginState.Active);
        host.State(OwnedImportingPlugin.Id).Should().Be(PluginState.Active);
        importer.Import.IsAvailable.Should().BeTrue();
        importer.Import.Value.FromOwner.Should().BeTrue();
    }

    private sealed class InactiveCommandPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.inactive-command");

        public override void Configure(IPluginBuilder builder)
            => builder.AddCommand<InactiveCommand, string, int>();

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
            => throw new InvalidOperationException("inactive");
    }

    [Command("test.inactive/run", Summary = "A command that must not route.")]
    private sealed class InactiveCommand : ICommand<string, int>
    {
        public Task<int> HandleAsync(
            string input, IExecutionContext context, CancellationToken ct) =>
            Task.FromResult(1);
    }

    [Fact]
    public async Task InactivePluginCommand_IsNotAdvertisedOrDispatched()
    {
        var host = await HostWith(
            (InactiveCommandPlugin.Id, new InactiveCommandPlugin(), TrustLevel.Trusted));

        host.State(InactiveCommandPlugin.Id).Should().Be(PluginState.Failed);
        host.CommandIds(InactiveCommandPlugin.Id).Should().BeEmpty();
        host.Declarations(InactiveCommandPlugin.Id).Should().BeEmpty();
        var dispatch = () => host.DispatchObjectAsync(
            InactiveCommandPlugin.Id,
            new CommandId("test.inactive/run"),
            "input");
        await dispatch.Should().ThrowAsync<KeyNotFoundException>();
    }

    public interface ICycleA
    {
    }

    public interface ICycleB
    {
    }

    private sealed class CycleAPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.cycle-a");

        public override void Configure(IPluginBuilder builder)
        {
            builder.Import<ICycleB>(ImportPolicy.Required);
            builder.Export<ICycleA>(_ => new CycleA());
        }
    }

    private sealed class CycleBPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.cycle-b");

        public override void Configure(IPluginBuilder builder)
        {
            builder.Import<ICycleA>(ImportPolicy.Required);
            builder.Export<ICycleB>(_ => new CycleB());
        }
    }

    private sealed class CycleA : ICycleA
    {
    }

    private sealed class CycleB : ICycleB
    {
    }

    [Fact]
    public async Task RequiredImportCycle_FailsBothPluginsWithReImport()
    {
        var host = await HostWith(
            (CycleAPlugin.Id, new CycleAPlugin(), TrustLevel.Trusted),
            (CycleBPlugin.Id, new CycleBPlugin(), TrustLevel.Trusted));

        host.State(CycleAPlugin.Id).Should().Be(PluginState.Failed);
        host.State(CycleBPlugin.Id).Should().Be(PluginState.Failed);
        host.Diagnostics(CycleAPlugin.Id)
            .Should().Contain(status => status.Point == new ExtensionPointId("re.import")
                && status.Verdict == ContributionVerdict.Misconfigured
                && status.Reason!.Contains("cycle", StringComparison.Ordinal));
        host.Diagnostics(CycleBPlugin.Id)
            .Should().Contain(status => status.Point == new ExtensionPointId("re.import"));
    }

    private sealed class StaticAndDynamicContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.sd-contrib");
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
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (StaticAndDynamicContributor.Id, contributor, TrustLevel.Trusted));

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().HaveCount(2);

        await host.DeactivateAsync();

        contributor.Deactivated.Should().BeTrue();
        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().BeEmpty();
    }

    private sealed class WireDeclarer : TestPlugin
    {
        public static readonly PluginId Id = new("test.wire-declarer");
        public static readonly ExtensionPointId Point = new("test/wire-point");

        public override void Configure(IPluginBuilder builder)
            => builder.DefineExtensionPoint<IFoo>(
                Point,
                new ExtensionPointPolicy(Wire: WireMode.Serializable));
    }

    private sealed class WireDynamicContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.wire-dynamic");

        public override void Configure(IPluginBuilder builder) { }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Contribute<IFoo>(WireDeclarer.Point, new Foo());
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task WireSerializablePointRefusesRuntimeContribution()
    {
        var host = await HostWith(
            (WireDeclarer.Id, new WireDeclarer(), TrustLevel.Trusted),
            (WireDynamicContributor.Id, new WireDynamicContributor(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(WireDeclarer.Point);

        point.Contributions.Should().BeEmpty();
        point.Status.Should().Be(ExtensionPointStatus.Misconfigured);
        host.Diagnostics(WireDynamicContributor.Id)
            .Should().Contain(status => status.ReasonCode == "wire-runtime"
                && status.Verdict == ContributionVerdict.Misconfigured);
    }

    private sealed class DynamicContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.dynamic");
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
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (DynamicContributor.Id, contributor, TrustLevel.Trusted));

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().HaveCount(1);

        contributor.DynamicHandle!.Dispose();

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_Reconciles_Idempotently()
    {
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted);
        host.AddPlugin(ContributesFoo.Id, new ContributesFoo(), TrustLevel.Trusted);

        var point = () => host.ExtensionPoint<IFoo>(Points.Foo);

        await host.BuildAsync();
        point().Contributions.Should().HaveCount(1);

        // Re-applying the same desired set is a no-op — nothing is configured or contributed twice.
        await host.ApplyAsync(new[] { DeclaresFoo.Id, ContributesFoo.Id });
        point().Contributions.Should().HaveCount(1);

        await host.ApplyAsync(Array.Empty<PluginId>());
        point().Contributions.Should().BeEmpty();
        host.State(ContributesFoo.Id).Should().Be(PluginState.Disabled);

        await host.ApplyAsync(new[] { DeclaresFoo.Id, ContributesFoo.Id });
        point().Contributions.Should().HaveCount(1);
        host.State(ContributesFoo.Id).Should().Be(PluginState.Active);
    }

    private sealed class FailingActivator : TestPlugin
    {
        public static readonly PluginId Id = new("test.failing-activator");

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
            => throw new InvalidOperationException("boom");
    }

    [Fact]
    public async Task ActivateFailure_IsIsolated_AndOthersStillActivate()
    {
        var contributor = new ContributesFoo();
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (ContributesFoo.Id, contributor, TrustLevel.Trusted),
            (FailingActivator.Id, new FailingActivator(), TrustLevel.Trusted));

        contributor.Activated.Should().BeTrue();
        host.State(FailingActivator.Id).Should().Be(PluginState.Failed);
        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().HaveCount(1);
    }

    private sealed class DynamicSingleSlotContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.dynamic-single-slot");

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Contribute<IFoo>(Points.Foo, new Foo());
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task DynamicContribution_ToSingleSlot_IsRefused()
    {
        var host = await HostWith(
            (DeclaresSingletonFail.Id, new DeclaresSingletonFail(), TrustLevel.Trusted),
            (DynamicSingleSlotContributor.Id, new DynamicSingleSlotContributor(), TrustLevel.Trusted));

        var point = host.ExtensionPoint<IFoo>(Points.Foo);
        point.Contributions.Should().BeEmpty();
        point.Status.Should().Be(ExtensionPointStatus.Conflicted);
        host.Diagnostics(DynamicSingleSlotContributor.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.Conflicted);
    }

    private sealed class DynamicUnknownContributor : TestPlugin
    {
        public static readonly PluginId Id = new("test.dynamic-unknown");
        public bool Activated;
        public IDisposable? Handle;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Activated = true;
            Handle = context.Contribute<IFoo>(Points.Undeclared, new Foo());
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task DynamicContribution_ToUndeclaredPoint_IsUnknownToHost()
    {
        var contributor = new DynamicUnknownContributor();
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (DynamicUnknownContributor.Id, contributor, TrustLevel.Trusted));

        contributor.Activated.Should().BeTrue();
        host.Diagnostics(DynamicUnknownContributor.Id)
            .Should().Contain(s => s.Verdict == ContributionVerdict.UnknownToHost && s.Point == Points.Undeclared);
    }

    private sealed class SubscribingPlugin : TestPlugin
    {
        public static readonly PluginId Id = new("test.subscriber");
        public int Calls;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            context.Events.Subscribe<EvtMsg>((_, _) =>
            {
                Calls++;
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Deactivate_UnsubscribesPluginEvents()
    {
        var subscriber = new SubscribingPlugin();
        var host = await HostWith((SubscribingPlugin.Id, subscriber, TrustLevel.Trusted));

        await host.SharedEvents.PublishAsync(new EvtMsg());
        subscriber.Calls.Should().Be(1);

        await host.DeactivateAsync();

        await host.SharedEvents.PublishAsync(new EvtMsg());
        subscriber.Calls.Should().Be(1);
    }

    private sealed class RetainsContext : TestPlugin
    {
        public static readonly PluginId Id = new("test.retains-context");
        public IActivationContext? Context;
        public int EventCalls;

        public override void Configure(IPluginBuilder builder)
        {
        }

        public override Task ActivateAsync(IActivationContext context, CancellationToken ct)
        {
            Context = context;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AContextRetainedAfterDeactivationCannotContributeOrSubscribe()
    {
        var plugin = new RetainsContext();
        var host = await HostWith(
            (DeclaresFoo.Id, new DeclaresFoo(), TrustLevel.Trusted),
            (RetainsContext.Id, plugin, TrustLevel.Trusted));

        await host.DeactivateAsync();
        var context = plugin.Context!;
        context.Contribute<IFoo>(Points.Foo, new Foo());
        context.Events.Subscribe<EvtMsg>((_, _) =>
        {
            plugin.EventCalls++;
            return Task.CompletedTask;
        });

        host.ExtensionPoint<IFoo>(Points.Foo).Contributions.Should().BeEmpty();
        await host.SharedEvents.PublishAsync(new EvtMsg());
        plugin.EventCalls.Should().Be(0);
    }

    [Component("test.shared-component", 1)]
    private sealed class SharedComponent
    {
        public string? Value { get; set; }
    }

    private sealed class ComponentContributor(string id) : TestPlugin
    {
        public static readonly PluginId First = new("test.component-first");
        public static readonly PluginId Second = new("test.component-second");
        public PluginId Id { get; } = new(id);

        public override void Configure(IPluginBuilder builder) =>
            builder.Component<SharedComponent>();
    }

    [Fact]
    public async Task DuplicateComponentRegistrationFailsTheLaterPluginWithoutAbortingTheHost()
    {
        var host = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(ComponentContributor.First, new ComponentContributor(ComponentContributor.First.Value), TrustLevel.Trusted);
        host.AddPlugin(ComponentContributor.Second, new ComponentContributor(ComponentContributor.Second.Value), TrustLevel.Trusted);

        await host.BuildAsync();

        host.State(ComponentContributor.First).Should().Be(PluginState.Active);
        host.State(ComponentContributor.Second).Should().Be(PluginState.Failed);
        host.Diagnostics(ComponentContributor.Second)
            .Should().Contain(status => status.Verdict == ContributionVerdict.Misconfigured
                && status.Reason!.Contains("test.shared-component", StringComparison.Ordinal));
    }

    private static async Task<Re.Host.PluginHost> HostWith(params (PluginId Id, IPlugin Plugin, TrustLevel Trust)[] plugins)
    {
        var h = new Re.Host.PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        foreach (var (id, plugin, trust) in plugins)
            h.AddPlugin(id, plugin, trust);
        await h.BuildAsync();
        return h;
    }
}