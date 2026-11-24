using FluentAssertions;
using Re.Abi;
using Re.Application.Snapshotting;
using Re.Cli.Commands;
using Re.Host;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The generic snapshot surface routes by the snapshotable verb: it never picks an
/// ecosystem by registration order, and the plan it prints carries the exclusions and the promise
/// verbatim.</summary>
public sealed class SnapshotDescribeCommandTests
{
    [Fact]
    public async Task DescribesTheTargetsExclusionsAndRestorePromise()
    {
        var describer = new RecordingSnapshots();
        var host = await HostAsync(("eco:test/one", describer, new PluginId("test.one")));

        var output = await new SnapshotDescribeCommand(new SnapshotWorkflow(host)).HandleAsync(
            new SnapshotDescribeInput("subject", "eco:test/one"),
            new NoContext(),
            CancellationToken.None);

        output.Kind.Should().Be("eco:test/one");
        output.Subject.Should().Be("subject");
        output.Targets.Should().Equal("subject/saves", "subject/config");
        output.Excluded.Should().ContainSingle()
            .Which.Reason.Should().Contain("publisher-managed");
        output.Restorable.Should().BeTrue();
        output.Caveat.Should().BeNull();
        describer.Described.Should().Be(new EntityRef("eco:test/one", "subject"));
    }

    [Fact]
    public async Task RendersEveryCoveredTargetAndExclusionWithItsReason()
    {
        var host = await HostAsync(
            ("eco:test/one", new RecordingSnapshots(), new PluginId("test.one")));
        var output = await new SnapshotDescribeCommand(new SnapshotWorkflow(host)).HandleAsync(
            new SnapshotDescribeInput("subject"), new NoContext(), CancellationToken.None);

        var fields = output.Describe();
        fields.Should().Contain(field => field.Label == "Covers" && field.Value == "subject/saves");
        fields.Should().Contain(field => field.Label == "Covers" && field.Value == "subject/config");
        fields.Should().Contain(field => field.Label == "Excluded"
            && field.Value == "subject/mods — publisher-managed content");
        fields.Should().Contain(field => field.Label == "Restorable"
            && field.Value == "yes (byte-exact)");
    }

    [Fact]
    public async Task SeveralSnapshotableEcosystemsRequireAKindRatherThanRegistrationOrder()
    {
        var first = new RecordingSnapshots();
        var second = new RecordingSnapshots();
        var host = await HostAsync(
            ("eco:test/one", first, new PluginId("test.one")),
            ("eco:test/two", second, new PluginId("test.two")));

        var bare = () => new SnapshotDescribeCommand(new SnapshotWorkflow(host)).HandleAsync(
            new SnapshotDescribeInput("subject"), new NoContext(), CancellationToken.None);

        await bare.Should().ThrowAsync<InvalidOperationException>().WithMessage("*--kind*");
        first.Described.Should().BeNull();
        second.Described.Should().BeNull();
    }

    [Fact]
    public async Task NoSnapshotableEcosystemIsRefusedRatherThanSilent()
    {
        var host = await HostAsync();

        var describe = () => new SnapshotDescribeCommand(new SnapshotWorkflow(host)).HandleAsync(
            new SnapshotDescribeInput("subject"), new NoContext(), CancellationToken.None);

        await describe.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*claims the snapshot verb*");
    }

    [Fact]
    public async Task AClaimedVerbWithoutADescriberIsRefused()
    {
        var host = await HostAsync(("eco:test/one", null, new PluginId("test.one")));

        var describe = () => new SnapshotDescribeCommand(new SnapshotWorkflow(host)).HandleAsync(
            new SnapshotDescribeInput("subject", "eco:test/one"),
            new NoContext(),
            CancellationToken.None);

        await describe.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*exports no snapshot describer*");
    }

    private static async Task<PluginHost> HostAsync(
        params (string Kind, RecordingSnapshots? Describer, PluginId Id)[] ecosystems)
    {
        var plugins = new List<(PluginId Id, IPlugin Plugin, TrustLevel Trust)>
        {
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
        };
        plugins.AddRange(ecosystems.Select(ecosystem => (
            ecosystem.Id,
            (IPlugin)new SnapshotPlugin(ecosystem.Kind, ecosystem.Describer),
            TrustLevel.Signed)));

        var host = SurfaceFixture.NewHost(plugins.ToArray());
        await host.BuildAsync();
        return host;
    }

    private sealed class SnapshotPlugin(string kind, ISnapshotable? describer) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    kind, new[] { Aspects.Snapshotable }, "Snapshot test"));
            if (describer is not null)
                builder.Export<ISnapshotable>(_ => describer);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingSnapshots : ISnapshotable
    {
        public EntityRef? Described { get; private set; }

        public Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct)
        {
            Described = subject;
            return Task.FromResult(new SnapshotPlan(
                new[] { $"{subject.Id}/saves", $"{subject.Id}/config" },
                new Promises(Custody.Owned, Verification.ByteExact),
                new[] { ($"{subject.Id}/mods", "publisher-managed content") }));
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
