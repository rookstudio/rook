using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using Re.GameKit;

namespace Re.GameKit.Tests;

public sealed class ArtifactSpeedTests
{
    [Fact]
    public void CacheExpiresAndInvalidatesByPrefix()
    {
        var clock = new Clock();
        var cache = new ArtifactCache(clock);

        cache.Set("artifact-speed:one", "hit", TimeSpan.FromMinutes(1));
        cache.TryGet<string>("artifact-speed:one", out var value).Should().BeTrue();
        value.Should().Be("hit");
        cache.TryGet<int>("artifact-speed:one", out _).Should().BeFalse();

        clock.Advance(TimeSpan.FromMinutes(2));
        cache.TryGet<string>("artifact-speed:one", out _).Should().BeFalse();

        cache.Set("artifact-speed:one", "one", TimeSpan.FromMinutes(1));
        cache.Set("artifact-speed:two", "two", TimeSpan.FromMinutes(1));
        cache.RemovePrefix("artifact-speed:one");
        cache.TryGet<string>("artifact-speed:one", out _).Should().BeFalse();
        cache.TryGet<string>("artifact-speed:two", out _).Should().BeTrue();
    }

    [Fact]
    public async Task ProbesPingAndBoundedSampleAndReusesTheCache()
    {
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Head)
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            request.Headers.Range.Should().Be(new RangeHeaderValue(0, 1023));
            return new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(new byte[1024]),
            };
        });
        var cache = new ArtifactCache();
        var tester = new ArtifactSpeedTester(new HttpClient(handler), cache);
        var options = new ArtifactSpeedTestOptions(
            new Uri("https://mirror.example/ping"),
            TimeSpan.FromSeconds(2),
            1024,
            TimeSpan.FromMinutes(5));

        var result = await tester.TestAsync(
            "community",
            options,
            new Uri("https://mirror.example/build.pwr"));

        result.Available.Should().BeTrue();
        result.PingMilliseconds.Should().BeGreaterThanOrEqualTo(0);
        result.MegabytesPerSecond.Should().BeGreaterThan(0);
        handler.Requests.Should().Be(2);

        var cached = await tester.TestAsync(
            "community",
            options,
            new Uri("https://mirror.example/build.pwr"));
        cached.TestedAt.Should().Be(result.TestedAt);
        handler.Requests.Should().Be(2);

        await tester.TestAsync(
            "community",
            options,
            new Uri("https://mirror.example/build.pwr"),
            refresh: true);
        handler.Requests.Should().Be(4);
    }

    [Fact]
    public async Task ResolverProbesSourcesThatExposeASpeedProfile()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(new byte[512]),
            });
        var source = new SpeedSource(
            new ArtifactBuild(
                "12",
                12,
                null,
                new Uri("https://mirror.example/12.pwr")),
            new ArtifactSpeedTestOptions(
                new Uri("https://mirror.example/ping"),
                TimeSpan.FromSeconds(1),
                512,
                TimeSpan.FromMinutes(1)));
        var resolver = new ArtifactSourceResolver([source]);
        var tester = new ArtifactSpeedTester(new HttpClient(handler));

        var results = await resolver.SpeedTestAsync(tester);

        results.Should().ContainSingle();
        results[0].SourceId.Should().Be("community");
        results[0].Available.Should().BeTrue();
        results[0].MegabytesPerSecond.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task A_failed_ping_is_reported_not_thrown()
    {
        var tester = new ArtifactSpeedTester(
            new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.BadGateway))));
        var result = await tester.TestAsync(
            "down",
            new ArtifactSpeedTestOptions(
                new Uri("https://mirror.example/ping"),
                TimeSpan.FromSeconds(1),
                0,
                TimeSpan.Zero));

        result.Available.Should().BeFalse();
        result.Error.Should().Contain("did not answer");
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class SpeedSource(
        ArtifactBuild build,
        ArtifactSpeedTestOptions speedTest) : IArtifactSource, IArtifactSpeedTestSource
    {
        public string Id => "community";
        public int Priority => 0;
        public bool Enabled => true;
        public ArtifactSpeedTestOptions? SpeedTest => speedTest;

        public Task<IReadOnlyList<ArtifactBuild>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ArtifactBuild>>([build]);

        public Task<ArtifactBuild> ResolveAsync(
            string? version = null,
            CancellationToken ct = default) => Task.FromResult(build);
    }
}
