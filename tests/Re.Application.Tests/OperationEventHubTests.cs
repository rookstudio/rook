using FluentAssertions;
using Re.Application.Operations;

namespace Re.Application.Tests;

/// <summary>The hub's fan-out is bounded per subscriber: a watcher that stops reading keeps only
/// the newest frames, detects the dropped ones through per-operation sequence gaps, and can never
/// make the daemon retain an unbounded backlog. Normal replay-then-tail and unfiltered streaming
/// stay ordered and lossless when the reader keeps up.</summary>
public sealed class OperationEventHubTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_stalled_operation_watcher_keeps_only_the_newest_bounded_frames()
    {
        const int limit = 8;
        var hub = new OperationEventHub(historyLimit: 32, subscriberLimit: limit);
        using var timeout = new CancellationTokenSource(Timeout);
        hub.Publish("op", new DaemonFrame(DaemonFrame.LogKind, Message: "history-1"));
        hub.Publish("op", new DaemonFrame(DaemonFrame.LogKind, Message: "history-2"));

        await using var watcher = hub.Subscribe("op", 0, timeout.Token).GetAsyncEnumerator();
        (await watcher.MoveNextAsync()).Should().BeTrue();
        var seen = new List<DaemonFrame> { watcher.Current };
        seen[0].Sequence.Should().Be(1, "the first replay frame registers the live subscription");

        // The watcher stops here: 100 more frames pile up while it is suspended between replay frames.
        for (var i = 0; i < 100; i++)
            hub.Publish("op", new DaemonFrame(DaemonFrame.LogKind, Message: $"line-{i}"));

        hub.QueuedFrameCount("op").Should().Be(limit,
            "a stalled subscriber must retain a bounded number of frames");
        hub.Publish("op", new DaemonFrame(
            DaemonFrame.FinishedKind, Status: "succeeded", ExitCode: 0));

        while (await watcher.MoveNextAsync())
            seen.Add(watcher.Current);

        // One replay frame was already read; the rest of the replay is contiguous, the live tail is
        // the newest window only, and the terminal frame survives the drop.
        seen.Should().HaveCount(limit + 2);
        seen.Take(2).Select(frame => frame.Sequence).Should().Equal(1, 2);
        seen.Skip(2).Select(frame => frame.Sequence).Should()
            .Equal(Enumerable.Range(103 - limit + 1, limit).Select(sequence => (long)sequence));
        seen[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        seen[^1].Sequence.Should().Be(103);
        seen.Zip(seen.Skip(1), (earlier, later) => later.Sequence - earlier.Sequence)
            .Should().Contain(gap => gap > 1,
                "dropped frames must leave a sequence gap the client can detect");
    }

    [Fact]
    public async Task A_stalled_unfiltered_watcher_keeps_only_the_newest_bounded_frames()
    {
        const int limit = 8;
        var hub = new OperationEventHub(historyLimit: 32, subscriberLimit: limit);
        using var timeout = new CancellationTokenSource(Timeout);
        hub.Open("a");
        hub.Open("b");

        await using var watcher = hub.SubscribeAll(timeout.Token).GetAsyncEnumerator();
        var pending = watcher.MoveNextAsync();
        hub.Publish("a", new DaemonFrame(DaemonFrame.LogKind, Message: "first"));
        (await pending).Should().BeTrue();
        var seen = new List<DaemonFrame> { watcher.Current };

        // The watcher stops here while 100 frames across two operations pile up.
        for (var i = 0; i < 100; i++)
            hub.Publish(
                i % 2 == 0 ? "a" : "b",
                new DaemonFrame(DaemonFrame.LogKind, Message: $"line-{i}"));

        hub.LiveQueuedFrameCount.Should().Be(limit);
        hub.Publish("a", new DaemonFrame(
            DaemonFrame.FinishedKind, Status: "succeeded", ExitCode: 0));
        hub.Publish("b", new DaemonFrame(
            DaemonFrame.FinishedKind, Status: "succeeded", ExitCode: 0));
        hub.LiveQueuedFrameCount.Should().Be(limit,
            "the unfiltered tail is bounded like a filtered subscriber's queue");

        for (var i = 0; i < limit; i++)
        {
            (await watcher.MoveNextAsync()).Should().BeTrue();
            seen.Add(watcher.Current);
        }

        seen.Should().HaveCount(limit + 1);
        seen[^1].Type.Should().Be(DaemonFrame.FinishedKind);
        seen[^2].Type.Should().Be(DaemonFrame.FinishedKind);
        seen.Zip(seen.Skip(1), (earlier, later) => later.Sequence - earlier.Sequence)
            .Should().Contain(gap => gap > 1,
                "an unfiltered reader that falls behind learns about loss from sequence gaps");
    }

    [Fact]
    public async Task Subscribe_replays_after_sequence_then_tails_a_contiguous_ordered_sequence()
    {
        var hub = new OperationEventHub(historyLimit: 16, subscriberLimit: 16);
        using var timeout = new CancellationTokenSource(Timeout);
        for (var i = 0; i < 5; i++)
            hub.Publish("op", new DaemonFrame(DaemonFrame.LogKind, Message: $"line-{i}"));

        await using var watcher = hub.Subscribe("op", afterSequence: 2, timeout.Token)
            .GetAsyncEnumerator();

        var seen = new List<DaemonFrame>();
        for (var i = 0; i < 3; i++)
        {
            (await watcher.MoveNextAsync()).Should().BeTrue();
            seen.Add(watcher.Current);
        }
        seen.Select(frame => frame.Sequence).Should().Equal(3, 4, 5);

        hub.Publish("op", new DaemonFrame(DaemonFrame.LogKind, Message: "live"));
        (await watcher.MoveNextAsync()).Should().BeTrue();
        seen.Add(watcher.Current);
        seen[^1].Sequence.Should().Be(6);
        seen[^1].Message.Should().Be("live");

        hub.Publish("op", new DaemonFrame(
            DaemonFrame.FinishedKind, Status: "succeeded", ExitCode: 0));
        (await watcher.MoveNextAsync()).Should().BeTrue();
        seen.Add(watcher.Current);
        (await watcher.MoveNextAsync()).Should().BeFalse();

        // A normal reader observes every frame exactly once: no gaps and no duplicates.
        seen.Select(frame => frame.Sequence).Should().Equal(3, 4, 5, 6, 7);
        seen[^1].Type.Should().Be(DaemonFrame.FinishedKind);
    }

    [Fact]
    public async Task SubscribeAll_streams_new_frames_from_every_operation_without_replay()
    {
        var hub = new OperationEventHub(historyLimit: 16, subscriberLimit: 16);
        using var timeout = new CancellationTokenSource(Timeout);
        hub.Publish("old", new DaemonFrame(DaemonFrame.LogKind, Message: "before-subscribe"));

        await using var watcher = hub.SubscribeAll(timeout.Token).GetAsyncEnumerator();
        var pending = watcher.MoveNextAsync();
        hub.Publish("a", new DaemonFrame(DaemonFrame.LogKind, Message: "a-1"));
        hub.Publish("b", new DaemonFrame(DaemonFrame.LogKind, Message: "b-1"));

        (await pending).Should().BeTrue();
        watcher.Current.OperationId.Should().Be("a");
        watcher.Current.Message.Should().Be("a-1");
        (await watcher.MoveNextAsync()).Should().BeTrue();
        watcher.Current.OperationId.Should().Be("b");
        watcher.Current.Message.Should().Be("b-1");
    }

    [Fact]
    public async Task Disposing_a_watcher_while_the_hub_publishes_does_not_deadlock()
    {
        var hub = new OperationEventHub(historyLimit: 64, subscriberLimit: 4);
        using var timeout = new CancellationTokenSource(Timeout);
        using var keepPublishing = new ManualResetEventSlim(true);
        var watcher = hub.Subscribe("op", 0, timeout.Token).GetAsyncEnumerator();
        Task? publishing = null;
        try
        {
            var registration = watcher.MoveNextAsync();
            var frame = new DaemonFrame(DaemonFrame.LogKind, Message: "burst");
            publishing = Task.Run(() =>
            {
                while (keepPublishing.IsSet)
                    hub.Publish("op", frame);
            });

            (await registration).Should().BeTrue();
            (await watcher.MoveNextAsync()).Should().BeTrue();

            // Dispose while the publisher is still hammering the hub: neither side may hold a lock
            // the other needs while waiting.
            await watcher.DisposeAsync();
        }
        finally
        {
            keepPublishing.Reset();
            await watcher.DisposeAsync();
            if (publishing is not null)
                await publishing.WaitAsync(Timeout);
        }
    }
}
