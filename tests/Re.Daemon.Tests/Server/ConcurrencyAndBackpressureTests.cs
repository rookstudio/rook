using System.Globalization;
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

public sealed class ConcurrencyAndBackpressureTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task One_connection_admits_thirty_two_in_flight_calls_and_refuses_the_rest()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Game.InspectRelease = release;
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();

        for (var index = 1u; index <= 33u; index++)
        {
            await raw.WriteFrameAsync(
                DaemonFrameKind.Call,
                index,
                new GetGameCall(ServerFixtureGame.GameIdValue)).ConfigureAwait(false);
        }

        var overloaded = false;
        var replies = 0;
        var seen = new HashSet<uint>();
        using var readCts = new CancellationTokenSource(Timeout);
        while (!overloaded)
        {
            var header = await raw.ReadHeaderAsync(readCts.Token);
            header.Should().NotBeNull();
            if (header!.Value.Kind == DaemonFrameKind.Error)
            {
                var error = await raw.ReadErrorAsync(header.Value, readCts.Token);
                header.Value.CorrelationId.Should().Be(33);
                error.Code.Should().Be(DaemonErrorCodes.Overloaded);
                error.Details!["maxInFlightCalls"].Should().Be(
                    DaemonLimits.MaxConcurrentCallsPerConnection.ToString(
                        CultureInfo.InvariantCulture));
                overloaded = true;
            }
            else
            {
                header.Value.Kind.Should().Be(DaemonFrameKind.Reply);
                var reply = await raw.ReadReplyAsync(header.Value, readCts.Token);
                reply.Should().BeOfType<GameReply>();
                seen.Add(header.Value.CorrelationId);
                replies++;
            }
        }
        replies.Should().Be(0, "the 32 admitted calls are still waiting on the fixture gate");

        release.TrySetResult();
        while (seen.Count < 32)
        {
            var header = await raw.ReadHeaderAsync(readCts.Token);
            header.Should().NotBeNull();
            header!.Value.Kind.Should().Be(DaemonFrameKind.Reply);
            var reply = await raw.ReadReplyAsync(header.Value, readCts.Token);
            reply.Should().BeOfType<GameReply>();
            seen.Add(header.Value.CorrelationId);
        }
        seen.Should().BeEquivalentTo(Enumerable.Range(1, 32).Select(index => (uint)index));
        fixture.Game.InspectCalls.Should().Be(32);

        var settings = await raw.CallAsync(100, new GetSettingsCall(), readCts.Token);
        settings.Should().BeOfType<SettingsReply>();
    }

    [Fact]
    public async Task Seventeenth_connection_is_refused_with_overloaded_and_closing_one_frees_a_slot()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var clients = new List<RawDaemonClient>();
        try
        {
            for (var index = 0; index < DaemonLimits.MaxConnections; index++)
            {
                var client = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
                    .WaitAsync(Timeout);
                client.Hello.Should().NotBeNull("connection {0}", index);
                clients.Add(client);
            }
            fixture.Server!.ActiveConnections.Should().Be(DaemonLimits.MaxConnections);

            await using (var rejected = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
                             .WaitAsync(Timeout))
            {
                rejected.Hello.Should().BeNull();
                rejected.HelloError.Should().NotBeNull();
                rejected.HelloError!.Code.Should().Be(DaemonErrorCodes.Overloaded);
                rejected.HelloError.Details!["maxConnections"].Should().Be(
                    DaemonLimits.MaxConnections.ToString(CultureInfo.InvariantCulture));
            }

            await clients[0].DisposeAsync();
            clients.RemoveAt(0);
            await WaitUntilAsync(
                () => fixture.Server!.ActiveConnections < DaemonLimits.MaxConnections,
                Timeout);

            await using var replacement = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths)
                .WaitAsync(Timeout);
            replacement.Hello.Should().NotBeNull();
            replacement.HelloError.Should().BeNull();
        }
        finally
        {
            foreach (var client in clients)
                await client.DisposeAsync();
        }
    }

    [Fact]
    public async Task Seventeenth_stream_is_refused_and_stream_cancel_frees_a_slot()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();
        var status = (StatusReply)await raw.CallAsync(1000, new StatusCall());
        var snapshot = status.Status;
        var cursor = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);

        var streamIds = new List<uint>();
        for (var index = 1u; index <= DaemonLimits.MaxStreamsPerConnection; index++)
        {
            var reply = await raw.CallAsync(
                index, new WatchStateCall(cursor, null)).WaitAsync(Timeout);
            var opened = reply.Should().BeOfType<StreamOpenedReply>().Subject;
            streamIds.Add(opened.StreamId);
        }
        streamIds.Should().OnlyHaveUniqueItems();

        var refused = await ClientTestData.CaptureApiExceptionAsync(
            () => raw.CallAsync(
                (uint)(DaemonLimits.MaxStreamsPerConnection + 1),
                new WatchStateCall(cursor, null)).WaitAsync(Timeout));
        refused.Error.Code.Should().Be(DaemonErrorCodes.Overloaded);
        refused.Error.Details!["maxStreamsPerConnection"].Should().Be(
            DaemonLimits.MaxStreamsPerConnection.ToString(CultureInfo.InvariantCulture));

        await raw.WriteFrameAsync(
            DaemonFrameKind.StreamControl, streamIds[0], new StreamCancel());
        var reopened = await raw.CallAsync(
            (uint)(DaemonLimits.MaxStreamsPerConnection + 2),
            new WatchStateCall(cursor, null)).WaitAsync(Timeout);
        var reopenedId = reopened.Should().BeOfType<StreamOpenedReply>().Subject.StreamId;
        reopenedId.Should().NotBe(streamIds[0]);
        streamIds[0] = reopenedId;

        foreach (var streamId in streamIds)
        {
            await raw.WriteFrameAsync(
                DaemonFrameKind.StreamControl, streamId, new StreamCancel());
        }
        await WaitUntilAsync(() => fixture.Server!.ActiveStreams == 0, Timeout);
    }

    [Fact]
    public async Task Stalled_operation_watcher_overflows_with_resync_error_without_blocking_producer()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            MaxStreamQueueFrames = 4,
            MaxStreamQueueBytes = 64 * 1024,
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generation = fixture.Server!.Launcher.Generations.Current;
        var handle = await generation.StartOperationAsync<GameTarget>(
            "stall-op-1",
            "stall-op-fp",
            "Stalled watcher operation",
            "test.stall",
            async (context, ct) =>
            {
                await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                var line = new string('x', 20_000);
                for (var index = 0; index < 140; index++)
                {
                    context.Log("info", line);
                    await Task.Delay(2, ct).ConfigureAwait(false);
                }
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });

        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();
        var opened = (StreamOpenedReply)await raw.CallAsync(
            1, new WatchOperationCall(handle.OperationId, 0)).WaitAsync(Timeout);
        opened.StreamId.Should().NotBe(0);

        gate.TrySetResult();
        // The raw client deliberately does not read while the operation emits large log lines;
        // the producer must still run to completion and another client must keep working.
        OperationSummary? summary = null;
        await WaitUntilAsync(
            () =>
            {
                summary = fixture.Server!.Launcher.Core.Operations
                    .GetOperationAsync(handle.OperationId, CancellationToken.None)
                    .GetAwaiter().GetResult();
                return summary is { Status: OperationStatus.Succeeded };
            },
            Timeout);
        summary!.Status.Should().Be(OperationStatus.Succeeded);

        await using var healthy = fixture.CreateClient();
        (await healthy.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();

        // Drain what the stalled socket buffered and observe the terminal stream control.
        var events = 0;
        var sawLog = false;
        using var readCts = new CancellationTokenSource(Timeout);
        while (true)
        {
            var header = await raw.ReadHeaderAsync(readCts.Token);
            header.Should().NotBeNull();
            if (header!.Value.Kind == DaemonFrameKind.Event)
            {
                var streamEvent = await raw.ReadStreamEventAsync(header.Value, readCts.Token);
                var operationEvent = streamEvent.Should().BeOfType<OperationStreamEvent>()
                    .Subject.Event;
                events++;
                if (operationEvent is OperationLogEvent log)
                {
                    sawLog = true;
                    Encoding.UTF8.GetByteCount(log.Message).Should()
                        .BeLessThanOrEqualTo(DaemonLimits.MaxLogLineUtf8Bytes);
                }
                continue;
            }
            header.Value.Kind.Should().Be(DaemonFrameKind.StreamControl);
            header.Value.CorrelationId.Should().Be(opened.StreamId);
            var control = await raw.ReadStreamControlAsync(header.Value, readCts.Token);
            var error = control.Should().BeOfType<StreamError>().Subject.Error;
            error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
            break;
        }
        events.Should().BeGreaterThan(0);
        sawLog.Should().BeTrue();
        handle.WaitAsync().WaitAsync(Timeout).Result.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Stalled_state_watcher_overflows_with_typed_stream_error_without_blocking_state()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync(options: new DaemonProcessOptions
        {
            ExternalRevision = static () => 0,
            MaxStreamQueueFrames = 4,
            MaxStreamQueueBytes = 64 * 1024,
            ShutdownGrace = TimeSpan.FromSeconds(2),
            SignalGrace = TimeSpan.FromSeconds(2),
            SessionCloseWait = TimeSpan.FromMilliseconds(250),
            ReplyFlushTimeout = TimeSpan.FromSeconds(1),
        });
        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        raw.Hello.Should().NotBeNull();
        var status = (StatusReply)await raw.CallAsync(1000, new StatusCall());
        var snapshot = status.Status;
        var cursor = new StateCursor(
            snapshot.StateRevision, snapshot.CatalogGeneration, snapshot.DaemonEpoch);
        var opened = (StreamOpenedReply)await raw.CallAsync(
            1, new WatchStateCall(cursor, null)).WaitAsync(Timeout);

        // Publish enough small state events to fill the socket buffers; the server must end only
        // this stalled stream with a typed error while the hub keeps serving.
        var state = fixture.Server!.Launcher.Core.State;
        for (var index = 0; index < 12_000; index++)
            state.PublishDomain("test.domain", gameId: "fixture", targetId: "target");

        await using var healthy = fixture.CreateClient();
        (await healthy.GetSettingsAsync().WaitAsync(Timeout)).Settings.Should().NotBeEmpty();

        var events = 0;
        using var readCts = new CancellationTokenSource(Timeout);
        while (true)
        {
            var header = await raw.ReadHeaderAsync(readCts.Token);
            header.Should().NotBeNull();
            if (header!.Value.Kind == DaemonFrameKind.Event)
            {
                _ = await raw.ReadStreamEventAsync(header.Value, readCts.Token);
                events++;
                continue;
            }
            header.Value.Kind.Should().Be(DaemonFrameKind.StreamControl);
            header.Value.CorrelationId.Should().Be(opened.StreamId);
            var control = await raw.ReadStreamControlAsync(header.Value, readCts.Token);
            var error = control.Should().BeOfType<StreamError>().Subject.Error;
            error.Code.Should().Be(DaemonErrorCodes.Overloaded);
            break;
        }
        events.Should().BeGreaterThan(0);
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
