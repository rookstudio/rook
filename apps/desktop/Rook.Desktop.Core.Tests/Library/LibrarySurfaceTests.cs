using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LibrarySurfaceTests
{
    [Fact]
    public async Task Surfaces_are_optional_and_do_not_replace_core_rows_or_registry_availability()
    {
        var catalogSurface = new ModuleSurface(
            "library.catalog",
            "Library",
            [])
        {
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame(
                        "merged",
                        "eco:one",
                        "Merged",
                        Favorite: true,
                        Hidden: false)
                    {
                        Aliases = ["eco:two"],
                    },
                ],
                []),
        };
        var script = new ScriptedLibraryApi(
            [
                LibraryTestData.Card("eco:one", displayName: "One"),
                LibraryTestData.Card("eco:two", displayName: "Two"),
            ],
            [],
            [LibraryTestData.GameOffer("available", displayName: "Available")],
            surfaces: [catalogSurface]);
        using (var library = new LibraryViewModel(script.Api))
        {
            await library.EnsureLoadedAsync();

            script.LastOverviewQuery.Should().Be(
                new OverviewQuery(false, true) { IncludeSurfaces = true });
            library.Error.Should().BeNull();
            library.Surfaces.Should().ContainSingle(surface => surface.Catalog != null);
            library.InstalledGames.Select(row => row.GameId).Should().Equal(
                "eco:one",
                "eco:two");
            library.AvailableGames.Select(row => row.OfferId).Should().Equal("available");
        }

        var absentScript = new ScriptedLibraryApi(
            [LibraryTestData.Card("eco:one", displayName: "One")],
            [],
            [LibraryTestData.GameOffer("available", displayName: "Available")]);
        using (var absent = new LibraryViewModel(absentScript.Api))
        {
            await absent.EnsureLoadedAsync();

            absent.Error.Should().BeNull();
            absent.Surfaces.Should().BeEmpty();
            absent.InstalledGames.Select(row => row.GameId).Should().Equal("eco:one");
            absent.AvailableGames.Select(row => row.OfferId).Should().Equal("available");
        }
    }

    [Fact]
    public async Task Refresh_dynamically_replaces_surfaces_and_notifies_surface_changes()
    {
        var first = new ModuleSurface(
            "first",
            "First",
            [new SurfaceSection("main", "Main", [])]);
        var second = new ModuleSurface(
            "second",
            "Second",
            [new SurfaceSection("main", "Main", [])]);
        var third = new ModuleSurface(
            "third",
            "Third",
            [new SurfaceSection("main", "Main", [])]);
        IReadOnlyList<IReadOnlyList<ModuleSurface>> phases =
        [
            [first],
            [second, third],
            [],
        ];
        var phase = 0;
        var api = new ScriptedApplicationApi
        {
            GetOverview = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.Overview(
                    [],
                    surfaces: phases[phase]));
            },
            QueryModules = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.ModulesPage([]));
            },
            QueryModuleRegistry = (_, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(LibraryTestData.RegistryPage([]));
            },
        };
        using var library = new LibraryViewModel(api);
        var propertyNames = new List<string?>();
        var changes = 0;
        library.PropertyChanged += (_, args) => propertyNames.Add(args.PropertyName);
        library.Changed += () => changes++;

        await library.EnsureLoadedAsync();

        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(first);
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
        var changesAfterLoad = changes;
        changesAfterLoad.Should().BeGreaterThan(0);

        phase = 1;
        propertyNames.Clear();
        await library.RefreshAsync();

        library.Surfaces.Should().HaveCount(2);
        library.Surfaces[0].Should().BeSameAs(second);
        library.Surfaces[1].Should().BeSameAs(third);
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
        changes.Should().BeGreaterThan(changesAfterLoad);

        phase = 2;
        propertyNames.Clear();
        await library.RefreshAsync();

        library.Surfaces.Should().BeEmpty();
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
    }

    [Fact]
    public async Task Invalidation_keeps_last_committed_surfaces_until_reload_commits()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var refreshStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var zero = new ModuleSurface("surface-0", "Zero", []);
        var one = new ModuleSurface("surface-1", "One", []);
        rig.Api.GetOverview = async (_, ct) =>
        {
            var stamp = rig.State.CurrentStamp!.Value;
            if (phase == 1)
            {
                refreshStarted.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            IReadOnlyList<ModuleSurface> surfaces = phase == 0 ? [zero] : [one];
            return LibraryTestData.Overview(
                [],
                stamp,
                surfaces: surfaces);
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        using var library = new LibraryViewModel(rig.Api, rig.State);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(zero);
        var surfaceNotifications = 0;
        library.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(LibraryViewModel.Surfaces))
                surfaceNotifications++;
        };

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));
        try
        {
            await refreshStarted.Task.TimeoutAsync();
            library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(
                zero,
                "previous committed surfaces stay visible while invalidation reloads");
        }
        finally
        {
            release.TrySetResult();
        }

        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 1, "epoch-1"),
            because: "the invalidated library reload commits the new surface snapshot");
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(one);
        surfaceNotifications.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task EditSurfaceAsync_replaces_matching_surface_in_place_without_auto_refresh_or_fallback()
    {
        var first = new ModuleSurface(
            "surface-a",
            "A",
            [new SurfaceSection("main", "Main", [])]);
        var second = new ModuleSurface(
            "surface-b",
            "B",
            [new SurfaceSection("main", "Main", [])])
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("one", "eco:one", "One", Favorite: false, Hidden: false)],
                []),
        };
        var third = new ModuleSurface(
            "surface-c",
            "C",
            [new SurfaceSection("main", "Main", [])]);
        var edited = second with
        {
            Title = "B edited",
            Catalog = new SurfaceCatalog(
                [
                    new SurfaceGame(
                        "one",
                        "eco:one",
                        "One",
                        Favorite: true,
                        Hidden: false)
                    {
                        Aliases = ["one-alias"],
                    },
                ],
                [new SurfaceCollection("Favourites", ["one"])]),
        };
        var missingReturned = new ModuleSurface("missing-surface", "Missing", []);
        var script = new ScriptedLibraryApi(
            [],
            [],
            [],
            surfaces: [first, second, third]);
        var edits = new List<SurfaceEdit>();
        var api = ScriptedSurfaceProxy.Create(script.Api, (edit, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            edits.Add(edit);
            return Task.FromResult(
                edit.SurfaceId == missingReturned.Id ? missingReturned : edited);
        });
        using var library = new LibraryViewModel(api);
        await library.EnsureLoadedAsync();
        var overviewCalls = script.OverviewCalls;
        var moduleCalls = script.ModuleCalls;
        var registryCalls = script.RegistryCalls;
        var propertyNames = new List<string?>();
        var changed = 0;
        library.PropertyChanged += (_, args) => propertyNames.Add(args.PropertyName);
        library.Changed += () => changed++;
        var edit = new SurfaceEdit("surface-b", SurfaceEditKinds.SetFavorite)
        {
            ItemId = "eco:one",
            Value = true,
        };

        var result = await library.EditSurfaceAsync(edit);

        result.Should().BeSameAs(edited);
        edits.Should().ContainSingle().Which.Should().Be(edit);
        library.Surfaces.Select(surface => surface.Id).Should().Equal(
            "surface-a",
            "surface-b",
            "surface-c");
        library.Surfaces[0].Should().BeSameAs(first);
        library.Surfaces[1].Should().BeSameAs(edited);
        library.Surfaces[2].Should().BeSameAs(third);
        library.Surfaces[1].Catalog!.Games[0].Favorite.Should().BeTrue();
        library.Surfaces[1].Catalog!.Collections[0].Name.Should().Be("Favourites");
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
        changed.Should().Be(1);
        script.OverviewCalls.Should().Be(overviewCalls);
        script.ModuleCalls.Should().Be(moduleCalls);
        script.RegistryCalls.Should().Be(registryCalls);

        propertyNames.Clear();
        changed = 0;
        var missingEdit = new SurfaceEdit("missing-surface", SurfaceEditKinds.SetFavorite)
        {
            ItemId = "eco:one",
            Value = false,
        };

        var missingResult = await library.EditSurfaceAsync(missingEdit);

        missingResult.Should().BeSameAs(missingReturned);
        library.Surfaces.Select(surface => surface.Id).Should().Equal(
            "surface-a",
            "surface-b",
            "surface-c");
        library.Surfaces[1].Should().BeSameAs(
            edited,
            "an unknown returned surface is not appended or substituted");
        changed.Should().Be(0);
        propertyNames.Should().NotContain(nameof(LibraryViewModel.Surfaces));
    }

    [Fact]
    public async Task EditSurfaceAsync_propagates_typed_failures_and_cancellation_without_mutation()
    {
        var surface = new ModuleSurface("surface-a", "A", []);
        var script = new ScriptedLibraryApi([], [], [], surfaces: [surface]);
        var mode = "conflict";
        var calls = 0;
        CancellationTokenSource? cancelSource = null;
        var api = ScriptedSurfaceProxy.Create(script.Api, (_, ct) =>
        {
            calls++;
            if (mode == "cancel")
            {
                cancelSource!.Cancel();
                return Task.FromCanceled<ModuleSurface>(ct);
            }
            return Task.FromException<ModuleSurface>(new ApiException(new ApiError(
                "surface.conflict",
                "The surface was changed elsewhere.")));
        });
        using var library = new LibraryViewModel(api);
        await library.EnsureLoadedAsync();
        var changed = 0;
        library.Changed += () => changed++;
        var edit = new SurfaceEdit("surface-a", SurfaceEditKinds.SetFavorite)
        {
            ItemId = "entry",
            Value = true,
        };

        var conflict = await FluentActions.Awaiting(() => library.EditSurfaceAsync(edit))
            .Should().ThrowAsync<ApiException>();
        conflict.Which.Error.Code.Should().Be("surface.conflict");
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(surface);
        changed.Should().Be(0);

        mode = "cancel";
        using var cts = new CancellationTokenSource();
        cancelSource = cts;
        await FluentActions.Awaiting(() => library.EditSurfaceAsync(edit, cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        calls.Should().Be(2);
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(surface);
        changed.Should().Be(0);
    }

    [Fact]
    public async Task EditSurfaceAsync_without_capability_refuses_and_dispose_clears_surfaces()
    {
        var surface = new ModuleSurface(
            "library.catalog",
            "Library",
            [new SurfaceSection("main", "Main", [])])
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:game", "Game", Favorite: false, Hidden: false)],
                []),
        };
        var script = new ScriptedLibraryApi([], [], [], surfaces: [surface]);
        var library = new LibraryViewModel(script.Api);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(surface);

        var refusal = await FluentActions.Awaiting(() => library.EditSurfaceAsync(
                new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "entry",
                    Value = true,
                }))
            .Should().ThrowAsync<ApiException>();
        refusal.Which.Error.Code.Should().Be(ApiErrorCodes.CapabilityUnavailable);
        refusal.Which.Error.Details!["capability"].Should().Be("surfaces");
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(surface);
        var edits = 0;
        var capableScript = new ScriptedLibraryApi([], [], [], surfaces: [surface]);
        var capableApi = ScriptedSurfaceProxy.Create(capableScript.Api, (_, ct) =>
        {
            edits++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(surface);
        });
        using var capable = new LibraryViewModel(capableApi);
        await capable.EnsureLoadedAsync();
        capable.Dispose();

        capable.Surfaces.Should().BeEmpty();
        await FluentActions.Awaiting(() => capable.EditSurfaceAsync(
                new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "entry",
                    Value = true,
                }))
            .Should().ThrowAsync<ObjectDisposedException>();
        edits.Should().Be(0);
        library.Dispose();
        library.Surfaces.Should().BeEmpty();
    }

    [Fact]
    public async Task Stale_refresh_cannot_overwrite_a_successful_surface_edit()
    {
        var oldSurface = new ModuleSurface(
            "library.catalog",
            "Library",
            [new SurfaceSection("main", "Main", [])])
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:game", "Old", Favorite: false, Hidden: false)],
                []),
        };
        var editedSurface = oldSurface with
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:game", "Old", Favorite: true, Hidden: false)],
                []),
        };
        var newerSurface = oldSurface with
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:game", "Newer", Favorite: false, Hidden: false)],
                []),
        };
        var api = new ScriptedApplicationApi();
        var calls = 0;
        var refreshStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRefresh = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        api.GetOverview = async (_, ct) =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 2)
            {
                refreshStarted.TrySetResult();
                await releaseRefresh.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            IReadOnlyList<ModuleSurface> surfaces = call == 3 ? [newerSurface] : [oldSurface];
            return LibraryTestData.Overview([], surfaces: surfaces);
        };
        api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage([]));
        };
        api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage([]));
        };
        var apiWithEdit = ScriptedSurfaceProxy.Create(api, (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(editedSurface);
        });
        using var library = new LibraryViewModel(apiWithEdit);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(oldSurface);

        var refreshTask = library.RefreshAsync();
        await refreshStarted.Task.TimeoutAsync();
        var result = await library.EditSurfaceAsync(new SurfaceEdit(
            "library.catalog",
            SurfaceEditKinds.SetFavorite)
        {
            ItemId = "entry",
            Value = true,
        });
        result.Should().BeSameAs(editedSurface);
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(editedSurface);
        releaseRefresh.TrySetResult();
        await refreshTask;

        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(
            editedSurface,
            "the older in-flight overview cannot overwrite the newer authoritative edit");
        await library.RefreshAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(
            newerSurface,
            "a refresh started after the edit commits its authoritative snapshot");
    }

    [Fact]
    public async Task Surfaces_domain_event_reloads_second_client_and_preserves_user_choice()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var overviewCalls = 0;
        var zero = new ModuleSurface("surface-0", "Zero", []);
        var one = new ModuleSurface("surface-1", "One", []);
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            IReadOnlyList<ModuleSurface> surfaces = phase == 0 ? [zero] : [one];
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld", stamp: stamp)],
                stamp,
                surfaces: surfaces));
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        using var library = new LibraryViewModel(rig.Api, rig.State);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(zero);
        library.SearchText = "Rim";
        library.LibrarySearchText = "Rim";
        library.SelectGame("eco:rimworld");
        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        var propertyNames = new List<string?>();
        library.PropertyChanged += (_, args) => propertyNames.Add(args.PropertyName);
        var callsBefore = overviewCalls;

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Domain(1, "surfaces"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 1, "epoch-1")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-1",
            because: "a host surfaces domain event must reload authoritative surfaces");

        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(one);
        library.Error.Should().BeNull();
        overviewCalls.Should().Be(callsBefore + 1, "one domain event reloads once");
        library.SearchText.Should().Be("Rim");
        library.LibrarySearchText.Should().Be("Rim");
        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        library.SelectedGameId.Should().Be("eco:rimworld");
        library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
        await Task.Delay(25);
        overviewCalls.Should().Be(callsBefore + 1, "a committed reload must not refetch in a loop");
    }

    [Fact]
    public async Task Surfaces_events_keep_epoch_retirement_and_external_write_resync_refreshes()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var overviewCalls = 0;
        ModuleSurface[] phases =
        [
            new("surface-0", "Zero", []),
            new("surface-1", "One", []),
            new("surface-2", "Two", []),
            new("surface-3", "Three", []),
            new("surface-4", "Four", []),
            new("surface-5", "Five", []),
        ];
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", stamp: stamp)],
                stamp,
                surfaces: [phases[phase]]));
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        using var library = new LibraryViewModel(rig.Api, rig.State);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Id.Should().Be("surface-0");
        var callsAfterLoad = overviewCalls;

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Domain(1, "surfaces"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 1, "epoch-1")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-1",
            because: "an active epoch surfaces event must reload surfaces");
        overviewCalls.Should().Be(callsAfterLoad + 1);

        var callsBeforeEpoch = overviewCalls;
        phase = 2;
        await rig.EmitAndWaitAsync(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-1",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 2, "epoch-2")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-2",
            because: "an epoch change resync must reload surfaces in the new epoch");
        overviewCalls.Should().Be(callsBeforeEpoch + 1);

        var callsAfterEpoch = overviewCalls;
        rig.Feed.Emit(Stamps.Domain(50, "surfaces", epoch: "epoch-1"));
        await rig.EmitAndWaitAsync(Stamps.Domain(3, "content", epoch: "epoch-2"));
        library.Stamp.Should().Be(
            new StateStamp("gen-1", 2, "epoch-2"),
            "unrelated content events do not refresh the library snapshot");
        library.Surfaces.Should().ContainSingle().Which.Id.Should().Be(
            "surface-2",
            "a surfaces event from a retired epoch is ignored");
        overviewCalls.Should().Be(callsAfterEpoch);

        phase = 3;
        await rig.EmitAndWaitAsync(Stamps.Domain(4, "surfaces", epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 4, "epoch-2")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-3",
            because: "a surfaces event in the active epoch reloads again");
        overviewCalls.Should().Be(callsAfterEpoch + 1);

        var callsBeforeExternal = overviewCalls;
        phase = 4;
        await rig.EmitAndWaitAsync(Stamps.Resync(
            5,
            StateResyncReasons.ExternalWrite,
            generation: "gen-1",
            epoch: "epoch-2"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 5, "epoch-2")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-4",
            because: "a CLI external-write resync must refresh surfaces through existing resync handling");
        overviewCalls.Should().Be(callsBeforeExternal + 1);

        var callsBeforeNewEpoch = overviewCalls;
        phase = 5;
        await rig.EmitAndWaitAsync(Stamps.Domain(6, "surfaces", epoch: "epoch-3"));
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 6, "epoch-3")
                && library.Surfaces.Count == 1
                && library.Surfaces[0].Id == "surface-5",
            because: "a surfaces domain event carrying a new epoch must reload in that epoch");
        overviewCalls.Should().Be(
            callsBeforeNewEpoch + 1,
            "the epoch domain reload must not be repeated by the following stamp notification");
    }

    [Fact]
    public async Task Own_surface_edit_echo_event_keeps_edit_and_does_not_refetch_loop()
    {
        await using var rig = await StateRig.CreateAsync();
        var overviewCalls = 0;
        var oldSurface = new ModuleSurface(
            "library.catalog",
            "Library",
            [])
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:rimworld", "RimWorld", Favorite: false, Hidden: false)],
                []),
        };
        var editedSurface = oldSurface with
        {
            Catalog = new SurfaceCatalog(
                [new SurfaceGame("entry", "eco:rimworld", "RimWorld", Favorite: true, Hidden: false)],
                []),
        };
        IReadOnlyList<ModuleSurface> currentSurfaces = [oldSurface];
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:rimworld", displayName: "RimWorld", stamp: stamp)],
                stamp,
                surfaces: currentSurfaces));
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [],
                stamp: rig.State.CurrentStamp));
        };
        var editApi = ScriptedSurfaceProxy.Create(rig.Api, async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            currentSurfaces = [editedSurface];
            rig.Feed.Emit(Stamps.Domain(1, "surfaces"));
            await Task.Yield();
            return editedSurface;
        });
        using var library = new LibraryViewModel(editApi, rig.State);
        await library.EnsureLoadedAsync();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(oldSurface);
        library.SearchText = "Rim";
        library.SelectGame("eco:rimworld");
        var propertyNames = new List<string?>();
        library.PropertyChanged += (_, args) => propertyNames.Add(args.PropertyName);
        var callsAfterLoad = overviewCalls;

        var result = await library.EditSurfaceAsync(new SurfaceEdit(
            "library.catalog",
            SurfaceEditKinds.SetFavorite)
        {
            ItemId = "entry",
            Value = true,
        });
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 1, "epoch-1")
                && overviewCalls >= callsAfterLoad + 1,
            because: "the host echoes a surfaces domain event after an accepted edit");
        await Task.Delay(25);

        result.Should().BeSameAs(editedSurface);
        library.Surfaces.Should().ContainSingle().Which.Catalog!.Games[0].Favorite.Should()
            .BeTrue("the local edit must survive the echoed authoritative reload");
        library.SearchText.Should().Be("Rim");
        library.SelectedRowKey.Should().Be("game:eco:rimworld");
        library.InstalledGames.Should().ContainSingle(row => row.GameId == "eco:rimworld");
        overviewCalls.Should().Be(
            callsAfterLoad + 1,
            "the edit echo reloads once and must not loop");
        propertyNames.Should().Contain(nameof(LibraryViewModel.Surfaces));
    }
}
