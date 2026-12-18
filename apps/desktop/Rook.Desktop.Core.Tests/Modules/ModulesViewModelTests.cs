using System.Reflection;
using System.Runtime.Loader;
using FluentAssertions;
using Re.Application.Api;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.Tests.Support;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Tests.Modules;

public sealed class ModulesViewModelTests
{
    private static async Task<ApplicationStateCoordinator> StartStateAsync(ApplicationRuntime runtime)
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

    [Fact]
    public async Task In_process_runtime_exposes_paged_inventory_detail_and_registry_metadata()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = ModuleTestData.Catalog(
                modules:
                [
                    ModuleTestData.Info("module-a"),
                    ModuleTestData.Info("module-b"),
                    ModuleTestData.Info("module-c"),
                ],
                root: "/modules",
                bundledRoots: ["/bundle/modules", "/extra/modules"],
                audit: ModuleTestData.Audit(
                    healthy: false,
                    errors: ["trust store needs rotation"],
                    notes: ["trust store note", "audit note"],
                    revocation: "revoked-2",
                    trustStore: "present",
                    trustRecords: 3),
                warnings: ["Modules run as trusted code.", "one bundle is read-only"],
                duplicateIds: ["module-dup"],
                healthAvailable: true,
                observedAt: ModuleTestData.At),
            Registry = ModuleTestData.Registry(
                offers:
                [
                    ModuleTestData.Offer("module-a", installed: true, installedVersion: "1.0.0", updateAvailable: true),
                    ModuleTestData.Offer("module-b"),
                    ModuleTestData.Offer("module-c", source: "child-registry"),
                ],
                source: "https://example.invalid/root.json",
                name: "Pinned Registry",
                stale: true,
                warning: "registry cache is stale",
                sources:
                [
                    new ModuleRegistrySourceInfo("Pinned Registry", "https://example.invalid/root.json", Stale: true, Warning: "root stale"),
                    new ModuleRegistrySourceInfo("Child", "https://example.invalid/child.json", Stale: false, Warning: null),
                ],
                hiddenForPlatform: 4),
        };
        var fixture = InProcessRuntimeFixture.Create(source);
        var runtime = fixture.Runtime;
        await using var state = await StartStateAsync(runtime);
        using var modules = new ModulesViewModel(runtime.Api, state, pageSize: 2);

        await modules.LoadInstalledAsync();

        modules.InstalledModules.Select(module => module.Id).Should().Equal("module-a", "module-b");
        modules.InstalledHasMore.Should().BeTrue();
        modules.InstalledNextCursor.Should().NotBeNullOrWhiteSpace();
        modules.HasLoadedInstalled.Should().BeTrue();
        modules.IsInstalledEmpty.Should().BeFalse();
        modules.IsLoadingInstalled.Should().BeFalse();
        modules.IsRefreshingInstalled.Should().BeFalse();
        modules.InstalledError.Should().BeNull();
        modules.InstalledStamp.Should().Be(
            new StateStamp(
                runtime.State.Snapshot().CatalogGeneration,
                runtime.State.Snapshot().Revision,
                runtime.State.Snapshot().DaemonEpoch));
        modules.TrustMode.Should().Be("permissive");
        modules.ModulesRoot.Should().Be("/modules");
        modules.BundledRoots.Should().Equal("/bundle/modules", "/extra/modules");
        var audit = modules.Audit!;
        audit.Healthy.Should().BeFalse();
        audit.Errors.Should().ContainSingle().Which.Should().Be("trust store needs rotation");
        audit.Notes.Should().Equal("trust store note", "audit note");
        audit.Revocation.Should().Be("revoked-2");
        audit.TrustStore.Should().Be("present");
        audit.TrustRecords.Should().Be(3);
        modules.Warnings.Should().Equal("Modules run as trusted code.", "one bundle is read-only");
        modules.DuplicateIds.Should().ContainSingle().Which.Should().Be("module-dup");
        modules.HealthAvailable.Should().BeTrue();
        modules.ObservedAt.Should().Be(ModuleTestData.At);
        var health = modules.InstalledModules[0].Health!;
        health.State.Should().Be("loaded");
        health.Plugins["re.sample"].Should().Be("active");
        source.LastIncludeHealth.Should().BeTrue();
        source.ModuleReads.Should().Be(1);

        await modules.LoadMoreInstalledAsync();

        modules.InstalledModules.Select(module => module.Id)
            .Should().Equal("module-a", "module-b", "module-c");
        modules.InstalledHasMore.Should().BeFalse();
        modules.InstalledNextCursor.Should().BeNull();
        modules.InstalledStamp.Should().Be(new StateStamp("gen-1", 0, runtime.State.Snapshot().DaemonEpoch));
        source.ModuleReads.Should().Be(2);

        await modules.SelectModuleAsync("module-b");

        modules.SelectedModuleId.Should().Be("module-b");
        modules.SelectedModule!.Module.Id.Should().Be("module-b");
        modules.SelectedModule.TrustMode.Should().Be("permissive");
        modules.SelectedModule.Audit.Revocation.Should().Be("revoked-2");
        modules.SelectedModule.Warnings.Should().Equal("Modules run as trusted code.", "one bundle is read-only");
        modules.SelectedModule.HealthAvailable.Should().BeTrue();
        modules.SelectedModule.CatalogGeneration.Should().Be("gen-1");
        modules.SelectedModule.StateRevision.Should().Be(0);
        modules.SelectedModuleGeneration.Should().Be("gen-1");
        modules.SelectedModuleStateRevision.Should().Be(0);
        modules.SelectedModuleStamp.Should().Be(
            new StateStamp("gen-1", 0, runtime.State.Snapshot().DaemonEpoch));
        modules.SelectedModuleAudit.Should().BeSameAs(modules.SelectedModule.Audit);
        modules.DetailError.Should().BeNull();
        modules.IsLoadingDetail.Should().BeFalse();
        source.ModuleReads.Should().Be(3);

        await modules.LoadRegistryAsync();

        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("module-a", "module-b");
        modules.RegistryHasMore.Should().BeTrue();
        modules.RegistryNextCursor.Should().NotBeNullOrWhiteSpace();
        modules.HasLoadedRegistry.Should().BeTrue();
        modules.IsRegistryEmpty.Should().BeFalse();
        modules.RegistryError.Should().BeNull();
        modules.RegistryStamp.Should().Be(
            new StateStamp("gen-1", 0, runtime.State.Snapshot().DaemonEpoch));
        modules.RegistrySource.Should().Be("https://example.invalid/root.json");
        modules.RegistryName.Should().Be("Pinned Registry");
        modules.RegistryIssuedAt.Should().Be(ModuleTestData.At);
        modules.RegistryExpiresAt.Should().Be(ModuleTestData.At.AddDays(30));
        modules.RegistryStale.Should().BeTrue();
        modules.RegistryWarning.Should().Be("registry cache is stale");
        modules.RegistrySources.Should().HaveCount(2);
        modules.RegistrySources[0].Stale.Should().BeTrue();
        modules.RegistrySources[0].Warning.Should().Be("root stale");
        modules.RegistryHiddenForPlatform.Should().Be(4);
        modules.RegistryOffers[0].Installed.Should().BeTrue();
        modules.RegistryOffers[0].InstalledVersion.Should().Be("1.0.0");
        modules.RegistryOffers[0].UpdateAvailable.Should().BeTrue();
        modules.RegistryOffers[1].Installed.Should().BeFalse();
        modules.RegistryOffers[1].UpdateAvailable.Should().BeFalse();
        source.LastRefresh.Should().BeFalse();
        source.RegistryReads.Should().Be(1);

        await modules.LoadMoreRegistryAsync();

        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("module-a", "module-b", "module-c");
        modules.RegistryOffers[2].Source.Should().Be("child-registry");
        modules.RegistryHasMore.Should().BeFalse();
        modules.RegistryNextCursor.Should().BeNull();
        source.LastRefresh.Should().BeFalse();
        source.RegistryReads.Should().Be(2);
    }

    [Fact]
    public async Task Empty_inventory_and_registry_pages_report_empty_states_after_load()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = ModuleTestData.Catalog(modules: [], healthAvailable: false),
            Registry = ModuleTestData.Registry(offers: [], hiddenForPlatform: 2),
        };
        var fixture = InProcessRuntimeFixture.Create(source);
        using var modules = new ModulesViewModel(fixture.Runtime.Api, state: null, pageSize: 10);

        await modules.EnsureLoadedAsync();

        modules.HasLoadedInstalled.Should().BeTrue();
        modules.IsInstalledEmpty.Should().BeTrue();
        modules.InstalledModules.Should().BeEmpty();
        modules.Inventory.Should().NotBeNull();
        modules.HealthAvailable.Should().BeFalse();
        modules.InstalledError.Should().BeNull();
        modules.IsLoadingInstalled.Should().BeFalse();
        modules.IsRefreshingInstalled.Should().BeFalse();
        source.ModuleReads.Should().Be(1);

        await modules.EnsureLoadedAsync();
        source.ModuleReads.Should().Be(1, "an already loaded pane is not fetched again");

        await modules.SelectTabAsync(ModulesTab.Registry);

        modules.ActiveTab.Should().Be(ModulesTab.Registry);
        modules.HasLoadedRegistry.Should().BeTrue();
        modules.IsRegistryEmpty.Should().BeTrue();
        modules.RegistryOffers.Should().BeEmpty();
        modules.Registry.Should().NotBeNull();
        modules.RegistryHiddenForPlatform.Should().Be(2);
        modules.RegistryError.Should().BeNull();
        source.RegistryReads.Should().Be(1);
        source.LastRefresh.Should().BeFalse();
    }

    [Fact]
    public async Task Missing_module_capability_and_typed_refusals_are_presented()
    {
        var fixture = InProcessRuntimeFixture.Create();
        using var modules = new ModulesViewModel(fixture.Runtime.Api);

        await modules.LoadInstalledAsync();

        modules.InstalledError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        modules.InstalledError.Details["capability"].Should().Be("modules");
        modules.InstalledError.SuggestedActions.Select(action => action.Kind)
            .Should().Contain(PresentedActionKinds.OpenDiagnostics);
        modules.HasLoadedInstalled.Should().BeFalse();
        modules.IsInstalledEmpty.Should().BeFalse();
        modules.IsLoadingInstalled.Should().BeFalse();

        await modules.LoadRegistryAsync();

        modules.RegistryError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        modules.RegistryError.SuggestedActions.Select(action => action.Kind)
            .Should().Contain(PresentedActionKinds.OpenDiagnostics);
        modules.HasLoadedRegistry.Should().BeFalse();
        modules.IsRegistryEmpty.Should().BeFalse();

        await modules.SelectModuleAsync("module-a");

        modules.SelectedModuleId.Should().Be("module-a");
        modules.SelectedModule.Should().BeNull();
        modules.DetailError!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        modules.SelectedModuleAudit.Should().BeNull();
        modules.SelectedModuleWarnings.Should().BeEmpty();
        modules.IsLoadingDetail.Should().BeFalse();

        var failing = new FakeModuleCatalogSource
        {
            ModulesError = new ApiException(new ApiError(
                ModuleErrorCodes.CatalogUnavailable,
                "catalog unavailable",
                new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = "manifest-root-missing" })),
            RegistryError = new ApiException(new ApiError(
                ModuleErrorCodes.RegistryUnavailable,
                "registry unavailable")),
        };
        var failingRuntime = InProcessRuntimeFixture.Create(failing);
        using var failingModules = new ModulesViewModel(failingRuntime.Runtime.Api);

        await failingModules.LoadInstalledAsync();

        failingModules.InstalledError!.Code.Should().Be(ModuleErrorCodes.CatalogUnavailable);
        failingModules.InstalledError.Details["reason"].Should().Be("manifest-root-missing");
        failingModules.InstalledError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.Retry);

        await failingModules.LoadRegistryAsync();

        failingModules.RegistryError!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
        failingModules.RegistryError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.Retry);

        failing.ModulesError = null;
        failing.Catalog = ModuleTestData.Catalog([ModuleTestData.Info("module-a")]);
        await failingModules.SelectModuleAsync("missing");

        failingModules.DetailError!.Code.Should().Be(ModuleErrorCodes.NotFound);
        failingModules.DetailError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.RefreshState);
        failingModules.SelectedModule.Should().BeNull();
    }

    [Fact]
    public async Task Installed_load_more_stale_cursor_restarts_paging_and_refreshes_metadata()
    {
        var api = new ScriptedApplicationApi();
        var requests = new List<(string? Cursor, bool IncludeHealth)>();
        var firstPageCalls = 0;
        api.QueryModules = async (query, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            requests.Add((query.Page?.Cursor, query.IncludeHealth));
            if (query.Page?.Cursor == "c1")
                throw new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "cursor bound to an older revision"));
            var page = Interlocked.Increment(ref firstPageCalls);
            return page == 1
                ? ModuleTestData.Page(
                    [ModuleTestData.Info("a"), ModuleTestData.Info("b")],
                    "c1",
                    new StateStamp("gen-1", 0, "epoch-1"),
                    trustMode: "permissive",
                    audit: ModuleTestData.Audit(revocation: "revoked-first"))
                : ModuleTestData.Page(
                    [ModuleTestData.Info("c")],
                    null,
                    new StateStamp("gen-1", 1, "epoch-1"),
                    trustMode: "pinned",
                    audit: ModuleTestData.Audit(revocation: "revoked-second"));
        };
        using var modules = new ModulesViewModel(api, pageSize: 2);

        await modules.LoadInstalledAsync();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("a", "b");
        modules.InstalledNextCursor.Should().Be("c1");
        modules.InstalledStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        modules.TrustMode.Should().Be("permissive");
        modules.Audit!.Revocation.Should().Be("revoked-first");

        await modules.LoadMoreInstalledAsync();

        modules.InstalledError.Should().BeNull();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("c");
        modules.InstalledNextCursor.Should().BeNull();
        modules.InstalledHasMore.Should().BeFalse();
        modules.InstalledStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        modules.TrustMode.Should().Be("pinned");
        modules.Audit!.Revocation.Should().Be("revoked-second");
        requests.Should().Equal((null, true), ("c1", true), (null, true));
    }

    [Fact]
    public async Task Registry_pages_keep_refresh_mode_and_stale_cursor_restarts_sequence()
    {
        var api = new ScriptedApplicationApi();
        var requests = new List<(bool Refresh, string? Cursor)>();
        var firstPageCalls = 0;
        api.QueryModuleRegistry = async (query, ct) =>
        {
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            var cursor = query.Page?.Cursor;
            requests.Add((query.Refresh, cursor));
            if (cursor == "r3")
                throw new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "stale registry cursor"));
            if (cursor is not null)
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("second-" + cursor)],
                    null,
                    new StateStamp("gen-1", int.Parse(cursor[^1..]) - 1, "epoch-1"),
                    stale: cursor == "r2",
                    warning: "page " + cursor);
            }
            var page = Interlocked.Increment(ref firstPageCalls);
            return page switch
            {
                1 => ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("a-first")],
                    "r1",
                    new StateStamp("gen-1", 0, "epoch-1"),
                    warning: "start"),
                2 => ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("c-first")],
                    "r2",
                    new StateStamp("gen-1", 1, "epoch-1"),
                    stale: true,
                    warning: "refreshed"),
                3 => ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("e-first")],
                    "r3",
                    new StateStamp("gen-1", 2, "epoch-1"),
                    stale: true,
                    warning: "candidate"),
                _ => ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("f-first")],
                    null,
                    new StateStamp("gen-1", 3, "epoch-1"),
                    stale: true,
                    warning: "recovered"),
            };
        };
        using var modules = new ModulesViewModel(api, pageSize: 1);

        await modules.LoadRegistryAsync();
        await modules.LoadMoreRegistryAsync();
        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("a-first", "second-r1");
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));

        await modules.RefreshRegistryAsync();
        await modules.LoadMoreRegistryAsync();
        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("c-first", "second-r2");
        modules.RegistryStale.Should().BeTrue();
        modules.RegistryWarning.Should().Be("page r2");
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));

        await modules.RefreshRegistryAsync();
        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("e-first");
        await modules.LoadMoreRegistryAsync();

        modules.RegistryError.Should().BeNull();
        modules.RegistryOffers.Select(offer => offer.Id).Should().Equal("f-first");
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 3, "epoch-1"));
        modules.RegistryStale.Should().BeTrue();
        modules.RegistryWarning.Should().Be("recovered");
        requests.Should().Equal(
            (false, null),
            (false, "r1"),
            (true, null),
            (true, "r2"),
            (true, null),
            (true, "r3"),
            (true, null));
    }

    [Fact]
    public async Task Installed_first_load_cancels_previous_request_and_propagates_current_cancellation()
    {
        var api = new ScriptedApplicationApi();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        api.QueryModules = async (query, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw new InvalidOperationException("unreachable");
                }
                catch (OperationCanceledException)
                {
                    firstCanceled.TrySetResult();
                    throw;
                }
            }
            await Task.Yield();
            return ModuleTestData.Page(
                [ModuleTestData.Info("second")],
                null,
                new StateStamp("gen-1", 1, "epoch-1"));
        };
        using var modules = new ModulesViewModel(api, pageSize: 1);
        var first = modules.LoadInstalledAsync();
        await firstStarted.Task.TimeoutAsync();
        var second = modules.LoadInstalledAsync();
        await second.TimeoutAsync();
        await firstCanceled.Task.TimeoutAsync();
        await first.TimeoutAsync();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("second");
        modules.IsLoadingInstalled.Should().BeFalse();
        modules.InstalledError.Should().BeNull();

        var canceledStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceledObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryModules = async (query, ct) =>
        {
            canceledStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            }
            catch (OperationCanceledException)
            {
                canceledObserved.TrySetResult();
                throw;
            }
        };
        using var secondModules = new ModulesViewModel(api, pageSize: 1);
        using var cts = new CancellationTokenSource();
        var load = secondModules.LoadInstalledAsync(cts.Token);
        await canceledStarted.Task.TimeoutAsync();
        cts.Cancel();
        await FluentActions.Awaiting(() => load).Should().ThrowAsync<OperationCanceledException>();
        await canceledObserved.Task.TimeoutAsync();
        secondModules.IsLoadingInstalled.Should().BeFalse();
        secondModules.InstalledError.Should().BeNull();
    }

    [Fact]
    public async Task Detail_selection_cancels_previous_load_and_propagates_caller_cancellation()
    {
        var api = new ScriptedApplicationApi();
        var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetModule = async (moduleId, ct) =>
        {
            if (moduleId == "slow")
            {
                slowStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw new InvalidOperationException("unreachable");
                }
                catch (OperationCanceledException)
                {
                    slowCanceled.TrySetResult();
                    throw;
                }
            }
            await Task.Yield();
            return ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                "gen-1",
                0);
        };
        using var modules = new ModulesViewModel(api);
        var slow = modules.SelectModuleAsync("slow");
        await slowStarted.Task.TimeoutAsync();
        await modules.SelectModuleAsync("fast");
        await slowCanceled.Task.TimeoutAsync();
        await slow.TimeoutAsync();
        modules.SelectedModuleId.Should().Be("fast");
        modules.SelectedModule!.Module.Id.Should().Be("fast");
        modules.IsLoadingDetail.Should().BeFalse();
        modules.DetailError.Should().BeNull();

        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetModule = async (moduleId, ct) =>
        {
            cancelStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            }
            catch (OperationCanceledException)
            {
                cancelObserved.TrySetResult();
                throw;
            }
        };
        using var cts = new CancellationTokenSource();
        var canceled = modules.SelectModuleAsync("cancel", cts.Token);
        await cancelStarted.Task.TimeoutAsync();
        cts.Cancel();
        await FluentActions.Awaiting(() => canceled).Should().ThrowAsync<OperationCanceledException>();
        await cancelObserved.Task.TimeoutAsync();
        modules.SelectedModuleId.Should().Be("cancel");
        modules.SelectedModule.Should().BeNull();
        modules.IsLoadingDetail.Should().BeFalse();
        modules.DetailError.Should().BeNull();
    }

    [Fact]
    public async Task Detail_refusal_is_presented_and_keeps_existing_detail_on_same_selection_refresh()
    {
        var api = new ScriptedApplicationApi();
        var detail = ModuleTestData.Detail(
            ModuleTestData.Info("module-a"),
            "gen-1",
            0,
            audit: ModuleTestData.Audit(revocation: "revoked-1"));
        var calls = 0;
        api.GetModule = (moduleId, _) =>
        {
            if (moduleId == "module-a" && Interlocked.Increment(ref calls) == 1)
                return Task.FromResult(detail);
            return Task.FromException<ModuleDetail>(new ApiException(new ApiError(
                ModuleErrorCodes.NotFound,
                $"No installed module has id '{moduleId}'.")));
        };
        using var modules = new ModulesViewModel(api);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModule.Should().BeSameAs(detail);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModule.Should().BeSameAs(detail);
        modules.DetailError!.Code.Should().Be(ModuleErrorCodes.NotFound);
        modules.DetailError.SuggestedActions.Select(action => action.Kind)
            .Should().Equal(PresentedActionKinds.RefreshState);
        modules.IsLoadingDetail.Should().BeFalse();

        await modules.SelectModuleAsync("missing");
        modules.SelectedModuleId.Should().Be("missing");
        modules.SelectedModule.Should().BeNull();
        modules.DetailError!.Code.Should().Be(ModuleErrorCodes.NotFound);
        modules.SelectedModuleAudit.Should().BeNull();

        modules.ClearSelection();
        modules.SelectedModuleId.Should().BeNull();
        modules.DetailError.Should().BeNull();
        modules.SelectedModule.Should().BeNull();
    }

    [Fact]
    public async Task RefreshAsync_reloads_active_pane_and_selected_detail()
    {
        var api = new ScriptedApplicationApi();
        var installedCalls = 0;
        var registryRequests = new List<(bool Refresh, string? Cursor)>();
        var detailCalls = 0;
        api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref installedCalls);
            return Task.FromResult(ModuleTestData.Page(
                [ModuleTestData.Info("module-a", version: $"list-{call}")],
                null,
                new StateStamp("gen-1", call - 1, "epoch-1")));
        };
        api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            registryRequests.Add((query.Refresh, query.Page?.Cursor));
            var call = registryRequests.Count;
            return Task.FromResult(ModuleTestData.RegistryPage(
                [ModuleTestData.Offer($"offer-{call}")],
                null,
                new StateStamp("gen-1", call - 1, "epoch-1")));
        };
        api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref detailCalls);
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId, version: $"detail-{call}"),
                "gen-1",
                call - 1));
        };
        using var modules = new ModulesViewModel(api, pageSize: 5);

        await modules.LoadInstalledAsync();
        await modules.SelectModuleAsync("module-a");
        modules.SelectTab(ModulesTab.Registry);
        await modules.LoadRegistryAsync();
        registryRequests.Should().Equal((false, (string?)null));

        await modules.RefreshAsync();

        modules.ActiveTab.Should().Be(ModulesTab.Registry);
        registryRequests.Should().Equal((false, (string?)null), (true, (string?)null));
        modules.RegistryOffers.Should().ContainSingle()
            .Which.Id.Should().Be("offer-2");
        modules.RegistryStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        modules.SelectedModule!.Module.Version.Should().Be("detail-2");
        modules.SelectedModuleStateRevision.Should().Be(1);

        modules.SelectTab(ModulesTab.Installed);
        await modules.RefreshAsync();

        modules.ActiveTab.Should().Be(ModulesTab.Installed);
        modules.InstalledModules.Should().ContainSingle()
            .Which.Version.Should().Be("list-2");
        modules.InstalledStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        modules.SelectedModule!.Module.Version.Should().Be("detail-3");
        modules.SelectedModuleStateRevision.Should().Be(2);
    }

    [Fact]
    public async Task RefreshAsync_does_not_reload_selection_changed_or_cleared_during_list_refresh()
    {
        var api = new ScriptedApplicationApi();
        var queryCalls = 0;
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryModules = async (query, ct) =>
        {
            var call = Interlocked.Increment(ref queryCalls);
            if (call == 1)
            {
                return ModuleTestData.Page(
                    [ModuleTestData.Info("module-a")],
                    null,
                    new StateStamp("gen-1", 0, "epoch-1"));
            }
            refreshStarted.TrySetResult();
            await releaseRefresh.Task.WaitAsync(ct);
            return ModuleTestData.Page(
                [ModuleTestData.Info("module-a")],
                null,
                new StateStamp("gen-1", call - 1, "epoch-1"));
        };
        var detailRequests = new List<string>();
        api.GetModule = (moduleId, _) =>
        {
            detailRequests.Add(moduleId);
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                "gen-1",
                0));
        };
        using var modules = new ModulesViewModel(api);

        await modules.LoadInstalledAsync();
        await modules.SelectModuleAsync("module-a");
        detailRequests.Should().Equal("module-a");

        var refresh = modules.RefreshAsync();
        await refreshStarted.Task.TimeoutAsync();
        await modules.SelectModuleAsync("module-b");
        detailRequests.Should().Equal("module-a", "module-b");
        releaseRefresh.TrySetResult();
        await refresh.TimeoutAsync();

        modules.SelectedModuleId.Should().Be("module-b");
        modules.SelectedModule!.Module.Id.Should().Be("module-b");
        detailRequests.Should().Equal("module-a", "module-b");

        var clearStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseClear = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.QueryModules = async (query, ct) =>
        {
            clearStarted.TrySetResult();
            await releaseClear.Task.WaitAsync(ct);
            return ModuleTestData.Page(
                [ModuleTestData.Info("module-a")],
                null,
                new StateStamp("gen-1", 2, "epoch-1"));
        };
        var refreshAfterClear = modules.RefreshAsync();
        await clearStarted.Task.TimeoutAsync();
        modules.ClearSelection();
        releaseClear.TrySetResult();
        await refreshAfterClear.TimeoutAsync();

        modules.SelectedModuleId.Should().BeNull();
        modules.SelectedModule.Should().BeNull();
        detailRequests.Should().Equal("module-a", "module-b");
    }

    [Fact]
    public async Task Detail_canceled_caller_rejects_detail_returned_by_api_that_ignores_cancellation()
    {
        var api = new ScriptedApplicationApi();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetModule = async (moduleId, _) =>
        {
            started.TrySetResult();
            await release.Task;
            return ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                "gen-1",
                0);
        };
        using var modules = new ModulesViewModel(api);
        using var cts = new CancellationTokenSource();
        var select = modules.SelectModuleAsync("module-a", cts.Token);
        await started.Task.TimeoutAsync();
        modules.IsLoadingDetail.Should().BeTrue();
        cts.Cancel();
        release.TrySetResult();

        await FluentActions.Awaiting(() => select).Should().ThrowAsync<OperationCanceledException>();
        modules.SelectedModuleId.Should().Be("module-a");
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        modules.IsLoadingDetail.Should().BeFalse();
        modules.DetailError.Should().BeNull();
    }

    [Fact]
    public async Task Installed_overlapping_loadmore_and_refresh_keeps_only_committed_metadata()
    {
        var api = new ScriptedApplicationApi();
        var firstPageCalls = 0;
        var loadMoreStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadMoreGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stamp0 = new StateStamp("gen-1", 0, "epoch-1");
        var stamp1 = new StateStamp("gen-1", 1, "epoch-1");
        api.QueryModules = async (query, ct) =>
        {
            await Task.Yield();
            if (query.Page?.Cursor == "c1")
            {
                loadMoreStarted.TrySetResult();
                await loadMoreGate.Task;
                return ModuleTestData.Page(
                    [ModuleTestData.Info("load-more")],
                    null,
                    stamp0,
                    audit: ModuleTestData.Audit(revocation: "load-more"));
            }
            var call = Interlocked.Increment(ref firstPageCalls);
            if (call == 1)
            {
                return ModuleTestData.Page(
                    [ModuleTestData.Info("initial")],
                    "c1",
                    stamp0,
                    audit: ModuleTestData.Audit(revocation: "initial"));
            }
            refreshStarted.TrySetResult();
            await refreshGate.Task;
            return ModuleTestData.Page(
                [ModuleTestData.Info("refreshed")],
                null,
                stamp1,
                audit: ModuleTestData.Audit(revocation: "refreshed"));
        };
        using var modules = new ModulesViewModel(api, pageSize: 1);

        await modules.LoadInstalledAsync();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("initial");
        modules.Audit!.Revocation.Should().Be("initial");

        var loadMore = modules.LoadMoreInstalledAsync();
        await loadMoreStarted.Task.TimeoutAsync();
        var refresh = modules.LoadInstalledAsync();
        await refreshStarted.Task.TimeoutAsync();

        refreshGate.TrySetResult();
        await refresh.TimeoutAsync();
        modules.InstalledModules.Select(module => module.Id).Should().Equal("refreshed");
        modules.Audit!.Revocation.Should().Be("refreshed");
        modules.InstalledStamp.Should().Be(stamp1);

        loadMoreGate.TrySetResult();
        await loadMore.TimeoutAsync();

        modules.InstalledModules.Select(module => module.Id).Should().Equal("refreshed");
        modules.Audit!.Revocation.Should().Be("refreshed");
        modules.InstalledStamp.Should().Be(stamp1);
        modules.InstalledError.Should().BeNull();
    }

    [Fact]
    public async Task Registry_overlapping_first_pages_keep_committed_metadata_and_refresh_mode()
    {
        var api = new ScriptedApplicationApi();
        var firstPageCalls = 0;
        var oldStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<(bool Refresh, string? Cursor)>();
        var stamp0 = new StateStamp("gen-1", 0, "epoch-1");
        var stamp1 = new StateStamp("gen-1", 1, "epoch-1");
        api.QueryModuleRegistry = async (query, ct) =>
        {
            await Task.Yield();
            var cursor = query.Page?.Cursor;
            requests.Add((query.Refresh, cursor));
            if (cursor == "c2")
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("second")],
                    null,
                    stamp1,
                    warning: "second-page");
            }
            var call = Interlocked.Increment(ref firstPageCalls);
            if (call == 1)
            {
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("initial")],
                    "c1",
                    stamp0,
                    warning: "initial");
            }
            if (call == 2)
            {
                oldStarted.TrySetResult();
                await oldGate.Task;
                return ModuleTestData.RegistryPage(
                    [ModuleTestData.Offer("stale-refresh")],
                    "bad-cursor",
                    stamp0,
                    stale: true,
                    warning: "stale-refresh");
            }
            newStarted.TrySetResult();
            await newGate.Task;
            return ModuleTestData.RegistryPage(
                [ModuleTestData.Offer("fresh-cached")],
                "c2",
                stamp1,
                warning: "fresh-cached");
        };
        using var modules = new ModulesViewModel(api, pageSize: 1);

        await modules.LoadRegistryAsync();
        modules.RegistryOffers[0].Id.Should().Be("initial");
        modules.RegistryWarning.Should().Be("initial");
        modules.RegistryStamp.Should().Be(stamp0);

        var oldRefresh = modules.RefreshRegistryAsync();
        await oldStarted.Task.TimeoutAsync();
        var newLoad = modules.LoadRegistryAsync();
        await newStarted.Task.TimeoutAsync();

        newGate.TrySetResult();
        await newLoad.TimeoutAsync();
        modules.RegistryOffers[0].Id.Should().Be("fresh-cached");
        modules.RegistryWarning.Should().Be("fresh-cached");
        modules.RegistryStamp.Should().Be(stamp1);

        oldGate.TrySetResult();
        await oldRefresh.TimeoutAsync();

        modules.RegistryOffers[0].Id.Should().Be("fresh-cached");
        modules.RegistryWarning.Should().Be("fresh-cached");
        modules.RegistryStamp.Should().Be(stamp1);
        modules.RegistryError.Should().BeNull();

        await modules.LoadMoreRegistryAsync();

        requests[^1].Should().Be((false, "c2"));
        modules.RegistryOffers.Select(offer => offer.Id)
            .Should().Equal("fresh-cached", "second");
        modules.RegistryWarning.Should().Be("second-page");
    }

    [Fact]
    public async Task Desktop_modules_surface_uses_typed_contracts_without_loading_module_code()
    {
        var source = new FakeModuleCatalogSource
        {
            Catalog = ModuleTestData.Catalog(
            [
                ModuleTestData.Info("sentinel-module") with
                {
                    Entry = "/sentinel/never-execute.dll",
                    Assembly = "Sentinel.Module.ShouldNotLoad",
                },
            ]),
            Registry = ModuleTestData.Registry(
                [ModuleTestData.Offer("sentinel-module", installed: true, installedVersion: "1.0.0")]),
        };
        var fixture = InProcessRuntimeFixture.Create(source);
        var attempts = new List<string>();
        Func<AssemblyLoadContext, AssemblyName, Assembly?> handler = (_, name) =>
        {
            lock (attempts)
                attempts.Add(name.Name ?? string.Empty);
            return null;
        };
        AssemblyLoadContext.Default.Resolving += handler;
        try
        {
            using var modules = new ModulesViewModel(fixture.Runtime.Api);
            await modules.LoadInstalledAsync();
            await modules.SelectModuleAsync("sentinel-module");
            await modules.LoadRegistryAsync();

            modules.InstalledModules.Should().ContainSingle()
                .Which.Assembly.Should().Be("Sentinel.Module.ShouldNotLoad");
            modules.SelectedModule!.Module.Entry.Should().Be("/sentinel/never-execute.dll");
            modules.RegistryOffers.Should().ContainSingle();
        }
        finally
        {
            AssemblyLoadContext.Default.Resolving -= handler;
        }

        attempts.Should().BeEmpty("typed module queries must not load or execute module code");
        AppDomain.CurrentDomain.GetAssemblies()
            .Should().NotContain(assembly =>
                assembly.GetName().Name == "Sentinel.Module.ShouldNotLoad");

        var referenced = typeof(ModulesViewModel).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();
        referenced.Should().NotContain(name =>
            name.StartsWith("Re.Cli", StringComparison.Ordinal)
            || name.StartsWith("Re.Modules", StringComparison.Ordinal)
            || name.StartsWith("Re.LauncherHost", StringComparison.Ordinal)
            || name.StartsWith("Re.Module.Sdk", StringComparison.Ordinal)
            || name.StartsWith("Re.Platform.Local", StringComparison.Ordinal)
            || name.StartsWith("Avalonia", StringComparison.Ordinal)
            || name.StartsWith("Spectre", StringComparison.Ordinal));
    }
}
