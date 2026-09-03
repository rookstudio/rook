using FluentAssertions;
using Re.Abi;
using Re.Sample.Backup;
using Re.Sample.Foreign;
using Re.Vocab.Core;

namespace Re.Host.Tests;

/// <summary>The payoff test: a plugin that names no game serves ecosystems that share nothing.
///
/// <para>This is the claim the whole platform is built to make good on, so it is tested directly
/// rather than argued for. The backup plugin selects subjects by VERB, and two deliberately dissimilar
/// ecosystems answer it — one owning its own bytes, one whose payload belongs to a store behind DRM.
/// Neither knows about the plugin; the plugin knows about neither.</para>
///
/// <para>The second ecosystem is the important one. It cannot promise byte rollback and cannot include
/// its payload in a snapshot, and the test asserts that the platform carries that limitation THROUGH
/// to the report instead of flattening it into a success. A platform that reported both the same way
/// would be lying about one of them.</para></summary>
public class CrossEcosystemPayoffTests
{
    private const string OwnKind = "eco:sample.own/profile";

    private static readonly SubjectKindDeclaration[] Kinds =
    {
        // An ecosystem that owns everything it manages: byte-exact, fully restorable.
        new(OwnKind,
            new[] { Aspects.Launchable, Aspects.Reconcilable, Aspects.Snapshotable }, "Own profile"),

        // The inconvenient one: payload owned by a store, behind DRM, not reconcilable at all.
        new(ForeignTitlePlugin.Kind,
            new[] { Aspects.Launchable, Aspects.Snapshotable, Aspects.Presentable }, "Foreign title"),

        // And one that claims nothing relevant. It must be skipped in silence: not claiming a verb is
        // degradation, never an error.
        new("eco:sample.bare/thing", Array.Empty<AspectId>(), "Bare thing"),
    };

    [Fact]
    public async Task ABackupPluginThatNamesNoGameServesTwoUnrelatedEcosystems()
    {
        var ownSubject = new EntityRef(OwnKind, "profile-1");
        var foreignSubject = new EntityRef(ForeignTitlePlugin.Kind, "store-app-42");
        var bareSubject = new EntityRef("eco:sample.bare/thing", "thing-9");

        var ownReport = await PlanFor(new OwnSnapshots(), ownSubject, OwnKind);
        var foreignReport = await PlanFor(new ForeignAdapter(), foreignSubject, ForeignTitlePlugin.Kind);
        var bareReports = await new BackupService(new Container(new OwnSnapshots()))
            .PlanAsync(Kinds, new[] { (bareSubject, "eco:sample.bare/thing") }, CancellationToken.None);

        // The ecosystem that owns its bytes gets the full promise.
        ownReport.Restorable.Should().BeTrue();
        ownReport.Excluded.Should().BeEmpty();
        ownReport.Caveat.Should().BeNull();

        // The inconvenient one gets an honest partial answer, and the limitation survives the trip.
        foreignReport.Covered.Should().NotBeEmpty("its own overlay is still worth capturing");
        foreignReport.Excluded.Should().ContainSingle()
            .Which.Reason.Should().Contain("never captured",
                "the reason must reach the report verbatim; a surface shows it to the user");
        foreignReport.Restorable.Should().BeTrue(
            "the overlay it does own is byte-exact — the caveat is about what is excluded, " +
            "not about what is captured");

        // And an ecosystem that claimed nothing is simply absent.
        bareReports.Should().BeEmpty("a subject whose kind claims no verb is skipped, not failed");
    }

    [Fact]
    public async Task TheForeignEcosystemNeverPromisesWhatItCannotDeliver()
    {
        var subject = new EntityRef(ForeignTitlePlugin.Kind, "store-app-42");

        var launch = await new ForeignAdapter().Launch.DescribeAsync(subject, CancellationToken.None);

        launch.Ownership.Should().Be(ProcessOwnership.Handoff,
            "the store owns the process; claiming otherwise would fake precision we do not have");
        launch.Caveat.Should().NotBeNullOrWhiteSpace(
            "the loss of telemetry precision is stated, not hidden");

        // The token is a placeholder, never a value: this is what keeps a secret out of every dry-run,
        // plan, log and exported manifest.
        launch.Arguments.Should().Contain("{session-token}");
        launch.Arguments.Should().NotContain(a => a.Contains("secret://", StringComparison.Ordinal),
            "an argument list must not carry a resolved secret");
        launch.Secrets.Should().ContainKey("{session-token}");
    }

    [Fact]
    public async Task SettingsOfAnUnknownGameRenderFromItsSchema()
    {
        // A surface has never seen this ecosystem and still has everything it needs to draw a form —
        // which is the same data a CLI turns into flags (ADR 0004).
        var fields = await new ForeignAdapter().Settings.DescribeAsync(
            new EntityRef(ForeignTitlePlugin.Kind, "store-app-42"), CancellationToken.None);

        fields.Should().NotBeEmpty();
        fields.Should().Contain(f => f.ReadOnly,
            "something owned by the store is shown, not offered for editing");
        fields.Should().Contain(f => f.Type == "enum" && f.Choices != null && f.Choices.Count > 1,
            "an enum carries its choices, so a surface never guesses them");
    }

    [Fact]
    public void PromisesAreComputedFromCustodyAndVerifiability()
    {
        // The honest-degradation matrix is a property of the type, not a quality of an implementation.
        new Promises(Custody.Owned, Verification.ByteExact).ByteRollback.Should().BeTrue();
        new Promises(Custody.Foreign, Verification.ByteExact).ByteRollback.Should().BeFalse();
        new Promises(Custody.Foreign, Verification.ByteExact).Deletable.Should().BeFalse(
            "an install laid down by another tool is adopted, never annexed");
        new Promises(Custody.Owned, Verification.None).DriftDetectable.Should().BeFalse();
        new Promises(Custody.Borrowed, Verification.RevisionToken).Caveat.Should().NotBeNull(
            "every missing promise has words a surface can show");
    }

    private static async Task<BackupReport> PlanFor(
        object provider, EntityRef subject, string kind)
    {
        var snapshots = provider is ForeignAdapter adapter
            ? adapter.Snapshots
            : (ISnapshotable)provider;

        var reports = await new BackupService(new Container(snapshots))
            .PlanAsync(Kinds, new[] { (subject, kind) }, CancellationToken.None);

        return reports.Should().ContainSingle().Subject;
    }

    /// <summary>An ecosystem that owns its own bytes end to end.</summary>
    private sealed class OwnSnapshots : ISnapshotable
    {
        public Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct) =>
            Task.FromResult(new SnapshotPlan(
                new[] { $"{subject.Id}/saves", $"{subject.Id}/config" },
                new Promises(Custody.Owned, Verification.ByteExact),
                Array.Empty<(string, string)>()));
    }

    /// <summary>Reaches the sample ecosystem's verb implementations, which are internal to it — the
    /// plugin exports them, and here the test resolves them the way the host would.</summary>
    private sealed class ForeignAdapter
    {
        private readonly Dictionary<Type, object> _exports = new();

        public ForeignAdapter()
        {
            var plugin = new ForeignTitlePlugin();
            plugin.Configure(new CapturingBuilder(_exports));
        }

        public ISnapshotable Snapshots => (ISnapshotable)_exports[typeof(ISnapshotable)];

        public ILaunchable Launch => (ILaunchable)_exports[typeof(ILaunchable)];

        public IPresentable Settings => (IPresentable)_exports[typeof(IPresentable)];
    }

    /// <summary>Captures what a plugin exports during Configure, standing in for the host's container.</summary>
    private sealed class CapturingBuilder(Dictionary<Type, object> exports) : IPluginBuilder
    {
        public PluginId Id => ForeignTitlePlugin.Id;

        public void Export<TService>(Func<IServiceProvider, TService> factory) where TService : class =>
            exports[typeof(TService)] = factory(new Container(null))!;

        public void DefineExtensionPoint<TContribution>(
            ExtensionPointId id, ExtensionPointPolicy policy)
        {
            // not needed by this test
        }

        public void Contribute<TContribution>(
            ExtensionPointId id, TContribution contribution, ContributionMeta? meta = null)
        {
            // not needed by this test
        }

        public void Contribute<TContribution>(
            ExtensionPointId id, Func<IServiceProvider, TContribution> factory,
            ContributionMeta? meta = null)
        {
            // not needed by this test
        }

        public IImport<TService> Import<TService>(ImportPolicy policy = ImportPolicy.Optional)
            where TService : class => throw new NotSupportedException();

        public void AddCommand<TCommand, TIn, TOut>() where TCommand : ICommand<TIn, TOut>
        {
            // not needed by this test
        }

        public void AddService<TService, TImplementation>()
            where TImplementation : class, TService
        {
            // not needed by this test
        }

        public IComponentBuilder<TComponent> Component<TComponent>() where TComponent : class =>
            throw new NotSupportedException();
    }

    /// <summary>Minimal container handing back one aspect implementation.</summary>
    private sealed class Container(ISnapshotable? snapshots) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ISnapshotable) ? snapshots : null;
    }
}
