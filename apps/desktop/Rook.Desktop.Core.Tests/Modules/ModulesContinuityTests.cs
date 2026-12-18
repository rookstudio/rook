using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.Modules;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.Modules;

public sealed class ModulesContinuityTests
{
    [Fact]
    public async Task Stale_epoch_detail_is_rejected_and_not_cached_until_new_epoch_detail_arrives()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await state.StartAsync();
        var detailEpoch = "epoch-1";
        var detailCalls = 0;
        api.GetModule = (moduleId, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref detailCalls);
            var stamp = state.CurrentStamp!.Value;
            return Task.FromResult(ModuleTestData.Detail(
                ModuleTestData.Info(moduleId),
                stamp.CatalogGeneration,
                stamp.Revision,
                daemonEpoch: detailEpoch));
        };
        using var modules = new ModulesViewModel(api, state);

        await modules.SelectModuleAsync("module-a");
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 0, "epoch-1"));

        state.ObserveSnapshot(new StateCursor(1, "gen-1", "epoch-2")).Should().BeTrue();
        await AsyncWait.UntilAsync(
            () => modules.DetailError is not null,
            because: "the automatic epoch reload receives only stale-epoch detail responses");
        modules.DetailError!.Code.Should().Be(DesktopErrorCodes.StateStale);
        modules.SelectedModule.Should().BeNull();
        modules.SelectedModuleStamp.Should().BeNull();
        detailCalls.Should().BeGreaterThanOrEqualTo(4, "the shared load retries stale epoch details");

        detailEpoch = "epoch-2";
        await modules.SelectModuleAsync("module-a");
        modules.DetailError.Should().BeNull();
        modules.SelectedModule.Should().NotBeNull();
        modules.SelectedModuleStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-2"));
    }
}
