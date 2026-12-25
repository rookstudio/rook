using System.Threading.Channels;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.State;

public sealed class PagedFeedTests
{
    private static T[] Items<T>(PagedFeed<T> feed) => feed.Items.ToArray();

    [Fact]
    public async Task Pages_are_deduplicated_and_stale_cursor_resets_to_first_page()
    {
        var requests = new List<string?>();
        var firstPageCalls = 0;
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            requests.Add(request.Cursor);
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (request.Cursor is null)
            {
                firstPageCalls++;
                return firstPageCalls == 1
                    ? new Page<string>(["a", "b"], "c1", "gen-1", 0, "epoch-1")
                    : new Page<string>(["d", "e"], null, "gen-1", 1, "epoch-1");
            }
            if (request.Cursor == "c1")
                return new Page<string>(["b", "c"], "c2", "gen-1", 0, "epoch-1");
            if (request.Cursor == "c2")
                throw new ApiException(new ApiError(ApiErrorCodes.StaleCursor, "stale"));
            throw new InvalidOperationException("unexpected cursor");
        }

        await using var feed = new PagedFeed<string>(Load, keySelector: item => item, pageSize: 2);
        await feed.LoadFirstAsync();
        Items(feed).Should().Equal("a", "b");
        feed.NextCursor.Should().Be("c1");

        await feed.LoadMoreAsync();
        Items(feed).Should().Equal("a", "b", "c");
        feed.NextCursor.Should().Be("c2");

        await feed.LoadMoreAsync();
        Items(feed).Should().Equal("d", "e");
        feed.NextCursor.Should().BeNull();
        feed.Error.Should().BeNull();
        firstPageCalls.Should().Be(2);
        requests.Should().Equal(null, "c1", "c2", null);
    }

    [Fact]
    public async Task Matching_domain_event_reloads_first_page()
    {
        var api = new ScriptedApplicationApi();
        var stateFeed = new StateFeed();
        api.WatchState = (_, _, ct) => stateFeed.Watch(ct);
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var stamps = Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        await coordinator.StartAsync();

        var calls = 0;
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            await Task.Yield();
            var stamp = coordinator.CurrentStamp!.Value;
            return call == 1
                ? new Page<string>(["old"], "old-cursor", stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch)
                : new Page<string>(["new"], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch);
        }

        await using var feed = new PagedFeed<string>(
            Load,
            pageSize: 10,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "list"), ["targets"]));
        await feed.LoadFirstAsync();
        Items(feed).Should().Equal("old");

        stateFeed.Emit(Stamps.Domain(1, "targets"));
        await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        await AsyncWait.UntilAsync(
            () => feed.Items.Count == 1 && feed.Items[0] == "new",
            because: "matching domain invalidation should reload the first page");
        Items(feed).Should().Equal("new");
        feed.Stamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        feed.NextCursor.Should().BeNull();
        calls.Should().Be(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resync_keeps_rows_only_within_the_same_epoch(bool sameEpoch)
    {
        await using var rig = await StateRig.CreateAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            var stamp = rig.State.CurrentStamp!.Value;
            if (stamp.Revision != 0) await release.Task.WaitAsync(ct);
            return new Page<string>([stamp.Revision == 0 ? "old" : "new"], null,
                stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch);
        }
        await using var feed = new PagedFeed<string>(Load, pageSize: 10, state: rig.State,
            descriptor: new QueryDescriptor(new QueryKey("targets", "list"), ["targets"]));
        await feed.LoadFirstAsync();
        await rig.EmitAndWaitAsync(Stamps.Resync(1,
            sameEpoch ? StateResyncReasons.ExternalWrite : StateResyncReasons.EpochChanged,
            epoch: sameEpoch ? "epoch-1" : "epoch-2"));
        await AsyncWait.UntilAsync(() => feed.IsLoading);
        if (sameEpoch)
        {
            Items(feed).Should().Equal("old");
            feed.IsSnapshotStale.Should().BeTrue();
        }
        else Items(feed).Should().BeEmpty();
        release.SetResult();
        await AsyncWait.UntilAsync(() => !feed.IsLoading);
        Items(feed).Should().Equal("new");
        feed.IsSnapshotStale.Should().BeFalse();
    }

    [Fact]
    public async Task LoadMore_after_unrelated_state_revision_reloads_first_page_instead_of_using_stale_cursor()
    {
        var api = new ScriptedApplicationApi();
        var stateFeed = new StateFeed();
        api.WatchState = (_, _, ct) => stateFeed.Watch(ct);
        await using var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var stamps = Channel.CreateUnbounded<StateStamp>();
        coordinator.StampChanged += stamp => stamps.Writer.TryWrite(stamp);
        await coordinator.StartAsync();

        var requests = new List<string?>();
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            requests.Add(request.Cursor);
            await Task.Yield();
            var stamp = coordinator.CurrentStamp!.Value;
            return stamp.Revision == 0
                ? new Page<string>(["a"], "c1", stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch)
                : new Page<string>(["b"], null, stamp.CatalogGeneration, stamp.Revision, stamp.DaemonEpoch);
        }

        await using var feed = new PagedFeed<string>(
            Load,
            pageSize: 1,
            state: coordinator,
            descriptor: new QueryDescriptor(new QueryKey("targets", "scoped"), ["targets"]));
        await feed.LoadFirstAsync();
        Items(feed).Should().Equal("a");

        stateFeed.Emit(Stamps.Domain(1, "content"));
        await stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        Items(feed).Should().Equal("a");

        await feed.LoadMoreAsync();
        Items(feed).Should().Equal("b");
        requests.Should().Equal(null, null);
    }

    [Fact]
    public async Task Committed_tag_is_published_only_when_its_page_commits()
    {
        var firstPageCalls = 0;
        var loadMoreStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadMoreGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<PagedPage<string>> Load(PageRequest request, CancellationToken ct)
        {
            if (request.Cursor is null && Interlocked.Increment(ref firstPageCalls) == 1)
            {
                await Task.Yield();
                return new PagedPage<string>(
                    new Page<string>(["initial"], "c1", "gen-1", 0, "epoch-1"),
                    "initial-tag");
            }
            if (request.Cursor == "c1")
            {
                loadMoreStarted.TrySetResult();
                await loadMoreGate.Task;
                return new PagedPage<string>(
                    new Page<string>(["discarded"], null, "gen-1", 0, "epoch-1"),
                    "discarded-tag");
            }
            refreshStarted.TrySetResult();
            await refreshGate.Task;
            return new PagedPage<string>(
                new Page<string>(["fresh"], null, "gen-1", 1, "epoch-1"),
                "fresh-tag");
        }
        await using var feed = new PagedFeed<string>(Load, pageSize: 1);
        var observedTags = new List<object?>();
        feed.Changed += () => observedTags.Add(feed.CommittedTag);

        await feed.LoadFirstAsync();
        feed.CommittedTag.Should().Be("initial-tag");
        feed.Items.Should().Equal("initial");

        var loadMore = feed.LoadMoreAsync();
        await loadMoreStarted.Task.TimeoutAsync();
        var refresh = feed.LoadFirstAsync();
        await refreshStarted.Task.TimeoutAsync();
        refreshGate.TrySetResult();
        await refresh.TimeoutAsync();
        loadMoreGate.TrySetResult();
        await loadMore.TimeoutAsync();

        feed.Items.Should().Equal("fresh");
        feed.CommittedTag.Should().Be("fresh-tag");
        feed.Stamp.Should().Be(new StateStamp("gen-1", 1, "epoch-1"));
        observedTags.Should().NotContain("discarded-tag");
        observedTags.Should().Contain("fresh-tag");
    }

    [Fact]
    public async Task Invalidation_retires_the_page_before_inline_cancellation_observers_run()
    {
        var pending = new TaskCompletionSource<Page<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestToken = CancellationToken.None;
        var calls = 0;
        Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            if (++calls == 2)
            {
                requestToken = ct;
                return pending.Task;
            }
            var title = calls == 1 ? "old" : "new";
            return Task.FromResult(new Page<string>([title], null, "gen-1", 0, "epoch-1"));
        }

        await using var feed = new PagedFeed<string>(Load, pageSize: 5);
        await feed.LoadFirstAsync();
        var refresh = feed.LoadFirstAsync();
        IReadOnlyList<string>? visibleAtCancel = null;
        using var listener = requestToken.Register(() =>
        {
            visibleAtCancel = feed.Items;
            pending.TrySetCanceled(requestToken);
        });

        feed.Invalidate();
        await refresh.TimeoutAsync();
        visibleAtCancel.Should().NotBeNull().And.BeEmpty();
        Items(feed).Should().Equal("new");
    }

    [Fact]
    public async Task New_first_load_cancels_previous_load()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<Page<string>> Load(PageRequest request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    return new Page<string>(["never"], null, "gen-1", 0, "epoch-1");
                }
                catch (OperationCanceledException)
                {
                    firstCanceled.TrySetResult();
                    throw;
                }
            }
            await Task.Yield();
            return new Page<string>(["second"], null, "gen-1", 1, "epoch-1");
        }

        await using var feed = new PagedFeed<string>(Load, pageSize: 5);
        var first = feed.LoadFirstAsync();
        await firstStarted.Task.TimeoutAsync();
        await feed.LoadFirstAsync();
        await firstCanceled.Task.TimeoutAsync();
        await first.TimeoutAsync();
        Items(feed).Should().Equal("second");
    }
}
