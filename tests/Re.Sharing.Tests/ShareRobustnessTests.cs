using System.Net;
using FluentAssertions;
using Re.Abi;
using Re.Product;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Sharing.Tests;

public sealed class ShareRobustnessTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-sharing-robustness", Guid.NewGuid().ToString("n"));

    public ShareRobustnessTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ListTargetsMergesPlatformAndAdapterTargetsAndReportsErrors()
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame());
        registry.Add(new SecondGame());
        registry.Add(new ThrowingGame());
        var platform = new StaticTargets(
        [
            new GameTarget(
                "eco:fake", "Fake Game", "DEMO", "Platform Demo",
                GameTargetKind.Profile, GameTargetIsolation.Switched, "1.0", 3, Active: true)
            {
                Capabilities = [GameTargetCapabilities.Share],
                Rules = new GameTargetRules(CanSelect: true),
            },
            new GameTarget(
                "eco:fake", "Fake Game", "hidden", "Hidden",
                GameTargetKind.Profile, GameTargetIsolation.Switched, "1.0", 1, Active: true)
            {
                Capabilities = [],
                Rules = new GameTargetRules(CanSelect: true),
            },
        ]);
        var manager = Manager("targets", registry, targets: platform);

        var listing = await manager.ListTargetsAsync();

        listing.Targets.Select(target => (target.GameId, target.Id))
            .Should().Equal(("eco:fake", "DEMO"), ("eco:second", "second"));
        listing.Targets[0].Name.Should().Be("Platform Demo");
        listing.Errors.Should().ContainSingle()
            .Which.Should().Contain("Broken Game").And.Contain("list exploded");
    }

    [Fact]
    public async Task FeedFolderFindsDocumentNameBeforeRenamedDisplayName()
    {
        var feed = Path.Combine(_root, "feed-renamed");
        Directory.CreateDirectory(feed);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner-renamed", Registry(ownerGame));
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower-renamed", Registry(followerGame));
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                Name: "Local Rename",
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true));
        imported.Record.Name.Should().Be("Local Rename");
        imported.Record.Document.Name.Should().Be("Coop");

        var other = await owner.CreateAsync("eco:fake", "demo", "Other", null, null, false);
        await owner.PublishAsync(other.Id, feed);
        Directory.GetFiles(feed, "*.rlshare").Should().HaveCount(2);

        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feed);

        var check = await follower.CheckAsync(imported.Record.Id);

        check.Status.Should().Be(ShareStatuses.UpdateAvailable);
        check.Remote!.Revision.Should().Be(2);
    }

    [Fact]
    public async Task ChangedFeedRequiresFreshConsentAndDropsInheritedConsent()
    {
        var feedA = Path.Combine(_root, "feed-a");
        var feedB = Path.Combine(_root, "feed-b");
        Directory.CreateDirectory(feedA);
        Directory.CreateDirectory(feedB);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner-feed-change", Registry(ownerGame));
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feedA);

        var followerGame = new FakeShareGame();
        var follower = Manager("follower-feed-change", Registry(followerGame));
        var imported = await follower.ImportAsync(
            feedA,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true,
                AutoApply: true,
                AllowUserData: true,
                Replace: true));
        imported.Record.AutoApply.Should().BeTrue();
        imported.Record.ConsentUserData.Should().BeTrue();
        imported.Record.ConsentReplace.Should().BeTrue();
        imported.Record.ConsentSourcePrefixes.Should().Equal("https://example.invalid/");

        var sameFeed = await follower.ImportAsync(
            feedA,
            new ShareImportOptions(AllowWrite: true, Follow: true));
        sameFeed.Record.AutoApply.Should().BeTrue();
        sameFeed.Record.ConsentUserData.Should().BeTrue();
        sameFeed.Record.ConsentReplace.Should().BeTrue();
        sameFeed.Record.ConsentSourcePrefixes.Should().Equal("https://example.invalid/");

        var sourceB = "https://other.invalid/";
        ownerGame.AddSource(sourceB);
        await owner.RefreshAsync(created.Id);
        await owner.PublishAsync(created.Id, feedB);

        var stale = () => follower.ImportAsync(
            feedB,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: new ShareSourceConsent(false, [sourceB]),
                Follow: true));
        await stale.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.SourcesNotAllowed);

        var changed = await follower.ImportAsync(
            feedB,
            new ShareImportOptions(
                AllowWrite: true,
                Sources: ShareSourceConsent.All,
                Follow: true));
        changed.Record.Feed.Should().Be(feedB);
        changed.Record.AutoApply.Should().BeFalse();
        changed.Record.ConsentUserData.Should().BeFalse();
        changed.Record.ConsentReplace.Should().BeFalse();
        changed.Record.ConsentSourcePrefixes.Should().BeEquivalentTo(
            "https://example.invalid/", sourceB);
    }

    [Fact]
    public async Task PostApplyStoreFailureRestoresCheckpoint()
    {
        var code = await OwnerCodeAsync("owner-store-restore");
        var store = new ControlledStore { FailSet = true };
        var targets = new RecordingTargets();
        var checkpoints = new RecordingCheckpoints();
        var follower = Manager(
            "store-restore", Registry(new FakeShareGame()), store, targets, checkpoints);

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.ApplyFailed);
        checkpoints.Created.Should().Equal("cp-0");
        checkpoints.Restored.Should().Equal("cp-0");
        targets.Deleted.Should().BeEmpty();
        (await follower.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task PostApplyStoreFailureDeletesStagedTarget()
    {
        var code = await OwnerCodeAsync("owner-store-stage");
        var store = new ControlledStore { FailSet = true };
        var targets = new RecordingTargets();
        var game = new FakeShareGame
        {
            StagePlan = new ShareStagePlan(GameTargetKind.Instance, "staged"),
        };
        var follower = Manager("store-stage", Registry(game), store, targets);

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All));

        await action.Should().ThrowAsync<ShareException>()
            .Where(exception => exception.Code == ShareCodes.ApplyFailed);
        targets.Created.Should().Equal("staged");
        targets.Deleted.Should().Equal("staged");
        (await follower.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationAfterApplyRestoresCheckpointWithLiveToken()
    {
        var code = await OwnerCodeAsync("owner-cancel-restore");
        using var cts = new CancellationTokenSource();
        var store = new ControlledStore { CancelOnSet = cts };
        var targets = new RecordingTargets();
        var checkpoints = new RecordingCheckpoints();
        var follower = Manager(
            "cancel-restore", Registry(new FakeShareGame()), store, targets, checkpoints);

        var action = () => follower.ImportAsync(
            code,
            new ShareImportOptions(AllowWrite: true, Sources: ShareSourceConsent.All),
            cts.Token);

        await action.Should().ThrowAsync<OperationCanceledException>();
        checkpoints.Created.Should().Equal("cp-0");
        checkpoints.Restored.Should().Equal("cp-0");
        checkpoints.RestoreTokenCanceled.Should().Equal(false);
        (await follower.ListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task HistoryTrimAndRemoveManageReferencedCheckpoints()
    {
        var feed = Path.Combine(_root, "feed-history");
        Directory.CreateDirectory(feed);
        var ownerGame = new FakeShareGame();
        var owner = Manager("owner-history", Registry(ownerGame));
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        await owner.PublishAsync(created.Id, feed);

        var targets = new RecordingTargets();
        var checkpoints = new RecordingCheckpoints();
        var followerGame = new FakeShareGame();
        var follower = Manager(
            "follower-history", Registry(followerGame), targets: targets, checkpoints: checkpoints);
        var imported = await follower.ImportAsync(
            feed,
            new ShareImportOptions(
                AllowWrite: true, Sources: ShareSourceConsent.All, Follow: true));

        for (var revision = 2; revision <= 21; revision++)
        {
            await owner.RefreshAsync(created.Id);
            await owner.PublishAsync(created.Id, feed);
            var sync = await follower.SyncAsync();
            sync.Items.Should().ContainSingle()
                .Which.Status.Should().Be(ShareStatuses.Updated);
        }

        var current = await follower.RequireAsync(imported.Record.Id);
        current.Document.Revision.Should().Be(21);
        current.History.Should().HaveCount(20);
        current.History.Select(entry => entry.CheckpointId)
            .Should().Equal(Enumerable.Range(1, 20).Select(index => $"cp-{index}"));
        checkpoints.Removed.Should().Equal("cp-0");

        await follower.RemoveAsync(current.Id);

        checkpoints.Removed.Should().Equal(
            Enumerable.Range(0, 21).Select(index => $"cp-{index}"));
    }

    private async Task<string> OwnerCodeAsync(string name)
    {
        var owner = Manager(name, Registry(new FakeShareGame()));
        var created = await owner.CreateAsync("eco:fake", "demo", "Coop", null, null, false);
        return (await owner.CodeAsync(created.Id)).Code;
    }

    private ShareManager Manager(
        string name,
        ShareGameRegistry registry,
        IStore? store = null,
        IGameTargetRegistry? targets = null,
        IGameTargetCheckpoints? checkpoints = null)
    {
        var root = Path.Combine(_root, name + "-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return new ShareManager(
            registry,
            store ?? new InMemoryStore(),
            root,
            new HttpClient(new NoNetworkHandler()),
            targets: targets,
            checkpoints: checkpoints);
    }

    private static ShareGameRegistry Registry(IShareGame game)
    {
        var registry = new ShareGameRegistry();
        registry.Add(game);
        return registry;
    }

    private sealed class SecondGame : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;
        public string GameId => "eco:second";
        public string DisplayName => "Second Game";

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
            [
                new ShareLocalTarget(
                    GameId, DisplayName, "second", "Second Target", "1.0", "second target", 1),
            ]);

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class ThrowingGame : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;
        public string GameId => "eco:broken";
        public string DisplayName => "Broken Game";

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            throw new InvalidOperationException("list exploded");

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);
    }

    private sealed class StaticTargets(IEnumerable<GameTarget> targets) : IGameTargetRegistry
    {
        private readonly GameTarget[] _targets = targets.ToArray();

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTarget>>(_targets
                .Where(target => gameId is null || string.Equals(
                    target.GameId, gameId, StringComparison.Ordinal))
                .ToArray());

        public Task<GameTarget?> FindAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_targets.FirstOrDefault(target =>
                string.Equals(target.GameId, gameId, StringComparison.Ordinal)
                && string.Equals(target.Id, targetId, StringComparison.Ordinal)));

        public Task<GameTarget> SelectAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<GameTarget> CreateAsync(
            string gameId, GameTargetCreateRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class RecordingTargets : IGameTargetRegistry
    {
        private readonly List<GameTarget> _targets = [Demo()];

        public List<string> Created { get; } = [];

        public List<string> Deleted { get; } = [];

        public Task<IReadOnlyList<GameTarget>> ListAsync(
            string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTarget>>(_targets
                .Where(target => gameId is null || string.Equals(
                    target.GameId, gameId, StringComparison.Ordinal))
                .ToArray());

        public Task<GameTarget?> FindAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_targets.FirstOrDefault(target =>
                string.Equals(target.GameId, gameId, StringComparison.Ordinal)
                && string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase)));

        public Task<GameTarget> SelectAsync(
            string gameId, string targetId, CancellationToken ct = default) =>
            Task.FromResult(_targets.First(target =>
                string.Equals(target.Id, targetId, StringComparison.OrdinalIgnoreCase)));

        public Task<GameTarget> CreateAsync(
            string gameId, GameTargetCreateRequest request, CancellationToken ct = default)
        {
            Created.Add(request.Name);
            var target = Demo() with
            {
                Id = request.Name,
                Name = request.Name,
                Kind = request.Kind,
                Rules = new GameTargetRules(CanSelect: true, CanCreate: true),
            };
            _targets.Add(target);
            return Task.FromResult(target);
        }

        public Task DeleteAsync(
            string gameId, string targetId, CancellationToken ct = default)
        {
            Deleted.Add(targetId);
            _targets.RemoveAll(target => string.Equals(
                target.Id, targetId, StringComparison.OrdinalIgnoreCase));
            return Task.CompletedTask;
        }

        private static GameTarget Demo() => new(
            "eco:fake", "Fake Game", "demo", "Demo Target",
            GameTargetKind.Profile, GameTargetIsolation.Switched,
            "1.0", 3, Active: true)
        {
            Capabilities =
            [
                GameTargetCapabilities.Share,
                GameTargetCapabilities.Backup,
            ],
            Rules = new GameTargetRules(CanSelect: true),
        };
    }

    private sealed class RecordingCheckpoints : IGameTargetCheckpoints
    {
        public List<string> Created { get; } = [];

        public List<string> Restored { get; } = [];

        public List<bool> RestoreTokenCanceled { get; } = [];

        public List<string> Removed { get; } = [];

        public Task<IReadOnlyList<GameTargetCheckpoint>> ListAsync(
            string? gameId = null, string? targetId = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameTargetCheckpoint>>([]);

        public Task<GameTargetCheckpoint> CreateAsync(
            string gameId, string targetId, string reason, CancellationToken ct = default)
        {
            var id = "cp-" + Created.Count;
            Created.Add(id);
            return Task.FromResult(new GameTargetCheckpoint(
                id, gameId, "Fake Game", targetId, "Demo Target",
                DateTimeOffset.UtcNow, reason, 1, 1, []));
        }

        public Task<GameTargetCheckpointRestore> RestoreAsync(
            string checkpointId, CancellationToken ct = default)
        {
            Restored.Add(checkpointId);
            RestoreTokenCanceled.Add(ct.IsCancellationRequested);
            return Task.FromResult(new GameTargetCheckpointRestore(
                checkpointId, 1, 1, [], []));
        }

        public Task<bool> RemoveAsync(string checkpointId, CancellationToken ct = default)
        {
            Removed.Add(checkpointId);
            return Task.FromResult(true);
        }
    }

    private sealed class ControlledStore : IStore
    {
        private readonly InMemoryStore _inner = new();

        public bool FailSet { get; set; }

        public CancellationTokenSource? CancelOnSet { get; set; }

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class =>
            _inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class
        {
            if (typeof(T) == typeof(ShareRecord))
            {
                if (FailSet)
                    throw new IOException("store write failed");
                if (CancelOnSet is { } cts)
                {
                    cts.Cancel();
                    throw new OperationCanceledException(cts.Token);
                }
            }
            return _inner.SetAsync(entity, value, ct);
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class =>
            _inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default)
            where T : class =>
            _inner.QueryAsync<T>(ct);
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
    }
}
