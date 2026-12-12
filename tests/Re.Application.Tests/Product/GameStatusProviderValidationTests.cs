using FluentAssertions;
using Re.Product;

namespace Re.Application.Tests.Product;

public sealed class GameStatusProviderValidationTests
{
    [Fact]
    public async Task NullAndEmptyProviderEntriesAreIgnored()
    {
        var registry = new GameStatusRegistry();
        registry.AddProvider(new DelegateProvider(_ =>
            Task.FromResult<IReadOnlyList<IGameStatus>>(
                [null!, new FakeGame(null!), new FakeGame(""), new FakeGame("valid")])));

        var games = await registry.ListAsync();

        games.Select(game => game.Id).Should().Equal("valid");
    }

    private sealed class DelegateProvider(
        Func<CancellationToken, Task<IReadOnlyList<IGameStatus>>> list) : IGameStatusProvider
    {
        public Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default) =>
            list(ct);
    }

    private sealed class FakeGame(string id) : IGameStatus
    {
        public string Id => id;
        public string DisplayName => id;
        public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
            Task.FromResult(new GameStatus(Id, DisplayName, true, string.Empty, []));
    }
}
