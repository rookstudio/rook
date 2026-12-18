using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class NavigationContinuityTests
{
    [Fact]
    public async Task Snapshot_catalog_change_revalidates_route_while_epoch_only_change_preserves_it()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await state.StartAsync();
        var games = new HashSet<string>(StringComparer.Ordinal) { "eco:test" };
        using var navigation = new NavigationCoordinator(
            preferences: null,
            state: state,
            gameExists: (gameId, _) => Task.FromResult(games.Contains(gameId)));
        navigation.Navigate(new GameRoute("eco:test"));

        games.Remove("eco:test");
        state.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-1"),
            "digest-2",
            "permissive",
            "4");
        await navigation.LastValidation.TimeoutAsync();

        navigation.CurrentRoute.Should().Be(new OverviewRoute());
        navigation.LastError!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);

        navigation.Navigate(new GameRoute("eco:test"));
        state.ObserveSnapshot(new StateCursor(2, "gen-2", "epoch-2"));
        await Task.Yield();

        navigation.CurrentRoute.Should().Be(
            new GameRoute("eco:test"),
            "an epoch change without a catalog identity change preserves the selected route rule");
    }

    [Fact]
    public async Task Combined_epoch_and_catalog_change_and_catalog_resync_revalidate_route()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await state.StartAsync();
        var games = new HashSet<string>(StringComparer.Ordinal) { "eco:test" };
        using var navigation = new NavigationCoordinator(
            preferences: null,
            state: state,
            gameExists: (gameId, _) => Task.FromResult(games.Contains(gameId)));
        var catalogEvents = new List<CatalogChangedEvent>();
        state.CatalogChanged += catalogEvents.Add;
        var resyncEvents = new List<ResyncRequiredEvent>();
        state.ResyncRequired += resyncEvents.Add;
        navigation.Navigate(new GameRoute("eco:test"));

        games.Remove("eco:test");
        state.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-2"),
            "digest-2",
            "pinned",
            "4");
        await navigation.LastValidation.TimeoutAsync();

        navigation.CurrentRoute.Should().Be(new OverviewRoute());
        navigation.LastError!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        resyncEvents.Should().ContainSingle().Which.Reason.Should().Be(StateResyncReasons.EpochChanged);
        catalogEvents.Should().ContainSingle();
        catalogEvents[0].CatalogGeneration.Should().Be("gen-2");
        catalogEvents[0].DaemonEpoch.Should().Be("epoch-2");
        catalogEvents[0].CatalogDigest.Should().Be("digest-2");

        navigation.Navigate(new GameRoute("eco:test"));
        feed.Emit(new ResyncRequiredEvent(
            2,
            DateTimeOffset.UnixEpoch,
            StateResyncReasons.CatalogChanged)
        {
            CatalogGeneration = "gen-3",
            DaemonEpoch = "epoch-2",
        });
        await AsyncWait.UntilAsync(
            () => state.CurrentStamp == new StateStamp("gen-3", 2, "epoch-2")
                && navigation.CurrentRoute is OverviewRoute
                && navigation.LastError is { Code: DesktopErrorCodes.RouteGameMissing },
            because: "a catalog-changing resync must emit CatalogChanged and revalidate the game route");

        catalogEvents.Should().HaveCount(2);
        catalogEvents[1].CatalogGeneration.Should().Be("gen-3");
        catalogEvents[1].DaemonEpoch.Should().Be("epoch-2");
        resyncEvents.Should().HaveCount(2);
    }
}
