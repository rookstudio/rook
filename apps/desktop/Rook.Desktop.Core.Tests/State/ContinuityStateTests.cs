using System.Threading.Channels;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.State;

public sealed class ContinuityStateTests
{
    private static ApplicationStateCoordinatorOptions FastOptions() => new()
    {
        ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
        ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
        MaxReconnectAttempts = 2,
    };

    [Fact]
    public async Task Resync_event_acknowledges_current_cursor_and_clears_guard_after_acceptance()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        StateStamp? observedStamp = null;
        var observedPending = false;
        control.Acknowledge = async (cursor, _) =>
        {
            await Task.Yield();
            observedStamp = coordinator.CurrentStamp;
            observedPending = coordinator.ResyncAcknowledgementPending;
            return new AcknowledgeResyncReply(cursor, "digest-2", "permissive");
        };
        var acknowledged = new List<AcknowledgeResyncReply>();
        coordinator.ResyncAcknowledged += reply => acknowledged.Add(reply);
        var resyncEvents = Channel.CreateUnbounded<ResyncRequiredEvent>();
        coordinator.ResyncRequired += evt => resyncEvents.Writer.TryWrite(evt);

        await coordinator.StartAsync();
        control.RequiresResync = true;
        feed.Emit(new ResyncRequiredEvent(
            5,
            DateTimeOffset.UnixEpoch,
            StateResyncReasons.EpochChanged)
        {
            CatalogGeneration = "gen-2",
            DaemonEpoch = "epoch-2",
        });

        var resync = await resyncEvents.Reader.ReadAsync().AsTask().TimeoutAsync();
        resync.CatalogGeneration.Should().Be("gen-2");
        resync.DaemonEpoch.Should().Be("epoch-2");
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1
            && !control.RequiresResync
            && !coordinator.ResyncAcknowledgementPending);

        observedStamp.Should().Be(new StateStamp("gen-2", 5, "epoch-2"));
        observedPending.Should().BeTrue("state is updated before the acknowledgement call");
        control.AcknowledgedCursors.Should().Equal(new StateCursor(5, "gen-2", "epoch-2"));
        coordinator.Cursor.Should().Be(new StateCursor(5, "gen-2", "epoch-2"));
        coordinator.ResyncAcknowledgementError.Should().BeNull();
        coordinator.LastResyncAcknowledgement!.Cursor
            .Should().Be(new StateCursor(5, "gen-2", "epoch-2"));
        coordinator.LastResyncAcknowledgement.CatalogDigest.Should().Be("digest-2");
        coordinator.LastResyncAcknowledgement.TrustMode.Should().Be("permissive");
        acknowledged.Should().ContainSingle();
    }

    [Fact]
    public async Task Resync_ack_failure_keeps_guard_pending_and_resynced_state_then_retries()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var attempts = 0;
        control.Acknowledge = (cursor, _) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                throw new ApiException(new ApiError(
                    DaemonErrorCodes.ReloadRequired,
                    "The resync cursor is stale; token=super-secret-failure",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["reason"] = StateResyncReasons.EpochChanged,
                        ["actualDaemonEpoch"] = "epoch-2",
                        ["apiToken"] = "leak-secret",
                    }));
            }
            return Task.FromResult(new AcknowledgeResyncReply(cursor with { Revision = 9 }));
        };
        var failures = new List<ApiError>();
        coordinator.ResyncAcknowledgementFailed += error => failures.Add(error);

        await coordinator.StartAsync();
        control.RequiresResync = true;
        feed.Emit(new ResyncRequiredEvent(5, DateTimeOffset.UnixEpoch, StateResyncReasons.EpochChanged)
        {
            CatalogGeneration = "gen-2",
            DaemonEpoch = "epoch-2",
        });

        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1 && coordinator.ResyncAcknowledgementError is not null);
        control.RequiresResync.Should().BeTrue("the guard stays until server acceptance");
        coordinator.ResyncAcknowledgementPending.Should().BeTrue();
        coordinator.ResyncAcknowledgementError!.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        coordinator.ResyncAcknowledgementError.Message.Should().NotContain("super-secret-failure");
        coordinator.ResyncAcknowledgementError.Details!["apiToken"].Should().Be("***");
        failures.Should().ContainSingle().Which.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 5, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);

        var reply = await coordinator.RetryResyncAcknowledgementAsync().TimeoutAsync();
        reply!.Cursor.Revision.Should().Be(9);
        control.RequiresResync.Should().BeFalse();
        coordinator.ResyncAcknowledgementPending.Should().BeFalse();
        coordinator.ResyncAcknowledgementError.Should().BeNull();
        control.AcknowledgedCursors.Should().Equal(
            new StateCursor(5, "gen-2", "epoch-2"),
            new StateCursor(5, "gen-2", "epoch-2"));
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 9, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1, "acknowledging does not reset state a second time");
    }

    [Fact]
    public async Task Resync_ack_cancellation_keeps_guard_and_pending_and_restart_retries()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        control.Acknowledge = async (cursor, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                firstStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    firstCanceled.TrySetResult();
                    throw;
                }
                return new AcknowledgeResyncReply(cursor);
            }
            await Task.Yield();
            return new AcknowledgeResyncReply(cursor);
        };

        await coordinator.StartAsync();
        control.RequiresResync = true;
        feed.Emit(new ResyncRequiredEvent(2, DateTimeOffset.UnixEpoch, StateResyncReasons.EpochChanged)
        {
            CatalogGeneration = "gen-2",
            DaemonEpoch = "epoch-2",
        });
        await firstStarted.Task.TimeoutAsync();

        await coordinator.StopAsync().TimeoutAsync();
        await firstCanceled.Task.TimeoutAsync();
        control.RequiresResync.Should().BeTrue();
        coordinator.ResyncAcknowledgementPending.Should().BeTrue();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 2, "epoch-2"));

        await coordinator.RestartAsync().TimeoutAsync();
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls >= 2
            && !control.RequiresResync
            && !coordinator.ResyncAcknowledgementPending);
        coordinator.Cursor.Should().Be(new StateCursor(2, "gen-2", "epoch-2"));
        coordinator.ResyncAcknowledgementError.Should().BeNull();
    }

    [Fact]
    public async Task Epoch_mismatch_ack_refusal_keeps_state_and_new_epoch_resync_succeeds()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        control.Acknowledge = (cursor, _) =>
        {
            if (!string.Equals(cursor.DaemonEpoch, "epoch-2", StringComparison.Ordinal))
            {
                throw new ApiException(new ApiError(
                    DaemonErrorCodes.ReloadRequired,
                    "The resync cursor does not match the live daemon epoch.",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["reason"] = StateResyncReasons.EpochChanged,
                        ["actualDaemonEpoch"] = "epoch-2",
                    }));
            }
            return Task.FromResult(new AcknowledgeResyncReply(cursor));
        };

        await coordinator.StartAsync();
        control.RequiresResync = true;
        feed.Emit(new ResyncRequiredEvent(2, DateTimeOffset.UnixEpoch, StateResyncReasons.ExternalWrite)
        {
            CatalogGeneration = "gen-1",
            DaemonEpoch = "epoch-1",
        });
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1 && coordinator.ResyncAcknowledgementError is not null);
        control.RequiresResync.Should().BeTrue();
        coordinator.ResyncAcknowledgementPending.Should().BeTrue();
        coordinator.ResyncAcknowledgementError!.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        coordinator.ResyncAcknowledgementError.Details!["reason"]
            .Should().Be(StateResyncReasons.EpochChanged);
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-1", 2, "epoch-1"));

        feed.Emit(new ResyncRequiredEvent(3, DateTimeOffset.UnixEpoch, StateResyncReasons.EpochChanged)
        {
            CatalogGeneration = "gen-2",
            DaemonEpoch = "epoch-2",
        });
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 2
            && !control.RequiresResync
            && !coordinator.ResyncAcknowledgementPending);
        control.AcknowledgedCursors.Should().Equal(
            new StateCursor(2, "gen-1", "epoch-1"),
            new StateCursor(3, "gen-2", "epoch-2"));
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 3, "epoch-2"));
        coordinator.ResetVersion.Should().Be(2);
        coordinator.ResyncAcknowledgementError.Should().BeNull();
    }

    [Fact]
    public async Task Observe_snapshot_resets_cached_state_and_ignores_retired_or_older_snapshots()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(2, "gen-1", "epoch-1"));
        using var cache = new QueryCache(coordinator);
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            [],
            AllDomains: true);
        await coordinator.StartAsync();
        (await cache.GetOrLoadAsync(descriptor, _ => Task.FromResult("old")))
            .Should().Be("old");
        var resyncs = Channel.CreateUnbounded<ResyncRequiredEvent>();
        coordinator.ResyncRequired += evt => resyncs.Writer.TryWrite(evt);

        coordinator.ObserveSnapshot(
            new StateCursor(0, "gen-2", "epoch-2"),
            "digest-2",
            "permissive",
            "4").Should().BeTrue();
        var snapshotResync = await resyncs.Reader.ReadAsync().AsTask().TimeoutAsync();
        snapshotResync.Reason.Should().Be(StateResyncReasons.EpochChanged);
        snapshotResync.DaemonEpoch.Should().Be("epoch-2");
        snapshotResync.CatalogGeneration.Should().Be("gen-2");
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1
            && !coordinator.ResyncAcknowledgementPending);
        control.AcknowledgedCursors.Should().Equal(new StateCursor(0, "gen-2", "epoch-2"));
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 0, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);
        cache.Count.Should().Be(0);

        // A late status/snapshot response from the retired epoch cannot roll state back.
        coordinator.ObserveSnapshot(new StateCursor(9, "gen-1", "epoch-1")).Should().BeFalse();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 0, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);
        control.AcknowledgeCalls.Should().Be(1);

        // Advancing revision within the current epoch keeps caches and does not re-acknowledge.
        coordinator.ObserveSnapshot(new StateCursor(9, "gen-2", "epoch-2")).Should().BeTrue();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 9, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);
        control.AcknowledgeCalls.Should().Be(1);

        coordinator.ObserveSnapshot(new StateCursor(8, "gen-2", "epoch-2")).Should().BeFalse();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 9, "epoch-2"));

        // Events from a retired epoch are ignored, while current-epoch events still apply.
        var domains = new List<string>();
        coordinator.DomainInvalidated += evt => domains.Add(evt.Domain);
        var stamps = Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        feed.Emit(Stamps.Domain(100, "stale", epoch: "epoch-1"));
        feed.Emit(Stamps.Domain(10, "content", epoch: "epoch-2"));
        var applied = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        applied.Should().Be(new StateStamp("gen-2", 10, "epoch-2"));
        domains.Should().Equal("content");
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 10, "epoch-2"));
    }

    [Fact]
    public async Task Observe_snapshot_catalog_change_resets_cache_fires_catalog_and_acknowledges()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var control = new FakeDaemonControl();
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        using var cache = new QueryCache(coordinator);
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            [],
            AllDomains: true);
        await coordinator.StartAsync();
        await cache.GetOrLoadAsync(descriptor, _ => Task.FromResult("cached"));
        var catalogEvents = Channel.CreateUnbounded<CatalogChangedEvent>();
        coordinator.CatalogChanged += evt => catalogEvents.Writer.TryWrite(evt);
        var resyncEvents = Channel.CreateUnbounded<ResyncRequiredEvent>();
        coordinator.ResyncRequired += evt => resyncEvents.Writer.TryWrite(evt);

        coordinator.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-1"),
            "digest-2",
            "pinned",
            "4").Should().BeTrue();

        var catalog = await catalogEvents.Reader.ReadAsync().AsTask().TimeoutAsync();
        catalog.CatalogGeneration.Should().Be("gen-2");
        catalog.CatalogDigest.Should().Be("digest-2");
        catalog.TrustMode.Should().Be("pinned");
        catalog.ModuleContractVersion.Should().Be("4");
        catalog.DaemonEpoch.Should().Be("epoch-1");
        resyncEvents.Reader.TryRead(out _).Should().BeFalse();
        await AsyncWait.UntilAsync(() =>
            control.AcknowledgeCalls == 1
            && !coordinator.ResyncAcknowledgementPending);
        control.AcknowledgedCursors.Should().Equal(new StateCursor(1, "gen-2", "epoch-1"));
        coordinator.ResetVersion.Should().Be(1);
        cache.Count.Should().Be(0);
        coordinator.ObserveSnapshot(new StateCursor(0, "gen-1", "epoch-1")).Should().BeFalse();
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
    }

    [Fact]
    public async Task Combined_reset_signals_do_not_start_duplicate_inflight_feed_reload()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await coordinator.StartAsync();
        var reloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                var stamp = coordinator.CurrentStamp!.Value;
                return new Page<string>(
                    ["old"],
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision,
                    stamp.DaemonEpoch);
            }
            if (call == 2)
            {
                reloadStarted.TrySetResult();
                await releaseReload.Task.WaitAsync(ct);
                var stamp = coordinator.CurrentStamp!.Value;
                return new Page<string>(
                    ["new"],
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision,
                    stamp.DaemonEpoch);
            }
            var extraStamp = coordinator.CurrentStamp!.Value;
            await Task.Yield();
            return new Page<string>(
                ["extra"],
                null,
                extraStamp.CatalogGeneration,
                extraStamp.Revision,
                extraStamp.DaemonEpoch);
        }

        await using var paged = new PagedFeed<string>(
            Load,
            keySelector: item => item,
            pageSize: 10,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "dedupe-inflight"), ["targets"]));
        await paged.LoadFirstAsync();
        paged.Items.Should().Equal("old");

        coordinator.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-2"),
            "digest-2",
            "permissive",
            "4");

        await reloadStarted.Task.TimeoutAsync();
        calls.Should().Be(2, "combined resync+catalog signals belong to one reset reload");
        paged.IsLoading.Should().BeTrue();
        releaseReload.TrySetResult();
        await AsyncWait.UntilAsync(
            () => paged.Stamp == new StateStamp("gen-2", 1, "epoch-2")
                && paged.Items.Count == 1
                && paged.Items[0] == "new");
        calls.Should().Be(2);
        paged.Error.Should().BeNull();
    }

    [Fact]
    public async Task Failed_reset_reload_is_not_retriggered_by_duplicate_signal()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await coordinator.StartAsync();
        var calls = 0;
        Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            var stamp = coordinator.CurrentStamp!.Value;
            if (call == 1)
            {
                return Task.FromResult(new Page<string>(
                    ["old"],
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision,
                    stamp.DaemonEpoch));
            }
            if (call == 2)
            {
                return Task.FromException<Page<string>>(new ApiException(new ApiError(
                    DaemonErrorCodes.Unavailable,
                    "reload failed")));
            }
            return Task.FromResult(new Page<string>(
                ["extra"],
                null,
                stamp.CatalogGeneration,
                stamp.Revision,
                stamp.DaemonEpoch));
        }

        await using var paged = new PagedFeed<string>(
            Load,
            keySelector: item => item,
            pageSize: 10,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "dedupe-failed"), ["targets"]));
        await paged.LoadFirstAsync();
        paged.Items.Should().Equal("old");

        coordinator.ObserveSnapshot(
            new StateCursor(1, "gen-2", "epoch-2"),
            "digest-2",
            "permissive",
            "4");

        calls.Should().Be(2, "the duplicate reset signal must not retry the failed reload");
        paged.Error!.Code.Should().Be(DaemonErrorCodes.Unavailable);
        paged.Items.Should().BeEmpty();
        paged.Stamp.Should().BeNull();
        await Task.Delay(20);
        calls.Should().Be(2);
    }

    [Fact]
    public async Task Restart_rejects_stale_cursor_without_churn_but_reopens_for_current_cursor()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        var watchCalls = 0;
        api.WatchState = (_, _, ct) =>
        {
            Interlocked.Increment(ref watchCalls);
            return feed.Watch(ct);
        };
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        await coordinator.StartAsync();
        await AsyncWait.UntilAsync(() => watchCalls == 1);
        feed.Emit(Stamps.Domain(1, "content", epoch: "epoch-1"));
        await AsyncWait.UntilAsync(() =>
            coordinator.CurrentStamp == new StateStamp("gen-1", 1, "epoch-1")
            && coordinator.Status == StateWatchStatus.Connected);

        await coordinator.RestartAsync(new StateCursor(0, "gen-1", "epoch-1"));

        watchCalls.Should().Be(1, "a stale cursor is rejected before stopping the live watch");
        coordinator.Status.Should().Be(StateWatchStatus.Connected);
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));

        await coordinator.RestartAsync(new StateCursor(1, "gen-1", "epoch-1"));

        await AsyncWait.UntilAsync(() => watchCalls == 2);
        coordinator.Status.Should().Be(StateWatchStatus.Connecting);
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
    }

    [Fact]
    public async Task Domain_event_epoch_change_resets_cache_and_feed_and_ignores_late_retired_event()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            FastOptions(),
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        using var cache = new QueryCache(coordinator);
        var descriptor = new QueryDescriptor(
            new QueryKey("targets", "eco"),
            ["targets"],
            GameId: "eco");
        await coordinator.StartAsync();
        await cache.GetOrLoadAsync(descriptor, _ => Task.FromResult("cached"));

        var feedCalls = 0;
        var paged = new PagedFeed<string>(
            (request, ct) =>
            {
                var stamp = coordinator.CurrentStamp!.Value;
                var call = Interlocked.Increment(ref feedCalls);
                return Task.FromResult(new Page<string>(
                    [call == 1 ? "old" : "new"],
                    null,
                    stamp.CatalogGeneration,
                    stamp.Revision,
                    stamp.DaemonEpoch));
            },
            keySelector: item => item,
            pageSize: 10,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "list"), ["targets"]));
        await paged.LoadFirstAsync();
        paged.Items.Should().Equal("old");

        var stamps = Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        var domains = new List<string>();
        coordinator.DomainInvalidated += evt => domains.Add(evt.Domain);

        feed.Emit(Stamps.Domain(1, "content", epoch: "epoch-2"));
        var epochStamp = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        epochStamp.Should().Be(new StateStamp("gen-1", 1, "epoch-2"));
        coordinator.ResetVersion.Should().Be(1);
        cache.Count.Should().Be(0, "an epoch change on any event resets cached reads");
        await AsyncWait.UntilAsync(
            () => paged.Stamp == new StateStamp("gen-1", 1, "epoch-2")
                && paged.Items.Count == 1
                && paged.Items[0] == "new",
            because: "an epoch change must also invalidate and reload a loaded feed");

        feed.Emit(Stamps.Domain(50, "stale", epoch: "epoch-1"));
        feed.Emit(Stamps.Domain(2, "content", epoch: "epoch-2"));
        var applied = await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        applied.Should().Be(new StateStamp("gen-1", 2, "epoch-2"));
        domains.Should().Equal("content", "content");
        coordinator.CurrentStamp.Should().Be(new StateStamp("gen-1", 2, "epoch-2"));

        var stalePageCalls = 0;
        var staleFeed = new PagedFeed<string>(
            (_, _) =>
            {
                Interlocked.Increment(ref stalePageCalls);
                return Task.FromResult(new Page<string>(
                    ["stale"],
                    null,
                    "gen-1",
                    0,
                    "epoch-1"));
            },
            keySelector: item => item,
            pageSize: 10,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "stale"), ["targets"]));
        await staleFeed.LoadFirstAsync();
        staleFeed.Error!.Code.Should().Be(DesktopErrorCodes.StateStale);
        staleFeed.Items.Should().BeEmpty("a stale-epoch page must never commit");
        staleFeed.Stamp.Should().BeNull();
        stalePageCalls.Should().Be(3, "stale pages retry within a bounded budget");
        await staleFeed.DisposeAsync();
        await paged.DisposeAsync();
    }
}
