using FluentAssertions;
using Re.Abi;
using Re.Application.Inspection;
using Re.Cli.Commands;
using Re.Host;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The generic inspection surfaces route through their verbs and services: settings come
/// from a presentable describer, containment from a storage-boundary provider, and kinds print the
/// live declarations without inventing a kind.</summary>
public sealed class SubjectInspectionCommandTests
{
    [Fact]
    public async Task PresentDescribesSettingsThroughThePresentableVerb()
    {
        var settings = new RecordingSettings
        {
            Fields =
            [
                new("maxMemoryMiB", "int", "Maximum JVM heap (MiB)", "4096", null, false),
                new("gameVersion", "string", "Minecraft version", "1.20.1", null, true),
            ],
        };
        var host = await HostAsync(new InspectionPlugin(
            "eco:test/instance", [Aspects.Presentable], settings, null));

        var output = await new PresentCommand(new PresentationWorkflow(host)).HandleAsync(
            new PresentInput("subject", "eco:test/instance"),
            new NoContext(),
            CancellationToken.None);

        output.Kind.Should().Be("eco:test/instance");
        output.Subject.Should().Be("subject");
        output.Settings.Select(field => field.Name).Should()
            .Equal("maxMemoryMiB", "gameVersion");
        var rendered = PresenterTestSupport.Render(new PresentPresenter(), output).Text;
        rendered.Should().Contain("maxMemoryMiB").And.Contain("editable")
            .And.Contain("gameVersion").And.Contain("read-only");
        settings.Described.Should().Be(new EntityRef("eco:test/instance", "subject"));
    }

    [Fact]
    public async Task ContainDescribesWritableRootsAndSealedSubtrees()
    {
        var boundaries = new RecordingBoundaries();
        var host = await HostAsync(new InspectionPlugin(
            "eco:test/instance", [], null, boundaries));

        var output = await new ContainCommand(new ContainmentWorkflow(host)).HandleAsync(
            new ContainInput("subject", "eco:test/instance"),
            new NoContext(),
            CancellationToken.None);

        output.WritableRoots.Should().ContainSingle().Which.Target.Should().Be("subject");
        output.SealedSubtrees.Should().ContainSingle().Which.Reason.Should().Be("user-saves");
        var rendered = PresenterTestSupport.Render(new ContainPresenter(), output).Text;
        rendered.Should().Contain("Sealed").And.Contain("user-saves");
        boundaries.Described.Should().Be(new EntityRef("eco:test/instance", "subject"));
    }

    [Fact]
    public async Task AContainmentRequestSkipsKindsWithoutAProvider()
    {
        var boundaries = new RecordingBoundaries();
        var host = await HostAsync(
            new InspectionPlugin("eco:test/plain", [], null, null),
            new InspectionPlugin("eco:test/storage", [], null, boundaries));

        var output = await new ContainCommand(new ContainmentWorkflow(host)).HandleAsync(
            new ContainInput("subject"),
            new NoContext(),
            CancellationToken.None);

        output.Kind.Should().Be("eco:test/storage");
    }

    [Fact]
    public async Task SeveralPresentableKindsRequireAKindRatherThanRegistrationOrder()
    {
        var host = await HostAsync(
            new InspectionPlugin("eco:test/one", [Aspects.Presentable], new RecordingSettings(), null),
            new InspectionPlugin("eco:test/two", [Aspects.Presentable], new RecordingSettings(), null));

        var present = () => new PresentCommand(new PresentationWorkflow(host)).HandleAsync(
            new PresentInput("subject"), new NoContext(), CancellationToken.None);

        await present.Should().ThrowAsync<InvalidOperationException>().WithMessage("*--kind*");
    }

    [Fact]
    public async Task PresentRefusesAClaimWithoutADescriber()
    {
        var host = await HostAsync(new InspectionPlugin(
            "eco:test/instance", [Aspects.Presentable], null, null));

        var present = () => new PresentCommand(new PresentationWorkflow(host)).HandleAsync(
            new PresentInput("subject", "eco:test/instance"),
            new NoContext(),
            CancellationToken.None);

        await present.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*exports no settings describer*");
    }

    [Fact]
    public async Task KindsListsTheVerbClaimsAndStorageCapability()
    {
        var host = await HostAsync(
            new InspectionPlugin(
                "eco:test/instance",
                [Aspects.Presentable, Aspects.Reconcilable],
                new RecordingSettings(),
                new RecordingBoundaries()));

        var output = await new KindsCommand(host).HandleAsync(
            new KindsInput(), new NoContext(), CancellationToken.None);

        var kind = output.Kinds.Should().ContainSingle().Which;
        kind.Kind.Should().Be("eco:test/instance");
        kind.Aspects.Should().Contain(new[] { Aspects.Presentable.Value, Aspects.Reconcilable.Value });
        kind.DescribesStorage.Should().BeTrue();
        PresenterTestSupport.Render(new KindsPresenter(), output).Text
            .Should().Contain("eco:test/instance").And.Contain("described");
    }

    [Fact]
    public async Task ListRoutesThroughTheEnumerableVerb()
    {
        var provider = new RecordingEnumeration();
        var host = await HostAsync(new InspectionPlugin(
            "eco:test/instance",
            [Aspects.Enumerable],
            null,
            null,
            provider));

        var output = await new EnumerateCommand(new EnumerationWorkflow(host)).HandleAsync(
            new EnumerateInput("eco:test/instance"),
            new NoContext(),
            CancellationToken.None);

        output.Kind.Should().Be("eco:test/instance");
        output.Entries.Should().ContainSingle().Which.Id.Should().Be("one");
        provider.Requests.Should().ContainSingle();
    }

    private static async Task<PluginHost> HostAsync(params InspectionPlugin[] ecosystems)
    {
        var plugins = new List<(PluginId Id, IPlugin Plugin, TrustLevel Trust)>
        {
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
        };
        for (var index = 0; index < ecosystems.Length; index++)
            plugins.Add((new PluginId($"test.inspection.{index}"), ecosystems[index], TrustLevel.Signed));

        var host = SurfaceFixture.NewHost(plugins.ToArray());
        await host.BuildAsync();
        return host;
    }

    private sealed class InspectionPlugin(
        string kind,
        AspectId[] aspects,
        IPresentable? settings,
        IStorageBoundaryProvider? boundaries,
        IEnumerableSubject? enumerable = null) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(kind, aspects, "Inspection test"));
            if (settings is not null)
                builder.Export<IPresentable>(_ => settings);
            if (boundaries is not null)
                builder.Export<IStorageBoundaryProvider>(_ => boundaries);
            if (enumerable is not null)
                builder.Export<IEnumerableSubject>(_ => enumerable);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingEnumeration : IEnumerableSubject
    {
        public List<EnumerationRequest> Requests { get; } = [];

        public Task<EnumerationPage> EnumerateAsync(EnumerationRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new EnumerationPage(
                [new EnumerationEntry("one", "One", "detail")],
                "next"));
        }
    }

    private sealed class RecordingSettings : IPresentable
    {
        public IReadOnlyList<SettingField> Fields { get; init; } = [];
        public EntityRef? Described { get; private set; }

        public Task<IReadOnlyList<SettingField>> DescribeAsync(
            EntityRef subject, CancellationToken ct)
        {
            Described = subject;
            return Task.FromResult(Fields);
        }
    }

    private sealed class RecordingBoundaries : IStorageBoundaryProvider
    {
        public EntityRef? Described { get; private set; }

        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject, CancellationToken ct)
        {
            Described = subject;
            return Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
                [new SealedSubtreeDeclaration(
                    "fs", $"{subject.Id}/saves", "user-saves", Custody.Borrowed)]));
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
