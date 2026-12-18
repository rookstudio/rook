using System.Text;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Server;

public sealed class ReconnectReplayResyncTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task State_watch_reconnects_after_connection_loss_and_continues_tail()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var transport = new FaultingDaemonTransport();
        await using var client = fixture.CreateClient(options => options with
        {
            Transport = transport,
            ReconnectAttempts = 5,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
        });
        var status = await (fixture.CreateClient()).GetStatusAsync().WaitAsync(Timeout);
        var snapshot = status.Snapshot!;
        var cursor = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);

        using var watchCts = new CancellationTokenSource(Timeout);
        await using var enumerator = client.WatchStateAsync(cursor, ct: watchCts.Token)
            .GetAsyncEnumerator(watchCts.Token);
        var first = enumerator.MoveNextAsync().AsTask();
        await WaitUntilAsync(() => fixture.Server!.ActiveStreams == 1, Timeout);
        fixture.Server!.Launcher.Core.State.PublishDomain("test.before");
        (await first.WaitAsync(Timeout)).Should().BeTrue();
        enumerator.Current.Should().BeOfType<DomainChangedEvent>()
            .Which.Domain.Should().Be("test.before");

        transport.KillCurrent();
        await WaitUntilAsync(() => fixture.Server!.ActiveStreams == 0, Timeout);

        var second = enumerator.MoveNextAsync().AsTask();
        await WaitUntilAsync(
            () => transport.Connects >= 2 && fixture.Server!.ActiveStreams == 1, Timeout);
        fixture.Server!.Launcher.Core.State.PublishDomain("test.after");
        (await second.WaitAsync(Timeout)).Should().BeTrue();
        enumerator.Current.Should().BeOfType<DomainChangedEvent>()
            .Which.Domain.Should().Be("test.after");
        transport.Connects.Should().BeGreaterThanOrEqualTo(2);
        watchCts.Cancel();
    }

    [Fact]
    public async Task Operation_watch_reconnects_replays_last_good_sequence_and_finishes()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var transport = new FaultingDaemonTransport();
        await using var client = fixture.CreateClient(options => options with
        {
            Transport = transport,
            ReconnectAttempts = 5,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(10),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(50),
        });
        // Open the primary connection before the operation stream so killing it breaks the stream.
        (await client.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "reconnect-op-key",
            "reconnect-op-fp",
            "Reconnect operation",
            "test.reconnect",
            async (context, ct) =>
            {
                context.Log("info", "first");
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                context.Log("info", "second");
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });

        using var cts = new CancellationTokenSource(Timeout);
        var events = new List<OperationEvent>();
        await using var enumerator = client.WatchOperationAsync(handle.OperationId, 0, cts.Token)
            .GetAsyncEnumerator(cts.Token);
        while (await enumerator.MoveNextAsync().ConfigureAwait(false))
        {
            events.Add(enumerator.Current);
            if (enumerator.Current is OperationLogEvent { Message: "first" })
                break;
        }
        events.OfType<OperationLogEvent>().Select(evt => evt.Message).Should().Contain("first");

        transport.KillCurrent();
        release.TrySetResult();

        while (await enumerator.MoveNextAsync().ConfigureAwait(false))
            events.Add(enumerator.Current);

        var sequences = events.Select(evt => evt.Sequence).ToArray();
        sequences.Should().BeInAscendingOrder();
        sequences.Should().OnlyHaveUniqueItems();
        events.OfType<OperationLogEvent>().Select(evt => evt.Message)
            .Should().ContainInOrder("first", "second");
        events.OfType<OperationFinishedEvent>().Should().ContainSingle();
        events[^1].Should().BeOfType<OperationFinishedEvent>();
        transport.Connects.Should().BeGreaterThanOrEqualTo(2);
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Replay_honors_after_sequence_and_trimmed_history_reports_resync_required()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            EventHistoryLimit = 8,
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var client = fixture.CreateClient();
        var status = await client.GetStatusAsync().WaitAsync(Timeout);
        status.Snapshot!.MaxEventHistory.Should().Be(8);

        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "trim-op-key",
            "trim-op-fp",
            "Trimmed history operation",
            "test.trim",
            (context, _) =>
            {
                for (var index = 1; index <= 12; index++)
                    context.Log("info", $"line-{index}");
                return Task.FromResult(
                    HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target()));
            });
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);

        // The retained history starts at sequence 6 (8 events ending in the terminal event at 13);
        // asking from 0 is older than retained history and must end as operation.resync-required.
        using (var cts = new CancellationTokenSource(Timeout))
        {
            var resync = await ClientTestData.CaptureApiExceptionAsync(async () =>
            {
                await foreach (var _ in client.WatchOperationAsync(
                                   handle.OperationId, 0, cts.Token))
                {
                }
            });
            resync.Error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
            resync.Error.Details!.Should().ContainKeys("earliestSequence", "lastSequence");
            resync.Error.Details!["earliestSequence"].Should().Be("6");
            resync.Error.Details!["lastSequence"].Should().Be("13");
        }

        // Reopening from the last known good sequence before the retained window replays exactly
        // the retained tail including the terminal event, then ends the stream.
        using (var cts = new CancellationTokenSource(Timeout))
        {
            var replayed = new List<OperationEvent>();
            await foreach (var evt in client.WatchOperationAsync(
                               handle.OperationId, 5, cts.Token))
            {
                replayed.Add(evt);
            }
            replayed.Select(evt => evt.Sequence).Should().Equal(
                Enumerable.Range(6, 8).Select(index => (long)index));
            replayed[^1].Should().BeOfType<OperationFinishedEvent>();
        }

        var typedOutcome = await client.GetOperationOutcomeAsync<GameTarget>(handle.OperationId)
            .WaitAsync(Timeout);
        typedOutcome.Should().NotBeNull();
        typedOutcome!.Status.Should().Be(OperationStatus.Succeeded);
        typedOutcome.Value!.Id.Should().Be(ServerFixtureGame.TargetIdValue);

        var missing = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await foreach (var _ in client.WatchOperationAsync("op_missing", 0))
            {
            }
        });
        missing.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Missing_operation_watch_opens_stream_and_ends_with_not_found_stream_error()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();

        await raw.WriteFrameAsync(DaemonFrameKind.Call, 77, new WatchOperationCall("op_missing", 0));
        var replyHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
        replyHeader.Should().NotBeNull();
        replyHeader!.Value.Kind.Should().Be(DaemonFrameKind.Reply);
        replyHeader.Value.CorrelationId.Should().Be(77);
        var opened = (await raw.ReadReplyAsync(replyHeader.Value).WaitAsync(Timeout))
            .Should().BeOfType<StreamOpenedReply>().Subject;

        var controlHeader = await raw.ReadHeaderAsync().WaitAsync(Timeout);
        controlHeader.Should().NotBeNull();
        controlHeader!.Value.Kind.Should().Be(DaemonFrameKind.StreamControl);
        controlHeader.Value.CorrelationId.Should().Be(opened.StreamId);
        var control = (await raw.ReadStreamControlAsync(controlHeader.Value).WaitAsync(Timeout))
            .Should().BeOfType<StreamError>().Subject;
        control.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Restart_changes_epoch_and_reports_resync_for_stale_cursors_and_keeps_outcomes()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var oldSnapshot = (await (fixture.CreateClient()).GetStatusAsync().WaitAsync(Timeout))
            .Snapshot!;
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "restart-op-key",
            "restart-op-fp",
            "Restart durable operation",
            "test.restart",
            (context, _) =>
            {
                context.Log("info", "durable line");
                return Task.FromResult(
                    HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target()));
            });
        (await handle.WaitAsync().WaitAsync(Timeout)).Status.Should().Be(OperationStatus.Succeeded);
        (await fixture.StopServerAsync(graceSeconds: 0, cancelActive: true)).Should().Be(0);

        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();
        var newStatus = await client.GetStatusAsync().WaitAsync(Timeout);
        var newSnapshot = newStatus.Snapshot!;
        newSnapshot.DaemonEpoch.Should().NotBe(oldSnapshot.DaemonEpoch);
        newSnapshot.CatalogGeneration.Should().NotBe(oldSnapshot.CatalogGeneration);

        var oldCursor = new StateCursor(
            oldSnapshot.StateRevision,
            oldSnapshot.CatalogGeneration,
            oldSnapshot.DaemonEpoch);
        using (var cts = new CancellationTokenSource(Timeout))
        {
            await using var enumerator = client.WatchStateAsync(oldCursor, ct: cts.Token)
                .GetAsyncEnumerator(cts.Token);
            (await enumerator.MoveNextAsync().AsTask().WaitAsync(Timeout)).Should().BeTrue();
            var resync = enumerator.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
            resync.Reason.Should().Be(StateResyncReasons.EpochChanged);
            resync.DaemonEpoch.Should().Be(newSnapshot.DaemonEpoch);
            resync.CatalogGeneration.Should().Be(newSnapshot.CatalogGeneration);
        }

        var catalogStale = new StateCursor(
            newSnapshot.StateRevision,
            oldSnapshot.CatalogGeneration,
            newSnapshot.DaemonEpoch);
        using (var cts = new CancellationTokenSource(Timeout))
        {
            await using var enumerator = client.WatchStateAsync(catalogStale, ct: cts.Token)
                .GetAsyncEnumerator(cts.Token);
            (await enumerator.MoveNextAsync().AsTask().WaitAsync(Timeout)).Should().BeTrue();
            enumerator.Current.Should().BeOfType<ResyncRequiredEvent>()
                .Which.Reason.Should().Be(StateResyncReasons.CatalogChanged);
        }

        var summary = await client.GetOperationAsync(handle.OperationId).WaitAsync(Timeout);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.Succeeded);
        var outcome = await client.GetOperationOutcomeAsync<GameTarget>(handle.OperationId)
            .WaitAsync(Timeout);
        outcome.Should().NotBeNull();
        outcome!.Value!.Id.Should().Be(ServerFixtureGame.TargetIdValue);

        var replayed = new List<OperationEvent>();
        using (var cts = new CancellationTokenSource(Timeout))
        {
            await foreach (var evt in client.WatchOperationAsync(
                               handle.OperationId, 0, cts.Token))
            {
                replayed.Add(evt);
            }
        }
        replayed.OfType<OperationLogEvent>().Should().ContainSingle(evt =>
            evt.Message == "durable line");
        replayed[^1].Should().BeOfType<OperationFinishedEvent>();
        replayed[^1].StatusCode().Should().Be(OperationStatus.Succeeded);

        var staleAck = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AcknowledgeResyncAsync(oldCursor));
        staleAck.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        staleAck.Error.Details!["reason"].Should().Be(StateResyncReasons.EpochChanged);
        staleAck.Error.Details!["actualDaemonEpoch"].Should().Be(newSnapshot.DaemonEpoch);
        var freshAck = await client.AcknowledgeResyncAsync(
            new StateCursor(
                newSnapshot.StateRevision,
                newSnapshot.CatalogGeneration,
                newSnapshot.DaemonEpoch)).WaitAsync(Timeout);
        freshAck.Cursor.DaemonEpoch.Should().Be(newSnapshot.DaemonEpoch);
        client.RequiresResync.Should().BeFalse();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("The condition was not reached in time.");
            await Task.Delay(10);
        }
    }
}

internal static class OperationEventTestExtensions
{
    internal static OperationStatus StatusCode(this OperationEvent evt) =>
        evt is OperationFinishedEvent finished
            ? finished.Status
            : throw new InvalidOperationException("Not a finished event.");
}
