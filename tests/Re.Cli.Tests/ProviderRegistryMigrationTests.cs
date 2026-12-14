using FluentAssertions;
using Re.Accounts;
using Re.Product.Sharing;

namespace Re.Cli.Tests;

public sealed class ProviderRegistryMigrationTests
{
    [Fact]
    public void AccountRegistryRejectsADuplicateIdAndRecordsTheConflict()
    {
        var registry = new AccountProviderRegistry();
        registry.Register(new FakeAccountProvider("ely"));

        var duplicate = () => registry.Register(new FakeAccountProvider("ely"));

        duplicate.Should().Throw<InvalidOperationException>();
        registry.List().Select(provider => provider.Id).Should().Equal("ely");
        registry.Conflicts.Should().ContainSingle(conflict => conflict.Key == "ely");
    }

    [Fact]
    public void AccountRegistryDisposesOnlyItsOwnRegistration()
    {
        var registry = new AccountProviderRegistry();
        var first = registry.RegisterWithOwner(new FakeAccountProvider("a"));
        registry.Register(new FakeAccountProvider("b"));

        first.Dispose();

        first.IsActive.Should().BeFalse();
        registry.Find("a").Should().BeNull();
        registry.Find("b").Should().NotBeNull();
        registry.Remove("a").Should().BeFalse();
    }

    [Fact]
    public void AccountRegistryRemovesEveryEntryOfOneOwner()
    {
        var registry = new AccountProviderRegistry();
        var first = registry.RegisterWithOwner(new FakeAccountProvider("a"), "mod.one");
        registry.RegisterWithOwner(new FakeAccountProvider("b"), "mod.one");
        registry.RegisterWithOwner(new FakeAccountProvider("c"), "mod.two");

        registry.RemoveOwner("mod.one").Should().Be(2);

        registry.List().Select(provider => provider.Id).Should().Equal("c");
        first.IsActive.Should().BeFalse();
        registry.RemoveOwner("mod.missing").Should().Be(0);
    }

    [Fact]
    public void AccountRegistryListsProvidersInStableIdOrder()
    {
        var registry = new AccountProviderRegistry();
        registry.RegisterWithOwner(new FakeAccountProvider("beta"));
        registry.RegisterWithOwner(new FakeAccountProvider("alpha"));
        registry.RegisterWithOwner(new FakeAccountProvider("gamma"));

        registry.List().Select(provider => provider.Id).Should().Equal("alpha", "beta", "gamma");
    }

    [Fact]
    public void ShareRegistryRejectsADuplicateGameIdAndRecordsTheConflict()
    {
        var registry = new ShareGameRegistry();
        registry.Add(new FakeShareGame("eco"));

        var duplicate = () => registry.Add(new FakeShareGame("eco"));

        duplicate.Should().Throw<InvalidOperationException>();
        registry.Games.Select(game => game.GameId).Should().Equal("eco");
        registry.Conflicts.Should().ContainSingle(conflict => conflict.Key == "eco");
    }

    [Fact]
    public void ShareRegistryDisposesOnlyItsOwnRegistration()
    {
        var registry = new ShareGameRegistry();
        var first = registry.AddWithOwner(new FakeShareGame("a"));
        var second = registry.AddWithOwner(new FakeShareGame("b"));

        first.Dispose();

        registry.Find("a").Should().BeNull();
        registry.Find("b").Should().BeSameAs(second.Provider);
        second.IsActive.Should().BeTrue();
        registry.Remove("a").Should().BeFalse();
    }

    [Fact]
    public void ShareRegistryStaleHandleDoesNotRemoveANewRegistration()
    {
        var registry = new ShareGameRegistry();
        var stale = registry.AddWithOwner(new FakeShareGame("a"));
        registry.Remove("a").Should().BeTrue();
        var current = registry.AddWithOwner(new FakeShareGame("a"));

        stale.Dispose();

        current.IsActive.Should().BeTrue();
        registry.Find("a").Should().BeSameAs(current.Provider);
    }

    [Fact]
    public void ShareRegistryRemovesEveryAdapterOfOneOwner()
    {
        var registry = new ShareGameRegistry();
        registry.AddWithOwner(new FakeShareGame("a"), "mod.one");
        registry.AddWithOwner(new FakeShareGame("b"), "mod.one");
        registry.AddWithOwner(new FakeShareGame("c"), "mod.two");

        registry.RemoveOwner("mod.one").Should().Be(2);

        registry.Games.Select(game => game.GameId).Should().Equal("c");
        registry.RemoveOwner("mod.missing").Should().Be(0);
    }

    [Fact]
    public void ShareRegistryKeepsRegistrationOrder()
    {
        var registry = new ShareGameRegistry();
        registry.AddWithOwner(new FakeShareGame("beta"));
        registry.AddWithOwner(new FakeShareGame("alpha"));
        registry.AddWithOwner(new FakeShareGame("gamma"));

        registry.Games.Select(game => game.GameId).Should().Equal("beta", "alpha", "gamma");
    }

    private sealed class FakeAccountProvider : IAccountProvider
    {
        public FakeAccountProvider(string id) => Id = id;

        public string Id { get; }

        public string DisplayName => Id;

        public IReadOnlyCollection<string> Capabilities => [];

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account, AccountCredential current, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeShareGame : IShareGame, IShareGamePayloadContract
    {
        public FakeShareGame(string gameId) => GameId = gameId;

        public SharePayloadContract PayloadContract => SharePayloadContract.Normalized;

        public string GameId { get; }

        public string DisplayName => GameId;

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
}
