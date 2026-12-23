using System.Collections;
using System.Reflection;
using System.Threading.Channels;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Tests.Support;

namespace Rook.Desktop.Core.Tests.State;

public sealed class QueryCacheTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public required ScriptedApplicationApi Api { get; init; }
        public required StateFeed Feed { get; init; }
        public required ApplicationStateCoordinator Coordinator { get; init; }
        public required QueryCache Cache { get; init; }
        public Channel<StateStamp> Stamps { get; } = Channel.CreateUnbounded<StateStamp>();

        public async ValueTask DisposeAsync()
        {
            Cache.Dispose();
            await Coordinator.DisposeAsync();
        }

        public async Task<StateStamp> EmitAndWaitAsync(StateEvent evt)
        {
            Feed.Emit(evt);
            return await Stamps.Reader.ReadAsync().AsTask().TimeoutAsync();
        }
    }

    private static async Task<Rig> CreateRigAsync()
    {
        var api = new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var coordinator = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, "gen-1", "epoch-1"));
        var rig = new Rig
        {
            Api = api,
            Feed = feed,
            Coordinator = coordinator,
            Cache = new QueryCache(coordinator),
        };
        coordinator.StampChanged += stamp => rig.Stamps.Writer.TryWrite(stamp);
        await coordinator.StartAsync();
        return rig;
    }

    [Fact]
    public async Task Cached_value_is_served_by_stamp_and_invalidated_precisely_by_domain_scope()
    {
        await using var rig = await CreateRigAsync();
        var loads = 0;
        var descriptor = new QueryDescriptor(
            new QueryKey("game", "eco"),
            ["targets", "games"],
            GameId: "eco");
        var cached = await rig.Cache.GetOrLoadAsync(
            descriptor,
            _ => Task.FromResult(++loads));
        cached.Should().Be(1);
        rig.Cache.Count.Should().Be(1);

        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(1);
        loads.Should().Be(1);

        // Another game's event and an unrelated domain must not invalidate this scoped query.
        await rig.EmitAndWaitAsync(Stamps.Domain(1, "targets", gameId: "other"));
        rig.Cache.Count.Should().Be(1);
        await rig.EmitAndWaitAsync(Stamps.Domain(2, "content", gameId: "eco"));
        rig.Cache.Count.Should().Be(1);
        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(1);
        loads.Should().Be(1);

        await rig.EmitAndWaitAsync(Stamps.Domain(3, "targets", gameId: "eco"));
        rig.Cache.Count.Should().Be(0);
        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(2);
        loads.Should().Be(2);
    }

    [Fact]
    public async Task Catalog_and_resync_reset_all_entries_and_never_serve_stale_generation_or_epoch()
    {
        await using var rig = await CreateRigAsync();
        var loads = 0;
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            [],
            AllDomains: true);
        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(1);
        rig.Cache.Count.Should().Be(1);

        var catalogStamp = await rig.EmitAndWaitAsync(Stamps.Catalog(1, "gen-2", epoch: "epoch-1"));
        catalogStamp.Should().Be(new StateStamp("gen-2", 1, "epoch-1"));
        rig.Cache.Count.Should().Be(0);
        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(2);

        var resyncStamp = await rig.EmitAndWaitAsync(Stamps.Resync(
            2,
            StateResyncReasons.EpochChanged,
            generation: "gen-2",
            epoch: "epoch-2"));
        resyncStamp.Should().Be(new StateStamp("gen-2", 2, "epoch-2"));
        rig.Cache.Count.Should().Be(0);
        (await rig.Cache.GetOrLoadAsync(descriptor, _ => Task.FromResult(++loads)))
            .Should().Be(3);
        loads.Should().Be(3);
    }

    [Fact]
    public async Task In_flight_load_superseded_by_resync_retries_and_returns_fresh_value()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "all"),
            [],
            AllDomains: true);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var task = rig.Cache.GetOrLoadAsync(
            descriptor,
            async ct =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 1)
                {
                    firstStarted.TrySetResult();
                    await release.Task.WaitAsync(ct);
                    return "old";
                }
                return "fresh";
            }).AsTask();

        await firstStarted.Task.TimeoutAsync();
        await rig.EmitAndWaitAsync(Stamps.Resync(
            1,
            StateResyncReasons.EpochChanged,
            generation: "gen-1",
            epoch: "epoch-2"));
        release.TrySetResult();

        var value = await task.TimeoutAsync();
        value.Should().Be("fresh");
        calls.Should().Be(2);
        rig.Cache.Count.Should().Be(1);
    }

    [Fact]
    public async Task Manual_invalidate_refuses_in_flight_stale_store()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "invalidate-race"),
            [],
            AllDomains: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<string> Load(CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct);
                return "stale";
            }
            return "fresh";
        }

        var task = rig.Cache.GetOrLoadAsync(descriptor, Load).AsTask();
        await started.Task.TimeoutAsync();
        rig.Cache.Invalidate(descriptor.Key);
        release.TrySetResult();

        (await task.TimeoutAsync()).Should().Be("stale");
        calls.Should().Be(1);
        rig.Cache.Count.Should().Be(0, "the stale in-flight result must not repopulate the cache");
        (await rig.Cache.GetOrLoadAsync(descriptor, Load)).Should().Be("fresh");
        calls.Should().Be(2);
        rig.Cache.Count.Should().Be(1);
    }

    [Fact]
    public async Task Manual_clear_refuses_in_flight_stale_store()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "clear-race"),
            [],
            AllDomains: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<string> Load(CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct);
                return "stale";
            }
            return "fresh";
        }

        var task = rig.Cache.GetOrLoadAsync(descriptor, Load).AsTask();
        await started.Task.TimeoutAsync();
        rig.Cache.Clear();
        release.TrySetResult();

        (await task.TimeoutAsync()).Should().Be("stale");
        calls.Should().Be(1);
        rig.Cache.Count.Should().Be(0, "Clear must detach and refuse the in-flight stale result");
        (await rig.Cache.GetOrLoadAsync(descriptor, Load)).Should().Be("fresh");
        calls.Should().Be(2);
        rig.Cache.Count.Should().Be(1);
    }

    [Fact]
    public async Task Invalidation_churn_does_not_retain_per_key_bookkeeping()
    {
        await using var rig = await CreateRigAsync();
        for (var index = 0; index < 4096; index++)
            rig.Cache.Invalidate(new QueryKey("invalidate-churn", $"key-{index}"));

        rig.Cache.Count.Should().Be(0);
        var retainedEntries = typeof(QueryCache)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Select(field => field.GetValue(rig.Cache))
            .OfType<IDictionary>()
            .Sum(dictionary => dictionary.Count);
        retainedEntries.Should().Be(0,
            "invalidated keys must not leave per-key bookkeeping behind once they are no longer cached or loading");
    }

    [Fact]
    public async Task Manual_invalidate_prevents_replaced_flight_from_overwriting_new_load()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "replace-race"),
            [],
            AllDomains: true);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<string> Load(CancellationToken ct)
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstStarted.TrySetResult();
                await firstRelease.Task.WaitAsync(ct);
                return "stale";
            }
            secondStarted.TrySetResult();
            await secondRelease.Task.WaitAsync(ct);
            return "fresh";
        }

        var first = rig.Cache.GetOrLoadAsync(descriptor, Load).AsTask();
        await firstStarted.Task.TimeoutAsync();
        rig.Cache.Invalidate(descriptor.Key);
        var second = rig.Cache.GetOrLoadAsync(descriptor, Load).AsTask();
        await secondStarted.Task.TimeoutAsync();

        firstRelease.TrySetResult();
        (await first.TimeoutAsync()).Should().Be("stale");
        rig.Cache.Count.Should().Be(0,
            "the invalidated flight must not overwrite the cache while its replacement is loading");

        secondRelease.TrySetResult();
        (await second.TimeoutAsync()).Should().Be("fresh");
        rig.Cache.Count.Should().Be(1);
        (await rig.Cache.GetOrLoadAsync(descriptor, Load)).Should().Be("fresh");
        calls.Should().Be(2);
    }

    [Fact]
    public async Task Single_flight_loader_survives_one_caller_cancellation()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("overview", "single"),
            [],
            AllDomains: true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        CancellationToken loaderToken = default;
        async Task<int> Load(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            loaderToken = ct;
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return 42;
        }

        using var firstCts = new CancellationTokenSource();
        var first = rig.Cache.GetOrLoadAsync(descriptor, Load, firstCts.Token).AsTask();
        await started.Task.TimeoutAsync();
        var second = rig.Cache.GetOrLoadAsync(descriptor, Load, CancellationToken.None).AsTask();
        calls.Should().Be(1);
        firstCts.Cancel();
        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        loaderToken.IsCancellationRequested.Should().BeFalse(
            "the shared fetch belongs to the cache lifetime, not one caller's token");
        release.TrySetResult();
        (await second.TimeoutAsync()).Should().Be(42);
        calls.Should().Be(1);
    }

    [Fact]
    public async Task Stale_cursor_refusal_is_retried_without_exposing_fatal_error()
    {
        await using var rig = await CreateRigAsync();
        var descriptor = new QueryDescriptor(
            new QueryKey("targets", "eco"),
            ["targets"],
            GameId: "eco");
        var calls = 0;
        var value = await rig.Cache.GetOrLoadAsync(
            descriptor,
            _ =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    throw new ApiException(new ApiError(
                        ApiErrorCodes.StaleCursor,
                        "stale cursor"));
                }
                return Task.FromResult("fresh");
            });
        value.Should().Be("fresh");
        calls.Should().Be(2);
    }
}
