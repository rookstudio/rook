using FluentAssertions;
using Re.Application.ContentUpdates;
using Re.Product;

namespace Re.Application.Tests.ContentUpdates;

public sealed class ContentPackWorkflowTests
{
    [Fact]
    public async Task DispatchesListCheckPinApplyAndRollbackToTheResolvedGame()
    {
        var game = new FakePackGame("eco:pack");
        var workflow = new ContentPackWorkflow(Registry(game));

        var generations = await workflow.ListGenerationsAsync("eco:pack", "main");
        generations.Should().ContainSingle().Which.Generation.Should().Be("g1");
        game.LastListInstance.Should().Be("main");

        var check = await workflow.CheckAsync("eco:pack", "main", "pack-a");
        check.PackId.Should().Be("pack-a");
        game.LastCheckPack.Should().Be("pack-a");

        var pin = await workflow.PinAsync(
            new ContentPackPinRequest("eco:pack", "main", "pack-a", Pinned: true, Confirmed: true));
        pin.Succeeded.Should().BeTrue();
        game.LastPinRequest.Should().NotBeNull();
        game.LastPinRequest!.Pinned.Should().BeTrue();

        var apply = await workflow.ApplyAsync(
            new ContentPackApplyRequest(
                "eco:pack", "main", "pack-a", Confirmed: true, AllowNetwork: false,
                Generation: "g2"));
        apply.ToVersion.Should().Be("2.0");
        game.LastApplyRequest!.AllowNetwork.Should().BeFalse();
        game.LastApplyRequest.Generation.Should().Be("g2");

        var rollback = await workflow.RollbackAsync(
            new ContentPackRollbackRequest(
                "eco:pack", "main", "pack-a", Confirmed: true, Generation: "g1"));
        rollback.FromVersion.Should().Be("2.0");
        rollback.ToVersion.Should().Be("1.0");
        game.LastRollbackRequest!.Generation.Should().Be("g1");
    }

    [Fact]
    public async Task BlankGameResolvesTheOnlyPackLifecycle()
    {
        var game = new FakePackGame("eco:pack");
        var workflow = new ContentPackWorkflow(Registry(game));

        var check = await workflow.CheckAsync(null, null, "pack-a");

        check.GameId.Should().Be("eco:pack");
        var applied = await workflow.ApplyAsync(
            new ContentPackApplyRequest("", null, "pack-a", Confirmed: true));
        applied.GameId.Should().Be("eco:pack");
        game.LastApplyRequest!.GameId.Should().Be("eco:pack");
    }

    [Fact]
    public async Task ResolutionFailuresUseStableContentPackCodes()
    {
        var noCapability = new ContentPackWorkflow(Registry());
        await FluentActions.Awaiting(() => noCapability.ListGenerationsAsync())
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.NoCapability);

        var ambiguous = new ContentPackWorkflow(
            Registry(new FakePackGame("eco:one"), new FakePackGame("eco:two")));
        await FluentActions.Awaiting(() => ambiguous.CheckAsync(null, null, "pack-a"))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.AmbiguousGame);

        await FluentActions.Awaiting(() => ambiguous.CheckAsync("eco:missing", null, "pack-a"))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.NoCapability);

        var game = new FakePackGame("eco:pack");
        var workflow = new ContentPackWorkflow(Registry(game));
        await FluentActions.Awaiting(() => workflow.CheckAsync("eco:pack", null, " "))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.NoPack);
    }

    [Fact]
    public async Task AdapterRefusalsPropagateUnchanged()
    {
        var game = new FakePackGame("eco:pack")
        {
            CheckFailure = new ContentPackException(
                ContentPackErrorCodes.NoInstance, "instance 'missing' does not exist"),
        };
        var workflow = new ContentPackWorkflow(Registry(game));

        var check = await FluentActions.Awaiting(
                () => workflow.CheckAsync("eco:pack", "missing", "pack-a"))
            .Should().ThrowAsync<ContentPackException>();
        check.Which.Code.Should().Be(ContentPackErrorCodes.NoInstance);

        game.CheckFailure = new ContentPackException(
            ContentPackErrorCodes.NoPack, "no such pack");
        var noPack = await FluentActions.Awaiting(
                () => workflow.CheckAsync("eco:pack", null, "missing"))
            .Should().ThrowAsync<ContentPackException>();
        noPack.Which.Code.Should().Be(ContentPackErrorCodes.NoPack);

        game.ApplyFailure = new ContentPackException(
            ContentPackErrorCodes.NetworkNotAllowed, "download is disabled");
        var network = await FluentActions.Awaiting(
                () => workflow.ApplyAsync(new ContentPackApplyRequest(
                    "eco:pack", null, "pack-a", Confirmed: true, AllowNetwork: false)))
            .Should().ThrowAsync<ContentPackException>();
        network.Which.Code.Should().Be(ContentPackErrorCodes.NetworkNotAllowed);

        game.RollbackFailure = new ContentPackException(
            ContentPackErrorCodes.GenerationMissing, "generation gone");
        var generation = await FluentActions.Awaiting(
                () => workflow.RollbackAsync(new ContentPackRollbackRequest(
                    "eco:pack", null, "pack-a", Confirmed: true, Generation: "missing")))
            .Should().ThrowAsync<ContentPackException>();
        generation.Which.Code.Should().Be(ContentPackErrorCodes.GenerationMissing);
    }

    [Fact]
    public async Task MutationsRequireConfirmationBeforeCallingTheAdapter()
    {
        var game = new FakePackGame("eco:pack");
        var workflow = new ContentPackWorkflow(Registry(game));

        foreach (var action in new Func<Task>[]
                 {
                     () => workflow.PinAsync(new ContentPackPinRequest(
                         "eco:pack", null, "pack-a", Pinned: true, Confirmed: false)),
                     () => workflow.ApplyAsync(new ContentPackApplyRequest(
                         "eco:pack", null, "pack-a", Confirmed: false)),
                     () => workflow.RollbackAsync(new ContentPackRollbackRequest(
                         "eco:pack", null, "pack-a", Confirmed: false)),
                 })
        {
            await FluentActions.Awaiting(action)
                .Should().ThrowAsync<ContentPackException>()
                .Where(exception => exception.Code == ContentPackErrorCodes.ConfirmationRequired);
        }

        game.LastPinRequest.Should().BeNull();
        game.LastApplyRequest.Should().BeNull();
        game.LastRollbackRequest.Should().BeNull();
    }

    [Fact]
    public async Task AdapterFailuresAreWrappedWithTheOperationCode()
    {
        var game = new FakePackGame("eco:pack")
        {
            CheckResult = new ContentPackCheck(
                "eco:other", null, "pack-a", null, null, false, false, "wrong game", []),
            ApplyFailure = new InvalidOperationException("boom"),
            RollbackFailure = new InvalidOperationException("rollback boom"),
        };
        var workflow = new ContentPackWorkflow(Registry(game));

        await FluentActions.Awaiting(() => workflow.CheckAsync("eco:pack", null, "pack-a"))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.CheckFailed);

        await FluentActions.Awaiting(() => workflow.ApplyAsync(
                new ContentPackApplyRequest("eco:pack", null, "pack-a", Confirmed: true)))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.ApplyFailed);

        await FluentActions.Awaiting(() => workflow.RollbackAsync(
                new ContentPackRollbackRequest("eco:pack", null, "pack-a", Confirmed: true)))
            .Should().ThrowAsync<ContentPackException>()
            .Where(exception => exception.Code == ContentPackErrorCodes.RollbackFailed);
    }

    [Fact]
    public async Task ApplyPassesProgressAndTheNetworkGrantToTheAdapter()
    {
        var game = new FakePackGame("eco:pack");
        var workflow = new ContentPackWorkflow(Registry(game));
        var progress = new RecordingProgress();

        await workflow.ApplyAsync(
            new ContentPackApplyRequest(
                "eco:pack", "main", "pack-a", Confirmed: true, AllowNetwork: true,
                Generation: "g2"),
            progress);

        game.LastApplyRequest.Should().BeSameAs(game.Calls.ApplyRequest);
        game.LastApplyRequest!.AllowNetwork.Should().BeTrue();
        game.LastApplyProgress.Should().BeSameAs(progress);
    }

    private static GameStatusRegistry Registry(params IGameStatus[] games)
    {
        var registry = new GameStatusRegistry();
        foreach (var game in games)
            registry.Add(game);
        return registry;
    }

    private sealed class RecordingProgress : IProgress<ContentUpdateProgress>
    {
        public void Report(ContentUpdateProgress value) { }
    }

    private sealed class FakePackGame(string gameId) : IGameStatus, IContentPackLifecycle
    {
        public string Id => gameId;
        public string DisplayName => gameId;
        public string GameId => gameId;

        public CallLog Calls { get; } = new();
        public Exception? ListFailure { get; set; }
        public Exception? CheckFailure { get; set; }
        public Exception? PinFailure { get; set; }
        public Exception? ApplyFailure { get; set; }
        public Exception? RollbackFailure { get; set; }
        public ContentPackCheck? CheckResult { get; set; }
        public ContentPackResult? PinResult { get; set; }
        public ContentPackResult? ApplyResult { get; set; }
        public ContentPackResult? RollbackResult { get; set; }
        public string? LastListInstance { get; private set; }
        public string? LastCheckPack { get; private set; }
        public ContentPackPinRequest? LastPinRequest { get; private set; }
        public ContentPackApplyRequest? LastApplyRequest { get; private set; }
        public ContentPackRollbackRequest? LastRollbackRequest { get; private set; }
        public IProgress<ContentUpdateProgress>? LastApplyProgress { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
            string? instanceId,
            CancellationToken ct = default)
        {
            if (ListFailure is not null)
                throw ListFailure;
            LastListInstance = instanceId;
            return Task.FromResult<IReadOnlyList<ContentPackGeneration>>(
            [
                new ContentPackGeneration(PackId: "pack-a", Generation: "g1", Version: "1.0", Active: true),
            ]);
        }

        public Task<ContentPackCheck> CheckAsync(
            string? instanceId,
            string packId,
            CancellationToken ct = default)
        {
            if (CheckFailure is not null)
                throw CheckFailure;
            LastCheckPack = packId;
            return Task.FromResult(CheckResult ?? new ContentPackCheck(
                GameId, instanceId, packId, "1.0", "2.0", true, false, "update available",
                ["version"]));
        }

        public Task<ContentPackResult> PinAsync(
            ContentPackPinRequest request,
            CancellationToken ct = default)
        {
            if (PinFailure is not null)
                throw PinFailure;
            LastPinRequest = request;
            return Task.FromResult(PinResult ?? new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "1.0", "1.0",
                request.Pinned ? "pinned" : "unpinned", []));
        }

        public Task<ContentPackResult> ApplyAsync(
            ContentPackApplyRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (ApplyFailure is not null)
                throw ApplyFailure;
            LastApplyRequest = request;
            LastApplyProgress = progress;
            Calls.ApplyRequest = request;
            return Task.FromResult(ApplyResult ?? new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "1.0", "2.0",
                "applied", ["updated"]));
        }

        public Task<ContentPackResult> RollbackAsync(
            ContentPackRollbackRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            if (RollbackFailure is not null)
                throw RollbackFailure;
            LastRollbackRequest = request;
            return Task.FromResult(RollbackResult ?? new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "2.0", "1.0",
                "rolled back", ["restored"]));
        }

        public sealed class CallLog
        {
            public ContentPackApplyRequest? ApplyRequest { get; set; }
        }
    }
}
