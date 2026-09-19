using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Cli;
using Re.Cli.Commands;
using Re.Contracts.Commands;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>Consent for the second effect family, end to end through the surface: an ecosystem
/// declares where it needs to reach, <c>plan show</c> prints it, and <c>--allow-sources</c> is the
/// only thing that turns a declaration into a request. Nothing else in the platform may.
///
/// <para>The transport answers from a table, so the assertion that carries the most weight is that
/// an address was never asked for. A test against a real host could not make it, and a test with a
/// fake fetcher would prove nothing about the capability checks - so the fetcher here is the real
/// one, over a substituted transport.</para></summary>
public class SourceConsentTests
{
    private const string Subject = "download-profile";
    private const string ArchiveSubject = "archive-profile";
    private const string Stray = "stray-profile";
    private const string Host = "https://publisher.example/objects/";
    private const string Elsewhere = "https://elsewhere.example/objects/";

    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("bytes a publisher published");
    private static readonly byte[] NativeArchive = Archive(
        ("META-INF/hidden.so", "metadata"),
        ("linux/libnative.so", "native"),
        ("readme.txt", "ignored"));

    [Fact]
    public async Task WithoutConsentTheFetchIsRefusedAndNothingIsRequested()
    {
        var (host, workspace, canned, fetcher) = await HostAsync();

        var output = await new PlanApplyCommand(host, workspace, fetcher).HandleAsync(
            new PlanApplyInput(Subject), new NoContext(), CancellationToken.None);

        output.Applied.Should().Be(0);
        output.Failed.Should().ContainSingle().Which.Should().Contain("capability.ungranted",
            "a plan refused for want of consent says so by name: the refusal is the platform's "
            + "decision, not a broken step, and only one of those a person can act on");
        output.UnconsentedSources.Should().Equal([Host],
            "and it says which consent it wanted, or the person is left guessing at a flag");
        canned.Requested.Should().BeEmpty(
            "refused before a packet moves: the publisher never learns that a plan ran at all");
        File.Exists(Path.Combine(workspace.World, Subject, "one.jar")).Should().BeFalse();
    }

    [Theory]
    [InlineData(Host)]
    [InlineData("all")]
    public async Task ConsentToWhatWasDeclaredLetsTheBytesLand(string allowed)
    {
        var (host, workspace, canned, fetcher) = await HostAsync();

        var output = await new PlanApplyCommand(host, workspace, fetcher).HandleAsync(
            new PlanApplyInput(Subject, AllowSources: allowed),
            new NoContext(), CancellationToken.None);

        output.Failed.Should().BeEmpty();
        output.Applied.Should().Be(1);
        output.UnconsentedSources.Should().BeEmpty();
        canned.Requested.Should().Equal([Host + "one.jar"],
            "exactly the address the plan declared, once - 'all' is bounded by the declaration, so "
            + "it grants what plan show printed rather than whatever a step turns out to ask for");
        File.ReadAllBytes(Path.Combine(workspace.World, Subject, "one.jar")).Should().Equal(Bytes);
    }

    [Fact]
    public async Task ApplyFetchesProjectsAndThenSkipsTheSatisfiedGeneration()
    {
        var (host, workspace, canned, fetcher) = await HostAsync();
        var command = new PlanApplyCommand(host, workspace, fetcher);

        var first = await command.HandleAsync(
            new PlanApplyInput(ArchiveSubject, AllowSources: "all"),
            new NoContext(), CancellationToken.None);
        var second = await command.HandleAsync(
            new PlanApplyInput(ArchiveSubject, AllowSources: "all"),
            new NoContext(), CancellationToken.None);

        first.Failed.Should().BeEmpty();
        first.Applied.Should().Be(2, "the archive must arrive before its projection runs");
        second.Failed.Should().BeEmpty();
        second.Applied.Should().Be(0);
        second.Skipped.Should().Be(2, "both source bytes and derived tree are promised");
        canned.Requested.Should().Equal(Host + "native.jar");
        var generation = Path.Combine(
            workspace.World, ArchiveSubject, "natives", "generation");
        File.ReadAllText(Path.Combine(generation, "libnative.so")).Should().Be("native");
        File.Exists(Path.Combine(generation, "hidden.so")).Should().BeFalse();
    }

    [Fact]
    public async Task APrefixNothingDeclaredCannotBeConsentedTo()
    {
        var (host, workspace, canned, fetcher) = await HostAsync();

        var apply = () => new PlanApplyCommand(host, workspace, fetcher).HandleAsync(
            new PlanApplyInput(Subject, AllowSources: Elsewhere),
            new NoContext(), CancellationToken.None);

        (await apply.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*nothing declared these sources*",
                "consent answers a declaration; a caller who could name a host would be widening "
                + "reach rather than allowing it, and the ecosystem never asked to go there");
        canned.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task APlanReachingWhereItsEcosystemNeverDeclaredIsRefusedInItsOwnDryRun()
    {
        var (host, workspace, canned, fetcher) = await HostAsync();

        var shown = await new PlanShowCommand(host, workspace, fetcher).HandleAsync(
            new PlanShowInput(Stray), new NoContext(), CancellationToken.None);

        shown.Sources.Should().ContainSingle().Which.Prefix.Should().Be(Host,
            "what an ecosystem declared is what a person is shown, whatever its plan asks for");
        shown.Stages.Should().ContainSingle().Which.Refusals
            .Should().Equal(["capability.ungranted"],
                "a dry run grants the whole declared reach, so a refusal it still reports is the "
                + "plan's own - this is where an ecosystem is caught reaching past its own "
                + "declaration, before anyone is asked to consent to anything");

        // And consenting to everything that WAS declared changes nothing about it.
        var output = await new PlanApplyCommand(host, workspace, fetcher).HandleAsync(
            new PlanApplyInput(Stray, AllowSources: "all"),
            new NoContext(), CancellationToken.None);

        output.Failed.Should().ContainSingle().Which.Should().Contain("capability.ungranted");
        canned.Requested.Should().BeEmpty(
            "consent to a declared host is not consent to a host nobody declared, and the two are "
            + "never summed into 'the plan may download'");
    }

    /// <summary>The real composition root plus one ecosystem that downloads, over a throwaway
    /// workspace and a transport that reaches no network.</summary>
    private static async Task<(
        PluginHost Host, KernelWorkspace Workspace, Canned Canned, IFetcher Fetcher)> HostAsync()
    {
        var workspace = new KernelWorkspace(
            Path.Combine(Path.GetTempPath(), $"re-consent-{Guid.NewGuid():N}"));

        var host = SurfaceFixture.NewHost(
            (PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted),
            (DownloadingEcosystem.Id, new DownloadingEcosystem(), TrustLevel.Signed));
        await host.BuildAsync();

        var canned = new Canned()
            .Serve(Host + "one.jar", Bytes)
            .Serve(Host + "native.jar", NativeArchive);

        // The real fetcher, so every capability check in this test is the one a deployment runs;
        // only the transport is substituted.
        return (host, workspace, canned, new HttpFetcher(new HttpClient(canned)));
    }

    /// <summary>An ecosystem that fetches: it declares one host, and plans a download for one
    /// subject inside it and for another outside it, which is how a declaration is proved to bound
    /// anything at all.</summary>
    private sealed class DownloadingEcosystem : IPlugin
    {
        public static readonly PluginId Id = new("test.downloading-eco");

        public const string Kind = "eco:test.downloading/profile";

        public void Configure(IPluginBuilder builder)
        {
            builder.Contribute(
                VocabularyPoints.SubjectKinds,
                new SubjectKindDeclaration(Kind, [Aspects.Reconcilable], DisplayName: "Downloads"));
            builder.Contribute(
                VocabularyPoints.Sources,
                new SourceDeclaration("net", Host, "where this ecosystem's objects are published"));
            builder.Export<IReconcilable>(_ => new DownloadPlan());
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

    /// <summary>One step: one address read from outside, one target written, and the digest the
    /// publisher would have published for it. The shape the kernel routes on, with nothing about
    /// this ecosystem in it.</summary>
    private sealed class DownloadPlan : IReconcilable
    {
        public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
        {
            if (subject.Id == ArchiveSubject)
                return Task.FromResult<IReadOnlyList<PlannedStep>>(ArchivePlan(subject.Id));

            // The stray subject reaches a host this ecosystem never declared; everything else is
            // identical, so the refusal can only be about the declaration.
            var source = (subject.Id == Stray ? Elsewhere : Host) + "one.jar";
            var target = $"{subject.Id}/one.jar";

            return Task.FromResult<IReadOnlyList<PlannedStep>>([
                Fetch(target, source, Promise.Of(Bytes), Bytes.LongLength),
            ]);
        }

        private static IReadOnlyList<PlannedStep> ArchivePlan(string subject)
        {
            var source = $"{subject}/libraries/native.jar";
            var target = $"{subject}/natives/generation";
            var sourcePromise = Promise.Of(NativeArchive);
            var recipe = JsonSerializer.SerializeToUtf8Bytes(new
            {
                sources = new[]
                {
                    new
                    {
                        target = source,
                        promise = sourcePromise,
                        excludePrefixes = new[] { "META-INF/" },
                    },
                },
                suffixes = new[] { ".so", ".dll", ".dylib" },
                flatten = true,
                unixExecutable = true,
            });
            var projectionPromise = "archive-projection-v1:"
                + Convert.ToBase64String(recipe).TrimEnd('=')
                    .Replace('+', '-').Replace('/', '_');

            return
            [
                Fetch(source, Host + "native.jar", sourcePromise, NativeArchive.LongLength),
                new PlannedStep(
                    new StepEnvelope(
                        new StepId(target),
                        [
                            new Effect("fs", source, Write: false),
                            new Effect("fs", target, Write: true),
                        ],
                        Reversibility.Compensable,
                        Interruptible: true,
                        new Payload("re.archive/project@1", default)),
                    new Dictionary<string, string> { [target] = projectionPromise }),
            ];
        }

        private static PlannedStep Fetch(
            string target, string source, string promise, long exactBytes) =>
            new(
                new StepEnvelope(
                    new StepId(target),
                    [
                        new Effect(
                            "net", source, Write: false, ExactBytes: exactBytes),
                        new Effect("fs", target, Write: true),
                    ],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload("test.downloading/fetch@1", default)),
                new Dictionary<string, string> { [target] = promise });
    }

    private static byte[] Archive(params (string Name, string Content)[] entries)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        return bytes.ToArray();
    }

    /// <summary>A transport that answers from a table and records every address it was asked for.
    /// An address nobody put in the table answers 404, and the recorded list is how a test proves a
    /// read never happened - which is the only form a refusal in this family has.</summary>
    private sealed class Canned : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _canned = new(StringComparer.Ordinal);

        /// <summary>Every address asked for, in order.</summary>
        public List<string> Requested { get; } = [];

        /// <summary>Serves <paramref name="bytes"/> at <paramref name="url"/>.</summary>
        public Canned Serve(string url, byte[] bytes)
        {
            _canned[url] = bytes;
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requested.Add(url);

            return Task.FromResult(_canned.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(bytes),
                }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>A context that answers nothing; it throws the moment a command starts
    /// asking.</summary>
    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");

        public Microsoft.Extensions.Logging.ILogger Log { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IJobs Jobs { get; } = new InMemoryJobs();

        public IPrompt Prompt => throw new NotSupportedException("no prompt in these tests");

        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
