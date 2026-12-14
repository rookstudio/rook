using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Application.ContentUpdates;
using Re.Cli.App;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

/// <summary>The content-pack surface dispatches to the game's lifecycle, keeps confirmation
/// enforced before any adapter call, and returns the typed generation, check and result payloads.</summary>
public sealed class ContentPackCommandTests
{
    [Fact]
    public async Task ListCheckPinApplyAndRollbackReturnTypedPayloads()
    {
        var game = new FakePackGame();
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var operations = new ContentPackProductOperations(new ContentPackWorkflow(registry));
        var context = new NoContext();

        var listed = await operations.ExecuteAsync(
            "content.pack.list", new ContentPackListInput("eco:pack", "main"), context,
            CancellationToken.None);
        listed.Succeeded.Should().BeTrue(listed.Error?.Message);
        listed.Payload.Should().BeOfType<LauncherContentPackGenerationList>()
            .Which.Generations.Should().ContainSingle(generation => generation.Generation == "g1");

        var checkedResult = await operations.ExecuteAsync(
            "content.pack.check",
            new ContentPackCheckInput("eco:pack", "main", "pack-a"),
            context,
            CancellationToken.None);
        checkedResult.Succeeded.Should().BeTrue(checkedResult.Error?.Message);
        checkedResult.Payload.Should().BeOfType<ContentPackCheck>()
            .Which.Available.Should().BeTrue();

        var pinned = await operations.ExecuteAsync(
            "content.pack.pin",
            new ContentPackPinInput("eco:pack", "main", "pack-a", Confirm: true),
            context,
            CancellationToken.None);
        pinned.Succeeded.Should().BeTrue(pinned.Error?.Message);
        pinned.Payload.Should().BeOfType<ContentPackResult>()
            .Which.Summary.Should().Be("pinned");
        game.LastPinRequest!.Pinned.Should().BeTrue();

        var applied = await operations.ExecuteAsync(
            "content.pack.apply",
            new ContentPackApplyInput(
                "eco:pack", "main", "pack-a", Generation: "g2", Confirm: true, NoNetwork: true),
            context,
            CancellationToken.None);
        applied.Succeeded.Should().BeTrue(applied.Error?.Message);
        applied.Payload.Should().BeOfType<ContentPackResult>()
            .Which.ToVersion.Should().Be("2.0");
        game.LastApplyRequest!.AllowNetwork.Should().BeFalse();
        game.LastApplyRequest.Generation.Should().Be("g2");

        var rolledBack = await operations.ExecuteAsync(
            "content.pack.rollback",
            new ContentPackRollbackInput(
                "eco:pack", "main", "pack-a", Generation: "g1", Confirm: true),
            context,
            CancellationToken.None);
        rolledBack.Succeeded.Should().BeTrue(rolledBack.Error?.Message);
        rolledBack.Payload.Should().BeOfType<ContentPackResult>()
            .Which.ToVersion.Should().Be("1.0");
        game.LastRollbackRequest!.Generation.Should().Be("g1");
    }

    [Fact]
    public async Task MutationsWithoutConfirmAreRefusedBeforeTheAdapterIsCalled()
    {
        var game = new FakePackGame();
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var operations = new ContentPackProductOperations(new ContentPackWorkflow(registry));
        var context = new NoContext();

        var pin = await operations.ExecuteAsync(
            "content.pack.pin",
            new ContentPackPinInput("eco:pack", Pack: "pack-a"),
            context,
            CancellationToken.None);
        pin.Succeeded.Should().BeFalse();
        pin.Error!.Code.Should().Be(ContentPackErrorCodes.ConfirmationRequired);

        var apply = await operations.ExecuteAsync(
            "content.pack.apply",
            new ContentPackApplyInput("eco:pack", Pack: "pack-a"),
            context,
            CancellationToken.None);
        apply.Succeeded.Should().BeFalse();
        apply.Error!.Code.Should().Be(ContentPackErrorCodes.ConfirmationRequired);

        var rollback = await operations.ExecuteAsync(
            "content.pack.rollback",
            new ContentPackRollbackInput("eco:pack", Pack: "pack-a"),
            context,
            CancellationToken.None);
        rollback.Succeeded.Should().BeFalse();
        rollback.Error!.Code.Should().Be(ContentPackErrorCodes.ConfirmationRequired);

        game.LastPinRequest.Should().BeNull();
        game.LastApplyRequest.Should().BeNull();
        game.LastRollbackRequest.Should().BeNull();
    }

    [Fact]
    public async Task AdapterRefusalCodeIsPreserved()
    {
        var game = new FakePackGame
        {
            CheckFailure = new ContentPackException(
                ContentPackErrorCodes.NoPack, "atlas does not exist"),
        };
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var operations = new ContentPackProductOperations(new ContentPackWorkflow(registry));

        var result = await operations.ExecuteAsync(
            "content.pack.check",
            new ContentPackCheckInput("eco:pack", "main", "atlas"),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Error!.Code.Should().Be(ContentPackErrorCodes.NoPack);
        result.Error.Message.Should().Contain("atlas");
    }

    [Fact]
    public async Task UnpinReleasesThePin()
    {
        var game = new FakePackGame();
        var registry = new GameStatusRegistry();
        registry.Add(game);
        var operations = new ContentPackProductOperations(new ContentPackWorkflow(registry));

        var result = await operations.ExecuteAsync(
            "content.pack.pin",
            new ContentPackPinInput("eco:pack", Pack: "pack-a", Unpin: true, Confirm: true),
            new NoContext(),
            CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Error?.Message);
        game.LastPinRequest!.Pinned.Should().BeFalse();
    }

    private sealed class FakePackGame : IGameStatus, IContentPackLifecycle
    {
        public string Id => "eco:pack";
        public string DisplayName => "Pack game";
        public string GameId => "eco:pack";

        public Exception? CheckFailure { get; init; }
        public ContentPackPinRequest? LastPinRequest { get; private set; }
        public ContentPackApplyRequest? LastApplyRequest { get; private set; }
        public ContentPackRollbackRequest? LastRollbackRequest { get; private set; }

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, "ready", []));

        public Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
            string? instanceId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ContentPackGeneration>>(
            [
                new ContentPackGeneration("pack-a", "g1", "1.0", Active: true),
            ]);

        public Task<ContentPackCheck> CheckAsync(
            string? instanceId,
            string packId,
            CancellationToken ct = default)
        {
            if (CheckFailure is not null)
                throw CheckFailure;
            return Task.FromResult(new ContentPackCheck(
                GameId, instanceId, packId, "1.0", "2.0", true, false, "update available",
                ["version"]));
        }

        public Task<ContentPackResult> PinAsync(
            ContentPackPinRequest request,
            CancellationToken ct = default)
        {
            LastPinRequest = request;
            return Task.FromResult(new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "1.0", "1.0",
                request.Pinned ? "pinned" : "unpinned", []));
        }

        public Task<ContentPackResult> ApplyAsync(
            ContentPackApplyRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            LastApplyRequest = request;
            return Task.FromResult(new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "1.0", "2.0",
                "applied", ["updated"]));
        }

        public Task<ContentPackResult> RollbackAsync(
            ContentPackRollbackRequest request,
            IProgress<ContentUpdateProgress>? progress = null,
            CancellationToken ct = default)
        {
            LastRollbackRequest = request;
            return Task.FromResult(new ContentPackResult(
                true, GameId, request.InstanceId, request.PackId, "2.0", "1.0",
                "rolled back", ["restored"]));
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
