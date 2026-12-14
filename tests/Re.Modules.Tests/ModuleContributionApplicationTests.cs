using FluentAssertions;
using Re.Accounts;
using Re.Modules;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Modules.Tests;

public sealed class ModuleContributionApplicationTests
{
    [Fact]
    public void ARejectedAccountProviderDoesNotHideLaterProviders()
    {
        var registry = new AccountProviderRegistry();
        registry.Register(new FakeAccountProvider("duplicate"));

        var errors = ModuleContributionApplication.ApplyAccountProviders(
            registry,
            [
                new FakeAccountProvider("duplicate"),
                new FakeAccountProvider("later"),
            ]);

        errors.Should().ContainSingle().Which.Should().Contain("duplicate");
        registry.List().Select(provider => provider.Id)
            .Should().BeEquivalentTo(["duplicate", "later"]);
    }

    [Fact]
    public void ARejectedShareAdapterDoesNotHideLaterAdapters()
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame("duplicate"));

        var errors = ModuleContributionApplication.ApplyShareGames(
            registry,
            [
                new FakeShareGame("duplicate"),
                new FakeShareGame("later"),
            ]);

        errors.Should().ContainSingle().Which.Should().Contain("duplicate");
        registry.Games.Select(game => game.GameId)
            .Should().BeEquivalentTo(["duplicate", "later"]);
    }

    [Fact]
    public void ARejectedContentSortProviderDoesNotHideLaterProviders()
    {
        var registry = new ContentSortProviderRegistry();
        registry.Add(new FakeSortProvider("duplicate"));

        var errors = ModuleContributionApplication.ApplyContentSortProviders(
            registry,
            [
                new FakeSortProvider("duplicate"),
                new FakeSortProvider("later"),
            ]);

        errors.Should().ContainSingle().Which.Should().Contain("duplicate");
        registry.List().Select(provider => provider.GameId)
            .Should().BeEquivalentTo(["duplicate", "later"]);
    }

    private sealed class FakeSortProvider(string gameId) : IContentSortProvider
    {
        public string GameId => gameId;

        public Task<ContentSortPlan> PlanAsync(
            ContentSortProviderRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContentSortPlan(request.InstanceId, [], [], []));
    }

    private sealed class FakeAccountProvider(string id) : IAccountProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeShareGame(string gameId) : IShareGame, IShareGamePayloadContract
    {
        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId => gameId;
        public string DisplayName => gameId;

        public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ShareCapture> CaptureAsync(
            ShareCaptureRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<SharePreview> PreviewAsync(
            SharePreviewRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ShareApplyResult> ApplyAsync(
            ShareApplyRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string?> FingerprintAsync(
            string localTargetId,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
