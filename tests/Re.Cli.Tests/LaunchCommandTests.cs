using FluentAssertions;
using Re.Abi;
using Re.Application.Launching;
using Re.Cli;
using Re.Cli.Commands;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The process surface routes by vocabulary, requires explicit consent and gives the
/// ecosystem only a one-shot kernel starter.</summary>
public sealed class LaunchCommandTests
{
    [Fact]
    public async Task WithoutConsentNoProcessBoundaryIsReached()
    {
        var runner = new RecordingLaunch();
        var (host, workspace) = await HostAsync(("eco:test/one", runner, new PluginId("test.one")));

        var output = await new LaunchCommand(host, workspace).HandleAsync(
            new LaunchInput("subject"), new NoContext(), CancellationToken.None);

        output.Approved.Should().BeFalse();
        output.Started.Should().BeFalse();
        runner.Starts.Should().Be(0);
        runner.Request.Should().BeNull();
        (await new JournalShowCommand(workspace).HandleAsync(
            new JournalShowInput(null), new NoContext(), CancellationToken.None))
            .Total.Should().Be(0);
    }

    [Fact]
    public async Task ConsentRunsExactlyOneJournalledProcessRequest()
    {
        var runner = new RecordingLaunch();
        var (host, workspace) = await HostAsync(("eco:test/one", runner, new PluginId("test.one")));

        var output = await new LaunchCommand(host, workspace).HandleAsync(
            new LaunchInput("subject", AllowLaunch: true, Identity: "chosen-one"),
            new NoContext(), CancellationToken.None);

        output.Approved.Should().BeTrue();
        output.Successful.Should().BeTrue();
        runner.Starts.Should().Be(1);
        runner.Request.Should().Be(new LaunchRequest(LaunchIdentity.Named("chosen-one")));
        runner.Approved.Should().BeEquivalentTo(
            runner.Description,
            "the approved snapshot carries the same values even when it freezes the runner's "
            + "mutable collection instances");
        var journal = await new JournalShowCommand(workspace).HandleAsync(
            new JournalShowInput(null), new NoContext(), CancellationToken.None);
        journal.Rows.Should().HaveCount(2);
        journal.Rows.Select(row => row.Kind).Should().Equal("Intent", "Outcome");
    }

    [Fact]
    public async Task AnUndescribableRuntimeIsRefusedBeforeConsentOrJournal()
    {
        var runner = new RecordingLaunch { DescriptionFailure = "Java 17 is not installed" };
        var (host, workspace) = await HostAsync(("eco:test/one", runner, new PluginId("test.one")));

        var output = await new LaunchCommand(host, workspace).HandleAsync(
            new LaunchInput("subject", AllowLaunch: true, Executable: "/wrong/java"),
            new NoContext(), CancellationToken.None);

        output.Refusal.Should().NotBeNull();
        var refusal = output.Refusal!;
        refusal.Code.Should().Be("launch.undescribable");
        refusal.Message.Should().Be(
            "No process effect can be proposed until the launch is describable.");
        refusal.Next.Should().Contain("Java 17 is not installed");
        output.Approved.Should().BeFalse();
        output.Succeeded.Should().BeFalse();
        runner.Starts.Should().Be(0);
        (await new JournalShowCommand(workspace).HandleAsync(
            new JournalShowInput(null), new NoContext(), CancellationToken.None))
            .Total.Should().Be(0);
    }

    [Fact]
    public async Task SeveralLaunchableEcosystemsRequireAKindRatherThanRegistrationOrder()
    {
        var first = new RecordingLaunch();
        var second = new RecordingLaunch();
        var (host, workspace) = await HostAsync(
            ("eco:test/one", first, new PluginId("test.one")),
            ("eco:test/two", second, new PluginId("test.two")));

        var bare = () => new LaunchCommand(host, workspace).HandleAsync(
            new LaunchInput("subject", AllowLaunch: true),
            new NoContext(), CancellationToken.None);

        var output = await bare();

        output.Refusal.Should().NotBeNull();
        var refusal = output.Refusal!;
        refusal.Code.Should().Be("launch.ambiguous-kind");
        refusal.Message.Should().Contain("--kind");
        first.Starts.Should().Be(0);
        second.Starts.Should().Be(0);
    }

    [Fact]
    public async Task DetachedLaunchOutputCarriesTheSessionId()
    {
        var runner = new RecordingLaunch();
        var (host, workspace) = await HostAsync(("eco:test/one", runner, new PluginId("test.one")));
        var workflow = new LaunchWorkflow(
            host, workspace, managedHost: new RecordingManagedHost());

        var output = await new LaunchCommand(workflow).HandleAsync(
            new LaunchInput("subject", AllowLaunch: true, Detach: true),
            new NoContext(), CancellationToken.None);

        output.Approved.Should().BeTrue();
        output.Started.Should().BeTrue();
        output.Detached.Should().BeTrue();
        output.SessionId.Should().Be("managed-session");
        output.ExitCode.Should().BeNull();
        output.Describe().Should().Contain(
            field => field.Label == "Session" && field.Value == "managed-session");
    }

    private sealed class RecordingManagedHost : IManagedProcessHost
    {
        public Task<ManagedProcessStatus> StartAsync(
            ManagedProcessSpec spec, CancellationToken ct = default) =>
            Task.FromResult(new ManagedProcessStatus(
                "managed-session",
                4242,
                Running: true,
                ExitCode: null,
                OutputPath: "/tmp/managed-session.log",
                StartedAt: DateTimeOffset.UtcNow,
                Error: null,
                ProcessStartedAt: DateTimeOffset.UtcNow));

        public IReadOnlyList<ManagedProcessStatus> List() => [];

        public ManagedProcessStatus? Find(string id) => null;

        public Task StopAsync(string id, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> ReadOutputAsync(
            string id, int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult(string.Empty);
    }

    private static async Task<(PluginHost Host, KernelWorkspace Workspace)> HostAsync(
        params (string Kind, RecordingLaunch Runner, PluginId Id)[] ecosystems)
    {
        var plugins = new List<(PluginId Id, IPlugin Plugin, TrustLevel Trust)>
        {
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
        };
        plugins.AddRange(ecosystems.Select(e =>
            (e.Id, (IPlugin)new LaunchPlugin(e.Kind, e.Runner), TrustLevel.Signed)));

        var host = SurfaceFixture.NewHost(plugins.ToArray());
        await host.BuildAsync();
        var workspace = new KernelWorkspace(
            Path.Combine(Path.GetTempPath(), $"re-launch-command-{Guid.NewGuid():N}"));
        Directory.CreateDirectory(Path.Combine(workspace.World, "subject"));
        return (host, workspace);
    }

    private sealed class LaunchPlugin(string kind, RecordingLaunch runner) : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(kind, new[] { Aspects.Launchable }, "Launch test"));
            builder.Export<ILaunchable>(_ => runner);
            builder.Export<IStorageBoundaryProvider>(_ => new SubjectStorageBoundaries());
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class SubjectStorageBoundaries : IStorageBoundaryProvider
    {
        public Task<StorageBoundaryDeclaration> DescribeAsync(
            EntityRef subject,
            CancellationToken ct) =>
            Task.FromResult(new StorageBoundaryDeclaration(
                [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
                []));
    }

    private sealed class RecordingLaunch : ILaunchable
    {
        private static readonly string LaunchExecutable = TestProcess.Executable(
            Path.Combine(Path.GetTempPath(), $"re-launch-{Guid.NewGuid():N}"),
            "exit 0");

        public int Starts { get; private set; }
        public LaunchRequest? Request { get; private set; }
        public LaunchDescription? Approved { get; private set; }
        public string? DescriptionFailure { get; init; }
        public LaunchDescription Description { get; } = new(
            Executable: LaunchExecutable,
            Arguments: [],
            WorkingArea: "subject",
            Areas: new Dictionary<string, string>(),
            Secrets: new Dictionary<string, SecretRef>(),
            Ownership: ProcessOwnership.Platform,
            Caveat: null);

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) => DescriptionFailure is null
                ? Task.FromResult(Description)
                : Task.FromException<LaunchDescription>(
                    new InvalidOperationException(DescriptionFailure));

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            Request = request;
            Approved = approved;
            return await starter.StartAsync(new ProcessSpec(
                Executable: LaunchExecutable,
                Arguments: [],
                WorkingArea: subject.Id,
                Areas: new Dictionary<string, string>(),
                Environment: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                WaitForExit: true,
                Censor: new Dictionary<string, string>(),
                Ownership: ProcessOwnership.Platform), ct);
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
