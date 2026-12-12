using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>What a script sees. Every other suite here asserts on a result object; this one asserts
/// on the number the shell branches on, through the whole surface - dispatch, render, and the
/// adapter's decision about the exit code.
///
/// <para>The distinction being pinned is not "did something go wrong" but "is the subject in the
/// state that was asked for". A consent gate that has not been opened is the platform working:
/// nothing was attempted, so nothing failed, and a person re-runs with the flag. An apply that
/// converged half a subject is not, however it got there - a caller reading zero would install half
/// a game and never learn it.</para>
///
/// <para>Both output modes are covered on purpose. The exit code and the JSON envelope's status are
/// derived from the same decision, and a surface that told a human one thing and a script another
/// would be the worst of the two.</para></summary>
public class ExitCodeTests
{
    private const string Kind = "eco:test.exit/subject";
    private const string Host = "https://publisher.example/objects/";
    private const string Installable = "installable";
    private const string Unreachable = "unreachable";

    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("bytes a publisher published");

    [Fact]
    public async Task AnApplyThatConvergesIsASuccess()
    {
        var (rl, _) = await LauncherAsync();

        var applied = await rl.RunAsync(
            "plan", "apply", Installable, "--kind", Kind, "--allow-sources", "all");

        applied.Exit.Should().Be(0, "everything the plan promised is now in place");
    }

    [Fact]
    public async Task AnApplyRefusedForWantOfConsentIsAFailure()
    {
        var (rl, _) = await LauncherAsync();

        var applied = await rl.RunAsync("plan", "apply", Installable, "--kind", Kind);

        applied.Exit.Should().Be(
            1,
            "nothing was installed: the source consent is missing, and a script that read zero "
            + "would go on to launch a subject that is not there");
    }

    [Fact]
    public async Task AnApplyThatCannotFetchIsAFailureInBothOutputModes()
    {
        var (rl, _) = await LauncherAsync();

        var prose = await rl.RunAsync(
            "plan", "apply", Unreachable, "--kind", Kind, "--allow-sources", "all");
        var machine = await rl.RunAsync(
            "--json", "plan", "apply", Unreachable, "--kind", Kind, "--allow-sources", "all");

        prose.Exit.Should().Be(1, "the address answers 404, so the promise cannot be kept");
        machine.Exit.Should().Be(1, "a JSON consumer branches on the same fact a human reads");

        using var envelope = JsonDocument.Parse(machine.Written.Trim());
        envelope.RootElement.GetProperty("status").GetString().Should().Be(
            "Failure", "the envelope's status is derived from the same decision, not a second one");
        envelope.RootElement.GetProperty("data").GetProperty("failed")
            .EnumerateArray().Should().NotBeEmpty("and the payload still says what went wrong");
    }

    [Fact]
    public async Task ADeclinedLaunchIsNotAFailure()
    {
        var (rl, runner) = await LauncherAsync();
        await rl.RunAsync("plan", "apply", Installable, "--kind", Kind, "--allow-sources", "all");

        var declined = await rl.RunAsync("launch", Installable, "--kind", Kind);

        declined.Exit.Should().Be(
            0,
            "the consent gate held, which is it working; the caller is being asked a question, not "
            + "told about a fault, and answering it is one flag away");
        runner.Starts.Should().Be(0, "nothing may start before --allow-launch is explicit");
    }

    [Fact]
    public async Task ALaunchOfWhatIsInstalledSucceeds()
    {
        var (rl, runner) = await LauncherAsync();
        await rl.RunAsync("plan", "apply", Installable, "--kind", Kind, "--allow-sources", "all");

        var launched = await rl.RunAsync("launch", Installable, "--kind", Kind, "--allow-launch");

        launched.Exit.Should().Be(0, "the process ran and exited cleanly");
        runner.Starts.Should().Be(1);
    }

    [Fact]
    public async Task AProcessThatExitsNonZeroIsAFailedLaunch()
    {
        var (rl, runner) = await LauncherAsync(exitCode: 3);
        await rl.RunAsync("plan", "apply", Installable, "--kind", Kind, "--allow-sources", "all");

        var launched = await rl.RunAsync("launch", Installable, "--kind", Kind, "--allow-launch");

        runner.Starts.Should().Be(1, "the process started; it is its result that is bad");
        launched.Exit.Should().Be(
            1,
            "a launcher whose exit code ignores the game's own is a launcher no script can use. It "
            + "is deliberately not the process's own code: 3 is this ecosystem's word, and one "
            + "exit code cannot mean both 'the launcher failed' and whatever the game meant");
    }

    /// <summary>The real application over a throwaway workspace, one ecosystem that both installs
    /// and starts, and a transport that reaches no network.</summary>
    private static async Task<(SurfaceFixture.CliHarness Rl, RecordingLaunch Runner)> LauncherAsync(
        int exitCode = 0)
    {
        var workspace = new KernelWorkspace(
            Path.Combine(Path.GetTempPath(), $"re-exit-{Guid.NewGuid():N}"));
        var runner = new RecordingLaunch(exitCode);
        var transport = new Canned().Serve(Host + "one.jar", Bytes);

        var harness = await SurfaceFixture.BuildCliAsync(
            SurfaceFixture.ConfigDir(),
            workspace,

            // The real fetcher over a substituted transport: the capability checks a refusal is
            // made of are the ones a deployment runs.
            new HttpFetcher(new HttpClient(transport)),
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (ExitEcosystem.Id, new ExitEcosystem(runner), TrustLevel.Signed));

        return (harness, runner);
    }

    /// <summary>An ecosystem that installs one subject and starts it. Both verbs on one kind
    /// because that is the shape the exit codes are about: the launch of something that was
    /// applied.</summary>
    private sealed class ExitEcosystem(RecordingLaunch runner) : IPlugin
    {
        public static readonly PluginId Id = new("test.exit-eco");

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(
                    Kind, [Aspects.Reconcilable, Aspects.Launchable], "Exit code test"));
            builder.Contribute(
                VocabularyPoints.Sources,
                new SourceDeclaration("net", Host, "where this ecosystem's objects are published"));
            builder.Export<IReconcilable>(_ => new OneFetch());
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

    /// <summary>One step: one address read, one target written, one publisher digest. The
    /// unreachable subject differs only in the address, so a failure can only be about the
    /// fetch.</summary>
    private sealed class OneFetch : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            var url = Host + (subject.Id == Unreachable ? "missing.jar" : "one.jar");
            var target = $"{subject.Id}/one.jar";

            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                new PlannedStep(
                    new StepEnvelope(
                        new StepId(target),
                        [
                            new Effect(
                                "net", url, Write: false, ExactBytes: Bytes.LongLength),
                            new Effect("fs", target, Write: true),
                        ],
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("test.exit/fetch@1", default)),
                    new Dictionary<string, string> { [target] = Promise.Of(Bytes) }),
            ]);
        }
    }

    /// <summary>A launch that runs a shell exiting with a chosen code, through the kernel's own
    /// starter - the exit code has to survive the supervisor, the result and the adapter, and a
    /// stubbed starter would prove none of that.</summary>
    private sealed class RecordingLaunch(int exitCode) : ILaunchable
    {
        private string ExecutablePath { get; } = TestProcess.Executable(
            Path.Combine(Path.GetTempPath(), $"re-exit-{Guid.NewGuid():N}"),
            $"exit {exitCode}");

        /// <summary>How many times the process boundary was reached.</summary>
        public int Starts { get; private set; }

        public Task<LaunchDescription> DescribeAsync(
            EntityRef subject,
            LaunchRequest request,
            CancellationToken ct) =>
            Task.FromResult(new LaunchDescription(
                Executable: ExecutablePath,
                Arguments: [],
                WorkingArea: subject.Id,
                Areas: new Dictionary<string, string>(),
                Secrets: new Dictionary<string, SecretRef>(),
                Ownership: ProcessOwnership.Platform,
                Caveat: null));

        public async Task<ProcessOutcome> StartAsync(
            EntityRef subject,
            LaunchRequest request,
            LaunchDescription approved,
            IProcessStarter starter,
            CancellationToken ct)
        {
            Starts++;
            return await starter.StartAsync(new ProcessSpec(
                Executable: ExecutablePath,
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

    /// <summary>A transport that answers from a table; an address nobody put in it answers 404.
    /// </summary>
    private sealed class Canned : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _canned = new(StringComparer.Ordinal);

        /// <summary>Serves <paramref name="bytes"/> at <paramref name="url"/>.</summary>
        public Canned Serve(string url, byte[] bytes)
        {
            _canned[url] = bytes;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_canned.TryGetValue(request.RequestUri!.ToString(), out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
