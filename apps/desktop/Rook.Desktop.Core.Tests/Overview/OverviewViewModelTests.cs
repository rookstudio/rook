using FluentAssertions;
using Re.Accounts;
using Re.Application.Api;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Overview;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Overview;

public sealed class OverviewViewModelTests
{
    private static async Task<ApplicationStateCoordinator> StartInProcessStateAsync(
        ApplicationRuntime runtime)
    {
        var snapshot = runtime.State.Snapshot();
        var state = new ApplicationStateCoordinator(
            runtime.Api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(
                snapshot.Revision,
                snapshot.CatalogGeneration,
                snapshot.DaemonEpoch));
        await state.StartAsync();
        return state;
    }

    [Fact]
    public async Task Overview_loads_cards_accounts_health_diagnostics_and_bounded_refresh()
    {
        var calls = 0;
        OverviewQuery? lastQuery = null;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (query, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                lastQuery = query;
                calls++;
                var generation = calls == 1 ? "gen-1" : "gen-2";
                var cards = new[]
                {
                    WorkspaceTestData.Card(
                        "eco:test",
                        displayName: calls == 1 ? "Test Game" : "Test Game Updated",
                        generation: generation,
                        revision: calls - 1,
                        selectedIdentityId: "player-1"),
                    WorkspaceTestData.Card(
                        "eco:other",
                        displayName: "Other Game",
                        generation: generation,
                        revision: calls - 1),
                };
                var accounts = new[]
                {
                    WorkspaceTestData.Account(
                        "acc-a",
                        selected: true,
                        healthState: AccountHealthStates.Expiring),
                    WorkspaceTestData.Account(
                        "acc-b",
                        healthState: AccountHealthStates.ProviderUnavailable,
                        offline: true),
                };
                return Task.FromResult(WorkspaceTestData.Snapshot(
                    cards,
                    generation,
                    calls - 1,
                    "epoch-1",
                    accounts,
                    "acc-a",
                    [
                        new ApiDiagnostic(
                            "account.expiring",
                            ApiSeverity.Warning,
                            "One account expires soon.",
                            Hint: "refresh the account"),
                        new ApiDiagnostic(
                            "game.note",
                            ApiSeverity.Info,
                            "Informational note."),
                    ]));
            },
        };
        using var overview = new OverviewViewModel(api);

        overview.HasLoaded.Should().BeFalse();
        overview.IsLoading.Should().BeFalse();
        overview.Games.Should().BeEmpty();
        overview.Accounts.Should().BeEmpty();
        overview.Error.Should().BeNull();

        await overview.EnsureLoadedAsync();

        calls.Should().Be(1);
        lastQuery.Should().Be(new OverviewQuery(true, true));
        overview.HasLoaded.Should().BeTrue();
        overview.IsLoading.Should().BeFalse();
        overview.IsRefreshing.Should().BeFalse();
        overview.IsEmpty.Should().BeFalse();
        overview.Stamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        overview.CatalogGeneration.Should().Be("gen-1");
        overview.StateRevision.Should().Be(0);
        overview.DaemonEpoch.Should().Be("epoch-1");
        overview.ObservedAt.Should().Be(WorkspaceTestData.At);
        overview.Games.Select(card => card.GameId).Should().Equal("eco:test", "eco:other");
        overview.Games[0].DisplayName.Should().Be("Test Game");
        overview.IncludesAccounts.Should().BeTrue();
        overview.Accounts.Should().HaveCount(2);
        overview.Accounts[0].Health!.State.Should().Be(AccountHealthStates.Expiring);
        overview.Accounts[1].Health!.State.Should().Be(AccountHealthStates.ProviderUnavailable);
        overview.SelectedAccountId.Should().Be("acc-a");
        overview.SelectedAccount!.Id.Should().Be("acc-a");
        overview.ApiDiagnostics.Should().HaveCount(2);
        overview.Diagnostics.Select(item => item.Code)
            .Should().Equal("account.expiring", "game.note");
        overview.Diagnostics[0].Severity.Should().Be(ApiSeverity.Warning);
        overview.Diagnostics[0].Hint.Should().Be("refresh the account");
        overview.HasDiagnostics.Should().BeTrue();
        overview.Error.Should().BeNull();

        await overview.EnsureLoadedAsync();
        calls.Should().Be(1, "an already loaded overview is not fetched again");

        await overview.RefreshAsync();

        calls.Should().Be(2);
        overview.Stamp.Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
        overview.Games[0].DisplayName.Should().Be("Test Game Updated");
        overview.Error.Should().BeNull();
    }

    [Fact]
    public async Task Overview_empty_snapshot_and_typed_refusal_are_explicit()
    {
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([])),
        };
        using var empty = new OverviewViewModel(api);

        await empty.EnsureLoadedAsync();

        empty.HasLoaded.Should().BeTrue();
        empty.IsEmpty.Should().BeTrue();
        empty.Games.Should().BeEmpty();
        empty.Accounts.Should().BeEmpty();
        empty.IncludesAccounts.Should().BeFalse(
            "a null accounts list is not the same as an included empty account section");
        empty.Error.Should().BeNull();

        var failing = new ScriptedApplicationApi
        {
            GetOverview = (_, _) => Task.FromException<OverviewSnapshot>(
                new ApiException(new ApiError(
                    "daemon.unavailable",
                    "The daemon is not running.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["endpoint"] = "/tmp/missing.sock",
                    }))),
        };
        using var failed = new OverviewViewModel(failing);

        await failed.EnsureLoadedAsync();

        failed.HasLoaded.Should().BeFalse();
        failed.IsEmpty.Should().BeFalse();
        failed.Error!.Code.Should().Be("daemon.unavailable");
        failed.Error.SuggestedActions.Select(action => action.Kind)
            .Should().Contain([PresentedActionKinds.Retry, PresentedActionKinds.StartDaemon]);
        failed.Games.Should().BeEmpty();
    }

    [Fact]
    public async Task Overview_refresh_failure_keeps_last_snapshot_and_exposes_error()
    {
        var calls = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    return Task.FromResult(WorkspaceTestData.Snapshot(
                        [WorkspaceTestData.Card("eco:test")]));
                }
                return Task.FromException<OverviewSnapshot>(
                    new ApiException(new ApiError(ApiErrorCodes.Failed, "refresh failed")));
            },
        };
        using var overview = new OverviewViewModel(api);
        await overview.EnsureLoadedAsync();

        await overview.RefreshAsync();

        calls.Should().Be(2);
        overview.Error!.Code.Should().Be(ApiErrorCodes.Failed);
        overview.HasLoaded.Should().BeTrue();
        overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be("eco:test");
        overview.Stamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
    }

    [Fact]
    public async Task Overview_retries_stale_cursor_and_rejects_stale_epoch_snapshot()
    {
        var calls = 0;
        var api = new ScriptedApplicationApi();
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            calls++;
            if (calls <= 2)
            {
                return Task.FromException<OverviewSnapshot>(
                    new ApiException(new ApiError(
                        ApiErrorCodes.StaleCursor,
                        "cursor bound to an older revision")));
            }
            return Task.FromResult(WorkspaceTestData.Snapshot(
                [WorkspaceTestData.Card("eco:test")]));
        };
        using var overview = new OverviewViewModel(api);

        await overview.EnsureLoadedAsync();

        calls.Should().Be(3);
        overview.Error.Should().BeNull();
        overview.HasLoaded.Should().BeTrue();

        await using var rig = await StateRig.CreateAsync();
        var epochCalls = 0;
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            epochCalls++;
            var stamp = rig.State.CurrentStamp!.Value;
            var epoch = epochCalls == 1 ? "epoch-old" : stamp.DaemonEpoch;
            var snapshot = WorkspaceTestData.Snapshot(
                [WorkspaceTestData.Card("eco:test")],
                stamp.CatalogGeneration,
                stamp.Revision,
                epoch);
            return Task.FromResult(snapshot);
        };
        using var stateOverview = new OverviewViewModel(rig.Api, rig.State);

        await stateOverview.EnsureLoadedAsync();

        epochCalls.Should().BeGreaterThanOrEqualTo(2);
        stateOverview.Error.Should().BeNull();
        stateOverview.Stamp.Should().Be(rig.State.CurrentStamp);
    }

    [Fact]
    public async Task Overview_selection_preserved_while_game_exists_and_cleared_when_it_vanishes()
    {
        var calls = 0;
        var api = new ScriptedApplicationApi();
        api.GetOverview = (_, _) =>
        {
            calls++;
            var cards = calls == 1
                ? new[]
                {
                    WorkspaceTestData.Card("eco:test"),
                    WorkspaceTestData.Card("eco:other"),
                }
                : new[]
                {
                    WorkspaceTestData.Card("eco:test", displayName: "Test Game Kept"),
                };
            return Task.FromResult(WorkspaceTestData.Snapshot(cards, revision: calls - 1));
        };
        using var navigation = new NavigationCoordinator();
        using var overview = new OverviewViewModel(api, navigation: navigation);
        await overview.EnsureLoadedAsync();

        overview.SelectGame("eco:test");
        overview.SelectedGameId.Should().Be("eco:test");
        overview.SelectedGame!.GameId.Should().Be("eco:test");

        await overview.RefreshAsync();
        overview.SelectedGameId.Should().Be("eco:test");
        overview.SelectedGame!.DisplayName.Should().Be("Test Game Kept");

        overview.OpenGame("eco:other");
        overview.SelectedGameId.Should().Be("eco:other");
        navigation.CurrentRoute.Should().Be(new GameRoute("eco:other"));

        await overview.RefreshAsync();
        overview.SelectedGameId.Should().BeNull(
            "the selected game disappeared from the refreshed snapshot");
        overview.SelectedGame.Should().BeNull();
    }

    [Fact]
    public async Task Overview_wires_end_to_end_state_catalog_epoch_resync_and_domain_invalidation()
    {
        await using var rig = await StateRig.CreateAsync();
        var calls = 0;
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            calls++;
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(WorkspaceTestData.SnapshotAt(
                [
                    WorkspaceTestData.Card(
                        "eco:test",
                        displayName: $"Test Game v{stamp.Revision}"),
                ],
                stamp,
                accounts:
                [
                    WorkspaceTestData.Account(
                        $"acc-{stamp.Revision}",
                        selected: true,
                        healthState: stamp.Revision >= 2
                            ? AccountHealthStates.Expiring
                            : AccountHealthStates.Fresh),
                ],
                selectedAccountId: $"acc-{stamp.Revision}"));
        };
        using var overview = new OverviewViewModel(rig.Api, rig.State);
        overview.SelectGame("eco:test");

        await overview.EnsureLoadedAsync();

        calls.Should().Be(1);
        overview.Stamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        overview.SelectedGameId.Should().Be("eco:test");

        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));
        await AsyncWait.UntilAsync(
            () => overview.Stamp == new StateStamp("gen-2", 1, "epoch-1"),
            because: "a catalog change must reload the overview snapshot");
        overview.SelectedGameId.Should().Be("eco:test");
        overview.Games[0].DisplayName.Should().Be("Test Game v1");
        overview.SelectedAccountId.Should().Be("acc-1");

        var callsAfterCatalog = calls;
        await rig.EmitAndWaitAsync(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => overview.Stamp == new StateStamp("gen-2", 2, "epoch-2"),
            because: "a daemon epoch resync must reload the overview");
        overview.SelectedGameId.Should().Be("eco:test");
        overview.Accounts[0].Health!.State.Should().Be(AccountHealthStates.Expiring);
        calls.Should().BeGreaterThan(callsAfterCatalog);

        var callsBeforeDomain = calls;
        await rig.EmitAndWaitAsync(Stamps.Domain(
            3,
            "accounts",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => overview.Stamp == new StateStamp("gen-2", 3, "epoch-2"),
            because: "a matching account domain event must reload the overview");
        calls.Should().BeGreaterThan(callsBeforeDomain);
        overview.SelectedAccountId.Should().Be("acc-3");

        var callsBeforeUnrelated = calls;
        await rig.EmitAndWaitAsync(Stamps.Domain(
            4,
            "operations",
            epoch: "epoch-2"));
        await Task.Yield();
        calls.Should().Be(callsBeforeUnrelated,
            "an unrelated domain event must not reload the overview");
        overview.Stamp.Should().Be(new StateStamp("gen-2", 3, "epoch-2"));
    }

    [Fact]
    public async Task Overview_cancel_stops_load_and_concurrent_callers_join_single_flight()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var apiTokenCanceled = false;
        var api = new ScriptedApplicationApi
        {
            GetOverview = async (_, ct) =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    started.TrySetResult();
                    try
                    {
                        await release.Task.WaitAsync(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        apiTokenCanceled = true;
                        throw;
                    }
                }
                ct.ThrowIfCancellationRequested();
                return WorkspaceTestData.Snapshot(
                    [WorkspaceTestData.Card("eco:test")],
                    revision: call - 1);
            },
        };
        using var overview = new OverviewViewModel(api);
        using var cts = new CancellationTokenSource();
        var first = overview.EnsureLoadedAsync(cts.Token);
        await started.Task.TimeoutAsync();
        var joined = overview.EnsureLoadedAsync();
        overview.IsLoading.Should().BeTrue();

        cts.Cancel();
        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => joined).Should().ThrowAsync<OperationCanceledException>();

        apiTokenCanceled.Should().BeTrue("the initiating caller cancels the host request");
        calls.Should().Be(1, "the concurrent caller joined the shared load");
        overview.IsLoading.Should().BeFalse();
        overview.HasLoaded.Should().BeFalse();
        overview.Error.Should().BeNull();

        await overview.EnsureLoadedAsync();

        calls.Should().Be(2);
        overview.HasLoaded.Should().BeTrue();
        overview.Error.Should().BeNull();
    }

    [Fact]
    public async Task Overview_uses_in_process_application_runtime_without_mutations()
    {
        var fixture = InProcessRuntimeFixture.Create();
        var runtime = fixture.Runtime;
        await using var state = await StartInProcessStateAsync(runtime);
        var before = runtime.State.Snapshot();
        using var overview = new OverviewViewModel(runtime.Api, state);

        await overview.EnsureLoadedAsync();

        overview.HasLoaded.Should().BeTrue();
        overview.Error.Should().BeNull();
        overview.Games.Should().ContainSingle()
            .Which.GameId.Should().Be(InProcessRuntimeFixture.GameId);
        var card = overview.Games[0];
        card.DisplayName.Should().Be("Test Game");
        card.Ready.Should().BeTrue();
        card.SelectedInstanceId.Should().Be("main");
        card.CatalogGeneration.Should().Be(before.CatalogGeneration);
        card.StateRevision.Should().Be(before.Revision);
        card.DaemonEpoch.Should().Be(before.DaemonEpoch);
        overview.Stamp.Should().Be(new StateStamp(
            before.CatalogGeneration,
            before.Revision,
            before.DaemonEpoch));
        overview.IncludesAccounts.Should().BeTrue();
        overview.Diagnostics.Should().BeEmpty();
        runtime.State.Snapshot().Should().Be(before, "overview reads never mutate host state");
    }

    [Fact]
    public void Workspace_view_models_do_not_reference_toolkit_cli_or_module_assemblies()
    {
        var assembly = typeof(OverviewViewModel).Assembly;
        typeof(GameWorkspaceViewModel).Assembly.Should().BeSameAs(assembly);
        var referenced = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        referenced.Should().NotContain(name =>
            name.StartsWith("Avalonia", StringComparison.Ordinal)
            || name.StartsWith("Re.Cli", StringComparison.Ordinal)
            || name.StartsWith("Re.LauncherHost", StringComparison.Ordinal)
            || name.StartsWith("Re.Modules", StringComparison.Ordinal)
            || name.StartsWith("Re.Module.Sdk", StringComparison.Ordinal)
            || name.StartsWith("Spectre", StringComparison.Ordinal)
            || name.StartsWith("Respect.CommandLine", StringComparison.Ordinal));
    }
}
