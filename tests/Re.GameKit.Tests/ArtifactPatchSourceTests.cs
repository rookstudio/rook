using FluentAssertions;

namespace Re.GameKit.Tests;

public sealed class ArtifactPatchSourceTests
{
    private static readonly string Digest = new('a', 64);

    [Fact]
    public async Task ResolvesTheHighestPriorityEnabledPatchSourceById()
    {
        var plan = PatchPlan("1.0", "1.2");
        var resolver = new ArtifactPatchResolver(
        [
            new FakePatchSource("b", 5, PatchPlan("1.0", "1.1")),
            new FakePatchSource("disabled", 100, PatchPlan("1.0", "9.9"), enabled: false),
            new FakePatchSource("a", 5, plan),
        ]);

        var resolved = await resolver.ResolveAsync("1.0");

        resolved.Should().BeSameAs(plan);
    }

    [Fact]
    public async Task FallsBackAndRethrowsSingleOriginalFailure()
    {
        var fallback = PatchPlan("1.0", "1.1");
        var fallbackResolver = new ArtifactPatchResolver(
        [
            new FakePatchSource("broken", 10, fallback)
            {
                Failure = new InvalidOperationException("offline"),
            },
            new FakePatchSource("working", 1, fallback),
        ]);
        (await fallbackResolver.ResolveAsync("1.0")).Should().BeSameAs(fallback);

        var original = new InvalidOperationException("only source");
        var onlyResolver = new ArtifactPatchResolver(
        [
            new FakePatchSource("only", 1, fallback) { Failure = original },
            new FakePatchSource("off", 2, fallback, enabled: false),
        ]);
        var thrown = await FluentActions
            .Awaiting(() => onlyResolver.ResolveAsync("1.0"))
            .Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Should().BeSameAs(original);

        var multiResolver = new ArtifactPatchResolver(
        [
            new FakePatchSource("one", 2, fallback)
            {
                Failure = new InvalidOperationException("first"),
            },
            new FakePatchSource("two", 1, fallback)
            {
                Failure = new InvalidOperationException("second"),
            },
        ]);
        await FluentActions
            .Awaiting(() => multiResolver.ResolveAsync("1.0"))
            .Should().ThrowAsync<ArtifactSourceException>()
            .WithMessage("*first*second*");
    }

    [Fact]
    public async Task SkipsAnInvalidPlanAndUsesTheNextSource()
    {
        var good = PatchPlan("1.0", "1.1");
        var resolver = new ArtifactPatchResolver(
        [
            new FakePatchSource("invalid", 10, PatchPlan("0.9", "1.2")),
            new FakePatchSource("good", 1, good),
        ]);

        var resolved = await resolver.ResolveAsync("1.0");

        resolved.Should().BeSameAs(good);
    }

    [Fact]
    public void ValidatesAContiguousPatchChain()
    {
        var plan = new ArtifactPatchPlan(
            "1.0",
            [
                new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://cdn.example.test/1.1.patch"),
                    Digest,
                    ["X-Patch: 1"],
                    new Uri("http://127.0.0.1:8080/1.1.sig"),
                    Digest),
                new ArtifactPatchStep(
                    "1.1",
                    "1.2",
                    new Uri("https://cdn.example.test/1.2.patch")),
            ],
            "1.2",
            Digest,
            new Dictionary<string, string> { ["X-Mirror-Token"] = "secret" });

        Action validate = () => ArtifactPolicy.ValidatePatchPlan(plan);

        validate.Should().NotThrow();
        Action metadata = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan("1.0", [], "1.0"),
            requireDownload: false);
        metadata.Should().NotThrow();
        Action stepHeaders = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"),
                    Headers: ["X-Patch: 1"])],
                "1.1"));
        stepHeaders.Should().NotThrow();
    }

    [Fact]
    public void RejectsInvalidPatchPlans()
    {
        Action empty = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan("1.0", [], "1.0"));
        Action badVersion = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan("1 0", [], "1.0"));
        Action gap = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [
                    new ArtifactPatchStep(
                        "1.0",
                        "1.1",
                        new Uri("https://example.test/a.patch")),
                    new ArtifactPatchStep(
                        "1.2",
                        "1.3",
                        new Uri("https://example.test/b.patch")),
                ],
                "1.3"));
        Action wrongTarget = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"))],
                "1.2"));
        Action badDigest = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"),
                    "not-a-digest")],
                "1.1"));
        Action badUrl = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("http://example.test/a.patch"))],
                "1.1"));
        Action credentials = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://user:pass@example.test/a.patch"))],
                "1.1"));
        Action badSignatureUrl = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"),
                    SignatureUrl: new Uri("ftp://example.test/a.sig"))],
                "1.1"));
        Action badHeader = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"))],
                "1.1",
                Headers: new Dictionary<string, string> { ["X-Bad"] = "a\nb" }));

        empty.Should().Throw<ArtifactSourceException>();
        badVersion.Should().Throw<ArtifactSourceException>();
        gap.Should().Throw<ArtifactSourceException>();
        wrongTarget.Should().Throw<ArtifactSourceException>();
        badDigest.Should().Throw<ArtifactSourceException>();
        badUrl.Should().Throw<ArtifactSourceException>();
        credentials.Should().Throw<ArtifactSourceException>();
        badSignatureUrl.Should().Throw<ArtifactSourceException>();
        badHeader.Should().Throw<ArtifactSourceException>();
        Action badStepHeader = () => ArtifactPolicy.ValidatePatchPlan(
            new ArtifactPatchPlan(
                "1.0",
                [new ArtifactPatchStep(
                    "1.0",
                    "1.1",
                    new Uri("https://example.test/a.patch"),
                    Headers: ["X-Bad: a\nb"])],
                "1.1"));
        badStepHeader.Should().Throw<ArtifactSourceException>();
    }

    private static ArtifactPatchPlan PatchPlan(string from, string to) => new(
        from,
        [
            new ArtifactPatchStep(
                from,
                to,
                new Uri($"https://example.test/{from}-{to}.patch")),
        ],
        to);

    private sealed class FakePatchSource(
        string id,
        int priority,
        ArtifactPatchPlan plan,
        bool enabled = true) : IArtifactPatchSource
    {
        public string Id { get; } = id;

        public int Priority { get; } = priority;

        public bool Enabled { get; } = enabled;

        public Exception? Failure { get; init; }

        public Task<ArtifactPatchPlan> ResolvePatchPlanAsync(
            string baselineVersion,
            string? targetVersion = null,
            CancellationToken ct = default) =>
            Failure is null
                ? Task.FromResult(plan)
                : Task.FromException<ArtifactPatchPlan>(Failure);
    }
}
