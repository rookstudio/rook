using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class WorkspaceNavigationTests
{
    private const string GameId = "eco:test";

    private static void ConfigureEmptyFeeds(ScriptedApplicationApi api, StateStamp stamp)
    {
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, stamp));
        };
        api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
        };
        api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        };
        api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
        };
    }

    [Fact]
    public async Task Shell_activates_overview_and_game_workspace_and_preserves_selection_and_persistence()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var overviewCalls = 0;
        var gameCalls = 0;
        var targetCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref overviewCalls);
                return Task.FromResult(WorkspaceTestData.SnapshotAt(
                    [WorkspaceTestData.Card(GameId)],
                    stamp));
            },
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref gameCalls);
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
        };
        ConfigureEmptyFeeds(api, stamp);
        api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref targetCalls);
            return Task.FromResult(WorkspaceTestData.Page(
                [WorkspaceTestData.Target(GameId, "main", active: true)],
                null,
                stamp));
        };
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());

        shell.IsOverviewRouteActive.Should().BeTrue();
        shell.IsGameRouteActive.Should().BeFalse();
        await shell.LastOverviewActivation.TimeoutAsync();
        shell.Overview.HasLoaded.Should().BeTrue();
        shell.Overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId);
        shell.Overview.SelectedGameId.Should().BeNull();
        shell.GameWorkspace.HasSelection.Should().BeFalse();
        overviewCalls.Should().Be(1);

        shell.NavigateTo(new GameRoute(GameId));

        await shell.LastGameActivation.TimeoutAsync();
        shell.CurrentRoute.Should().Be(new GameRoute(GameId));
        shell.IsOverviewRouteActive.Should().BeFalse();
        shell.IsGameRouteActive.Should().BeTrue();
        shell.Overview.SelectedGameId.Should().Be(GameId);
        shell.GameWorkspace.GameId.Should().Be(GameId);
        shell.GameWorkspace.HasLoadedWorkspace.Should().BeTrue();
        shell.GameWorkspace.Game.Should().NotBeNull();
        shell.GameWorkspace.SelectedTargetId.Should().Be("main");
        gameCalls.Should().Be(1);
        targetCalls.Should().Be(1);
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("game:eco%3Atest");

        shell.NavigateTo(new OperationsRoute());

        shell.CurrentRoute.Should().Be(new OperationsRoute());
        shell.IsGameRouteActive.Should().BeFalse();
        shell.Overview.SelectedGameId.Should().Be(GameId);
        shell.GameWorkspace.GameId.Should().Be(GameId);
        shell.GameWorkspace.Game.Should().NotBeNull();

        shell.Back();
        await shell.LastGameActivation.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new GameRoute(GameId));
        shell.IsGameRouteActive.Should().BeTrue();
        shell.GameWorkspace.GameId.Should().Be(GameId);
        gameCalls.Should().Be(1, "returning to the loaded game must not reload the card");
        targetCalls.Should().Be(1, "returning to the loaded game must not reload its targets");

        shell.Back();
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.IsOverviewRouteActive.Should().BeTrue();
        shell.Overview.SelectedGameId.Should().Be(GameId);
        shell.Overview.HasLoaded.Should().BeTrue();
        overviewCalls.Should().Be(1, "returning to a loaded overview must not reload it");
        shell.GameWorkspace.GameId.Should().Be(GameId);

        shell.NavigateTo(new GameContentRoute(GameId, "main"));
        shell.CurrentRoute.Should().Be(new GameContentRoute(GameId, "main"));
        shell.IsGameRouteActive.Should().BeFalse();
        shell.Overview.SelectedGameId.Should().Be(GameId);
    }

    [Fact]
    public async Task Shell_keeps_game_route_across_epoch_resync_then_resets_when_catalog_removes_game()
    {
        await using var rig = await StateRig.CreateAsync();
        var includeGame = true;
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            var games = includeGame
                ? new[] { WorkspaceTestData.Card(GameId, displayName: $"Game v{stamp.Revision}") }
                : [];
            return Task.FromResult(WorkspaceTestData.SnapshotAt(games, stamp));
        };
        rig.Api.GetGame = (gameId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (!includeGame || !string.Equals(gameId, GameId, StringComparison.Ordinal))
            {
                return Task.FromException<GameCard>(WorkspaceTestData.ApiError(
                    ApiErrorCodes.GameNotFound,
                    $"No installed game contribution owns '{gameId}'."));
            }
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.Card(
                gameId,
                displayName: $"Game v{stamp.Revision}",
                generation: stamp.CatalogGeneration,
                revision: stamp.Revision,
                epoch: stamp.DaemonEpoch));
        };
        ThreadEmpty(rig);

        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store, rig.State);
        await using var board = new OperationBoard(rig.Api);
        var session = new DaemonSessionCoordinator(rig.Api, new FakeDaemonControl(), rig.State);
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(rig.State),
            rig.State);

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.Overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId);

        shell.NavigateTo(new GameRoute(GameId));
        await shell.LastGameActivation.TimeoutAsync();
        shell.CurrentRoute.Should().Be(new GameRoute(GameId));
        shell.GameWorkspace.Game.Should().NotBeNull();
        shell.Overview.SelectedGameId.Should().Be(GameId);
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("game:eco%3Atest");

        await rig.EmitAndWaitAsync(Stamps.Resync(
            1,
            StateResyncReasons.EpochChanged,
            generation: "gen-1",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => shell.Overview.Stamp == new StateStamp("gen-1", 1, "epoch-2")
                && shell.GameWorkspace.GameStamp == new StateStamp("gen-1", 1, "epoch-2"),
            because: "an epoch resync reloads both surfaces under the new epoch");
        shell.CurrentRoute.Should().Be(new GameRoute(GameId));
        shell.Overview.SelectedGameId.Should().Be(GameId);
        shell.GameWorkspace.GameId.Should().Be(GameId);
        shell.ErrorBanner.Should().BeNull();

        includeGame = false;
        await rig.EmitAndWaitAsync(Stamps.Catalog(2, "gen-2", epoch: "epoch-2"));

        await AsyncWait.UntilAsync(
            () => shell.CurrentRoute is OverviewRoute
                && navigation.LastError is { Code: DesktopErrorCodes.RouteGameMissing }
                && shell.GameWorkspace.GameId is null
                && shell.Overview.HasLoaded
                && shell.Overview.Games.Count == 0
                && shell.Overview.SelectedGameId is null,
            because: "a catalog change that removes the selected game returns to Overview and clears selection");
        shell.IsOverviewRouteActive.Should().BeTrue();
        shell.IsGameRouteActive.Should().BeFalse();
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        shell.ErrorBanner.Details["gameId"].Should().Be(GameId);
        shell.Diagnostics.Warnings.Should().ContainSingle(item =>
            item.Code == DesktopErrorCodes.RouteGameMissing);
        shell.GameWorkspace.Game.Should().BeNull();
        shell.GameWorkspace.GameError.Should().BeNull();
        navigation.CanGoBack.Should().BeFalse();
        navigation.CanGoForward.Should().BeFalse();
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    [Fact]
    public async Task Shell_reentrant_missing_game_fallback_skips_workspace_activation_and_persists_overview()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var gameCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.SnapshotAt([], stamp));
            },
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref gameCalls);
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
        };
        ConfigureEmptyFeeds(api, stamp);
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.Overview.HasLoaded.Should().BeTrue();
        shell.Overview.Games.Should().BeEmpty();

        shell.NavigateTo(new GameRoute("missing"));

        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.IsOverviewRouteActive.Should().BeTrue();
        shell.IsGameRouteActive.Should().BeFalse();
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        shell.ErrorBanner.Details["gameId"].Should().Be("missing");
        shell.Overview.SelectedGameId.Should().BeNull();
        shell.GameWorkspace.HasSelection.Should().BeFalse();
        shell.GameWorkspace.GameId.Should().BeNull();
        gameCalls.Should().Be(0,
            "the reentrant fallback must prevent activating a workspace for the missing game");
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    [Fact]
    public async Task Shell_content_route_missing_overview_game_falls_back_without_activation()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var gameCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.SnapshotAt([], stamp));
            },
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref gameCalls);
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
        };
        ConfigureEmptyFeeds(api, stamp);
        using var navigation = new NavigationCoordinator();
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.NavigateTo(new GameContentRoute("missing", "main"));

        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        shell.ErrorBanner.Details["gameId"].Should().Be("missing");
        shell.Overview.SelectedGameId.Should().BeNull();
        shell.GameWorkspace.HasSelection.Should().BeFalse();
        gameCalls.Should().Be(0,
            "a missing game on a content route must not activate the game workspace");
    }

    [Fact]
    public async Task Shell_content_route_workspace_missing_game_falls_back_to_overview()
    {
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        var gameMissing = false;
        var overviewCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref overviewCalls);
                return Task.FromResult(WorkspaceTestData.SnapshotAt(
                    [WorkspaceTestData.Card(GameId)],
                    stamp));
            },
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (gameMissing)
                {
                    return Task.FromException<GameCard>(WorkspaceTestData.ApiError(
                        ApiErrorCodes.GameNotFound,
                        $"No installed game contribution owns '{gameId}'."));
                }
                return Task.FromResult(WorkspaceTestData.Card(
                    gameId,
                    generation: stamp.CatalogGeneration,
                    revision: stamp.Revision,
                    epoch: stamp.DaemonEpoch));
            },
        };
        ConfigureEmptyFeeds(api, stamp);
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        await using var board = new OperationBoard(api);
        var session = new DaemonSessionCoordinator(api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        shell.NavigateTo(new GameContentRoute(GameId, "main"));
        await shell.LastGameActivation.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new GameContentRoute(GameId, "main"));
        shell.Overview.SelectedGameId.Should().Be(GameId);
        shell.GameWorkspace.GameId.Should().Be(GameId);
        shell.GameWorkspace.Game.Should().NotBeNull();

        gameMissing = true;
        await shell.GameWorkspace.RefreshAsync();

        shell.CurrentRoute.Should().Be(new OverviewRoute());
        shell.ErrorBanner!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        shell.ErrorBanner.Details["gameId"].Should().Be(GameId);
        shell.Diagnostics.Warnings.Should().ContainSingle(item =>
            item.Code == DesktopErrorCodes.RouteGameMissing);
        shell.GameWorkspace.GameId.Should().BeNull();
        shell.GameWorkspace.Game.Should().BeNull();
        shell.Overview.SelectedGameId.Should().BeNull();
        shell.Overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(GameId,
                "the overview snapshot was not reloaded; the workspace refusal drove the fallback");
        overviewCalls.Should().Be(1);
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    [Fact]
    public async Task Report_game_unavailable_is_scoped_to_matching_game_routes_and_persists_overview()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);
        var diagnostics = new List<PresentedError>();
        navigation.DiagnosticRaised += error => diagnostics.Add(error);
        navigation.Navigate(new GameRoute("alpha"));
        await navigation.LastPersistence.TimeoutAsync();

        navigation.ReportGameUnavailable("beta").Should().BeFalse();
        navigation.CurrentRoute.Should().Be(new GameRoute("alpha"));
        navigation.LastError.Should().BeNull();
        diagnostics.Should().BeEmpty();

        navigation.ReportGameUnavailable("alpha").Should().BeTrue();

        navigation.CurrentRoute.Should().Be(new OverviewRoute());
        navigation.LastError!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        navigation.LastError.Details["gameId"].Should().Be("alpha");
        diagnostics.Should().ContainSingle()
            .Which.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        navigation.CanGoBack.Should().BeFalse();
        navigation.CanGoForward.Should().BeFalse();
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    private static void ThreadEmpty(StateRig rig)
    {
        rig.Api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>(
                [],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>(
                [],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>(
                [],
                null,
                rig.State.CurrentStamp!.Value));
        };
        rig.Api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>(
                [],
                null,
                rig.State.CurrentStamp!.Value));
        };
    }
}
