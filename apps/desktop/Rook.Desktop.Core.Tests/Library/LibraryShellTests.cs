using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Actions;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LibraryShellTests
{
    private static readonly DateTimeOffset TriggerObservedAt =
        new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Library_route_codec_round_trips_persists_and_restores_without_game_validation()
    {
        ShellRouteCodec.ToToken(new LibraryRoute()).Should().Be("library");
        ShellRouteCodec.TryParse("library", out var parsed).Should().BeTrue();
        parsed.Should().Be(new LibraryRoute());
        ShellRouteCodec.TryParse("Library", out _).Should().BeFalse();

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
            navigation.Navigate(new LibraryRoute());
            await navigation.LastPersistence.TimeoutAsync();

            navigation.CurrentRoute.Should().Be(new LibraryRoute());
            navigation.LastError.Should().BeNull();
        }

        (await store.LoadAsync()).LastRoute.Should().Be("library");

        using (var restored = new NavigationCoordinator(store, gameExists: GameExists))
        {
            await restored.RestoreAsync();

            restored.CurrentRoute.Should().Be(new LibraryRoute());
            restored.LastError.Should().BeNull();
            (await restored.ValidateAsync()).Should().BeTrue();
        }

        gameChecks.Should().Be(0, "library is a non-game route and never validates game existence");
    }

    [Fact]
    public async Task Shell_activates_library_refreshes_triggers_applies_suggestions_and_keeps_prior_snapshot()
    {
        var script = new ScriptedLibraryApi(
            [],
            [],
            [
                LibraryTestData.GameOffer(
                    "steam-game",
                    displayName: "Steam Game",
                    triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer(
                    "discord-game",
                    displayName: "Discord Game",
                    triggers: ["app-installed:discord"]),
            ]);
        var triggerMode = "steam";
        var triggerRefreshes = new List<bool>();
        script.Api.QueryApplicationInstallTriggers = (refresh, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            triggerRefreshes.Add(refresh);
            return triggerMode switch
            {
                "unavailable" => Task.FromException<ApplicationInstallTriggerSnapshot>(
                    new ApiException(new ApiError(
                        ApiErrorCodes.CapabilityUnavailable,
                        "Trigger snapshots are unavailable.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["capability"] = "application-triggers",
                        }))),
                "discord" => Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    ["app-installed:discord"],
                    TriggerObservedAt,
                    FromCache: false)),
                _ => Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    ["app-installed:steam"],
                    TriggerObservedAt,
                    FromCache: false)),
            };
        };
        await using var board = new OperationBoard(script.Api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(script.Api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.IsLibraryRouteActive.Should().BeFalse();
        shell.LastLibraryActivation.IsCompleted.Should().BeTrue();

        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();

        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.CurrentRoute.Should().Be(new LibraryRoute());
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.ActiveTriggers.Should().Equal("app-installed:steam");
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeTrue();
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .MatchedTriggers.Should().Equal("app-installed:steam");
        shell.Library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeFalse();
        triggerRefreshes.Should().Equal(false);
        var registryCalls = script.RegistryCalls;
        var moduleCalls = script.ModuleCalls;
        shell.ErrorBanner.Should().BeNull();

        triggerMode = "unavailable";
        await shell.RefreshCurrentRouteAsync();

        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.ActiveTriggers.Should().Equal("app-installed:steam");
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeTrue("a missing trigger capability keeps the prior host snapshot");
        shell.ErrorBanner.Should().BeNull();
        triggerRefreshes.Should().Equal(false, true);
        script.RegistryCalls.Should().Be(registryCalls + 1);
        script.ModuleCalls.Should().Be(moduleCalls + 1);

        triggerMode = "discord";
        shell.NavigateTo(new OverviewRoute());
        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();

        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.Library.ActiveTriggers.Should().Equal("app-installed:discord");
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeFalse();
        shell.Library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeTrue();
        triggerRefreshes.Should().Equal(false, true, false);
        script.RegistryCalls.Should().Be(registryCalls + 1);
        script.ModuleCalls.Should().Be(moduleCalls + 1);
        shell.ErrorBanner.Should().BeNull();
    }

    [Fact]
    public async Task Shell_library_still_loads_when_initial_trigger_capability_is_unavailable()
    {
        var script = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [LibraryTestData.Module("rimworld")],
            [
                LibraryTestData.GameOffer(
                    "rimworld",
                    installed: true,
                    installedVersion: "0.1.0",
                    triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer(
                    "hytale",
                    displayName: "Hytale",
                    triggers: ["app-installed:steam"]),
            ]);
        var triggerCalls = 0;
        script.Api.QueryApplicationInstallTriggers = (_, _) =>
        {
            Interlocked.Increment(ref triggerCalls);
            return Task.FromException<ApplicationInstallTriggerSnapshot>(
                new ApiException(new ApiError(
                    ApiErrorCodes.CapabilityUnavailable,
                    "Trigger snapshots are unavailable.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["capability"] = "application-triggers",
                    })));
        };
        await using var board = new OperationBoard(script.Api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(script.Api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();

        triggerCalls.Should().Be(1);
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.ActiveTriggers.Should().BeEmpty();
        shell.Library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        shell.Library.AvailableGames.Should().ContainSingle(row => row.OfferId == "hytale")
            .Which.Suggested.Should().BeFalse();
        shell.ErrorBanner.Should().BeNull();
    }

    [Fact]
    public async Task Shell_library_surfaces_real_load_error_without_shell_banner()
    {
        var script = new ScriptedLibraryApi([], [], []);
        script.Api.QueryApplicationInstallTriggers = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                [],
                TriggerObservedAt,
                FromCache: false));
        };
        script.Api.QueryModuleRegistry = (_, _) =>
            Task.FromException<ModuleRegistryPage>(
                new ApiException(new ApiError(
                    ModuleErrorCodes.RegistryUnavailable,
                    "The signed registry could not be verified.")));
        await using var board = new OperationBoard(script.Api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(script.Api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();

        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeFalse();
        shell.Library.Error.Should().NotBeNull();
        shell.Library.Error!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
        shell.Library.Error.SuggestedActions.Select(action => action.Kind)
            .Should().Contain(PresentedActionKinds.Retry);
        shell.ErrorBanner.Should().BeNull();
    }

    [Fact]
    public async Task Shell_library_refresh_joins_inflight_work_and_updates_rows_and_suggestions()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var libraryCalls = 0;
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var triggerRefreshes = new List<bool>();
        var api = new ScriptedApplicationApi
        {
            GetOverview = async (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (query is not { IncludeAccounts: false, IncludeStats: false })
                    return LibraryTestData.Overview([], stamp);
                var call = Interlocked.Increment(ref libraryCalls);
                if (call == 1)
                {
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Initial")],
                        stamp);
                }
                if (call == 2)
                {
                    refreshStarted.TrySetResult();
                    await releaseRefresh.Task.WaitAsync(ct).ConfigureAwait(false);
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Refreshed")],
                        stamp);
                }
                throw new InvalidOperationException("the joined refresh must not issue another read");
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage([], stamp: stamp));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage(
                    [
                        LibraryTestData.GameOffer(
                            "steam-game",
                            triggers: ["app-installed:steam"]),
                        LibraryTestData.GameOffer(
                            "discord-game",
                            triggers: ["app-installed:discord"]),
                    ],
                    stamp: stamp));
            },
            QueryApplicationInstallTriggers = (refresh, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                triggerRefreshes.Add(refresh);
                var triggers = triggerRefreshes.Count == 1
                    ? new[] { "app-installed:steam" }
                    : new[] { "app-installed:discord" };
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    triggers,
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();
        shell.Library.InstalledGames.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("Initial");
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeTrue();

        var refresh = shell.RefreshCurrentRouteAsync();
        await refreshStarted.Task.TimeoutAsync();
        var routeWork = shell.LastRouteRefresh;
        shell.Library.IsRefreshing.Should().BeTrue();

        var joined = shell.RefreshCurrentRouteAsync();

        shell.LastRouteRefresh.Should().BeSameAs(routeWork);
        libraryCalls.Should().Be(2);
        triggerRefreshes.Should().Equal(false, true);

        releaseRefresh.TrySetResult();
        await refresh.TimeoutAsync();
        await joined.TimeoutAsync();

        shell.Library.IsRefreshing.Should().BeFalse();
        shell.Library.Error.Should().BeNull();
        shell.Library.InstalledGames.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("Refreshed");
        shell.Library.AvailableGames.Single(row => row.OfferId == "steam-game")
            .Suggested.Should().BeFalse();
        shell.Library.AvailableGames.Single(row => row.OfferId == "discord-game")
            .Suggested.Should().BeTrue();
        libraryCalls.Should().Be(2);
        triggerRefreshes.Should().Equal(false, true);
        shell.ErrorBanner.Should().BeNull();
    }

    [Fact]
    public async Task Shell_library_refresh_supersedes_an_older_library_refresh()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var libraryCalls = 0;
        var olderStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var olderCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetOverview = async (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (query is not { IncludeAccounts: false, IncludeStats: false })
                    return LibraryTestData.Overview([], stamp);
                var call = Interlocked.Increment(ref libraryCalls);
                if (call == 1)
                {
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Initial")],
                        stamp);
                }
                if (call == 2)
                {
                    olderStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        olderCanceled.TrySetResult();
                        throw;
                    }
                    throw new InvalidOperationException("unreachable");
                }
                return LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:test", displayName: "Newer")],
                    stamp);
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage([], stamp: stamp));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage([], stamp: stamp));
            },
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();
        shell.Library.Rows.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("Initial");

        var older = shell.Library.RefreshAsync();
        await olderStarted.Task.TimeoutAsync();
        shell.Library.IsRefreshing.Should().BeTrue();

        await shell.RefreshCurrentRouteAsync();
        await olderCanceled.Task.TimeoutAsync();
        await older.TimeoutAsync();

        shell.Library.IsRefreshing.Should().BeFalse();
        shell.Library.Error.Should().BeNull();
        shell.Library.Rows.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("Newer");
        shell.ErrorBanner.Should().BeNull();
        libraryCalls.Should().Be(3);
    }

    [Fact]
    public async Task Shell_library_skips_loads_while_session_blocked_and_loads_once_ready()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var triggerRefreshes = new List<bool>();
        var libraryCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref libraryCalls);
                return Task.FromResult(LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:test")],
                    stamp));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage([], stamp: stamp));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage([], stamp: stamp));
            },
            QueryApplicationInstallTriggers = (refresh, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                triggerRefreshes.Add(refresh);
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(
                new DaemonClientStatus(false, null, false, "/tmp/absent.sock")),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control,
            new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 2,
            });
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var initial = await session.ProbeAsync().TimeoutAsync();
        initial.Should().Be(DaemonConnectionState.Unavailable);
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(),
            state: state);

        shell.LastLibraryActivation.IsCompleted.Should().BeTrue();
        shell.NavigateTo(new LibraryRoute());
        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeFalse();
        shell.Library.Error.Should().BeNull();
        shell.LastLibraryActivation.IsCompleted.Should().BeTrue();
        triggerRefreshes.Should().BeEmpty();
        libraryCalls.Should().Be(0);

        await shell.RefreshCurrentRouteAsync();

        triggerRefreshes.Should().BeEmpty();
        libraryCalls.Should().Be(0);
        shell.Library.HasLoaded.Should().BeFalse();
        shell.ErrorBanner.Should().BeNull();

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var ready = await session.ProbeAsync().TimeoutAsync();

        ready.Should().Be(DaemonConnectionState.Ready);
        await shell.LastRouteRefresh.TimeoutAsync();

        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.Rows.Should().ContainSingle().Which.Key.Should().Be("game:eco:test");
        triggerRefreshes.Should().Equal(true);
        libraryCalls.Should().Be(1);
        shell.ErrorBanner.Should().BeNull();
    }

    [Fact]
    public async Task Shell_dispose_cancels_inflight_library_load_and_disposes_library()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var libraryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var libraryCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedApplicationApi
        {
            GetOverview = async (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                if (query is { IncludeAccounts: false, IncludeStats: false })
                {
                    libraryStarted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        libraryCanceled.TrySetResult();
                        throw;
                    }
                }
                return LibraryTestData.Overview([], stamp);
            },
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await libraryStarted.Task.TimeoutAsync();
        shell.Library.IsLoading.Should().BeTrue();

        shell.Dispose();

        await libraryCanceled.Task.TimeoutAsync();
        await shell.LastLibraryActivation.TimeoutAsync();
        shell.Library.IsLoading.Should().BeFalse();
        shell.Library.HasLoaded.Should().BeFalse();
        shell.Library.Error.Should().BeNull();
        await FluentActions.Awaiting(() => shell.Library.EnsureLoadedAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
        FluentActions.Invoking(() => shell.Library.RefreshTriggers())
            .Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task Host_trigger_source_dispose_rejects_further_reads_and_refreshes()
    {
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                calls++;
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    ["app-installed:steam"],
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        var source = new HostActiveTriggerSource(api);
        await source.RefreshAsync();
        source.GetActiveTriggers().Should().BeEquivalentTo(["app-installed:steam"]);

        source.Dispose();
        source.Dispose();

        FluentActions.Invoking(() => source.GetActiveTriggers())
            .Should().Throw<ObjectDisposedException>();
        await FluentActions.Awaiting(() => source.RefreshAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
        calls.Should().Be(1);
    }

    [Fact]
    public async Task Shell_CreateLibraryInstall_maps_request_and_returns_a_plan_first_action()
    {
        var plan = new ModuleInstallPlanView(
            "module.install:0123456789abcdef",
            "module-plan-hash",
            true,
            [
                new Effect(EffectKind.Network, "module:external-sample/registry"),
                new Effect(EffectKind.Write, "module:external-sample/store"),
            ],
            [EffectKind.Write, EffectKind.Network],
            [],
            "external-sample",
            "1.2.3",
            new string('a', 64),
            OfficialAddon: true,
            AlreadyInstalled: false,
            InstalledVersion: null,
            Warnings: ["registry warning"]);
        var outcome = new ModuleInstallOutcome(
            "external-sample",
            "1.2.3",
            null,
            Installed: true,
            Changed: true,
            Activated: true,
            RestartRequired: false,
            OfficialAddon: true,
            CatalogGeneration: "gen-2",
            ReloadDiagnostics: [],
            Warnings: ["installed warning"]);
        var feed = new OperationFeed();
        ModuleInstallRequest? plannedRequest = null;
        ModuleInstallRequest? installedRequest = null;
        ConsentGrant? grant = null;
        string? idempotencyKey = null;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview([]));
            },
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
            PlanModuleInstall = (request, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                plannedRequest = request;
                return Task.FromResult(plan);
            },
            InstallModule = (request, consent, key, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                installedRequest = request;
                grant = consent;
                idempotencyKey = key;
                return Task.FromResult(ActionTestSupport.Handle<ModuleInstallOutcome>(
                    "op-library-install",
                    (after, token) => feed.Watch("op-library-install", after, token)));
            },
            GetOperation = (id, _) => Task.FromResult<OperationSummary?>(
                ActionTestSupport.Summary(id, "Install module", "module.install")),
            WatchOperation = (id, after, ct) => feed.Watch(id, after, ct),
            GetOutcome = (id, _) => Task.FromResult<object?>(
                new OperationOutcome<ModuleInstallOutcome>(
                    id,
                    OperationStatus.Succeeded,
                    outcome,
                    null,
                    [])),
        };
        await using var board = new OperationBoard(api, ActionTestSupport.BoardOptions());
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());
        await shell.LastOverviewActivation.TimeoutAsync();

        var offer = LibraryTestData.GameOffer(
            "external-sample",
            version: "1.2.3",
            displayName: "External Sample",
            triggers: ["app-installed:steam"]);
        var request = new LibraryInstallRequest(
            "offer:external-sample",
            "external-sample",
            null,
            offer,
            WasSuggested: true);
        FluentActions.Invoking(() => shell.CreateLibraryInstall(null!))
            .Should().Throw<ArgumentNullException>();

        using var action = shell.CreateLibraryInstall(request);

        action.Phase.Should().Be(DesktopActionPhase.Idle);
        action.CanPlan.Should().BeTrue();
        action.CanApply.Should().BeFalse();
        action.IdempotencyKey.Should().StartWith("act_");
        var review = await action.PlanAsync();

        review.Should().NotBeNull();
        plannedRequest.Should().Be(new ModuleInstallRequest("external-sample", "1.2.3", null));
        plannedRequest!.ModuleId.Should().Be(request.ModuleId);
        plannedRequest.Version.Should().Be(request.Version);
        plannedRequest.Range.Should().BeNull();
        action.Phase.Should().Be(DesktopActionPhase.NeedsConsent);
        action.CanApply.Should().BeTrue();

        var rejected = await action.ApplyAsync(new PlanApproval(true, []));

        rejected.Should().BeNull();
        installedRequest.Should().BeNull();
        action.Error!.Code.Should().Be(ApiErrorCodes.ConsentRequired);

        var session = await action.ApplyAsync(PlanApproval.Confirm(review!.Plan));

        session.Should().NotBeNull();
        installedRequest.Should().Be(plannedRequest);
        installedRequest!.Should().Be(new ModuleInstallRequest("external-sample", "1.2.3"));
        idempotencyKey.Should().Be(action.IdempotencyKey);
        grant.Should().NotBeNull();
        grant!.PlanId.Should().Be(plan.PlanId);
        grant.PlanHash.Should().Be(plan.PlanHash);
        grant.Granted.Should().Equal(EffectKind.Write, EffectKind.Network);
        action.OperationId.Should().Be("op-library-install");

        feed.Emit(new OperationFinishedEvent(
            "op-library-install",
            1,
            ActionTestSupport.At,
            OperationStatus.Succeeded,
            "installed",
            null,
            null,
            []));
        await action.Completion.TimeoutAsync();

        action.Phase.Should().Be(DesktopActionPhase.Succeeded);
        action.Error.Should().BeNull();
        action.Outcome.Should().NotBeNull();
        action.Outcome!.Value.Should().BeEquivalentTo(outcome);
    }

    [Fact]
    public async Task OpenLibraryRow_navigates_installed_rows_with_known_game_ids_and_refuses_others()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var overviewCards = new[]
        {
            LibraryTestData.Card("eco:rimworld", displayName: "RimWorld"),
            LibraryTestData.Card("eco:hytale", displayName: "Hytale"),
        };
        var libraryCards = new[]
        {
            LibraryTestData.Card("eco:rimworld", displayName: "RimWorld"),
        };
        var modules = new[]
        {
            LibraryTestData.Module("rimworld"),
            LibraryTestData.Module("hytale"),
        };
        var offers = new[]
        {
            LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
            LibraryTestData.GameOffer("hytale", installed: true, installedVersion: "0.1.0"),
            LibraryTestData.GameOffer("available-game", displayName: "Available Game"),
        };
        var api = new ScriptedApplicationApi
        {
            GetOverview = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var cards = query is { IncludeAccounts: false, IncludeStats: false }
                    ? libraryCards
                    : overviewCards;
                return Task.FromResult(LibraryTestData.Overview(cards, stamp));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage(modules, stamp: stamp));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage(offers, stamp: stamp));
            },
            QueryApplicationInstallTriggers = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
            GetGame = (gameId, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Card(gameId, displayName: "Game " + gameId));
            },
            QueryTargets = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTarget>([], null, stamp));
            },
            QueryCheckpoints = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
            },
            QueryContentProfiles = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
            },
            QueryContentUpdates = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
            },
        };
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            new DaemonSessionCoordinator(api, new FakeDaemonControl()),
            board,
            navigation,
            new PlanConsentCoordinator());

        await shell.LastOverviewActivation.TimeoutAsync();
        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();
        shell.Library.Error.Should().BeNull();

        var cardRow = shell.Library.InstalledGames.Single(row =>
            row.GameId == "eco:rimworld" && row.HasGameCard);
        var installedOfferRow = shell.Library.InstalledGames.Single(row =>
            row.OfferId == "hytale");
        var availableRow = shell.Library.AvailableGames.Single(row =>
            row.OfferId == "available-game");
        installedOfferRow.IsInstalledOfferOnly.Should().BeTrue();
        installedOfferRow.NavigationGameId.Should().Be("eco:hytale");
        cardRow.NavigationGameId.Should().Be("eco:rimworld");
        availableRow.NavigationGameId.Should().BeNull();

        shell.OpenLibraryRow(cardRow).Should().BeTrue();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:rimworld"));
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:rimworld");
        shell.ErrorBanner.Should().BeNull();

        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();

        shell.OpenLibraryRow(installedOfferRow).Should().BeTrue();
        shell.CurrentRoute.Should().Be(new GameRoute("eco:hytale"));
        shell.IsGameRouteActive.Should().BeTrue();
        await shell.LastGameActivation.TimeoutAsync();
        shell.GameWorkspace.GameId.Should().Be("eco:hytale");
        shell.ErrorBanner.Should().BeNull();

        shell.NavigateTo(new LibraryRoute());
        await shell.LastLibraryActivation.TimeoutAsync();
        var currentAvailable = shell.Library.AvailableGames.Single(row =>
            row.OfferId == "available-game");

        shell.OpenLibraryRow(currentAvailable).Should().BeFalse();

        shell.CurrentRoute.Should().Be(new LibraryRoute());
        shell.IsLibraryRouteActive.Should().BeTrue();
        shell.ErrorBanner.Should().BeNull();
        FluentActions.Invoking(() => shell.OpenLibraryRow(null!))
            .Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task Discover_route_codec_round_trips_persists_and_restores_without_game_validation()
    {
        ShellRouteCodec.ToToken(new DiscoverRoute()).Should().Be("discover");
        ShellRouteCodec.TryParse("discover", out var parsed).Should().BeTrue();
        parsed.Should().Be(new DiscoverRoute());
        ShellRouteCodec.TryParse("Discover", out _).Should().BeFalse();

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
            navigation.Navigate(new LibraryRoute());
            await navigation.LastPersistence.TimeoutAsync();
            navigation.Navigate(new DiscoverRoute());
            await navigation.LastPersistence.TimeoutAsync();

            navigation.CurrentRoute.Should().Be(new DiscoverRoute());
            navigation.LastError.Should().BeNull();
            navigation.CanGoBack.Should().BeTrue();
            navigation.CanGoForward.Should().BeFalse();

            navigation.Back();
            await navigation.LastPersistence.TimeoutAsync();
            navigation.CurrentRoute.Should().Be(new LibraryRoute());
            navigation.CanGoForward.Should().BeTrue();

            navigation.Forward();
            await navigation.LastPersistence.TimeoutAsync();
            navigation.CurrentRoute.Should().Be(new DiscoverRoute());
        }

        (await store.LoadAsync()).LastRoute.Should().Be("discover");

        using (var restored = new NavigationCoordinator(store, gameExists: GameExists))
        {
            await restored.RestoreAsync();

            restored.CurrentRoute.Should().Be(new DiscoverRoute());
            restored.LastError.Should().BeNull();
            (await restored.ValidateAsync()).Should().BeTrue();
            restored.CanGoBack.Should().BeFalse();
            restored.CanGoForward.Should().BeFalse();
        }

        gameChecks.Should().Be(0, "discover is a non-game route and never validates game existence");
    }

    [Fact]
    public async Task Shell_activates_discover_refreshes_triggers_and_exposes_available_suggested_offers()
    {
        var script = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld")],
            [LibraryTestData.Module("rimworld")],
            [
                LibraryTestData.GameOffer("rimworld", installed: true, installedVersion: "0.1.0"),
                LibraryTestData.GameOffer(
                    "steam-game",
                    displayName: "Steam Game",
                    triggers: ["app-installed:steam"]),
                LibraryTestData.GameOffer(
                    "discord-game",
                    displayName: "Discord Game",
                    triggers: ["app-installed:discord"]),
            ]);
        var triggerRefreshes = new List<bool>();
        script.Api.QueryApplicationInstallTriggers = (refresh, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            triggerRefreshes.Add(refresh);
            return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                ["app-installed:steam"],
                TriggerObservedAt,
                FromCache: false));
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
        var libraryChanges = 0;
        shell.Library.Changed += () => libraryChanges++;
        LibraryInstallRequest? installRequest = null;
        shell.Library.InstallRequested += request => installRequest = request;

        shell.NavigateTo(new DiscoverRoute());
        await shell.LastDiscoverActivation.TimeoutAsync();

        shell.IsDiscoverRouteActive.Should().BeTrue();
        shell.IsLibraryRouteActive.Should().BeFalse();
        shell.CurrentRoute.Should().Be(new DiscoverRoute());
        shell.LastDiscoverActivation.IsCompleted.Should().BeTrue();
        propertyChanges.Should().Contain(nameof(ShellViewModel.IsDiscoverRouteActive));
        libraryChanges.Should().BeGreaterThan(0);
        triggerRefreshes.Should().Equal(false);
        script.RegistryCalls.Should().Be(1);
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        shell.Library.AvailableGames.Select(row => row.OfferId).Should().Equal(
            "steam-game", "discord-game");
        shell.Library.SuggestedGames.Select(row => row.OfferId).Should().Equal("steam-game");
        shell.Library.OtherAvailableGames.Select(row => row.OfferId).Should().Equal("discord-game");
        shell.Library.SuggestedGames[0].Suggested.Should().BeTrue();
        shell.Library.SuggestedGames[0].MatchedTriggers.Should().Equal("app-installed:steam");
        shell.Library.LibraryDiscoverMatches.Should().BeEmpty("Discover search is empty");
        shell.ErrorBanner.Should().BeNull();

        var suggestedRow = shell.Library.SuggestedGames[0];
        shell.Library.RequestInstall(suggestedRow.Key).Should().BeTrue();
        installRequest.Should().NotBeNull();
        installRequest!.RowKey.Should().Be(suggestedRow.Key);
        installRequest.ModuleId.Should().Be("steam-game");
        installRequest.WasSuggested.Should().BeTrue("the suggestion is advisory metadata only");
        installRequest.Offer.Id.Should().Be("steam-game");

        var registryCalls = script.RegistryCalls;
        await shell.RefreshCurrentRouteAsync();
        shell.Library.Error.Should().BeNull();
        shell.IsDiscoverRouteActive.Should().BeTrue();
        script.RegistryCalls.Should().Be(registryCalls + 1);
        triggerRefreshes.Should().Equal(false, true);
        shell.Library.SuggestedGames.Select(row => row.OfferId).Should().Equal("steam-game");
    }

    [Fact]
    public async Task Shell_discover_skips_loads_while_session_blocked_and_loads_once_ready()
    {
        var stamp = LibraryTestData.DefaultStamp;
        var triggerRefreshes = new List<bool>();
        var libraryCalls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref libraryCalls);
                return Task.FromResult(LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:test")],
                    stamp));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage([], stamp: stamp));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("hytale", displayName: "Hytale")],
                    stamp: stamp));
            },
            QueryApplicationInstallTriggers = (refresh, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                triggerRefreshes.Add(refresh);
                return Task.FromResult(new ApplicationInstallTriggerSnapshot(
                    [],
                    TriggerObservedAt,
                    FromCache: false));
            },
        };
        var control = new FakeDaemonControl
        {
            GetStatus = _ => Task.FromResult(
                new DaemonClientStatus(false, null, false, "/tmp/absent.sock")),
        };
        await using var state = new ApplicationStateCoordinator(
            api,
            control,
            new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 2,
            });
        var session = new DaemonSessionCoordinator(api, control, state: state);
        var initial = await session.ProbeAsync().TimeoutAsync();
        initial.Should().Be(DaemonConnectionState.Unavailable);
        await using var board = new OperationBoard(api);
        using var navigation = new NavigationCoordinator();
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(),
            state: state);

        shell.LastDiscoverActivation.IsCompleted.Should().BeTrue();
        shell.NavigateTo(new DiscoverRoute());
        shell.IsDiscoverRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeFalse();
        shell.Library.Error.Should().BeNull();
        shell.LastDiscoverActivation.IsCompleted.Should().BeTrue();
        triggerRefreshes.Should().BeEmpty();
        libraryCalls.Should().Be(0);

        await shell.RefreshCurrentRouteAsync();

        triggerRefreshes.Should().BeEmpty();
        libraryCalls.Should().Be(0);
        shell.Library.HasLoaded.Should().BeFalse();
        shell.ErrorBanner.Should().BeNull();

        control.GetStatus = _ => Task.FromResult(TestStatus.Running());
        var ready = await session.ProbeAsync().TimeoutAsync();

        ready.Should().Be(DaemonConnectionState.Ready);
        await shell.LastRouteRefresh.TimeoutAsync();

        shell.IsDiscoverRouteActive.Should().BeTrue();
        shell.Library.HasLoaded.Should().BeTrue();
        shell.Library.Error.Should().BeNull();
        shell.Library.AvailableGames.Select(row => row.OfferId).Should().Equal("hytale");
        triggerRefreshes.Should().Equal(true);
        libraryCalls.Should().Be(1);
        shell.ErrorBanner.Should().BeNull();
    }
}
