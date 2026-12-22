using System.Reflection;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Errors;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LibraryStateAndLifecycleTests
{
    private static int CountStateSubscribers(ApplicationStateCoordinator state)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        return typeof(ApplicationStateCoordinator)
            .GetFields(flags)
            .Where(field => typeof(Delegate).IsAssignableFrom(field.FieldType))
            .Sum(field => ((Delegate?)field.GetValue(state))?.GetInvocationList().Length ?? 0);
    }

    [Fact]
    public async Task State_catalog_resync_epoch_and_domain_events_reload_and_preserve_selection()
    {
        await using var rig = await StateRig.CreateAsync();
        var overviewCalls = 0;
        var moduleCalls = 0;
        var registryCalls = 0;
        var registryRefreshes = new List<bool>();
        var moduleIncludeHealth = new List<bool>();
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.Overview(
                [
                    LibraryTestData.Card(
                        "eco:rimworld",
                        displayName: $"RimWorld v{stamp.Revision}",
                        stamp: stamp),
                ],
                stamp));
        };
        rig.Api.QueryModules = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref moduleCalls);
            moduleIncludeHealth.Add(query.IncludeHealth);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.ModulesPage(
                [LibraryTestData.Module("rimworld", version: $"mod-{stamp.Revision}")],
                null,
                stamp));
        };
        rig.Api.QueryModuleRegistry = (query, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref registryCalls);
            registryRefreshes.Add(query.Refresh);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.RegistryPage(
                [
                    LibraryTestData.GameOffer(
                        "rimworld",
                        installed: true,
                        installedVersion: $"mod-{stamp.Revision}",
                        updateAvailable: stamp.Revision >= 1,
                        displayName: $"RimWorld Offer v{stamp.Revision}",
                        triggers: ["app-installed:steam"]),
                ],
                null,
                stamp));
        };
        var source = new MutableTriggerSource();
        source.Triggers.Add("app-installed:steam");
        using var library = new LibraryViewModel(rig.Api, rig.State, source);
        library.SelectGame("eco:rimworld");

        await library.EnsureLoadedAsync();

        library.Error.Should().BeNull();
        library.Stamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        library.InstalledGames.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("RimWorld v0");
        library.InstalledGames[0].UpdateAvailable.Should().BeFalse();
        library.InstalledGames[0].Offer!.InstalledVersion.Should().Be("mod-0");
        library.InstalledGames[0].Suggested.Should().BeTrue();
        overviewCalls.Should().Be(1);
        moduleCalls.Should().Be(1);
        registryCalls.Should().Be(1);

        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 1, "epoch-1"),
            because: "a catalog change must reload the library snapshot");

        library.Error.Should().BeNull();
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        library.InstalledGames[0].Game!.DisplayName.Should().Be("RimWorld v1");
        library.InstalledGames[0].Offer!.InstalledVersion.Should().Be("mod-1");
        library.InstalledGames[0].UpdateAvailable.Should().BeTrue();
        library.ObservedAt.Should().Be(WorkspaceTestData.At);

        await rig.EmitAndWaitAsync(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 2, "epoch-2"),
            because: "a daemon epoch resync must reload the library with the new epoch");

        library.Error.Should().BeNull();
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.InstalledGames[0].Game!.DisplayName.Should().Be("RimWorld v2");
        library.InstalledGames[0].Offer!.InstalledVersion.Should().Be("mod-2");

        await rig.EmitAndWaitAsync(Stamps.Domain(3, "games", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 3, "epoch-2"),
            because: "a matching games domain event must reload the library");

        library.SelectedGameId.Should().Be("eco:rimworld");
        library.InstalledGames[0].Game!.DisplayName.Should().Be("RimWorld v3");

        await rig.EmitAndWaitAsync(Stamps.Domain(4, "modules", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 4, "epoch-2"),
            because: "a matching modules domain event must reload the library");

        library.SelectedGameId.Should().Be("eco:rimworld");
        library.InstalledGames[0].Game!.DisplayName.Should().Be("RimWorld v4");

        var callsBeforeUnrelated = (overviewCalls, moduleCalls, registryCalls);
        await rig.EmitAndWaitAsync(Stamps.Domain(5, "content", epoch: "epoch-2"));
        await Task.Yield();

        (overviewCalls, moduleCalls, registryCalls).Should().Be(callsBeforeUnrelated);
        library.Stamp.Should().Be(new StateStamp("gen-2", 4, "epoch-2"));
        library.SelectedGameId.Should().Be("eco:rimworld");

        await rig.EmitAndWaitAsync(Stamps.Domain(6, "games", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 6, "epoch-2"),
            because: "a later matching domain event must reload again");

        (overviewCalls, moduleCalls, registryCalls).Should().NotBe(callsBeforeUnrelated);
        registryRefreshes.Should().NotBeEmpty();
        registryRefreshes.Should().OnlyContain(refresh => !refresh);
        moduleIncludeHealth.Should().NotBeEmpty();
        moduleIncludeHealth.Should().OnlyContain(includeHealth => !includeHealth);
    }

    [Fact]
    public async Task EnsureLoaded_is_single_flight_and_cancels_the_shared_load_for_all_callers()
    {
        var api = new ScriptedApplicationApi();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var apiCanceled = false;
        api.GetOverview = async (_, ct) =>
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
                    apiCanceled = true;
                    throw;
                }
            }
            ct.ThrowIfCancellationRequested();
            return LibraryTestData.Overview([LibraryTestData.Card("eco:test")]);
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        using var library = new LibraryViewModel(api);
        using var cts = new CancellationTokenSource();

        var first = library.EnsureLoadedAsync(cts.Token);
        await started.Task.TimeoutAsync();
        var joined = library.EnsureLoadedAsync();
        library.IsLoading.Should().BeTrue();

        cts.Cancel();
        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => joined).Should().ThrowAsync<OperationCanceledException>();

        apiCanceled.Should().BeTrue("the initiating caller cancels the host request");
        calls.Should().Be(1, "the concurrent caller joined the shared load");
        library.IsLoading.Should().BeFalse();
        library.HasLoaded.Should().BeFalse();
        library.Error.Should().BeNull();
        library.AllRows.Should().BeEmpty();

        await library.EnsureLoadedAsync();

        calls.Should().Be(2);
        library.HasLoaded.Should().BeTrue();
        library.Error.Should().BeNull();
        library.Rows.Select(row => row.Key).Should().Equal("game:eco:test");
    }

    [Fact]
    public async Task Refresh_cancellation_propagates_and_a_newer_refresh_supersedes_the_older_one()
    {
        var api = new ScriptedApplicationApi();
        var overviewCalls = 0;
        var started2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started4 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetOverview = async (_, ct) =>
        {
            var call = Interlocked.Increment(ref overviewCalls);
            switch (call)
            {
                case 1:
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Initial")]);
                case 2:
                    started2.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        canceled2.TrySetResult();
                        throw;
                    }
                    throw new InvalidOperationException("unreachable");
                case 3:
                    started3.TrySetResult();
                    try
                    {
                        await release3.Task.WaitAsync(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Older")]);
                case 4:
                    started4.TrySetResult();
                    return LibraryTestData.Overview(
                        [LibraryTestData.Card("eco:test", displayName: "Newer")]);
                default:
                    throw new InvalidOperationException("unexpected overview request");
            }
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        using var library = new LibraryViewModel(api);
        await library.EnsureLoadedAsync();

        using var cts = new CancellationTokenSource();
        var canceledRefresh = library.RefreshAsync(cts.Token);
        await started2.Task.TimeoutAsync();
        library.IsLoading.Should().BeTrue();
        cts.Cancel();
        await FluentActions.Awaiting(() => canceledRefresh)
            .Should().ThrowAsync<OperationCanceledException>();
        await canceled2.Task.TimeoutAsync();

        library.IsLoading.Should().BeFalse();
        library.IsRefreshing.Should().BeFalse();
        library.HasLoaded.Should().BeTrue();
        library.Error.Should().BeNull();
        library.Rows[0].Game!.DisplayName.Should().Be("Initial");

        var olderRefresh = library.RefreshAsync();
        await started3.Task.TimeoutAsync();
        var newerRefresh = library.RefreshAsync();
        await started4.Task.TimeoutAsync();
        await newerRefresh.TimeoutAsync();
        await olderRefresh.TimeoutAsync();

        library.IsLoading.Should().BeFalse();
        library.Error.Should().BeNull();
        library.HasLoaded.Should().BeTrue();
        library.Rows.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("Newer");
        overviewCalls.Should().Be(4);
    }

    [Fact]
    public async Task Dispose_cancels_inflight_load_and_rejects_further_use()
    {
        var api = new ScriptedApplicationApi();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetOverview = async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            catch (OperationCanceledException)
            {
                canceled.TrySetResult();
                throw;
            }
            throw new InvalidOperationException("unreachable");
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        var library = new LibraryViewModel(api);
        var load = library.EnsureLoadedAsync();
        await started.Task.TimeoutAsync();
        library.IsLoading.Should().BeTrue();

        library.Dispose();
        library.Dispose();

        await canceled.Task.TimeoutAsync();
        await FluentActions.Awaiting(() => load)
            .Should().ThrowAsync<OperationCanceledException>();
        library.IsLoading.Should().BeFalse();
        library.HasLoaded.Should().BeFalse();
        library.Error.Should().BeNull();
        library.AllRows.Should().BeEmpty();

        await FluentActions.Awaiting(() => library.EnsureLoadedAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
        await FluentActions.Awaiting(() => library.RefreshAsync())
            .Should().ThrowAsync<ObjectDisposedException>();
        FluentActions.Invoking(() => library.RefreshTriggers())
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.SelectGame("eco:test"))
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.SelectOffer("test"))
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.SelectRow(null))
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.SearchText = "test")
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.RequestInstall("offer:test"))
            .Should().Throw<ObjectDisposedException>();
        FluentActions.Invoking(() => library.RequestInstallSelected())
            .Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task Dispose_unsubscribes_state_events()
    {
        await using var rig = await StateRig.CreateAsync();
        var baseline = CountStateSubscribers(rig.State);
        var library = new LibraryViewModel(rig.Api, rig.State);

        CountStateSubscribers(rig.State).Should().BeGreaterThan(baseline);

        library.Dispose();

        CountStateSubscribers(rig.State).Should().Be(baseline);
    }

    [Fact]
    public async Task Empty_missing_capability_refusals_and_refresh_failure_are_explicit()
    {
        var emptyScript = new ScriptedLibraryApi([], [], []);
        using (var empty = new LibraryViewModel(emptyScript.Api))
        {
            await empty.EnsureLoadedAsync();

            empty.HasLoaded.Should().BeTrue();
            empty.IsEmpty.Should().BeTrue();
            empty.HasNoMatches.Should().BeFalse();
            empty.Error.Should().BeNull();
            empty.AllRows.Should().BeEmpty();
            empty.InstalledGames.Should().BeEmpty();
            empty.AvailableGames.Should().BeEmpty();
            emptyScript.OverviewCalls.Should().Be(1);
            emptyScript.RegistryCalls.Should().Be(1);
            emptyScript.ModuleCalls.Should().Be(
                0,
                "module inventory is not read when neither installed cards nor game offers exist");
        }

        var fixture = InProcessRuntimeFixture.Create();
        using (var missing = new LibraryViewModel(fixture.Runtime.Api))
        {
            await missing.EnsureLoadedAsync();

            missing.HasLoaded.Should().BeFalse();
            missing.IsEmpty.Should().BeFalse();
            missing.Error.Should().NotBeNull();
            missing.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
            missing.Error.Details["capability"].Should().Be("modules");
            missing.Error.SuggestedActions.Select(action => action.Kind)
                .Should().Contain(PresentedActionKinds.OpenDiagnostics);
            missing.AllRows.Should().BeEmpty();
        }

        var moduleUnavailableApi = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview([]));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage(
                    [LibraryTestData.GameOffer("hytale")]));
            },
            QueryModules = (_, _) => Task.FromException<ModulesPage>(
                new ApiException(new ApiError(
                    ApiErrorCodes.CapabilityUnavailable,
                    "No module inventory API.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["capability"] = "modules",
                    }))),
        };
        using (var missingModules = new LibraryViewModel(moduleUnavailableApi))
        {
            await missingModules.EnsureLoadedAsync();

            missingModules.Error!.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
            missingModules.Error.Details["capability"].Should().Be("modules");
            missingModules.HasLoaded.Should().BeFalse();
            missingModules.AllRows.Should().BeEmpty();
        }

        var registryRefusal = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:test", displayName: "Test Game")]));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage(
                    [LibraryTestData.Module("test", version: "1.2.3")]));
            },
            QueryModuleRegistry = (_, _) => Task.FromException<ModuleRegistryPage>(
                new ApiException(new ApiError(
                    ModuleErrorCodes.RegistryUnavailable,
                    "The signed registry could not be verified."))),
        };
        using (var refused = new LibraryViewModel(registryRefusal))
        {
            await refused.EnsureLoadedAsync();

            refused.HasLoaded.Should().BeTrue();
            refused.Error.Should().BeNull();
            refused.RegistryError!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
            refused.RegistryError.SuggestedActions.Select(action => action.Kind)
                .Should().Equal(PresentedActionKinds.Retry);
            refused.Stamp.Should().Be(LibraryTestData.DefaultStamp);
            refused.RegistrySource.Should().BeNull();
            refused.RegistryName.Should().BeNull();
            refused.RegistryWarning.Should().BeNull();
            refused.RegistryStale.Should().BeFalse();
            refused.RegistrySources.Should().BeEmpty();
            refused.RegistryHiddenForPlatform.Should().Be(0);
            refused.AvailableGames.Should().BeEmpty();
            refused.IsAvailableEmpty.Should().BeFalse();
            refused.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:test");
            refused.InstalledGames[0].Module!.Version.Should().Be("1.2.3");
            refused.InstalledGames[0].Offer.Should().BeNull();
            refused.AllRows.Select(row => row.Key).Should().Equal("game:eco:test");
        }

        var refreshCalls = 0;
        var refreshApi = new ScriptedApplicationApi();
        refreshApi.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test")]));
        };
        refreshApi.QueryModuleRegistry = (_, _) =>
        {
            if (Interlocked.Increment(ref refreshCalls) == 2)
            {
                return Task.FromException<ModuleRegistryPage>(
                    new ApiException(new ApiError(
                        ModuleErrorCodes.RegistryUnavailable,
                        "registry refresh failed")));
            }
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        refreshApi.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        using (var refreshing = new LibraryViewModel(refreshApi))
        {
            await refreshing.EnsureLoadedAsync();
            refreshing.Error.Should().BeNull();
            refreshing.RegistryError.Should().BeNull();
            refreshing.Rows.Select(row => row.Key).Should().Equal("game:eco:test");
            refreshing.RegistrySource.Should().NotBeNull();

            await refreshing.RefreshAsync();

            refreshing.Error.Should().BeNull();
            refreshing.RegistryError!.Code.Should().Be(ModuleErrorCodes.RegistryUnavailable);
            refreshing.RegistryError.SuggestedActions.Select(action => action.Kind)
                .Should().Equal(PresentedActionKinds.Retry);
            refreshing.HasLoaded.Should().BeTrue();
            refreshing.IsLoading.Should().BeFalse();
            refreshing.IsRefreshing.Should().BeFalse();
            refreshing.Stamp.Should().Be(LibraryTestData.DefaultStamp);
            refreshing.Rows.Select(row => row.Key).Should().Equal("game:eco:test");
            refreshing.RegistrySource.Should().BeNull();

            await refreshing.RefreshAsync();

            refreshing.Error.Should().BeNull();
            refreshing.RegistryError.Should().BeNull();
            refreshing.HasLoaded.Should().BeTrue();
            refreshing.Rows.Select(row => row.Key).Should().Equal("game:eco:test");
            refreshing.RegistrySource.Should().NotBeNull();
            refreshCalls.Should().Be(3);
        }
    }

    [Fact]
    public async Task Mixed_source_stamps_retry_bounded_and_present_stale_error_until_consistent()
    {
        var firstStamp = new StateStamp("gen-1", 1, "epoch-1");
        var secondStamp = new StateStamp("gen-1", 0, "epoch-1");
        var api = new ScriptedApplicationApi();
        var overviewCalls = 0;
        var moduleCalls = 0;
        var registryCalls = 0;
        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            return Task.FromResult(LibraryTestData.Overview([], firstStamp));
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref registryCalls);
            return Task.FromResult(LibraryTestData.RegistryPage(
                [LibraryTestData.GameOffer("hytale")],
                null,
                secondStamp));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref moduleCalls);
            return Task.FromResult(LibraryTestData.ModulesPage([], null, secondStamp));
        };
        using var library = new LibraryViewModel(api);

        await library.EnsureLoadedAsync();

        library.HasLoaded.Should().BeFalse();
        library.Error.Should().NotBeNull();
        library.Error!.Code.Should().Be(ApiErrorCodes.StaleCursor);
        library.Error.SuggestedActions.Select(action => action.Kind)
            .Should().Contain(PresentedActionKinds.ResetPagination);
        library.AllRows.Should().BeEmpty();
        overviewCalls.Should().Be(3);
        registryCalls.Should().Be(3);
        moduleCalls.Should().Be(3);

        api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.Overview([], secondStamp));
        };
        await library.EnsureLoadedAsync();

        library.HasLoaded.Should().BeTrue();
        library.Error.Should().BeNull();
        library.Stamp.Should().Be(secondStamp);
        library.AvailableGames.Select(row => row.OfferId).Should().Equal("hytale");
    }

    [Fact]
    public async Task Default_page_size_and_bounds_are_validated()
    {
        var api = new ScriptedApplicationApi();
        FluentActions.Invoking(() => new LibraryViewModel(api, pageSize: 0))
            .Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new LibraryViewModel(api, pageSize: 201))
            .Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new LibraryViewModel(api, maxPages: 0))
            .Should().Throw<ArgumentOutOfRangeException>();

        var script = new ScriptedLibraryApi(
            [],
            [],
            [LibraryTestData.GameOffer("default-offer")]);
        using var library = new LibraryViewModel(script.Api);
        await library.EnsureLoadedAsync();
        script.LastModulesQuery!.Page!.Limit.Should().Be(50);
        script.LastRegistryQuery!.Page!.Limit.Should().Be(50);
    }

    [Fact]
    public async Task State_event_during_inflight_initial_load_never_commits_stale_snapshot()
    {
        await using var rig = await StateRig.CreateAsync();
        var oldStamp = new StateStamp("gen-1", 0, "epoch-1");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overviewGate = new TaskCompletionSource<OverviewSnapshot>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var overviewCalls = 0;
        var registryCalls = 0;
        var moduleCalls = 0;
        rig.Api.GetOverview = async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref overviewCalls) == 1)
            {
                started.TrySetResult();
                return await overviewGate.Task.ConfigureAwait(false);
            }
            var stamp = rig.State.CurrentStamp!.Value;
            return LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "fresh", stamp: stamp)],
                stamp);
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref registryCalls);
            var stamp = call == 1 ? oldStamp : rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.RegistryPage([], null, stamp));
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var call = Interlocked.Increment(ref moduleCalls);
            var stamp = call == 1 ? oldStamp : rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.ModulesPage([], null, stamp));
        };
        using var library = new LibraryViewModel(rig.Api, rig.State);
        var gate = typeof(LibraryViewModel)
            .GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(library)!;
        var cache = (QueryCache)typeof(LibraryViewModel)
            .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(library)!;

        var load = library.EnsureLoadedAsync();
        await started.Task.TimeoutAsync();
        Monitor.Enter(gate);
        try
        {
            overviewGate.TrySetResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "stale", stamp: oldStamp)],
                oldStamp));
            SpinWait.SpinUntil(() => cache.Count == 1, TimeSpan.FromSeconds(5))
                .Should().BeTrue("the initial load result must be ready before the state event");
            rig.State.ObserveSnapshot(new StateCursor(1, "gen-2", "epoch-1"))
                .Should().BeTrue();
        }
        finally
        {
            Monitor.Exit(gate);
        }

        await load.TimeoutAsync();
        await AsyncWait.UntilAsync(
            () => library.HasLoaded && library.Stamp == new StateStamp("gen-2", 1, "epoch-1"),
            because: "the invalidated initial load must not commit stale data and a fresh load must run");
        library.Error.Should().BeNull();
        library.InstalledGames.Should().ContainSingle()
            .Which.Game!.DisplayName.Should().Be("fresh");
        overviewCalls.Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Failed_initial_load_reloads_after_catalog_and_matching_domain_invalidation()
    {
        async Task VerifyAsync(
            StateRig rig,
            Func<Task<StateStamp>> emit,
            StateStamp expected)
        {
            var fail = 1;
            var overviewCalls = 0;
            rig.Api.GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref overviewCalls);
                if (Volatile.Read(ref fail) == 1)
                {
                    return Task.FromException<OverviewSnapshot>(
                        new ApiException(new ApiError(
                            ModuleErrorCodes.CatalogUnavailable,
                            "catalog unavailable")));
                }
                var stamp = rig.State.CurrentStamp!.Value;
                return Task.FromResult(LibraryTestData.Overview(
                    [LibraryTestData.Card("eco:test", displayName: $"v{stamp.Revision}", stamp: stamp)],
                    stamp));
            };
            rig.Api.QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var stamp = rig.State.CurrentStamp!.Value;
                return Task.FromResult(LibraryTestData.RegistryPage([], null, stamp));
            };
            rig.Api.QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var stamp = rig.State.CurrentStamp!.Value;
                return Task.FromResult(LibraryTestData.ModulesPage([], null, stamp));
            };
            using var library = new LibraryViewModel(rig.Api, rig.State);

            await library.EnsureLoadedAsync();

            library.HasLoaded.Should().BeFalse();
            library.Error.Should().NotBeNull();
            library.Error!.Code.Should().Be(ModuleErrorCodes.CatalogUnavailable);
            library.AllRows.Should().BeEmpty();

            Volatile.Write(ref fail, 0);
            await emit();

            await AsyncWait.UntilAsync(
                () => library.HasLoaded && library.Stamp == expected && library.Error is null,
                because: "a failed initial load must reload after state invalidation clears its error");
            library.Rows.Should().ContainSingle()
                .Which.Game!.DisplayName.Should().Be($"v{expected.Revision}");
            overviewCalls.Should().BeGreaterThanOrEqualTo(2);
        }

        await using (var catalogRig = await StateRig.CreateAsync())
        {
            await VerifyAsync(
                catalogRig,
                () => catalogRig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2")),
                new StateStamp("gen-2", 1, "epoch-1"));
        }
        await using (var domainRig = await StateRig.CreateAsync())
        {
            await VerifyAsync(
                domainRig,
                () => domainRig.EmitAndWaitAsync(Stamps.Domain(1, "games")),
                new StateStamp("gen-1", 1, "epoch-1"));
        }
    }

    [Fact]
    public async Task Dispose_race_with_api_completion_cancels_waiter_instead_of_success()
    {
        var api = new ScriptedApplicationApi();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetOverview = (_, ct) =>
        {
            var completion = new TaskCompletionSource<OverviewSnapshot>();
            ct.Register(() => completion.TrySetResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test")])));
            started.TrySetResult();
            return completion.Task;
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        var library = new LibraryViewModel(api);
        var load = library.EnsureLoadedAsync();
        await started.Task.TimeoutAsync();

        library.Dispose();

        await FluentActions.Awaiting(() => load).Should().ThrowAsync<OperationCanceledException>();
        library.HasLoaded.Should().BeFalse();
        library.AllRows.Should().BeEmpty();
        library.Error.Should().BeNull();
    }
}
