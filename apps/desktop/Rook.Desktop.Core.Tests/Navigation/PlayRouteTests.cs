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

public sealed class PlayRouteTests
{
    private static readonly DateTimeOffset TriggerObservedAt =
        new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Play_route_codec_round_trips_persists_and_restores_without_game_validation()
    {
        ShellRouteCodec.ToToken(new PlayRoute()).Should().Be("play");
        ShellRouteCodec.TryParse("play", out var parsed).Should().BeTrue();
        parsed.Should().Be(new PlayRoute());
        ShellRouteCodec.TryParse("Play", out _).Should().BeFalse();

        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        var gameChecks = 0;
        Task<bool> GameExists(string gameId, CancellationToken ct)
        {
            gameChecks++;
            return Task.FromResult(true);
        }

        using (var navigation = new NavigationCoordinator(store, gameExists: GameExists))
        {
            navigation.Navigate(new PlayRoute());
            await navigation.LastPersistence.TimeoutAsync();

            navigation.CurrentRoute.Should().Be(new PlayRoute());
            navigation.LastError.Should().BeNull();
        }

        (await store.LoadAsync()).LastRoute.Should().Be("play");

        using (var restored = new NavigationCoordinator(store, gameExists: GameExists))
        {
            await restored.RestoreAsync();

            restored.CurrentRoute.Should().Be(new PlayRoute());
            restored.LastError.Should().BeNull();
            (await restored.ValidateAsync()).Should().BeTrue();
            restored.CanGoBack.Should().BeFalse();
            restored.CanGoForward.Should().BeFalse();
        }

        gameChecks.Should().Be(0, "play is a non-game route and never validates game existence");
    }

    [Fact]
    public async Task Shell_play_route_loads_shared_library_and_opens_games_with_back_forward_movement()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var playStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var playGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var script = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [
                LibraryTestData.Module("rimworld"),
                LibraryTestData.Module("hytale"),
            ],
            [
                LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer("hytale", installed: true, installedVersion: "0.1.0"),
            ]);
        script.Api.QueryApplicationInstallTriggers = async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            playStarted.TrySetResult();
            await playGate.Task.WaitAsync(ct).ConfigureAwait(false);
            return new ApplicationInstallTriggerSnapshot(
                [],
                TriggerObservedAt,
                FromCache: false);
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
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(script.Api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        var propertyChanges = new List<string?>();
        shell.PropertyChanged += (_, args) => propertyChanges.Add(args.PropertyName);

        shell.NavigateTo(new PlayRoute());
        await playStarted.Task.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new PlayRoute());
        shell.IsPlayRouteActive.Should().BeTrue();
        shell.IsLibraryRouteActive.Should().BeFalse();
        propertyChanges.Should().Contain(nameof(ShellViewModel.IsPlayRouteActive));
        shell.LastPlayActivation.IsCompleted.Should().BeFalse(
            "Play route activation starts the shared library load");

        playGate.TrySetResult();
        await shell.LastPlayActivation.TimeoutAsync();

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
        shell.IsPlayRouteActive.Should().BeFalse();
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:rimworld");
        shell.Library.SelectedRowKey.Should().Be(
            cardRow.Key,
            "the shared library selection survives opening a game from Play");
        shell.ErrorBanner.Should().BeNull();

        shell.Back();
        shell.CurrentRoute.Should().Be(new PlayRoute());
        shell.IsPlayRouteActive.Should().BeTrue();
        await shell.LastPlayActivation.TimeoutAsync();
        shell.Library.HasLoaded.Should().BeTrue();

        shell.Forward();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:rimworld"));
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:rimworld");

        shell.Back();
        await shell.LastPlayActivation.TimeoutAsync();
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
