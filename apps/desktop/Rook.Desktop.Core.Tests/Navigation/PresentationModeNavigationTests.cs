using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.Tests.Library;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Navigation;

public sealed class PresentationModeNavigationTests
{
    private static readonly DateTimeOffset TriggerObservedAt =
        new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Legacy_play_route_preference_migrates_to_library_route_and_play_presentation()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        await store.SaveAsync(new DesktopPreferences { LastRoute = "play" });
        var gameChecks = 0;
        Task<bool> GameExists(string gameId, CancellationToken ct)
        {
            gameChecks++;
            return Task.FromResult(true);
        }

        using var navigation = new NavigationCoordinator(store, gameExists: GameExists);
        await navigation.RestoreAsync();

        navigation.CurrentRoute.Should().Be(new LibraryRoute());
        navigation.LastError.Should().BeNull();
        navigation.CanGoBack.Should().BeFalse();
        navigation.CanGoForward.Should().BeFalse();
        var migrated = await store.LoadAsync();
        migrated.LastRoute.Should().Be("library");
        migrated.PresentationMode.Should().Be(ShellPresentationModes.Play);
        gameChecks.Should().Be(0, "legacy play migrated to the non-game library route");
        ShellRouteCodec.TryParse("play", out _).Should().BeFalse(
            "play is presentation state, not a top-level route token");
        ShellRouteCodec.ToToken(new LibraryRoute()).Should().Be("library");
    }

    [Fact]
    public async Task Presentation_mode_preference_round_trips_and_invalid_tokens_normalize_to_desktop()
    {
        using var temp = new TempDirectory();
        var path = temp.File("prefs.json");
        var store = new JsonDesktopPreferencesStore(path);
        await store.SaveAsync(new DesktopPreferences { PresentationMode = "PLAY" });
        (await store.LoadAsync()).PresentationMode.Should().Be(ShellPresentationModes.Play);
        await store.SaveAsync(new DesktopPreferences { PresentationMode = "desktop" });
        (await store.LoadAsync()).PresentationMode.Should().Be(ShellPresentationModes.Desktop);

        await File.WriteAllTextAsync(path, "{\"presentationMode\": \"bogus\"}");
        (await store.LoadAsync()).PresentationMode.Should().Be(ShellPresentationModes.Desktop);
    }

    [Fact]
    public async Task Library_route_loads_shared_library_and_opens_games_with_back_forward_movement()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var card = LibraryTestData.Card("eco:rimworld", displayName: "RimWorld");
        var script = new ScriptedLibraryApi(
            [card],
            [
                LibraryTestData.Module("rimworld"),
                LibraryTestData.Module("hytale"),
            ],
            [
                LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("hytale", installed: true, installedVersion: "0.1.0"),
            ]);
        // The library projection has only the offer; the full overview must still know
        // the game or navigation correctly treats the route as stale.
        var libraryOverview = script.Api.GetOverview!;
        var overview = LibraryTestData.Overview([card, LibraryTestData.Card("eco:hytale")], stamp);
        script.Api.GetOverview = (query, ct) => query is { IncludeAccounts: false, IncludeStats: true }
            ? libraryOverview(query, ct)
            : Task.FromResult(overview);
        script.Api.QueryApplicationInstallTriggers = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                Array.Empty<string>(),
                TriggerObservedAt,
                FromCache: false));
        };
        script.Api.GetGame = (gameId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.Card(gameId, displayName: "Game " + gameId));
        };
        script.Api.QueryTargets = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, stamp));
        };
        script.Api.QueryCheckpoints = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
        };
        script.Api.QueryContentProfiles = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        };
        script.Api.QueryContentUpdates = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
        };
        await using var board = new OperationBoard(script.Api);
        using var navigation = new NavigationCoordinator(initialRoute: new LibraryRoute());
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(script.Api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastLibraryActivation.TimeoutAsync();
        shell.CurrentRoute.Should().Be(new LibraryRoute());
        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        shell.Library.InstalledGames.Should().ContainSingle(row => row.OfferId == "hytale");
        shell.ErrorBanner.Should().BeNull();

        var cardRow = shell.Library.InstalledGames.Single(row => row.GameId == "eco:rimworld");
        shell.Library.SelectRow(cardRow.Key);
        shell.Library.SelectedRowKey.Should().Be(cardRow.Key);

        shell.OpenLibraryRow(cardRow).Should().BeTrue();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:rimworld"));
        shell.IsLibraryRouteActive.Should().BeFalse();
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:rimworld");
        shell.Library.SelectedRowKey.Should().Be(
            cardRow.Key,
            "the shared library selection survives opening a game");
        shell.ErrorBanner.Should().BeNull();

        shell.Back();
        shell.CurrentRoute.Should().Be(new LibraryRoute());
        shell.IsLibraryRouteActive.Should().BeTrue();
        await shell.LastLibraryActivation.TimeoutAsync();
        shell.Library.HasLoaded.Should().BeTrue();

        shell.Forward();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:rimworld"));
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:rimworld");

        shell.Back();
        await shell.LastLibraryActivation.TimeoutAsync();
        var offerRow = shell.Library.InstalledGames.Single(row => row.OfferId == "hytale");
        offerRow.IsInstalledOfferOnly.Should().BeTrue();
        offerRow.NavigationGameId.Should().Be("eco:hytale");

        shell.OpenLibraryRow(offerRow).Should().BeTrue();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:hytale"));
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:hytale");
        shell.ErrorBanner.Should().BeNull();
    }
}
