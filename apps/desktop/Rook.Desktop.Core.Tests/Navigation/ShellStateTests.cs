using System.Threading.Channels;
using FluentAssertions;
using Re.Application;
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

public sealed class ShellStateTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Navigate_back_forward_and_restore_last_valid_route()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using var navigation = new NavigationCoordinator(store);

        navigation.Navigate(new GameRoute("eco:test"));
        await navigation.LastPersistence.TimeoutAsync();
        navigation.Navigate(new GameContentRoute("eco:test", "main"));
        await navigation.LastPersistence.TimeoutAsync();

        navigation.CurrentRoute.Should().Be(new GameContentRoute("eco:test", "main"));
        navigation.CanGoBack.Should().BeTrue();
        navigation.CanGoForward.Should().BeFalse();
        var stored = await store.LoadAsync();
        stored.LastRoute.Should().Be(ShellRouteCodec.ToToken(new GameContentRoute("eco:test", "main")));

        navigation.Back();
        await navigation.LastPersistence.TimeoutAsync();
        navigation.CurrentRoute.Should().Be(new GameRoute("eco:test"));
        navigation.CanGoForward.Should().BeTrue();

        navigation.Forward();
        await navigation.LastPersistence.TimeoutAsync();
        navigation.CurrentRoute.Should().Be(new GameContentRoute("eco:test", "main"));

        using var restored = new NavigationCoordinator(store);
        await restored.RestoreAsync();
        restored.CurrentRoute.Should().Be(new GameContentRoute("eco:test", "main"));
        restored.CanGoBack.Should().BeFalse();
        restored.CanGoForward.Should().BeFalse();
    }

    [Fact]
    public async Task Route_persistence_uses_atomic_update_and_preserves_concurrent_preferences()
    {
        var store = new InMemoryPreferencesStore();
        using var navigation = new NavigationCoordinator(store);
        navigation.Navigate(new GameRoute("eco:test"));
        await Task.WhenAll(
            navigation.LastPersistence,
            store.UpdateAsync(preferences => preferences with { ThemeId = "dark" }));

        store.LoadCalls.Should().Be(0, "navigation must not load-modify-save across other writers");
        store.SaveCalls.Should().Be(0);
        store.UpdateCalls.Should().Be(2);
        var loaded = await store.LoadAsync();
        loaded.LastRoute.Should().Be("game:eco%3Atest");
        loaded.ThemeId.Should().Be("dark");
    }

    [Fact]
    public async Task Unknown_saved_route_falls_back_to_overview_with_diagnostic_and_persists_fallback()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        await store.SaveAsync(new DesktopPreferences { LastRoute = "not-a-real-route" });
        using var navigation = new NavigationCoordinator(store);
        var diagnostics = new List<PresentedError>();
        navigation.DiagnosticRaised += error => diagnostics.Add(error);

        await navigation.RestoreAsync();
        navigation.CurrentRoute.Should().Be(new OverviewRoute());
        navigation.LastError!.Code.Should().Be(DesktopErrorCodes.RouteInvalid);
        diagnostics.Should().ContainSingle().Which.Code.Should().Be(DesktopErrorCodes.RouteInvalid);
        await navigation.LastPersistence.TimeoutAsync();
        (await store.LoadAsync()).LastRoute.Should().Be("overview");
    }

    [Fact]
    public async Task Catalog_change_that_removes_current_game_returns_overview_with_diagnostic()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            resync: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var stamps = Channel.CreateUnbounded<StateStamp>();
        state.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        await state.StartAsync();

        var games = new HashSet<string>(StringComparer.Ordinal) { "eco:test" };
        using var navigation = new NavigationCoordinator(
            preferences: null,
            state: state,
            gameExists: (gameId, _) => Task.FromResult(games.Contains(gameId)));
        var diagnostics = new List<PresentedError>();
        navigation.DiagnosticRaised += error => diagnostics.Add(error);
        navigation.Navigate(new GameRoute("eco:test"));
        navigation.CurrentRoute.Should().Be(new GameRoute("eco:test"));

        games.Remove("eco:test");
        feed.Emit(Stamps.Catalog(1, "gen-2"));
        await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await navigation.LastValidation.TimeoutAsync();

        navigation.CurrentRoute.Should().Be(new OverviewRoute());
        navigation.LastError!.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        navigation.LastError.Details["gameId"].Should().Be("eco:test");
        diagnostics.Should().ContainSingle().Which.Code.Should().Be(DesktopErrorCodes.RouteGameMissing);
        navigation.CanGoBack.Should().BeFalse();
    }

    [Fact]
    public async Task Shell_prompt_queue_and_operation_dock_survive_route_changes()
    {
        var feed = new OperationFeed();
        feed.Emit(new OperationPromptEvent(
            "op-shell",
            1,
            At,
            new OperationPrompt("op-shell:p1", PromptKind.Confirm, "Proceed?", RequiresAnswer: true)));
        var api = new ScriptedApplicationApi
        {
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                new OperationSummary(id, "Login", "account.login", OperationStatus.Running, 0, null, At, null, 1)),
        };
        await using var board = new OperationBoard(api);
        var session = await board.AttachExistingAsync(
            new OperationSummary("op-shell", "Login", "account.login", OperationStatus.Running, 0, null, At, null, 1));
        await AsyncWait.UntilAsync(() => board.PromptQueue.Count == 1);

        using var navigation = new NavigationCoordinator();
        var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());
        try
        {
            shell.PromptQueue.Count.Should().Be(1);
            shell.NavigateTo(new GameRoute("eco:test"));
            shell.CurrentRoute.Should().Be(new GameRoute("eco:test"));
            shell.PromptQueue.Current!.OperationId.Should().Be("op-shell");
            shell.Operations.GetSession("op-shell").Should().BeSameAs(session);

            shell.NavigateTo(new OperationsRoute());
            shell.CurrentRoute.Should().Be(new OperationsRoute());
            shell.PromptQueue.Count.Should().Be(1);
            shell.PromptQueue.Current!.Prompt.PromptId.Should().Be("op-shell:p1");

            shell.ShowError(new ApiError(ApiErrorCodes.Failed, "boom"));
            shell.ErrorBanner!.Code.Should().Be(ApiErrorCodes.Failed);
            shell.DismissError();
            shell.ErrorBanner.Should().BeNull();
        }
        finally
        {
            shell.Dispose();
        }
    }
}
