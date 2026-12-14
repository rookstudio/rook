using FluentAssertions;
using Re.Application.Captures;
using Re.Product;

namespace Re.Application.Tests.Captures;

public sealed class CaptureWorkflowTests
{
    [Fact]
    public async Task ListsDeclaredImageSuffixesNewestFirst()
    {
        using var temp = new TempDir();
        temp.Write("captures/old.png", "old");
        temp.Write("captures/new.PNG", "new");
        temp.Write("captures/ignore.txt", "ignore");
        temp.Touch("captures/old.png", DateTime.UtcNow.AddMinutes(-5));
        temp.Touch("captures/new.PNG", DateTime.UtcNow);
        var registry = Registry(new FakeGame(temp));

        var listing = await new CaptureWorkflow(registry).ListAsync();

        listing.Captures.Select(capture => capture.FileName)
            .Should().Equal("new.PNG", "old.png");
        listing.Captures.Should().OnlyContain(capture =>
            capture.MediaKind == CaptureMediaKinds.Image
            && capture.GameId == "eco:test"
            && capture.InstanceId == "main"
            && capture.SourceId == "screenshots");
        listing.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task LimitTruncatesTheOldestEntries()
    {
        using var temp = new TempDir();
        for (var index = 0; index < 4; index++)
        {
            var name = $"captures/{index}.png";
            temp.Write(name, name);
            temp.Touch(name, DateTime.UtcNow.AddMinutes(index));
        }
        var registry = Registry(new FakeGame(temp));

        var listing = await new CaptureWorkflow(registry).ListAsync(limit: 2);

        listing.Captures.Should().HaveCount(2);
        listing.Truncated.Should().BeTrue();
        listing.Captures.Select(capture => capture.FileName).Should().Equal("3.png", "2.png");
    }

    [Fact]
    public async Task SourceInstanceAndGameFiltersNarrowTheIndex()
    {
        using var temp = new TempDir();
        temp.Write("captures/main.png", "main");
        temp.Write("clips/main.mp4", "clip");
        temp.Write("captures/alt.png", "alt");
        var game = new FakeGame(temp)
        {
            Roots =
            [
                new CaptureRoot(
                    "screenshots", "main", Path.Combine(temp.Root, "captures"), [".png"], "Screens"),
                new CaptureRoot(
                    "clips", "main", Path.Combine(temp.Root, "clips"), [".mp4"], "Clips")
                {
                    MediaKind = CaptureMediaKinds.Video,
                },
                new CaptureRoot(
                    "screenshots", "alt", Path.Combine(temp.Root, "captures"), [".png"], "Screens"),
            ],
        };
        var registry = Registry(game);

        var clips = await new CaptureWorkflow(registry)
            .ListAsync(instanceId: "main", sourceId: "clips");
        clips.Captures.Should().ContainSingle(capture =>
            capture.FileName == "main.mp4"
            && capture.MediaKind == CaptureMediaKinds.Video);

        var alt = await new CaptureWorkflow(registry)
            .ListAsync(gameId: "eco:test", instanceId: "alt");
        alt.Captures.Should().ContainSingle(capture =>
            capture.FileName == "alt.png" && capture.InstanceId == "alt");
    }

    [Fact]
    public async Task ShareCopiesWithoutOverwritingTheOriginalOrDestination()
    {
        using var temp = new TempDir();
        temp.Write("captures/shot.png", "pixels");
        var workflow = new CaptureWorkflow(Registry(new FakeGame(temp)));
        var listing = await workflow.ListAsync();
        var destination = Path.Combine(temp.Root, "shared");

        var first = await workflow.ShareAsync(listing.Captures[0].CaptureId, destination);
        var second = await workflow.ShareAsync(listing.Captures[0].CaptureId, destination);

        File.ReadAllText(first.Destination).Should().Be("pixels");
        first.Destination.Should().Be(Path.Combine(destination, "shot.png"));
        second.Destination.Should().Be(Path.Combine(destination, "shot-2.png"));
        File.ReadAllText(listing.Captures[0].Path).Should().Be("pixels");
    }

    [Fact]
    public async Task GlobalRootsAreIncludedOnceAndFilteredSeparately()
    {
        using var temp = new TempDir();
        temp.Write("captures/main.png", "main");
        temp.Write("global/user.png", "global");
        var game = new FakeGame(temp)
        {
            Roots =
            [
                new CaptureRoot(
                    "screenshots", "main", Path.Combine(temp.Root, "captures"), [".png"]),
                new CaptureRoot(
                    "userwide", null, Path.Combine(temp.Root, "global"), [".png"]),
            ],
        };
        var workflow = new CaptureWorkflow(Registry(game));

        var all = await workflow.ListAsync();

        all.GlobalOnly.Should().BeFalse();
        all.Captures.Should().HaveCount(2);
        var main = all.Captures.Single(capture => capture.FileName == "main.png");
        var global = all.Captures.Single(capture => capture.FileName == "user.png");
        main.InstanceId.Should().Be("main");
        global.InstanceId.Should().BeNull();
        main.CaptureId.Should().NotBe(global.CaptureId);

        var globalOnly = await workflow.ListAsync(instanceId: CaptureInstanceIds.Global);

        globalOnly.GlobalOnly.Should().BeTrue();
        globalOnly.Captures.Should().ContainSingle()
            .Which.FileName.Should().Be("user.png");
        globalOnly.Captures[0].InstanceId.Should().BeNull();
        globalOnly.Captures[0].CaptureId.Should().Be(global.CaptureId);

        var concrete = await workflow.ListAsync(instanceId: "main");

        concrete.GlobalOnly.Should().BeFalse();
        concrete.Captures.Should().ContainSingle()
            .Which.FileName.Should().Be("main.png");
        concrete.Captures[0].CaptureId.Should().Be(main.CaptureId);
    }

    [Fact]
    public async Task NonNullBlankInstanceIdIsAnInvalidRoot()
    {
        using var temp = new TempDir();
        var game = new FakeGame(temp)
        {
            Roots =
            [
                new CaptureRoot(
                    "screenshots", " ", Path.Combine(temp.Root, "captures"), [".png"]),
            ],
        };

        var failure = await FluentActions.Awaiting(() =>
                new CaptureWorkflow(Registry(game)).ListAsync())
            .Should().ThrowAsync<CaptureException>();
        failure.Which.Code.Should().Be(CaptureErrorCodes.InvalidSource);
    }

    [Fact]
    public async Task InvalidRootNoCapabilityAndStaleIdAreStableRefusals()
    {
        using var temp = new TempDir();
        var invalid = new FakeGame(temp)
        {
            Roots =
            [
                new CaptureRoot("screenshots", "main", "relative/captures", [".png"]),
            ],
        };
        var invalidFailure = await FluentActions.Awaiting(() =>
                new CaptureWorkflow(Registry(invalid)).ListAsync())
            .Should().ThrowAsync<CaptureException>();
        invalidFailure.Which.Code.Should().Be(CaptureErrorCodes.InvalidSource);

        var noCapability = await FluentActions.Awaiting(() =>
                new CaptureWorkflow(new GameStatusRegistry()).ListAsync())
            .Should().ThrowAsync<CaptureException>();
        noCapability.Which.Code.Should().Be(CaptureErrorCodes.NoCapability);

        var stale = await FluentActions.Awaiting(() =>
                new CaptureWorkflow(Registry(new FakeGame(temp))).ResolveAsync("deadbeef"))
            .Should().ThrowAsync<CaptureException>();
        stale.Which.Code.Should().Be(CaptureErrorCodes.NoCapture);
    }

    private static GameStatusRegistry Registry(IGameStatus game)
    {
        var registry = new GameStatusRegistry();
        registry.Add(game);
        return registry;
    }

    private sealed class FakeGame(TempDir temp) : IGameStatus, ICaptureSource
    {
        public string Id => "eco:test";
        public string DisplayName => "Test game";
        public string GameId => Id;
        public IReadOnlyList<CaptureRoot> Roots { get; init; } =
        [
            new CaptureRoot(
                "screenshots", "main", Path.Combine(temp.Root, "captures"), [".png", ".jpg"],
                "Screenshots"),
        ];

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
            CaptureSourceRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(Roots);
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "re-capture-tests", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Write(string relative, string content)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void Touch(string relative, DateTime utc)
        {
            File.SetLastWriteTimeUtc(
                Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)), utc);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                TestDirectory.Delete(Root);
        }
    }
}
