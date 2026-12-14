using System.Runtime.Loader;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Module.Sdk;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Modules.Tests;

/// <summary>A module generation owns the provider registrations it made: unloading it withdraws
/// exactly those entries, a later generation can register the same id, and a stale generation
/// never removes the new owner's instance.</summary>
public sealed class ProviderLifecycleTests
{
    [Fact]
    public void Unload_runs_tracked_cleanups_in_reverse_order_once()
    {
        var order = new List<int>();
        var set = NewGeneration();
        set.Track(() => order.Add(1));
        set.Track(() => order.Add(2));

        set.Unload().Should().BeTrue();
        order.Should().Equal(2, 1);

        set.Unload().Should().BeFalse();
        order.Should().Equal(2, 1);

        // A cleanup registered after the generation unloaded belongs to no live generation; it
        // runs immediately instead of being retained forever.
        set.Track(() => order.Add(3));
        order.Should().Equal(2, 1, 3);
    }

    [Fact]
    public void Unload_disposes_tracked_registrations_once()
    {
        var disposable = new RecordingDisposable();
        var set = NewGeneration();
        set.Track(disposable);

        set.Unload().Should().BeTrue();
        set.Unload().Should().BeFalse();

        disposable.DisposeCount.Should().Be(1);
    }

    [Fact]
    public void Module_generation_withdraws_its_account_and_share_registrations()
    {
        var accounts = new AccountProviderRegistry();
        var shares = new ShareGameRegistry();
        var first = NewGeneration();
        var account = new FakeAccountProvider("generation-one");
        var share = new FakeShareGame("generation-one");

        ModuleContributionApplication.ApplyAccountProviders(
            accounts, [account], first.Track).Should().BeEmpty();
        ModuleContributionApplication.ApplyShareGames(
            shares, [share], first.Track).Should().BeEmpty();
        accounts.Find("generation-one").Should().BeSameAs(account);
        shares.Find("generation-one").Should().BeSameAs(share);

        first.Unload().Should().BeTrue();
        accounts.Find("generation-one").Should().BeNull();
        shares.Find("generation-one").Should().BeNull();

        // The next generation can own the same ids, and unloading the already unloaded first
        // generation again must not touch them.
        var second = NewGeneration();
        var replacementAccount = new FakeAccountProvider("generation-one");
        var replacementShare = new FakeShareGame("generation-one");
        ModuleContributionApplication.ApplyAccountProviders(
            accounts, [replacementAccount], second.Track).Should().BeEmpty();
        ModuleContributionApplication.ApplyShareGames(
            shares, [replacementShare], second.Track).Should().BeEmpty();
        first.Unload().Should().BeFalse();

        accounts.Find("generation-one").Should().BeSameAs(replacementAccount);
        shares.Find("generation-one").Should().BeSameAs(replacementShare);

        second.Unload().Should().BeTrue();
        accounts.Find("generation-one").Should().BeNull();
        shares.Find("generation-one").Should().BeNull();
    }

    [Fact]
    public void Stale_account_and_share_handles_do_not_remove_a_replacement()
    {
        var accounts = new AccountProviderRegistry();
        var shares = new ShareGameRegistry();
        var set = NewGeneration();
        ModuleContributionApplication.ApplyAccountProviders(
            accounts, [new FakeAccountProvider("same")], set.Track).Should().BeEmpty();
        ModuleContributionApplication.ApplyShareGames(
            shares, [new FakeShareGame("same")], set.Track).Should().BeEmpty();

        // Another composition removed and replaced the entries while this generation was still
        // alive. Its cleanup disposes stale handles, which must be no-ops.
        accounts.Remove("same").Should().BeTrue();
        shares.Remove("same").Should().BeTrue();
        var replacementAccount = new FakeAccountProvider("same");
        var replacementShare = new FakeShareGame("same");
        accounts.Register(replacementAccount);
        shares.Add(replacementShare);

        set.Unload().Should().BeTrue();

        accounts.Find("same").Should().BeSameAs(replacementAccount);
        shares.Find("same").Should().BeSameAs(replacementShare);
    }

    [Fact]
    public void Module_generation_withdraws_its_content_sort_providers()
    {
        var registry = new ContentSortProviderRegistry();
        var set = NewGeneration();
        var provider = new FakeSortProvider("eco:sort");

        ModuleContributionApplication.ApplyContentSortProviders(
            registry, [provider], set.Track).Should().BeEmpty();
        registry.Find("eco:sort").Should().BeSameAs(provider);

        set.Unload().Should().BeTrue();
        registry.Find("eco:sort").Should().BeNull();

        var second = NewGeneration();
        var replacement = new FakeSortProvider("eco:sort");
        ModuleContributionApplication.ApplyContentSortProviders(
            registry, [replacement], second.Track).Should().BeEmpty();
        set.Unload().Should().BeFalse();
        registry.Find("eco:sort").Should().BeSameAs(replacement);
    }

    private sealed class FakeSortProvider(string gameId) : IContentSortProvider
    {
        public string GameId => gameId;

        public Task<ContentSortPlan> PlanAsync(
            ContentSortProviderRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentSortPlan(request.InstanceId, [], [], []));
    }

    [Fact]
    public void Rejected_duplicate_is_not_tracked_and_does_not_withdraw_the_owner()
    {
        var accounts = new AccountProviderRegistry();
        var shares = new ShareGameRegistry();
        var owner = new FakeAccountProvider("shared");
        var ownerShare = new FakeShareGame("shared");
        var first = NewGeneration();
        ModuleContributionApplication.ApplyAccountProviders(
            accounts, [owner], first.Track).Should().BeEmpty();
        ModuleContributionApplication.ApplyShareGames(
            shares, [ownerShare], first.Track).Should().BeEmpty();

        var second = NewGeneration();
        var errors = ModuleContributionApplication.ApplyAccountProviders(
            accounts, [new FakeAccountProvider("shared")], second.Track);
        errors.Should().ContainSingle().Which.Should().Contain("shared");
        ModuleContributionApplication.ApplyShareGames(
            shares, [new FakeShareGame("shared")], second.Track)
            .Should().ContainSingle().Which.Should().Contain("shared");

        second.Unload().Should().BeTrue();

        accounts.Find("shared").Should().BeSameAs(owner);
        shares.Find("shared").Should().BeSameAs(ownerShare);
        first.Unload().Should().BeTrue();
        accounts.Find("shared").Should().BeNull();
        shares.Find("shared").Should().BeNull();
    }

    [Fact]
    public void Module_generation_withdraws_its_netplay_server_and_party_additions()
    {
        var netplay = new NetplayGameRegistry();
        var baseNetplay = new FakeNetplay("eco:base");
        netplay.Register(baseNetplay);
        var browsers = new ServerBrowserRegistry();
        var baseBrowser = new FakeBrowser("eco:base");
        browsers.Add(baseBrowser);
        var parties = new PartyInviteRegistry();
        var baseSource = new FakePartySource("party:base");
        var baseJoiner = new FakePartyJoiner("party:base");
        parties.AddSource(baseSource);
        parties.AddJoiner(baseJoiner);

        var netplayBefore = netplay.Games.ToArray();
        var browsersBefore = browsers.List().ToArray();
        var sourcesBefore = parties.SourcesSnapshot;
        var joinersBefore = parties.JoinersSnapshot;

        var set = NewGeneration();
        var moduleNetplay = new FakeNetplay("eco:module");
        var moduleBrowser = new FakeBrowser("eco:module");
        var moduleSource = new FakePartySource("party:module");
        var moduleJoiner = new FakePartyJoiner("party:module");
        netplay.Register(moduleNetplay);
        browsers.Add(moduleBrowser);
        parties.AddSource(moduleSource);
        parties.AddJoiner(moduleJoiner);

        LauncherModuleLoader.TrackProviderAdditions(set, netplay, netplayBefore);
        LauncherModuleLoader.TrackServerBrowserAdditions(set, browsers, browsersBefore);
        LauncherModuleLoader.TrackPartyAdditions(
            set, parties, sourcesBefore, joinersBefore);

        set.Unload().Should().BeTrue();

        netplay.Find("eco:module").Should().BeNull();
        netplay.Find("eco:base").Should().BeSameAs(baseNetplay);
        browsers.Find("eco:module").Should().BeNull();
        browsers.Find("eco:base").Should().BeSameAs(baseBrowser);
        parties.SourcesSnapshot.Should().ContainSingle().Which.Should().BeSameAs(baseSource);
        parties.JoinersSnapshot.Should().ContainSingle().Which.Should().BeSameAs(baseJoiner);
    }

    [Fact]
    public void Stale_netplay_server_and_party_cleanups_leave_replacements()
    {
        var netplay = new NetplayGameRegistry();
        var browsers = new ServerBrowserRegistry();
        var parties = new PartyInviteRegistry();

        var netplayBefore = netplay.Games.ToArray();
        var browsersBefore = browsers.List().ToArray();
        var sourcesBefore = parties.SourcesSnapshot;
        var joinersBefore = parties.JoinersSnapshot;

        var set = NewGeneration();
        netplay.Register(new FakeNetplay("same"));
        browsers.Add(new FakeBrowser("same"));
        parties.AddSource(new FakePartySource("same"));
        parties.AddJoiner(new FakePartyJoiner("same"));

        LauncherModuleLoader.TrackProviderAdditions(set, netplay, netplayBefore);
        LauncherModuleLoader.TrackServerBrowserAdditions(set, browsers, browsersBefore);
        LauncherModuleLoader.TrackPartyAdditions(
            set, parties, sourcesBefore, joinersBefore);

        // The composition replaced each entry with a new owner under the same id before the old
        // generation unloaded.
        netplay.Remove("same").Should().BeTrue();
        browsers.Remove("same").Should().BeTrue();
        parties.RemoveSource("same").Should().BeTrue();
        parties.RemoveJoiner("same").Should().BeTrue();
        var replacementNetplay = new FakeNetplay("same");
        var replacementBrowser = new FakeBrowser("same");
        var replacementSource = new FakePartySource("same");
        var replacementJoiner = new FakePartyJoiner("same");
        netplay.Register(replacementNetplay);
        browsers.Add(replacementBrowser);
        parties.AddSource(replacementSource);
        parties.AddJoiner(replacementJoiner);

        set.Unload().Should().BeTrue();

        netplay.Find("same").Should().BeSameAs(replacementNetplay);
        browsers.Find("same").Should().BeSameAs(replacementBrowser);
        parties.SourcesSnapshot.Should().ContainSingle().Which.Should().BeSameAs(replacementSource);
        parties.JoinersSnapshot.Should().ContainSingle().Which.Should().BeSameAs(replacementJoiner);
    }

    [Fact]
    public async Task Module_generation_withdraws_its_game_status_and_keeps_a_replacement()
    {
        var registry = new GameStatusRegistry();
        var baseGame = new FakeGame("eco:base");
        registry.Add(baseGame);

        var set = NewGeneration();
        var moduleGame = new FakeGame("eco:module");
        registry.Add(moduleGame);
        LauncherModuleLoader.TrackGameStatusAdditions(set, registry, [moduleGame]);

        set.Unload().Should().BeTrue();

        var games = await registry.ListAsync();
        games.Should().ContainSingle();
        games[0].Should().BeSameAs(baseGame);

        // A replacement under the old id must survive the stale generation's id-only removal.
        var stale = NewGeneration();
        var replaced = new FakeGame("eco:replaced");
        registry.Add(replaced);
        LauncherModuleLoader.TrackGameStatusAdditions(stale, registry, [replaced]);
        registry.Remove("eco:replaced").Should().BeTrue();
        var replacement = new FakeGame("eco:replaced");
        registry.Add(replacement);

        stale.Unload().Should().BeTrue();

        (await registry.ListAsync()).Should().Contain(replacement);
    }

    private static LauncherModuleSet NewGeneration()
    {
        var set = new LauncherModuleSet();
        set.AttachContext(new AssemblyLoadContext(
            "provider-lifecycle-" + Guid.NewGuid().ToString("n"), isCollectible: true));
        return set;
    }

    private sealed class RecordingDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose() => DisposeCount++;
    }

    private sealed class FakeAccountProvider(string id) : IAccountProvider
    {
        public string Id => id;

        public string DisplayName => id;

        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeShareGame(string gameId) : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId => gameId;

        public string DisplayName => gameId;

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);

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

    private sealed class FakeNetplay(string gameId) : INetplayGame
    {
        public string GameId => gameId;

        public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
            Task.FromResult<NetplayHostEndpoint?>(null);

        public Task<NetplayJoinResult> LaunchJoinAsync(
            string? instance,
            string host,
            int port,
            IExecutionContext context,
            CancellationToken ct) => Task.FromResult(new NetplayJoinResult(false));
    }

    private sealed class FakeBrowser(string gameId) : IServerBrowser
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList([]));
    }

    private sealed class FakePartySource(string sourceId) : IPartyInviteSource
    {
        public string SourceId => sourceId;

        public Task<ActivePartyInvite?> CurrentAsync(CancellationToken ct = default) =>
            Task.FromResult<ActivePartyInvite?>(null);
    }

    private sealed class FakePartyJoiner(string sourceId) : IPartyJoinService
    {
        public string SourceId => sourceId;

        public Task<ProductCommandResult> JoinAsync(
            string code,
            bool launch,
            string? instance,
            bool confirmed,
            IExecutionContext context,
            CancellationToken ct = default) =>
            Task.FromResult(ProductCommandResult.Success("Joined", code));
    }

    [Fact]
    public void Server_browser_rollback_restores_a_join_capable_browser()
    {
        var registry = new ServerBrowserRegistry();
        var original = new FakeJoinBrowser("eco:old");
        registry.Add(original);
        var before = registry.List().ToArray();

        registry.Remove("eco:old").Should().BeTrue();
        registry.Add(new FakeJoinBrowser("eco:old"));
        registry.Add(new FakeJoinBrowser("eco:new"));

        LauncherModuleLoader.RollbackServerBrowsers(registry, before);

        var remaining = registry.List().Should().ContainSingle().Which;
        remaining.Should().BeSameAs(original);
        remaining.Should().BeAssignableTo<IServerBrowserJoin>();
    }

    private sealed class FakeJoinBrowser(string gameId) : IServerBrowser, IServerBrowserJoin
    {
        public string GameId => gameId;

        public Task<LauncherServerBrowserList> ListAsync(
            ServerBrowserQuery query, CancellationToken ct = default) =>
            Task.FromResult(new LauncherServerBrowserList([]));

        public Task<LauncherServerJoin> ResolveJoinAsync(
            ServerBrowserJoinRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void Module_generation_withdraws_its_dynamic_game_status_provider()
    {
        var registry = new GameStatusRegistry();
        var provider = new FakeGameStatusProvider();
        registry.AddProvider(provider);
        var set = NewGeneration();
        LauncherModuleLoader.TrackGameStatusProviderAdditions(
            set, registry, [provider]);

        set.Unload();
        registry.ListAsync().GetAwaiter().GetResult().Should().BeEmpty();
    }

    private sealed class FakeGame(string id) : IGameStatus
    {
        public string Id => id;

        public string DisplayName => id;

        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(id, id, false, string.Empty, []));
    }

    private sealed class FakeGameStatusProvider : IGameStatusProvider
    {
        public Task<IReadOnlyList<IGameStatus>> ListAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<IGameStatus>>([new FakeGame("provider-game")]);
    }
}
