using System.Reflection;
using System.Threading.Channels;
using FluentAssertions;
using Re.Application.Api;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Consent;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Navigation;
using Rook.Desktop.Core.Operations;
using Rook.Desktop.Core.Preferences;
using Rook.Desktop.Core.Session;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Modules;

public sealed class ModulesStateAndShellTests
{
    private sealed class StateRig : IAsyncDisposable
    {
        public required ScriptedApplicationApi Api { get; init; }

        public required StateFeed Feed { get; init; }

        public required ApplicationStateCoordinator State { get; init; }

        public Channel<StateStamp> Stamps { get; } = Channel.CreateUnbounded<StateStamp>();

        public async Task<StateStamp> EmitAndWaitAsync(StateEvent evt)
        {
            Feed.Emit(evt);
            return await Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await State.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<StateRig> CreateStateRigAsync(ScriptedApplicationApi? api = null)
    {
        api ??= new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var state = new ApplicationStateCoordinator(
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
        var rig = new StateRig
        {
            Api = api,
            Feed = feed,
            State = state,
        };
        state.StampChanged += stamp => rig.Stamps.Writer.TryWrite(stamp);
        await state.StartAsync();
        return rig;
    }

    private static async Task<ApplicationStateCoordinator> StartInProcessStateAsync(
        ApplicationRuntime runtime)
    {
        var snapshot = runtime.State.Snapshot();
        var state = new ApplicationStateCoordinator(
            runtime.Api,
            control: null,
            resync: null,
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

    private static int CountStateSubscribers(ApplicationStateCoordinator state)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        return typeof(ApplicationStateCoordinator)
            .GetFields(flags)
            .Where(field => typeof(Delegate).IsAssignableFrom(field.FieldType))
            .Sum(field => ((Delegate?)field.GetValue(state))?.GetInvocationList().Length ?? 0);
    }

    [Fact]
    public async Task Catalog_resync_and_module_domain_events_reload_lists_and_detail_preserving_tab()
    {
        await using var rig = await CreateStateRigAsync();
        var installedQueries = new List<StateStamp>();
        var registryQueries = new List<(bool Refresh, StateStamp Stamp)>();
        var detailQueries = new List<(string ModuleId, StateStamp Stamp)>();

        rig.Api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            installedQueries.Add(stamp);
            return Task.FromResult(ModuleTestData.Page(
                [ModuleTestData.Info("module-a", version: $"list-{stamp.Revision}")],
                null,
                stamp,
                trustMode: stamp.CatalogGeneration == "gen-1" ? "permissive" : "pinned",
                audit: ModuleTestData.Audit(revocation: $"rev-{stamp.Revision}"),
                observedAt: ModuleTestData.At.AddSeconds(stamp.Revision)));
        };
        rig.Api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            registryQueries.Add((query.Refresh, stamp));
            return Task.FromResult(ModuleTestData.RegistryPage(
                [ModuleTestData.Offer($"offer-{stamp.Revision}")],
                null,
                stamp,
                stale: stamp.Revision >= 2,
                warning: $"warning-{stamp.Revision}",
                sources:
                [
                    new ModuleRegistrySourceInfo(
                        "Test Registry",
                        "https://example.invalid/registry.json",
                        Stale: stamp.Revision >= 2,
                        Warning: $"source-{stamp.Revision}"),
                ]));
        };
        rig.Api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            detailQueries.Add((moduleId, stamp));
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId, version: $"v{stamp.Revision}"),
                stamp.CatalogGeneration,
                stamp.Revision,
                trustMode: stamp.CatalogGeneration == "gen-1" ? "permissive" : "pinned",
                audit: ModuleTestData.Audit(revocation: $"rev-{stamp.Revision}")));
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State, pageSize: 10);

        await modules.LoadInstalledAsync();
        await modules.RefreshRegistryAsync();
        await modules.SelectModuleAsync("module-a");
        modules.SelectTab(ModulesTab.Registry);

        modules.InstalledStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        registryQueries.Should().Equal((true, new StateStamp("gen-1", 0, "epoch-1")));
        detailQueries.Should().Equal(("module-a", new StateStamp("gen-1", 0, "epoch-1")));

        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));

        await AsyncWait.UntilAsync(
            () => modules.InstalledStamp is { CatalogGeneration: "gen-2", Revision: 1 }
                && modules.RegistryStamp is { CatalogGeneration: "gen-2", Revision: 1 }
                && modules.SelectedModule is { CatalogGeneration: "gen-2", StateRevision: 1 }
                && modules.SelectedModule.Module.Version == "v1",
            because: "a catalog change must reload both lists and the selected module detail");
        modules.ActiveTab.Should().Be(ModulesTab.Registry);
        modules.SelectedModuleId.Should().Be("module-a");
        modules.InstalledModules.Should().ContainSingle()
            .Which.Version.Should().Be("list-1");
        modules.TrustMode.Should().Be("pinned");
        modules.Audit!.Revocation.Should().Be("rev-1");
        modules.ObservedAt.Should().Be(ModuleTestData.At.AddSeconds(1));
        modules.RegistryOffers.Should().ContainSingle()
            .Which.Id.Should().Be("offer-1");
        modules.RegistryWarning.Should().Be("warning-1");
        modules.RegistrySources[0].Warning.Should().Be("source-1");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
        modules.DetailError.Should().BeNull();
        registryQueries[^1].Refresh.Should().BeFalse(
            "invalidation reloads use the cached registry query, not a source refresh");
        installedQueries[^1].Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
        detailQueries[^1].Should().Be(("module-a", new StateStamp("gen-2", 1, "epoch-1")));

        await rig.EmitAndWaitAsync(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));

        await AsyncWait.UntilAsync(
            () => modules.InstalledStamp == new StateStamp("gen-2", 2, "epoch-2")
                && modules.RegistryStamp == new StateStamp("gen-2", 2, "epoch-2")
                && modules.SelectedModuleStamp == new StateStamp("gen-2", 2, "epoch-2")
                && modules.SelectedModule!.Module.Version == "v2",
            because: "a resync event must reload lists and detail with the new daemon epoch");
        modules.ActiveTab.Should().Be(ModulesTab.Registry);
        modules.SelectedModuleId.Should().Be("module-a");
        modules.RegistryOffers[0].Id.Should().Be("offer-2");
        modules.RegistryStale.Should().BeTrue();
        modules.RegistryWarning.Should().Be("warning-2");
        modules.DetailError.Should().BeNull();

        await rig.EmitAndWaitAsync(Stamps.Domain(3, "modules", epoch: "epoch-2"));

        await AsyncWait.UntilAsync(
            () => modules.InstalledStamp == new StateStamp("gen-2", 3, "epoch-2")
                && modules.RegistryStamp == new StateStamp("gen-2", 3, "epoch-2")
                && modules.SelectedModule is { StateRevision: 3, Module.Version: "v3" },
            because: "a modules domain event must invalidate the module surfaces");
        modules.ActiveTab.Should().Be(ModulesTab.Registry);
        modules.SelectedModuleId.Should().Be("module-a");

        var installedCount = installedQueries.Count;
        var registryCount = registryQueries.Count;
        var detailCount = detailQueries.Count;
        await rig.EmitAndWaitAsync(Stamps.Domain(4, "content", epoch: "epoch-2"));
        await Task.Yield();

        installedQueries.Count.Should().Be(installedCount);
        registryQueries.Count.Should().Be(registryCount);
        detailQueries.Count.Should().Be(detailCount);
        modules.InstalledStamp.Should().Be(new StateStamp("gen-2", 3, "epoch-2"));
        modules.RegistryStamp.Should().Be(new StateStamp("gen-2", 3, "epoch-2"));
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-2", 3, "epoch-2"));
    }

    [Fact]
    public async Task State_backed_detail_caller_cancellation_keeps_shared_flight_for_later_caller()
    {
        await using var rig = await CreateStateRigAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        CancellationToken apiToken = default;
        rig.Api.GetModule = async (moduleId, ct) =>
        {
            Interlocked.Increment(ref calls);
            apiToken = ct;
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            var stamp = rig.State.CurrentStamp!.Value;
            return ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                stamp.CatalogGeneration,
                stamp.Revision);
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State);
        using var cts = new CancellationTokenSource();
        var first = modules.SelectModuleAsync("module-a", cts.Token);
        await started.Task.TimeoutAsync();
        cts.Cancel();
        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        modules.IsLoadingDetail.Should().BeFalse();
        modules.SelectedModule.Should().BeNull();
        modules.DetailError.Should().BeNull();
        calls.Should().Be(1);
        apiToken.IsCancellationRequested.Should().BeFalse(
            "the shared cache loader belongs to the cache lifetime, not one caller token");

        var second = modules.SelectModuleAsync("module-a");
        calls.Should().Be(1, "a later caller must join the still-running shared flight");
        release.TrySetResult();
        await second.TimeoutAsync();

        calls.Should().Be(1);
        modules.SelectedModule!.Module.Id.Should().Be("module-a");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        modules.IsLoadingDetail.Should().BeFalse();
        modules.DetailError.Should().BeNull();
    }

    [Fact]
    public async Task Changing_selection_clears_previous_detail_stamp_on_refusal_and_cancellation()
    {
        await using var rig = await CreateStateRigAsync();
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Api.GetModule = async (moduleId, ct) =>
        {
            if (moduleId == "module-a")
            {
                await Task.Yield();
                var stamp = rig.State.CurrentStamp!.Value;
                return ModuleTestData.Detail(
                    ModuleTestData.Info(moduleId),
                    stamp.CatalogGeneration,
                    stamp.Revision);
            }
            if (moduleId == "module-cancel")
            {
                cancelStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            }
            throw new ApiException(new ApiError(
                ModuleErrorCodes.NotFound,
                $"No installed module has id '{moduleId}'."));
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));

        await modules.SelectModuleAsync("module-missing");

        modules.SelectedModuleId.Should().Be("module-missing");
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        modules.DetailError!.Code.Should().Be(ModuleErrorCodes.NotFound);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));

        using var cts = new CancellationTokenSource();
        var canceled = modules.SelectModuleAsync("module-cancel", cts.Token);
        await cancelStarted.Task.TimeoutAsync();
        cts.Cancel();
        await FluentActions.Awaiting(() => canceled).Should().ThrowAsync<OperationCanceledException>();

        modules.SelectedModuleId.Should().Be("module-cancel");
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        modules.DetailError.Should().BeNull();
    }

    [Fact]
    public async Task Detail_canceled_caller_rejects_cache_hit_before_commit()
    {
        await using var rig = await CreateStateRigAsync();
        rig.Api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                stamp.CatalogGeneration,
                stamp.Revision));
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModule.Should().NotBeNull();
        modules.ClearSelection();
        modules.SelectedModule.Should().BeNull();

        using var cts = new CancellationTokenSource();
        var canceledDuringSelection = false;
        Action cancelOnLoading = () =>
        {
            if (canceledDuringSelection)
                return;
            if (modules.SelectedModuleId == "module-a" && modules.IsLoadingDetail)
            {
                canceledDuringSelection = true;
                cts.Cancel();
            }
        };
        modules.Changed += cancelOnLoading;
        await FluentActions.Awaiting(() => modules.SelectModuleAsync("module-a", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        modules.Changed -= cancelOnLoading;

        canceledDuringSelection.Should().BeTrue();
        modules.SelectedModuleId.Should().Be("module-a");
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        modules.IsLoadingDetail.Should().BeFalse();
        modules.DetailError.Should().BeNull();
    }

    [Fact]
    public async Task Catalog_invalidation_reentrant_selection_change_is_not_overwritten_by_stale_detail_reload()
    {
        await using var rig = await CreateStateRigAsync();
        var detailCalls = 0;
        rig.Api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Page(
                [ModuleTestData.Info("module-a")],
                null,
                stamp));
        };
        rig.Api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref detailCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                stamp.CatalogGeneration,
                stamp.Revision));
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State);
        await modules.LoadInstalledAsync();
        await modules.SelectModuleAsync("module-a");
        detailCalls.Should().Be(1);

        var cleared = false;
        Action clearOnInvalidation = () =>
        {
            if (cleared)
                return;
            if (modules.SelectedModuleId == "module-a"
                && modules.SelectedModule is null
                && !modules.IsLoadingDetail)
            {
                cleared = true;
                modules.ClearSelection();
            }
        };
        modules.Changed += clearOnInvalidation;
        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));
        await AsyncWait.UntilAsync(
            () => modules.InstalledStamp is { CatalogGeneration: "gen-2" },
            because: "the catalog event must still refresh the installed list");
        await Task.Yield();

        cleared.Should().BeTrue();
        modules.SelectedModuleId.Should().BeNull();
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        detailCalls.Should().Be(1, "the stale invalidation reload must not start after ClearSelection");
        modules.Changed -= clearOnInvalidation;

        await modules.SelectModuleAsync("module-a");
        detailCalls.Should().Be(2);
        Task? selectedDuringInvalidation = null;
        var selected = false;
        Action selectOnInvalidation = () =>
        {
            if (selected)
                return;
            if (modules.SelectedModuleId == "module-a"
                && modules.SelectedModule is null
                && !modules.IsLoadingDetail)
            {
                selected = true;
                selectedDuringInvalidation = modules.SelectModuleAsync("module-b");
            }
        };
        modules.Changed += selectOnInvalidation;
        await rig.EmitAndWaitAsync(Stamps.Catalog(2, "gen-3"));
        await AsyncWait.UntilAsync(
            () => modules.InstalledStamp is { CatalogGeneration: "gen-3" },
            because: "the second catalog event must refresh the installed list");
        if (selectedDuringInvalidation is not null)
            await selectedDuringInvalidation.TimeoutAsync();
        await Task.Yield();

        selected.Should().BeTrue();
        modules.SelectedModuleId.Should().Be("module-b");
        modules.SelectedModule!.Module.Id.Should().Be("module-b");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-3", 2, "epoch-1"));
        detailCalls.Should().Be(3, "the stale module-a reload must not run after selecting module-b");
        modules.Changed -= selectOnInvalidation;
    }

    [Fact]
    public async Task Registry_refresh_rejected_without_commit_keeps_committed_refresh_mode()
    {
        await using var rig = await CreateStateRigAsync();
        var requests = new List<(bool Refresh, string? Cursor)>();
        var rejectedRefreshAttempts = 0;
        rig.Api.QueryModuleRegistry = async (query, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            var cursor = query.Page?.Cursor;
            requests.Add((query.Refresh, cursor));
            var stamp = rig.State.CurrentStamp!.Value;
            if (cursor == "c1")
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("committed-second")],
                    null,
                    stamp,
                    warning: "second-warning");
            }
            if (!query.Refresh)
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("committed-first")],
                    "c1",
                    stamp,
                    warning: "committed-warning");
            }
            Interlocked.Increment(ref rejectedRefreshAttempts);
            return ModuleTestData.RegistryPage(
                [ModuleTestData.Offer("rejected")],
                "bad-cursor",
                new StateStamp(stamp.CatalogGeneration, stamp.Revision, "epoch-other"),
                warning: "rejected-warning");
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State, pageSize: 1);

        await modules.LoadRegistryAsync();
        modules.RegistryOffers[0].Id.Should().Be("committed-first");
        modules.RegistryNextCursor.Should().Be("c1");
        modules.RegistryWarning.Should().Be("committed-warning");

        await modules.RefreshRegistryAsync();

        rejectedRefreshAttempts.Should().Be(3);
        modules.RegistryError!.Code.Should().Be(DesktopErrorCodes.StateStale);
        modules.RegistryOffers[0].Id.Should().Be("committed-first");
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        modules.RegistryNextCursor.Should().Be("c1");
        modules.RegistryWarning.Should().Be("committed-warning");

        await modules.LoadMoreRegistryAsync();

        requests[^1].Should().Be((false, "c1"));
        modules.RegistryError.Should().BeNull();
        modules.RegistryOffers.Select(offer => offer.Id)
            .Should().Equal("committed-first", "committed-second");
        modules.RegistryWarning.Should().Be("second-warning");
    }

    [Fact]
    public async Task Registry_refresh_retry_updates_mode_only_when_final_page_commits()
    {
        await using var rig = await CreateStateRigAsync();
        var requests = new List<(bool Refresh, string? Cursor)>();
        var refreshAttempts = 0;
        rig.Api.QueryModuleRegistry = async (query, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            var cursor = query.Page?.Cursor;
            requests.Add((query.Refresh, cursor));
            var stamp = rig.State.CurrentStamp!.Value;
            if (cursor == "c2")
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("refreshed-second")],
                    null,
                    stamp,
                    warning: "second-warning");
            }
            if (cursor == "c1")
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("initial-second")],
                    null,
                    stamp,
                    warning: "initial-page-two");
            }
            if (!query.Refresh)
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("initial-first")],
                    "c1",
                    stamp,
                    warning: "initial-warning");
            }
            if (Interlocked.Increment(ref refreshAttempts) == 1)
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("retry-rejected")],
                    "bad-cursor",
                    new StateStamp(stamp.CatalogGeneration, stamp.Revision, "epoch-other"),
                    warning: "rejected-warning");
            }
            return ModuleTestData.RegistryPage(
                [ModuleTestData.Offer("refreshed-first")],
                "c2",
                stamp,
                warning: "refreshed-warning");
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State, pageSize: 1);

        await modules.LoadRegistryAsync();
        modules.RegistryOffers[0].Id.Should().Be("initial-first");
        modules.RegistryWarning.Should().Be("initial-warning");
        await modules.RefreshRegistryAsync();

        refreshAttempts.Should().Be(2);
        modules.RegistryError.Should().BeNull();
        modules.RegistryOffers[0].Id.Should().Be("refreshed-first");
        modules.RegistryNextCursor.Should().Be("c2");
        modules.RegistryWarning.Should().Be("refreshed-warning");

        await modules.LoadMoreRegistryAsync();

        requests.Should().Equal(
            (false, null),
            (true, null),
            (true, null),
            (true, "c2"));
        modules.RegistryOffers.Select(offer => offer.Id)
            .Should().Equal("refreshed-first", "refreshed-second");
        modules.RegistryWarning.Should().Be("second-warning");
    }

    [Fact]
    public async Task Normal_revision_refreshes_replace_inventory_metadata_and_dispose_clears_it()
    {
        await using var rig = await CreateStateRigAsync();
        rig.Api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Page(
                [ModuleTestData.Info("module-a", version: $"v{stamp.Revision}")],
                null,
                stamp,
                trustMode: stamp.Revision % 2 == 0 ? "permissive" : "pinned",
                audit: ModuleTestData.Audit(revocation: $"rev-{stamp.Revision}")));
        };
        var modules = new ModulesViewModel(rig.Api, rig.State);

        await modules.LoadInstalledAsync();
        for (var revision = 1; revision <= 12; revision++)
        {
            await rig.EmitAndWaitAsync(Stamps.Domain(revision, "content"));
            await modules.LoadInstalledAsync();

            modules.InstalledStamp.Should().Be(new StateStamp("gen-1", revision, "epoch-1"));
            modules.InstalledModules[0].Version.Should().Be($"v{revision}");
            modules.TrustMode.Should().Be(revision % 2 == 0 ? "permissive" : "pinned");
            modules.Audit!.Revocation.Should().Be($"rev-{revision}");
        }

        modules.Dispose();
        modules.Inventory.Should().BeNull();
        modules.Registry.Should().BeNull();
    }

    [Fact]
    public async Task Invalid_page_size_is_rejected_before_query_cache_subscribes_to_state()
    {
        await using var rig = await CreateStateRigAsync();
        var subscribersBefore = CountStateSubscribers(rig.State);

        FluentActions.Invoking(() => new ModulesViewModel(rig.Api, rig.State, pageSize: 0))
            .Should().Throw<ArgumentOutOfRangeException>()
            .Which.ParamName.Should().Be("pageSize");

        CountStateSubscribers(rig.State).Should().Be(subscribersBefore);
    }

    [Fact]
    public async Task Catalog_change_that_removes_selected_module_reloads_and_presents_not_found()
    {
        await using var rig = await CreateStateRigAsync();
        var detailCalls = 0;
        rig.Api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Page(
                [ModuleTestData.Info("module-a")],
                null,
                stamp));
        };
        rig.Api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var stamp = rig.State.CurrentStamp!.Value;
            if (Interlocked.Increment(ref detailCalls) == 1)
            {
                return Task.FromResult(ModuleTestData.Detail(
                    ModuleTestData.Info(moduleId),
                    stamp.CatalogGeneration,
                    stamp.Revision));
            }
            return Task.FromException<ModuleDetail>(new ApiException(new ApiError(
                ModuleErrorCodes.NotFound,
                $"No installed module has id '{moduleId}'.",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["moduleId"] = moduleId })));
        };
        using var modules = new ModulesViewModel(rig.Api, rig.State);

        await modules.LoadInstalledAsync();
        await modules.SelectModuleAsync("module-a");
        modules.SelectedModule.Should().NotBeNull();

        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));

        await AsyncWait.UntilAsync(
            () => modules.DetailError is not null && modules.SelectedModule is null,
            because: "the selected module vanished and its detail refresh must surface the refusal");
        modules.SelectedModuleId.Should().Be("module-a");
        modules.DetailError!.Code.Should().Be(ModuleErrorCodes.NotFound);
        modules.DetailError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.RefreshState);
        modules.IsLoadingDetail.Should().BeFalse();
        modules.InstalledStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
    }

    [Fact]
    public async Task Shell_activates_modules_route_preserves_tab_and_refreshes_after_catalog_event()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = ModuleTestData.Catalog([ModuleTestData.Info("module-a")]),
            Registry = ModuleTestData.Registry(
                [ModuleTestData.Offer("offer-a", installed: true, installedVersion: "1.0.0", updateAvailable: true)]),
        };
        var fixture = InProcessRuntimeFixture.Create(source);
        var runtime = fixture.Runtime;
        await using var state = await StartInProcessStateAsync(runtime);
        using var navigation = new NavigationCoordinator(state: state);
        await using var board = new OperationBoard(runtime.Api);
        var session = new DaemonSessionCoordinator(runtime.Api, new FakeDaemonControl());
        using var shell = new ShellViewModel(
            session,
            board,
            navigation,
            new PlanConsentCoordinator(state),
            state);

        shell.IsModulesRouteActive.Should().BeFalse();
        shell.LastModulesActivation.IsCompleted.Should().BeTrue();

        shell.NavigateTo(new ModulesRoute());
        await shell.LastModulesActivation.TimeoutAsync();

        shell.CurrentRoute.Should().Be(new ModulesRoute());
        shell.IsModulesRouteActive.Should().BeTrue();
        shell.Modules.HasLoadedInstalled.Should().BeTrue();
        shell.Modules.InstalledModules.Should().ContainSingle()
            .Which.Id.Should().Be("module-a");
        shell.Modules.InstalledStamp.Should().Be(
            new StateStamp(
                runtime.State.Snapshot().CatalogGeneration,
                0,
                runtime.State.Snapshot().DaemonEpoch));
        source.ModuleReads.Should().Be(1);

        await shell.Modules.SelectModuleAsync("module-a");
        await shell.Modules.SelectTabAsync(ModulesTab.Registry);
        shell.Modules.ActiveTab.Should().Be(ModulesTab.Registry);
        shell.Modules.RegistryOffers.Should().ContainSingle()
            .Which.Id.Should().Be("offer-a");
        source.RegistryReads.Should().Be(1);

        shell.NavigateTo(new SettingsRoute());
        shell.IsModulesRouteActive.Should().BeFalse();
        shell.Modules.ActiveTab.Should().Be(ModulesTab.Registry);
        shell.Modules.SelectedModuleId.Should().Be("module-a");
        shell.Modules.RegistryOffers.Should().ContainSingle();

        shell.NavigateTo(new ModulesRoute());
        await shell.LastModulesActivation.TimeoutAsync();
        shell.IsModulesRouteActive.Should().BeTrue();
        shell.Modules.ActiveTab.Should().Be(ModulesTab.Registry);
        shell.Modules.SelectedModuleId.Should().Be("module-a");
        shell.Modules.RegistryOffers.Should().ContainSingle();
        source.RegistryReads.Should().Be(1, "returning to an already loaded tab must preserve state");

        source.Catalog = ModuleTestData.Catalog(
            [ModuleTestData.Info("module-a", version: "2.0.0")],
            trustMode: "pinned",
            audit: ModuleTestData.Audit(revocation: "revoked-2"));
        source.Registry = ModuleTestData.Registry(
            [ModuleTestData.Offer("offer-b", installed: true, installedVersion: "2.0.0")],
            stale: true,
            warning: "registry stale after catalog change");

        runtime.NotifyCatalogChanged(
            "gen-2",
            "digest-2",
            "pinned",
            "4",
            ["module-a"]);

        await AsyncWait.UntilAsync(
            () => shell.Modules.InstalledStamp is { CatalogGeneration: "gen-2" }
                && shell.Modules.RegistryStamp is { CatalogGeneration: "gen-2" }
                && shell.Modules.SelectedModule is { CatalogGeneration: "gen-2" }
                && shell.Modules.RegistryOffers.Count == 1
                && shell.Modules.RegistryOffers[0].Id == "offer-b",
            because: "the active modules surface must refresh after a catalog event");

        shell.CurrentRoute.Should().Be(new ModulesRoute());
        shell.IsModulesRouteActive.Should().BeTrue();
        shell.Modules.ActiveTab.Should().Be(ModulesTab.Registry);
        shell.Modules.SelectedModuleId.Should().Be("module-a");
        shell.Modules.TrustMode.Should().Be("pinned");
        shell.Modules.Audit!.Revocation.Should().Be("revoked-2");
        shell.Modules.RegistryStale.Should().BeTrue();
        shell.Modules.RegistryWarning.Should().Be("registry stale after catalog change");
        shell.Modules.SelectedModule!.Module.Version.Should().Be("2.0.0");
        shell.Modules.DetailError.Should().BeNull();
        shell.ErrorBanner.Should().BeNull();
        source.LastRefresh.Should().BeFalse();
    }

    [Fact]
    public async Task Modules_route_token_round_trips_and_restores_from_preferences()
    {
        using var temp = new TempDirectory();
        var store = new JsonDesktopPreferencesStore(temp.File("prefs.json"));
        using (var navigation = new NavigationCoordinator(store))
        {
            navigation.Navigate(new ModulesRoute());
            await navigation.LastPersistence.TimeoutAsync();
            navigation.CurrentRoute.Should().Be(new ModulesRoute());
        }

        ShellRouteCodec.ToToken(new ModulesRoute()).Should().Be("modules");
        (await store.LoadAsync()).LastRoute.Should().Be("modules");

        using var restored = new NavigationCoordinator(store);
        await restored.RestoreAsync();

        restored.CurrentRoute.Should().Be(new ModulesRoute());
        restored.LastError.Should().BeNull();
        ShellRouteCodec.ToToken(restored.CurrentRoute).Should().Be("modules");
    }
}
