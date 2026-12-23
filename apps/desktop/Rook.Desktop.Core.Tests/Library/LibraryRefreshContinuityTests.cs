using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Library;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Library;

public sealed class LibraryRefreshContinuityTests
{
    [Fact]
    public async Task External_write_retains_games_until_the_new_launch_identity_is_ready()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Api.GetOverview = async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (phase == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            var stamp = rig.State.CurrentStamp!.Value;
            return LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "Atlas", stamp: stamp) with
                    { SelectedAccountId = phase == 0 ? "first" : "second" }],
                stamp);
        };
        rig.Api.QueryModules = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.ModulesPage(
                [LibraryTestData.Module("test")],
                stamp: rig.State.CurrentStamp));
        };
        rig.Api.QueryModuleRegistry = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(LibraryTestData.RegistryPage(
                [
                    LibraryTestData.GameOffer(
                        "test",
                        installed: true,
                        installedVersion: "0.1.0"),
                ],
                stamp: rig.State.CurrentStamp));
        };
        using var library = new LibraryViewModel(rig.Api, rig.State);
        await library.EnsureLoadedAsync();
        var installed = library.InstalledGames;
        var allRows = library.AllRows;
        var row = installed.Should().ContainSingle().Which;
        var oldStamp = new StateStamp("gen-1", 0, "epoch-1");
        library.Stamp.Should().Be(oldStamp);

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Resync(
            1,
            StateResyncReasons.ExternalWrite,
            generation: "gen-1",
            epoch: "epoch-1"));
        await started.Task.TimeoutAsync();

        library.HasLoaded.Should().BeTrue("a background reload keeps the committed snapshot");
        library.IsLoading.Should().BeTrue();
        library.IsRefreshing.Should().BeTrue();
        library.Stamp.Should().Be(oldStamp);
        library.InstalledGames.Should().BeSameAs(installed);
        library.AllRows.Should().BeSameAs(allRows);
        library.InstalledGames[0].Should().BeSameAs(row);

        release.TrySetResult();
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 1, "epoch-1"),
            because: "the resynced snapshot commits with the advanced revision");
        library.Error.Should().BeNull();
        library.HasLoaded.Should().BeTrue();
        library.IsRefreshing.Should().BeFalse();
        library.InstalledGames.Should().ContainSingle().Which.Game!.SelectedAccountId.Should().Be("second");
        var committed = library.InstalledGames;

        var changes = 0;
        library.Changed += () => changes++;
        await rig.EmitAndWaitAsync(Stamps.Domain(2, "content"));

        changes.Should().Be(0, "an unrelated state event does not notify the library");
        library.Stamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        library.InstalledGames.Should().BeSameAs(committed);
    }

    [Fact]
    public async Task Catalog_generation_change_clears_rows_and_retains_surfaces_until_reload_commits()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var zero = new ModuleSurface("surface-0", "Zero", []);
        var one = new ModuleSurface("surface-1", "One", []);
        rig.Api.GetOverview = async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (phase == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            var stamp = rig.State.CurrentStamp!.Value;
            return LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "Atlas", stamp: stamp)],
                stamp,
                surfaces: phase == 0 ? [zero] : [one]);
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

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2"));
        await started.Task.TimeoutAsync();

        library.HasLoaded.Should().BeFalse(
            "catalog generation changes drop stale game rows before the reload commits");
        library.AllRows.Should().BeEmpty();
        library.InstalledGames.Should().BeEmpty();
        library.IsLoading.Should().BeTrue();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(
            zero,
            "the previous committed surfaces stay visible while invalidation reloads");

        release.TrySetResult();
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-2", 1, "epoch-1"),
            because: "the new catalog generation reload commits");
        library.HasLoaded.Should().BeTrue();
        library.InstalledGames.Should().ContainSingle();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(one);
    }

    [Fact]
    public async Task Epoch_change_clears_rows_and_surfaces_before_reload_commits()
    {
        await using var rig = await StateRig.CreateAsync();
        var phase = 0;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var zero = new ModuleSurface("surface-0", "Zero", []);
        var one = new ModuleSurface("surface-1", "One", []);
        rig.Api.GetOverview = async (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (phase == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            var stamp = rig.State.CurrentStamp!.Value;
            return LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "Atlas", stamp: stamp)],
                stamp,
                surfaces: phase == 0 ? [zero] : [one]);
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

        phase = 1;
        await rig.EmitAndWaitAsync(Stamps.Resync(
            1,
            StateResyncReasons.EpochChanged,
            generation: "gen-1",
            epoch: "epoch-2"));
        await started.Task.TimeoutAsync();

        library.HasLoaded.Should().BeFalse("a new daemon epoch must not retain old rows");
        library.AllRows.Should().BeEmpty();
        library.InstalledGames.Should().BeEmpty();
        library.Surfaces.Should().BeEmpty("a new daemon epoch must not retain old surfaces");
        library.IsLoading.Should().BeTrue();
        library.IsRefreshing.Should().BeFalse();

        release.TrySetResult();
        await AsyncWait.UntilAsync(
            () => library.Stamp == new StateStamp("gen-1", 1, "epoch-2"),
            because: "the reload commits in the new daemon epoch");
        library.HasLoaded.Should().BeTrue();
        library.InstalledGames.Should().ContainSingle();
        library.Surfaces.Should().ContainSingle().Which.Should().BeSameAs(one);
    }

    [Fact]
    public async Task State_watch_stop_clears_snapshot_without_retaining_stale_games()
    {
        await using var rig = await StateRig.CreateAsync();
        var overviewCalls = 0;
        rig.Api.GetOverview = (_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref overviewCalls);
            var stamp = rig.State.CurrentStamp!.Value;
            return Task.FromResult(LibraryTestData.Overview(
                [LibraryTestData.Card("eco:test", displayName: "Atlas", stamp: stamp)],
                stamp,
                surfaces: [new ModuleSurface("surface-0", "Zero", [])]));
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
        library.HasLoaded.Should().BeTrue();
        library.InstalledGames.Should().ContainSingle();

        await rig.State.StopAsync();

        library.HasLoaded.Should().BeFalse();
        library.IsLoading.Should().BeFalse();
        library.AllRows.Should().BeEmpty();
        library.InstalledGames.Should().BeEmpty();
        library.Surfaces.Should().BeEmpty();
        library.Error.Should().BeNull();
        overviewCalls.Should().Be(1, "a disconnected library does not start a stale reload");
    }
}
