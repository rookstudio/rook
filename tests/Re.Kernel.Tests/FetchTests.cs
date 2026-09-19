using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>The second effect family (docs/canon.md 7.1, invariants 1 and 5): bytes from outside
/// the machine are reached for under a handle, at every address the transport ends up at, and land
/// in the world only once they match what was promised for them.
///
/// <para>Nothing here opens a socket. The transport answers from a table, which is the only way a
/// refusal can be proved at all: the assertion that matters most is that an address was never
/// requested, and a test against a real host could never make it.</para></summary>
public class FetchTests
{
    private const string Fs = "fs";
    private const string Net = "net";
    private const string Host = "https://ok.example/game/";

    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("bytes a publisher published");

    [Fact]
    public void AStepReachingAHostNobodyGrantedIsRefusedBeforeItRuns()
    {
        var broker = Broker(sources: []);

        var refusal = broker.Validate(Step(Host + "one.jar", "area/one.jar"));

        refusal.Should().NotBeNull();
        refusal!.Code.Should().Be("capability.ungranted");
        refusal.JournalRef.Should().Contain(Net,
            "the family is named in the refusal: consent to write somewhere is not consent to read "
            + "from anywhere, and a person reading this has to see which one was missing");
    }

    [Theory]
    [InlineData("https://ok.example/game/one.jar", true)]
    [InlineData("https://ok.example/game/nested/one.jar", true)]
    [InlineData("https://ok.example/other/one.jar", false)]
    [InlineData("https://ok.example.evil/game/one.jar", false)]
    [InlineData("http://ok.example/game/one.jar", false)]
    public void AGrantedPrefixCoversWhatIsUnderItAndNothingBesideIt(string source, bool granted)
    {
        // The same prefix reasoning the filesystem family uses, over addresses: a look-alike host
        // and a downgraded scheme are both outside a prefix that ends at its own slash.
        var refusal = Broker(sources: [Host]).Validate(Step(source, "area/one.jar"));

        (refusal is null).Should().Be(granted);
    }

    [Fact]
    public async Task AHandleAuthorizesOnlyTheAddressItsStepDeclared()
    {
        var canned = new Canned().Serve(Host + "two.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "two.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*capability.denied*",
                "the run consented to the host, but this step declared one address under it - a "
                + "handle is scoped to the step, and consent authorizes a redirect rather than a "
                + "first request nothing planned");
        canned.Requested.Should().BeEmpty("refused before the first packet, not after the answer");
    }

    [Fact]
    public async Task ARevokedHandleReachesNothingEither()
    {
        var canned = new Canned().Serve(Host + "one.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);
        handle.Dispose();

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        await fetch.Should().ThrowAsync<CapabilityRefusedException>(
            "a right dies with its step in this family too, or an ecosystem could hold a handle "
            + "and keep downloading after the step it was issued for was over - and the consent "
            + "this fetcher is bounded to does not resurrect it");
        canned.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task ARedirectInsideTheConsentIsFollowed()
    {
        var canned = new Canned()
            .Redirect(Host + "one.jar", Host + "moved/one.jar")
            .Serve(Host + "moved/one.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);
        var sink = new MemoryStream();

        await fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), sink, CancellationToken.None);

        sink.ToArray().Should().Equal(Bytes,
            "a publisher may move its own bytes within what was consented to; the control that "
            + "proves the refusal below is a refusal and not a broken redirect loop");
        canned.Requested.Should().Equal([Host + "one.jar", Host + "moved/one.jar"]);
    }

    [Fact]
    public async Task ARedirectOutOfTheConsentIsRefusedAndNeverRequested()
    {
        const string elsewhere = "https://elsewhere.example/two.jar";
        var canned = new Canned()
            .Redirect(Host + "one.jar", elsewhere)
            // Served on purpose: the refusal must be the consent's doing, not a 404's.
            .Serve(elsewhere, Bytes);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*capability.denied*");
        canned.Requested.Should().Equal([Host + "one.jar"],
            "a consented prefix a 302 can walk out of would make the consent decorative: the hop "
            + "is checked before it is taken, so the other host never hears from this machine");
    }

    [Fact]
    public async Task ARedirectBelowTheDeclaredUrlStillRequiresRedirectConsent()
    {
        var moved = Host + "one.jar/collect";
        var canned = new Canned()
            .Redirect(Host + "one.jar", moved)
            .Serve(moved, Bytes);
        var fetcher = Fetcher(canned);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*capability.denied*");
        canned.Requested.Should().Equal([Host + "one.jar"],
            "a descendant happens to fit the handle's prefix rules, but only run consent may "
            + "authorize an address the step did not declare");
    }

    [Fact]
    public async Task AFetcherNobodyBoundedFollowsNoRedirectAtAll()
    {
        var canned = new Canned()
            // Inside the grant, inside the host, and still nowhere this fetcher may go: consent is
            // what authorizes a hop, and nobody consented to anything here.
            .Redirect(Host + "one.jar", Host + "moved/one.jar")
            .Serve(Host + "moved/one.jar", Bytes);
        var fetcher = Fetcher(canned);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*capability.denied*",
                "a fetcher a run never bounded has no consent to appeal to, and the safe reading "
                + "of no consent is none rather than all");
        canned.Requested.Should().Equal([Host + "one.jar"]);
    }

    [Fact]
    public async Task AnAddressTheTransportReachedOnItsOwnIsHeldToTheSameConsent()
    {
        const string elsewhere = "https://elsewhere.example/two.jar";
        // A transport that follows redirects itself never asks this loop for permission, so the one
        // thing left to check is the address its answer reports coming from.
        var canned = new Canned().Serve(Host + "one.jar", Bytes, reportedFrom: elsewhere);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);
        var sink = new MemoryStream();

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), sink, CancellationToken.None);

        (await fetch.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*capability.denied*");
        sink.Length.Should().Be(0,
            "the address is demanded before the body is read, so bytes from a host nobody "
            + "consented to never reach the caller's stream - a client configured to redirect on "
            + "its own is less informative here, never less bounded");
    }

    [Fact]
    public async Task AChainLongerThanTheHopLimitIsRefusedAndBounded()
    {
        var canned = new Canned().RedirectForever();
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>())
            .WithMessage("*redirected more than*");
        canned.Requested.Should().HaveCount(6,
            "the limit bounds the requests rather than only the answer: five hops taken from the "
            + "address they started at, and the seventh never asked for");
    }

    [Fact]
    public async Task AnAddressThatAnswersWithAnErrorPlacesNothingAndLeavesRecoveryAJob()
    {
        using var world = new World();
        // Nothing is served, so the address answers 404 - which is what a wrong url does in the
        // world, and the one failure a download must never mistake for an empty file.
        var canned = new Canned();
        var fetcher = Fetcher(canned, Host);
        var step = Step(Host + "one.jar", "area/one.jar");
        using var handle = await Broker(sources: [Host]).IssueAsync(step, CancellationToken.None);

        var write = () => world.Realm.WriteAsync(
            handle, step.Id, "area/one.jar", fetcher, Source(Host + "one.jar"),
            Published(Bytes), CancellationToken.None);

        (await write.Should().ThrowAsync<IOException>()).WithMessage("*404*");
        File.Exists(world.At("area/one.jar")).Should().BeFalse(
            "an answer that is not the content is not content: nothing reaches the world");
        (await world.Realm.HasStagedAsync(step.Id, CancellationToken.None)).Should().BeTrue(
            "what a failed fetch leaves is a staged form, which is exactly what recovery discards "
            + "- an interrupted download is never the world's problem");
    }

    [Fact]
    public async Task AFetchWithNothingPromisedIsRefusedBeforeAPacketMoves()
    {
        using var world = new World();
        var canned = new Canned().Serve(Host + "one.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        var step = Step(Host + "one.jar", "area/one.jar");
        using var handle = await Broker(sources: [Host]).IssueAsync(step, CancellationToken.None);

        var write = () => world.Realm.WriteAsync(
            handle, step.Id, "area/one.jar", fetcher, Source(Host + "one.jar"),
            promised: null, CancellationToken.None);

        (await write.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*realm.unpromised-fetch*",
                "a local write carries bytes the caller already holds; a fetch takes them from "
                + "outside, where the promise is the only thing standing between a plan and "
                + "whatever answered");
        canned.Requested.Should().BeEmpty(
            "asked for nothing at all: bytes nothing could verify are bytes nobody should ask for");
    }

    [Fact]
    public async Task AFetchIsVerifiedInThePublishersOwnCurrency()
    {
        using var world = new World();
        var canned = new Canned().Serve(Host + "one.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        var step = Step(Host + "one.jar", "area/one.jar");
        using var handle = await Broker(sources: [Host]).IssueAsync(step, CancellationToken.None);

        await world.Realm.WriteAsync(
            handle, step.Id, "area/one.jar", fetcher, Source(Host + "one.jar"),
            Published(Bytes), CancellationToken.None);

        File.ReadAllBytes(world.At("area/one.jar")).Should().Equal(Bytes,
            "the publisher promised sha1 and this realm stores sha256 by default; a promise is "
            + "verified in the currency it was made in or the comparison is theatre");
    }

    [Fact]
    public async Task AHeaderThatAnnouncesTooManyBytesIsRejectedBeforeTheBodyIsRead()
    {
        var content = new RecordingContent(Bytes, announcedLength: Bytes.Length + 1);
        var canned = new Canned().Serve(Host + "one.jar", content);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*announced*more*");
        content.Opened.Should().BeFalse("the header already proves the response cannot be accepted");
    }

    [Fact]
    public async Task AHeaderThatAnnouncesTooFewBytesIsRejectedBeforeTheBodyIsRead()
    {
        var content = new RecordingContent(Bytes, announcedLength: Bytes.Length - 1);
        var canned = new Canned().Serve(Host + "one.jar", content);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*announced*fewer*");
        content.Opened.Should().BeFalse("the header already proves the body will end early");
    }

    [Fact]
    public async Task AnEndlessBodyCannotWritePastThePublishedCeiling()
    {
        var content = new EndlessContent();
        var canned = new Canned().Serve(Host + "one.jar", content);
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);
        var sink = new MemoryStream();

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), sink, CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*exceeded*");
        sink.Length.Should().Be(Bytes.Length,
            "the byte beyond the ceiling is observed but never written to staging");
    }

    [Fact]
    public async Task AShortChunkedBodyIsReportedAsAnEarlyEnd()
    {
        var shortBody = Bytes[..^1];
        var canned = new Canned().Serve(
            Host + "one.jar", new RecordingContent(shortBody, announcedLength: null));
        var fetcher = Fetcher(canned, Host);
        using var handle = await Broker(sources: [Host])
            .IssueAsync(Step(Host + "one.jar", "area/one.jar"), CancellationToken.None);

        var fetch = () => fetcher.FetchAsync(
            handle, Source(Host + "one.jar"), new MemoryStream(), CancellationToken.None);

        (await fetch.Should().ThrowAsync<IOException>()).WithMessage("*ended after*declared*");
    }

    [Fact]
    public async Task TheRealmEnforcesTheCeilingEvenWhenAFetcherDoesNot()
    {
        using var world = new World();
        var step = Step(Host + "one.jar", "area/one.jar");
        using var handle = await Broker(sources: [Host]).IssueAsync(step, CancellationToken.None);
        var fetcher = new OverwritingFetcher([.. Bytes, 0xff]);

        var write = () => world.Realm.WriteAsync(
            handle, step.Id, "area/one.jar", fetcher, Source(Host + "one.jar"),
            Published(Bytes), CancellationToken.None);

        (await write.Should().ThrowAsync<IOException>()).WithMessage("*exceeded*");
        File.Exists(world.At("area/one.jar")).Should().BeFalse();
    }

    [Fact]
    public async Task ASourceThatBreaksThePromiseCommitsNothing()
    {
        using var world = new World();
        var replacement = Bytes.ToArray();
        replacement[^1] ^= 0xff;
        var canned = new Canned().Serve(Host + "one.jar", replacement);
        var fetcher = Fetcher(canned, Host);
        var step = Step(Host + "one.jar", "area/one.jar");
        using var handle = await Broker(sources: [Host]).IssueAsync(step, CancellationToken.None);

        var write = () => world.Realm.WriteAsync(
            handle, step.Id, "area/one.jar", fetcher, Source(Host + "one.jar"),
            Published(Bytes), CancellationToken.None);

        (await write.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*realm.promise-broken*");
        File.Exists(world.At("area/one.jar")).Should().BeFalse(
            "verified while still in staging, so a truncated or substituted download is discarded "
            + "instead of installed - the whole reason a plan states content rather than actions");
    }

    [Fact]
    public async Task AnUnwritableTargetIsRefusedBeforeAPacketMoves()
    {
        using var world = new World();
        var canned = new Canned().Serve(Host + "one.jar", Bytes);
        var fetcher = Fetcher(canned, Host);
        // Granted and held, and still outside the realm: Path.Combine discards a rooted target, so
        // this escapes without a single '..' in it.
        var step = Step(Host + "one.jar", "/escaped.jar");
        using var handle = await Broker(areas: ["/escaped.jar"], sources: [Host])
            .IssueAsync(step, CancellationToken.None);

        var write = () => world.Realm.WriteAsync(
            handle, step.Id, "/escaped.jar", fetcher, Source(Host + "one.jar"),
            Published(Bytes), CancellationToken.None);

        (await write.Should().ThrowAsync<CapabilityRefusedException>())
            .WithMessage("*realm.escape*");
        canned.Requested.Should().BeEmpty(
            "an unwritable target makes the bytes pointless, and asking for them anyway would tell "
            + "a server about a plan that was never allowed to run");
    }

    /// <summary>A broker over one write area and the addresses this run may read from.</summary>
    private static CapabilityBroker Broker(string[]? areas = null, string[]? sources = null) =>
        new(new Dictionary<string, IReadOnlyList<string>>
        {
            [Fs] = areas ?? ["area"],
            [Net] = sources ?? [],
        });

    /// <summary>A fetch step in the shape the executor routes on: one read from outside paired with
    /// one write, and the target as the step's own id.</summary>
    private static StepEnvelope Step(string source, string target) => new(
        new StepId(target),
        [Source(source), new Effect(Fs, target, Write: true)],
        Reversibility.Compensable,
        Interruptible: true,
        new Payload("test/fetch@1", default));

    private static Effect Source(string source, long? exactBytes = null) =>
        new(Net, source, Write: false, ExactBytes: exactBytes ?? Bytes.LongLength);

    /// <summary>The real fetcher over a table instead of a network, bounded to what a run consented
    /// to reach: every capability check here is the one a deployment runs, and only the transport
    /// is substituted. Nothing owns a socket, so nothing here is disposed.</summary>
    private static IFetcher Fetcher(Canned canned, params string[] consented) =>
        new HttpFetcher(new HttpClient(canned)).Within(consented);

    /// <summary>What a publisher would have promised for these bytes. SHA-1, because that is what
    /// the manifests this platform reads publish, and a promise is verified in its own
    /// currency.</summary>
    private static Fingerprint Published(byte[] bytes) =>
        new BlobId("sha1", Convert.ToHexStringLower(SHA1.HashData(bytes))).Fingerprint;

    /// <summary>A realm with its own root, staging area and store, deleted with the test.</summary>
    private sealed class World : IDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), $"re-fetch-{Guid.NewGuid():N}");

        public World() => Realm = new LocalRealm(
            Path.Combine(_root, "world"), Path.Combine(_root, "stage"),
            Path.Combine(_root, "store"));

        /// <summary>The realm under test.</summary>
        public LocalRealm Realm { get; }

        /// <summary>Where a target actually lands, so a test can look at the world directly rather
        /// than ask the thing it is testing.</summary>
        public string At(string target) => Path.Combine(_root, "world", target);

        public void Dispose()
        {
            // Admitted content is sealed read-only, which on some platforms is also unlinkable.
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                try
                {
                    if (OperatingSystem.IsWindows())
                        File.SetAttributes(file, FileAttributes.Normal);
                    else
                        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A file that will not unseal fails the delete loudly; nothing to add here.
                }

            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class OverwritingFetcher(byte[] bytes) : IFetcher
    {
        public string Kind => Net;

        public IFetcher Within(IReadOnlyList<string> consented) => this;

        public Task FetchAsync(
            ICapability capability, Effect source, Stream sink, CancellationToken ct) =>
            sink.WriteAsync(bytes, ct).AsTask();
    }

    private sealed class EndlessContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException();

        protected override Stream CreateContentReadStream(CancellationToken cancellationToken) =>
            new EndlessStream();

        protected override Task<Stream> CreateContentReadStreamAsync() =>
            Task.FromResult<Stream>(new EndlessStream());

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            Array.Fill(buffer, (byte)0x7f, offset, count);
            return count;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            buffer.Span.Fill(0x7f);
            return ValueTask.FromResult(buffer.Length);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingContent : HttpContent
    {
        private readonly byte[] _bytes;
        private readonly long? _announcedLength;

        public RecordingContent(byte[] bytes, long? announcedLength)
        {
            _bytes = bytes;
            _announcedLength = announcedLength;
        }

        public bool Opened { get; private set; }

        protected override Task SerializeToStreamAsync(
            Stream stream, TransportContext? context)
        {
            Opened = true;
            return stream.WriteAsync(_bytes).AsTask();
        }

        protected override Stream CreateContentReadStream(CancellationToken cancellationToken)
        {
            Opened = true;
            return new MemoryStream(_bytes, writable: false);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _announcedLength.GetValueOrDefault();
            return _announcedLength.HasValue;
        }
    }

    /// <summary>A transport that answers from a table and records every address it was asked for.
    /// An address nobody put in the table answers 404, and the recorded list is how a test proves a
    /// read never happened - which is the only form most of these refusals have.</summary>
    private sealed class Canned : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<string, HttpResponseMessage>> _routes =
            new(StringComparer.Ordinal);

        private Func<string, HttpResponseMessage>? _everything;

        /// <summary>Every address asked for, in order.</summary>
        public List<string> Requested { get; } = [];

        /// <summary>Serves <paramref name="bytes"/> at <paramref name="url"/>.</summary>
        /// <param name="url">Where the bytes are asked for.</param>
        /// <param name="bytes">The bytes.</param>
        /// <param name="reportedFrom">The address the answer claims to come from, as a transport
        /// that followed a redirect on its own would report it; null answers as itself.</param>
        public Canned Serve(string url, byte[] bytes, string? reportedFrom = null) =>
            Route(url, _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(bytes),
                RequestMessage = reportedFrom is null
                    ? null
                    : new HttpRequestMessage(HttpMethod.Get, reportedFrom),
            });

        /// <summary>Serves custom content at <paramref name="url"/>.</summary>
        public Canned Serve(string url, HttpContent content) =>
            Route(url, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });

        /// <summary>Answers <paramref name="url"/> with a redirect to
        /// <paramref name="to"/>.</summary>
        public Canned Redirect(string url, string to) => Route(url, _ => Moved(to));

        /// <summary>Redirects every address to another one under it, without end.</summary>
        public Canned RedirectForever()
        {
            _everything = url => Moved(url + "/next");
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requested.Add(url);

            return Task.FromResult(_routes.TryGetValue(url, out var route)
                ? route(url)
                : _everything?.Invoke(url) ?? new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private Canned Route(string url, Func<string, HttpResponseMessage> answer)
        {
            _routes[url] = answer;
            return this;
        }

        private static HttpResponseMessage Moved(string to)
        {
            var moved = new HttpResponseMessage(HttpStatusCode.Found);
            moved.Headers.Location = new Uri(to);
            return moved;
        }
    }
}
