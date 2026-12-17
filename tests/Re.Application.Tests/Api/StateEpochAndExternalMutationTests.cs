using FluentAssertions;
using Re.Accounts;
using Re.Application.Api;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Tests.Api;

public sealed class StateEpochAndExternalMutationTests
{
    private static ApplicationApiDependencies Deps(Action<ApplicationApiDependencies>? configure = null)
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ApiFakeGame(ApiFixtures.Status()));
        var deps = new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Settings = new ApiFakeSettings(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
        configure?.Invoke(deps);
        return deps;
    }

    [Fact]
    public async Task State_hub_reports_epoch_changes_as_resync_for_old_cursors()
    {
        var first = new StateHub("gen-1", "digest-1", "permissive", "4", daemonEpoch: "epoch-1");
        var second = new StateHub("gen-1", "digest-1", "permissive", "4", daemonEpoch: "epoch-2");
        first.DaemonEpoch.Should().Be("epoch-1");
        second.DaemonEpoch.Should().Be("epoch-2");
        var cursor = new StateCursor(0, "gen-1", first.DaemonEpoch);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = second.WatchAsync(cursor, null, cts.Token)
            .GetAsyncEnumerator();
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var resync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.EpochChanged);
        resync.DaemonEpoch.Should().Be("epoch-2");
        resync.CatalogGeneration.Should().Be("gen-1");
        resync.Revision.Should().Be(0);
    }

    [Fact]
    public async Task External_mutation_publishes_state_external_write_resync_and_new_snapshot_revision()
    {
        long durableRevision = 1;
        var hub = new StateHub(
            "gen-1", "digest-1", "permissive", "4",
            daemonEpoch: "epoch-1",
            externalRevision: () => durableRevision);
        var initial = hub.Snapshot();
        initial.Revision.Should().Be(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = hub
            .WatchAsync(new StateCursor(
                initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch), null, cts.Token)
            .GetAsyncEnumerator();

        durableRevision = 2;
        hub.ObserveExternalMutation().Should().BeTrue();
        hub.ObserveExternalMutation().Should().BeFalse("the durable revision has not moved again");
        (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        var resync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.ExternalWrite);
        resync.Revision.Should().Be(1);
        resync.CatalogGeneration.Should().Be("gen-1");
        resync.DaemonEpoch.Should().Be("epoch-1");
        hub.Snapshot().Revision.Should().Be(1);

        durableRevision = 3;
        var snapshot = hub.Snapshot();
        snapshot.Revision.Should().Be(2);
        await using var late = hub.WatchAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();
        var seen = new List<StateEvent>();
        while (await late.MoveNextAsync())
        {
            seen.Add(late.Current);
            if (late.Current is ResyncRequiredEvent)
                break;
        }
        seen.OfType<ResyncRequiredEvent>().Should().Contain(item =>
            item.Reason == StateResyncReasons.ExternalWrite);
    }

    [Fact]
    public async Task Runtime_external_write_emits_resync_and_invalidates_existing_page_cursor()
    {
        long durableRevision = 1;
        var runtime = ApplicationRuntime.Create(
            Deps(deps => deps.ExternalStateRevision = () => durableRevision));
        var initial = runtime.State.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = runtime.Api.WatchStateAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();

        var page = await runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1)));
        page.NextCursor.Should().NotBeNull();

        // An external CLI/module write moves the durable revision without calling StateHub.
        durableRevision = 2;
        var observed = runtime.State.Snapshot();
        observed.Revision.Should().Be(1);
        (await watcher.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        var resync = watcher.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.ExternalWrite);

        var stale = () => runtime.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, page.NextCursor)));
        var error = (await stale.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Details!["daemonEpoch"].Should().Be(initial.DaemonEpoch);
    }

    [Fact]
    public async Task Page_and_state_cursors_invalidate_across_runtime_daemon_epochs()
    {
        var first = ApplicationRuntime.Create(Deps());
        var second = ApplicationRuntime.Create(Deps());
        first.State.DaemonEpoch.Should().NotBe(second.State.DaemonEpoch);

        var page = await first.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1)));
        page.NextCursor.Should().NotBeNull();
        var stale = () => second.Api.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1, page.NextCursor)));
        var error = (await stale.Should().ThrowAsync<ApiException>()).Which.Error;
        error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        error.Details!["daemonEpoch"].Should().Be(second.State.DaemonEpoch);

        var initial = first.State.Snapshot();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watcher = second.Api.WatchStateAsync(
                new StateCursor(initial.Revision, initial.CatalogGeneration, initial.DaemonEpoch),
                null,
                cts.Token)
            .GetAsyncEnumerator();
        (await watcher.MoveNextAsync()).Should().BeTrue();
        watcher.Current.Should().BeOfType<ResyncRequiredEvent>()
            .Which.Reason.Should().Be(StateResyncReasons.EpochChanged);
    }
}
