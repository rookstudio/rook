using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ArtifactSourceTests
{
    [Fact]
    public async Task ResolvesTheHighestPriorityEnabledSource()
    {
        var low = Build("1");
        var high = Build("2");
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("low", priority: 1, builds: [low]),
            new FakeSource("high", priority: 10, builds: [high]),
        ]);

        var resolved = await resolver.ResolveAsync();

        resolved.Should().BeSameAs(high);
    }

    [Fact]
    public async Task SkipsDisabledSourcesAndBreaksEqualPriorityById()
    {
        var disabled = Build("0");
        var firstById = Build("1");
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("b", priority: 5, builds: [Build("b")]),
            new FakeSource("disabled", priority: 100, enabled: false, builds: [disabled]),
            new FakeSource("a", priority: 5, builds: [firstById]),
        ]);

        var resolved = await resolver.ResolveAsync();

        resolved.Should().BeSameAs(firstById);
    }

    [Fact]
    public async Task FallsBackWhenAHigherPrioritySourceFails()
    {
        var fallback = Build("fallback");
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("broken", priority: 10, builds: [Build("broken")])
            {
                ResolveFailure = new InvalidOperationException("provider offline"),
            },
            new FakeSource("working", priority: 1, builds: [fallback]),
        ]);

        var resolved = await resolver.ResolveAsync();

        resolved.Should().BeSameAs(fallback);
    }

    [Fact]
    public async Task RethrowsTheOriginalExceptionWhenOnlyOneSourceWasTried()
    {
        var expected = new InvalidOperationException("the only source is offline");
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("only", priority: 1, builds: [Build("1")])
            {
                ResolveFailure = expected,
            },
            new FakeSource("disabled", priority: 2, enabled: false, builds: [Build("2")]),
        ]);

        var resolve = () => resolver.ResolveAsync();

        var thrown = await resolve.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Should().BeSameAs(expected);
    }

    [Fact]
    public async Task FailsWhenEveryEnabledSourceFails()
    {
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("one", priority: 2, builds: [Build("1")])
            {
                ResolveFailure = new InvalidOperationException("first"),
            },
            new FakeSource("two", priority: 1, builds: [Build("2")])
            {
                ResolveFailure = new InvalidOperationException("second"),
            },
        ]);

        var resolve = () => resolver.ResolveAsync();

        await resolve.Should().ThrowAsync<ArtifactSourceException>()
            .WithMessage("*first*second*");
    }

    [Fact]
    public async Task ListsInPriorityOrderAndCarriesPolicy()
    {
        var headers = new Dictionary<string, string> { ["X-Mirror-Token"] = "secret" };
        var digest = new string('a', 64);
        var low = Build("1", headers: headers, digest: digest);
        var high = Build("2", headers: headers, digest: digest);
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("low", priority: 1, builds: [low]),
            new FakeSource("high", priority: 10, builds: [high]),
        ]);

        var builds = await resolver.ListAsync();

        builds.Select(build => build.Version).Should().Equal("2", "1");
        builds[0].Headers.Should().BeSameAs(headers);
        builds[0].ProviderDigest.Should().Be(digest);
    }

    [Fact]
    public async Task ListFailsInsteadOfReturningAnIncompleteCatalog()
    {
        var resolver = new ArtifactSourceResolver(
        [
            new FakeSource("ok", priority: 2, builds: [Build("1")]),
            new FakeSource("broken", priority: 1, builds: [Build("2")])
            {
                ListFailure = new InvalidOperationException("index unavailable"),
            },
        ]);

        var list = () => resolver.ListAsync();

        await list.Should().ThrowAsync<ArtifactSourceException>()
            .WithMessage("*broken*index unavailable*");
    }

    [Fact]
    public void MetadataOnlyBuildsAreAllowedButNotWhenBytesAreRequired()
    {
        var metadata = new ArtifactBuild("1.0.0", null, null, null);

        Action allowed = () => ArtifactPolicy.Validate(metadata);
        Action needsBytes = () => ArtifactPolicy.Validate(metadata, requireDownload: true);

        allowed.Should().NotThrow();
        needsBytes.Should().Throw<ArtifactSourceException>();
    }

    [Theory]
    [InlineData("http://example.test/game.zip")]
    [InlineData("ftp://example.test/game.zip")]
    [InlineData("https://user:pass@example.test/game.zip")]
    [InlineData("relative.zip")]
    public void RejectsUnsafeDownloadAddresses(string address)
    {
        var uri = Uri.TryCreate(address, UriKind.Absolute, out var absolute)
            ? absolute
            : new Uri(address, UriKind.Relative);
        var build = new ArtifactBuild("1", 1, null, uri);

        Action validate = () => ArtifactPolicy.Validate(build);

        validate.Should().Throw<ArtifactSourceException>();
    }

    [Fact]
    public void AllowsLoopbackHttpAndRejectsInvalidHeadersAndDigests()
    {
        Action loopback = () => ArtifactPolicy.Validate(
            new ArtifactBuild("1", 1, null, new Uri("http://127.0.0.1:8080/game.zip")));
        Action badDigest = () => ArtifactPolicy.Validate(
            new ArtifactBuild("1", 1, null, null, "not-a-digest"));
        Action badHeader = () => ArtifactPolicy.Validate(
            new ArtifactBuild("1", 1, null, null, null,
                new Dictionary<string, string> { ["X-Bad"] = "a\nb" }));

        loopback.Should().NotThrow();
        badDigest.Should().Throw<ArtifactSourceException>();
        badHeader.Should().Throw<ArtifactSourceException>();
    }

    private static ArtifactBuild Build(
        string version,
        IReadOnlyDictionary<string, string>? headers = null,
        string? digest = null) => new(
        version,
        int.TryParse(version, out var build) ? build : null,
        null,
        new Uri($"https://example.test/{version}.zip"),
        digest,
        headers);

    private sealed class FakeSource(
        string id,
        int priority,
        IEnumerable<ArtifactBuild> builds,
        bool enabled = true) : IArtifactSource
    {
        private readonly IReadOnlyList<ArtifactBuild> _builds = builds.ToArray();

        public string Id { get; } = id;

        public int Priority { get; } = priority;

        public bool Enabled { get; } = enabled;

        public Exception? ResolveFailure { get; init; }

        public Exception? ListFailure { get; init; }

        public Task<IReadOnlyList<ArtifactBuild>> ListAsync(CancellationToken ct = default) =>
            ListFailure is null
                ? Task.FromResult(_builds)
                : Task.FromException<IReadOnlyList<ArtifactBuild>>(ListFailure);

        public Task<ArtifactBuild> ResolveAsync(
            string? version = null,
            CancellationToken ct = default)
        {
            if (ResolveFailure is not null)
                return Task.FromException<ArtifactBuild>(ResolveFailure);
            var build = version is null
                ? _builds[0]
                : _builds.First(item => string.Equals(
                    item.Version, version, StringComparison.Ordinal));
            return Task.FromResult(build);
        }
    }
}
