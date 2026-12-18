using System.Threading.Channels;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Core.Tests.Support;

internal sealed class StateRig : IAsyncDisposable
{
    private StateRig(
        ScriptedApplicationApi api,
        StateFeed feed,
        ApplicationStateCoordinator state)
    {
        Api = api;
        Feed = feed;
        State = state;
        State.StampChanged += stamp => Stamps.Writer.TryWrite(stamp);
    }

    public ScriptedApplicationApi Api { get; }

    public StateFeed Feed { get; }

    public ApplicationStateCoordinator State { get; }

    public Channel<StateStamp> Stamps { get; } = Channel.CreateUnbounded<StateStamp>();

    public static async Task<StateRig> CreateAsync(
        ScriptedApplicationApi? api = null,
        string generation = "gen-1",
        string epoch = "epoch-1")
    {
        api ??= new ScriptedApplicationApi();
        var feed = new StateFeed();
        api.WatchState = (_, _, ct) => feed.Watch(ct);
        var state = new ApplicationStateCoordinator(
            api,
            control: null,
            options: new ApplicationStateCoordinatorOptions
            {
                ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
                ReconnectMaxDelay = TimeSpan.FromMilliseconds(5),
                MaxReconnectAttempts = 1,
            },
            initialCursor: new StateCursor(0, generation, epoch));
        var rig = new StateRig(api, feed, state);
        await state.StartAsync().ConfigureAwait(false);
        return rig;
    }

    public async Task<StateStamp> EmitAndWaitAsync(StateEvent evt)
    {
        Feed.Emit(evt);
        return await Stamps.Reader.ReadAsync().AsTask().TimeoutAsync().ConfigureAwait(false);
    }

    public async Task<StateStamp> ObserveAndWaitAsync(StateCursor cursor)
    {
        var observed = new TaskCompletionSource<StateStamp>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(StateStamp stamp) => observed.TrySetResult(stamp);
        State.StampChanged += Handler;
        try
        {
            State.ObserveSnapshot(cursor).Should().BeTrue();
            return await observed.Task.TimeoutAsync().ConfigureAwait(false);
        }
        finally
        {
            State.StampChanged -= Handler;
        }
    }

    public ValueTask DisposeAsync() => State.DisposeAsync();
}
