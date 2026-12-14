using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.Captures;
using Re.Cli.App;
using Re.Kernel;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Cli.Tests;

/// <summary>The capture surface discovers ICaptureSource from the game registration, lists bounded
/// metadata, resolves paths without decoding media, and copies for sharing.</summary>
public sealed class CaptureCommandTests
{
    [Fact]
    public async Task ListOpenAndShareAcrossTheCapabilitySeam()
    {
        using var temp = new TempDir();
        temp.Write("captures/shot.png", "pixels");
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp));
        var adapter = new CaptureOperationsAdapter(new CaptureWorkflow(registry));
        var context = new NoContext();

        var listed = await adapter.ExecuteAsync(
            "captures.list", new CaptureListInput(), context, CancellationToken.None);
        listed.Succeeded.Should().BeTrue();
        var payload = listed.Payload.Should().BeOfType<LauncherCaptureList>().Subject;
        payload.Captures.Should().ContainSingle(capture =>
            capture.FileName == "shot.png" && capture.MediaKind == CaptureMediaKinds.Image);
        var id = payload.Captures[0].CaptureId;

        var opened = await adapter.ExecuteAsync(
            "captures.open", new CaptureOpenInput(id, PathOnly: true), context,
            CancellationToken.None);
        opened.Succeeded.Should().BeTrue();
        opened.Payload.Should().BeOfType<LauncherCaptureView>()
            .Which.Path.Should().Be(Path.Combine(temp.Root, "captures", "shot.png"));

        var destination = Path.Combine(temp.Root, "shared");
        var shared = await adapter.ExecuteAsync(
            "captures.share", new CaptureShareInput(id, destination), context,
            CancellationToken.None);
        shared.Succeeded.Should().BeTrue();
        var share = shared.Payload.Should().BeOfType<LauncherCaptureShareView>().Subject;
        File.ReadAllText(share.Destination).Should().Be("pixels");

        var missingDestination = await adapter.ExecuteAsync(
            "captures.share", new CaptureShareInput(id), context, CancellationToken.None);
        missingDestination.Succeeded.Should().BeFalse();
        missingDestination.Error!.Code.Should().Be(CaptureErrorCodes.InvalidRequest);
    }

    [Fact]
    public async Task GlobalInstanceFilterRendersAndOpensUserWideCaptures()
    {
        using var temp = new TempDir();
        temp.Write("captures/main.png", "main");
        temp.Write("global/user.png", "user");
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp)
        {
            Roots =
            [
                new CaptureRoot(
                    "screenshots", "main", Path.Combine(temp.Root, "captures"), [".png"]),
                new CaptureRoot(
                    "userwide", null, Path.Combine(temp.Root, "global"), [".png"]),
            ],
        });
        var adapter = new CaptureOperationsAdapter(new CaptureWorkflow(registry));
        var context = new NoContext();

        var listed = await adapter.ExecuteAsync(
            "captures.list",
            new CaptureListInput(Instance: CaptureInstanceIds.Global),
            context,
            CancellationToken.None);

        listed.Succeeded.Should().BeTrue();
        var payload = listed.Payload.Should().BeOfType<LauncherCaptureList>().Subject;
        var capture = payload.Captures.Should().ContainSingle().Subject;
        capture.FileName.Should().Be("user.png");
        capture.InstanceId.Should().Be(CaptureInstanceIds.Global);
        var view = ((IRichlyPresentable)listed).Present();
        var table = view.Sections.OfType<TableSection>().Single();
        table.Title.Should().Contain(CaptureInstanceIds.Global);
        table.Rows.Single().Select(cell => cell.Text).Should().Contain("user.png");

        var opened = await adapter.ExecuteAsync(
            "captures.open",
            new CaptureOpenInput(
                capture.CaptureId,
                Instance: CaptureInstanceIds.Global,
                PathOnly: true),
            context,
            CancellationToken.None);

        opened.Succeeded.Should().BeTrue();
        opened.Payload.Should().BeOfType<LauncherCaptureView>()
            .Which.InstanceId.Should().Be(CaptureInstanceIds.Global);
    }

    [Fact]
    public async Task ANullCaptureRootEntryIsATypedRefusal()
    {
        using var temp = new TempDir();
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp) { NullRoot = true });
        var adapter = new CaptureOperationsAdapter(new CaptureWorkflow(registry));

        var result = await adapter.ExecuteAsync(
            "captures.list", new CaptureListInput(), new NoContext(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(CaptureErrorCodes.InvalidSource);
    }

    [Fact]
    public async Task LimitedListingShowsTheUsableIdAndThePartialScanNotice()
    {
        using var temp = new TempDir();
        temp.Write("captures/first.png", "one");
        temp.Write("captures/second.png", "two");
        var registry = new GameStatusRegistry();
        registry.Add(new FakeGame(temp));
        var adapter = new CaptureOperationsAdapter(new CaptureWorkflow(registry));
        var result = await adapter.ExecuteAsync("captures.list", new CaptureListInput(Limit: 1),
            new NoContext(), CancellationToken.None);
        var id = ((LauncherCaptureList)result.Payload!).Captures.Single().CaptureId;
        var sections = ((IRichlyPresentable)result).Present().Sections;
        var table = sections.OfType<TableSection>().Single();
        table.Rows.Single().Select(cell => cell.Text).Should().Contain(id);
        var notes = sections.OfType<FieldsSection>().Single().Fields;
        notes.Should().Contain(field => field.Value.Text!.Contains("Partial list"));
        notes.Should().Contain(field => field.Value.Text == $"rl captures open {id} --path");
    }

    private sealed class FakeGame(TempDir temp) : IGameStatus, ICaptureSource
    {
        public string Id => "eco:test";
        public string DisplayName => "Test game";
        public string GameId => Id;

        public bool NullRoot { get; init; }

        public IReadOnlyList<CaptureRoot>? Roots { get; init; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
            CaptureSourceRequest request,
            CancellationToken ct = default) =>
            NullRoot
                ? Task.FromResult<IReadOnlyList<CaptureRoot>>([null!])
                : Task.FromResult<IReadOnlyList<CaptureRoot>>(Roots
                ??
                [
                    new CaptureRoot(
                        "screenshots", "main", Path.Combine(temp.Root, "captures"), [".png"]),
                ]);
    }

    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "re-capture-cli-tests", Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Write(string relative, string content)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                TestDirectory.Delete(Root);
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new NoServices();

        private sealed class NoServices : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
