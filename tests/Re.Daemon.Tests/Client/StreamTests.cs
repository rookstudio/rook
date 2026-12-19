using System.Collections.Concurrent;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class StreamTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Operation_watch_replays_ordered_events_and_terminal_finish()
    {
        await using var daemon = new TestDaemon();
        var watched = new TaskCompletionSource<WatchOperationCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var watch = (WatchOperationCall)call;
            watched.TrySetResult(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent(watch.OperationId, 1, ClientTestData.At, "info", "one"),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationProgressEvent(
                    watch.OperationId,
                    2,
                    ClientTestData.At,
                    new OperationProgress(
                        watch.OperationId,
                        OperationStatus.Running,
                        "stage",
                        "Stage",
                        0.5,
                        1,
                        2,
                        0,
                        0)),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationFinishedEvent(
                    watch.OperationId,
                    3,
                    ClientTestData.At,
                    OperationStatus.Succeeded,
                    "done",
                    null,
                    null,
                    []),
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<OperationEvent>();
        await foreach (var evt in client.WatchOperationAsync("op_1", 0))
            events.Add(evt);

        events.Should().HaveCount(3);
        events.Select(evt => evt.Sequence).Should().Equal(1, 2, 3);
        events[0].Should().BeOfType<OperationLogEvent>();
        events[1].Should().BeOfType<OperationProgressEvent>();
        events[2].Should().BeOfType<OperationFinishedEvent>();
        var call = await watched.Task.WaitAsync(Timeout);
        call.OperationId.Should().Be("op_1");
        call.AfterSequence.Should().Be(0);
    }

    [Fact]
    public async Task Operation_watch_sequence_gap_reopens_from_last_good_sequence()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchOperationCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var watch = (WatchOperationCall)call;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (watch.AfterSequence == 0)
            {
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent("op_gap", 1, ClientTestData.At, "info", "one"),
                    ct);
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent("op_gap", 3, ClientTestData.At, "info", "three"),
                    ct);
                return;
            }
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_gap", 2, ClientTestData.At, "info", "two"),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_gap", 3, ClientTestData.At, "info", "three"),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationFinishedEvent(
                    "op_gap", 4, ClientTestData.At, OperationStatus.Succeeded, "done", null, null, []),
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<OperationEvent>();
        await foreach (var evt in client.WatchOperationAsync("op_gap", 0))
            events.Add(evt);

        events.Select(evt => evt.Sequence).Should().Equal(1, 2, 3, 4);
        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[0].AfterSequence.Should().Be(0);
        calls[1].AfterSequence.Should().Be(1);
    }

    [Fact]
    public async Task Operation_watch_persistent_sequence_gap_throws_resync_required()
    {
        await using var daemon = new TestDaemon();
        var watches = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            Interlocked.Increment(ref watches);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_gap", 2, ClientTestData.At, "info", "gap"),
                ct);
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await foreach (var _ in client.WatchOperationAsync("op_gap", 0))
            {
            }
        });

        error.Error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
        watches.Should().Be(2);
    }

    [Fact]
    public async Task Operation_watch_stream_error_and_missing_operation_map_to_typed_errors()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var watch = (WatchOperationCall)call;
            if (watch.OperationId == "op_trimmed")
            {
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendStreamErrorAsync(
                    stream,
                    new ApiError(
                        ApiErrorCodes.OperationResyncRequired,
                        "The requested replay position is older than retained history.",
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["earliestSequence"] = "5",
                            ["lastSequence"] = "10",
                        }),
                    ct);
                return;
            }
            await connection.SendErrorAsync(
                correlation,
                new ApiError(
                    ApiErrorCodes.OperationNotFound,
                    "Operation 'op_missing' is not hosted by this daemon."),
                ct);
        };
        await using var client = daemon.CreateClient();

        var trimmed = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await foreach (var _ in client.WatchOperationAsync("op_trimmed", 0))
            {
            }
        });
        trimmed.Error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
        trimmed.Error.Details!["earliestSequence"].Should().Be("5");

        var missing = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await foreach (var _ in client.WatchOperationAsync("op_missing", 0))
            {
            }
        });
        missing.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Operation_watch_reconnects_and_replays_after_connection_loss()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchOperationCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var watch = (WatchOperationCall)call;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (connection.Id == 1)
            {
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent("op_replay", 1, ClientTestData.At, "info", "one"),
                    ct);
                connection.Close();
                return;
            }
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_replay", 2, ClientTestData.At, "info", "two"),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationFinishedEvent(
                    "op_replay", 3, ClientTestData.At, OperationStatus.Succeeded, "done", null, null, []),
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<OperationEvent>();
        await foreach (var evt in client.WatchOperationAsync("op_replay", 0))
            events.Add(evt);

        events.Select(evt => evt.Sequence).Should().Equal(1, 2, 3);
        daemon.ConnectCount.Should().Be(2);
        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[1].AfterSequence.Should().Be(1);
    }

    [Fact]
    public async Task Operation_watch_overflow_fails_with_resync_and_cancels_only_the_stream()
    {
        await using var daemon = new TestDaemon();
        var sendRest = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var eventsSent = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var streamOpened = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is WatchOperationCall)
            {
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent("op_over", 1, ClientTestData.At, "info", "one"),
                    ct);
                streamOpened.TrySetResult(stream);
                await sendRest.Task.WaitAsync(ct);
                for (long sequence = 2; sequence <= 300; sequence++)
                {
                    await connection.SendOperationEventAsync(
                        stream,
                        new OperationLogEvent(
                            "op_over", sequence, ClientTestData.At, "info", "line " + sequence),
                        ct);
                }
                eventsSent.TrySetResult();
            }
            else if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        await using var client = daemon.CreateClient();
        await using var enumerator = client
            .WatchOperationAsync("op_over", 0)
            .GetAsyncEnumerator();

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.Sequence.Should().Be(1);
        var streamId = await streamOpened.Task.WaitAsync(Timeout);
        sendRest.TrySetResult();
        await eventsSent.Task.WaitAsync(Timeout);
        // The reply is ordered after every event on the wire, so all 300 events have been
        // processed by the client reader (and the stalled consumer queue overflowed) when it lands.
        await client.GetSettingsAsync().WaitAsync(Timeout);

        var error = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await enumerator.MoveNextAsync();
        });
        error.Error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
        var connection = daemon.Connections.Should().ContainSingle().Subject;
        var cancelled = await connection.FirstStreamCancel.WaitAsync(Timeout);
        cancelled.Should().Be(streamId);
        daemon.Calls.Should().NotContain(call => call is CancelOperationCall);
    }

    [Fact]
    public async Task Operation_watch_caller_cancellation_cancels_the_tail_only()
    {
        await using var daemon = new TestDaemon();
        var opened = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is WatchOperationCall)
            {
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent("op_cancel", 1, ClientTestData.At, "info", "one"),
                    ct);
                opened.TrySetResult(stream);
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
            }
        };
        await using var client = daemon.CreateClient();
        using var cts = new CancellationTokenSource();
        await using var enumerator = client
            .WatchOperationAsync("op_cancel", 0, cts.Token)
            .GetAsyncEnumerator(cts.Token);

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        var streamId = await opened.Task.WaitAsync(Timeout);
        cts.Cancel();
        try
        {
            await enumerator.MoveNextAsync();
            Assert.Fail("Cancelling the watch must end the enumerator.");
        }
        catch (OperationCanceledException)
        {
        }

        var connection = daemon.Connections.Should().ContainSingle().Subject;
        var cancelled = await connection.FirstStreamCancel.WaitAsync(Timeout);
        cancelled.Should().Be(streamId);
        daemon.Calls.Should().NotContain(call => call is CancelOperationCall);
    }

    [Fact]
    public async Task State_watch_passes_resync_and_tracks_cursor_across_reconnect()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchStateCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var watch = (WatchStateCall)call;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (connection.Id == 1)
            {
                await connection.SendStateEventAsync(
                    stream,
                    new DomainChangedEvent(6, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                await connection.SendStateEventAsync(
                    stream,
                    new CatalogChangedEvent(
                        7,
                        ClientTestData.At,
                        "gen-2",
                        "digest-2",
                        "permissive",
                        "4",
                        ["mod"])
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                daemon.CatalogGeneration = "gen-2";
                daemon.CatalogDigest = "digest-2";
                connection.Close();
                return;
            }
            await connection.SendStateEventAsync(
                stream,
                new ResyncRequiredEvent(8, ClientTestData.At, StateResyncReasons.EpochChanged)
                {
                    CatalogGeneration = "gen-2",
                    DaemonEpoch = "epoch-2",
                },
                ct);
            await connection.SendStateEventAsync(
                stream,
                new DomainChangedEvent(9, ClientTestData.At, "settings")
                {
                    DaemonEpoch = "epoch-2",
                },
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<StateEvent>();
        await foreach (var evt in client.WatchStateAsync(new StateCursor(5, "gen-1", "epoch-1")))
            events.Add(evt);

        events.Should().HaveCount(4);
        events[0].Should().BeOfType<DomainChangedEvent>().Which.Revision.Should().Be(6);
        events[1].Should().BeOfType<CatalogChangedEvent>()
            .Which.CatalogGeneration.Should().Be("gen-2");
        var resync = events[2].Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.EpochChanged);
        resync.CatalogGeneration.Should().Be("gen-2");
        resync.DaemonEpoch.Should().Be("epoch-2");
        events[3].Should().BeOfType<DomainChangedEvent>().Which.Revision.Should().Be(9);

        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[0].Cursor.Should().Be(new StateCursor(5, "gen-1", "epoch-1"));
        calls[1].Cursor.Should().Be(new StateCursor(7, "gen-2", "epoch-1"));
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public async Task State_watch_overflow_drops_pending_and_emits_synthetic_stream_overflow_resync()
    {
        await using var daemon = new TestDaemon();
        var sendRest = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var eventsSent = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sendTail = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is WatchStateCall)
            {
                var stream = connection.NextStreamId();
                await connection.OpenStreamAsync(correlation, stream, ct);
                await connection.SendStateEventAsync(
                    stream,
                    new DomainChangedEvent(1, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                opened.TrySetResult(stream);
                await sendRest.Task.WaitAsync(ct);
                for (long revision = 2; revision <= 300; revision++)
                {
                    await connection.SendStateEventAsync(
                        stream,
                        new DomainChangedEvent(revision, ClientTestData.At, "settings")
                        {
                            DaemonEpoch = "epoch-1",
                        },
                        ct);
                }
                eventsSent.TrySetResult();
                await sendTail.Task.WaitAsync(ct);
                await connection.SendStateEventAsync(
                    stream,
                    new DomainChangedEvent(301, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                await connection.SendStreamEndAsync(stream, ct);
            }
            else if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        await using var client = daemon.CreateClient();
        await using var enumerator = client
            .WatchStateAsync(new StateCursor(0, "catalog-1", "epoch-1"))
            .GetAsyncEnumerator();

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.Should().BeOfType<DomainChangedEvent>().Which.Revision.Should().Be(1);
        await opened.Task.WaitAsync(Timeout);
        sendRest.TrySetResult();
        await eventsSent.Task.WaitAsync(Timeout);
        await client.GetSettingsAsync().WaitAsync(Timeout);
        sendTail.TrySetResult();

        var events = new List<StateEvent>();
        while (await enumerator.MoveNextAsync())
            events.Add(enumerator.Current);

        events.Should().HaveCount(44);
        var synthetic = events[0].Should().BeOfType<ResyncRequiredEvent>().Subject;
        synthetic.Reason.Should().Be(StateResyncReasons.StreamOverflow);
        synthetic.Revision.Should().Be(258);
        synthetic.DaemonEpoch.Should().Be("epoch-1");
        events.Skip(1).Select(evt => evt.Revision).Should().Equal(
            Enumerable.Range(259, 300 - 259 + 1).Select(value => (long)value).Append(301L));
        daemon.Calls.Should().NotContain(call => call is CancelOperationCall);
    }

    [Fact]
    public async Task State_watch_resets_cursor_revision_on_daemon_epoch_change()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchStateCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is not WatchStateCall watch)
                return;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (connection.Id == 1)
            {
                await connection.SendStateEventAsync(
                    stream,
                    new DomainChangedEvent(10, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                connection.Close();
                return;
            }
            if (connection.Id == 2)
            {
                daemon.Epoch = "epoch-2";
                await connection.SendStateEventAsync(
                    stream,
                    new ResyncRequiredEvent(
                        2, ClientTestData.At, StateResyncReasons.EpochChanged)
                    {
                        CatalogGeneration = "catalog-1",
                        DaemonEpoch = "epoch-2",
                    },
                    ct);
                connection.Close();
                return;
            }
            await connection.SendStateEventAsync(
                stream,
                new DomainChangedEvent(3, ClientTestData.At, "settings")
                {
                    DaemonEpoch = "epoch-2",
                },
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        await using var client = daemon.CreateClient();

        var events = new List<StateEvent>();
        await foreach (var evt in client.WatchStateAsync(
                           new StateCursor(0, "catalog-1", "epoch-1")))
        {
            events.Add(evt);
        }

        events.Select(evt => evt.Revision).Should().Equal(10, 2, 3);
        var calls = watches.ToArray();
        calls.Should().HaveCount(3);
        calls[0].Cursor.Should().Be(new StateCursor(0, "catalog-1", "epoch-1"));
        calls[1].Cursor.Should().Be(new StateCursor(10, "catalog-1", "epoch-1"));
        calls[2].Cursor.Should().Be(new StateCursor(2, "catalog-1", "epoch-2"));
        client.RequiresResync.Should().BeFalse();
    }

    [Fact]
    public async Task Cancellation_racing_stream_opened_reply_removes_slot_and_cancels_server_stream()
    {
        await using var daemon = new TestDaemon { MaxStreamsPerConnection = 1 };
        var firstStream = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStream = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is not WatchOperationCall watch)
                return;
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            (watch.OperationId == "op_race" ? firstStream : secondStream).TrySetResult(stream);
        };
        var options = daemon.CreateOptions();
        var hello = new HelloRequest(
            string.Empty,
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "test-client",
            "1.0.0",
            "4");
        var opened = await DaemonConnection.OpenAsync(
            daemon, options, hello, CancellationToken.None);
        await using var connection = opened.Connection;
        using var cts = new CancellationTokenSource();
        var slot = new AttachCancelingStreamSlot(cts);

        try
        {
            await connection.OpenStreamAsync(
                    new WatchOperationCall("op_race", 0),
                    slot,
                    timeout: null,
                    cts.Token)
                .WaitAsync(Timeout);
            Assert.Fail("The cancellation racing the stream reply must throw.");
        }
        catch (OperationCanceledException)
        {
        }

        var racedStreamId = await firstStream.Task.WaitAsync(Timeout);
        var server = daemon.Connections.Should().ContainSingle().Subject;
        (await server.FirstStreamCancel.WaitAsync(Timeout)).Should().Be(racedStreamId);

        await using var secondHandle = await connection.OpenStreamAsync(
                new WatchOperationCall("op_ok", 0),
                new OperationStreamSlot(),
                timeout: null,
                CancellationToken.None)
            .WaitAsync(Timeout);
        var healthyStreamId = await secondStream.Task.WaitAsync(Timeout);
        healthyStreamId.Should().NotBe(racedStreamId);
    }

    [Fact]
    public async Task State_watch_catalog_mismatch_notifies_active_subscriber_and_new_watch_clears_resync()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case WatchStateCall watch:
                {
                    var stream = connection.NextStreamId();
                    await connection.OpenStreamAsync(correlation, stream, ct);
                    if (connection.Id == 1 && watch.Cursor.CatalogGeneration == "catalog-1")
                    {
                        await connection.SendStateEventAsync(
                            stream,
                            new DomainChangedEvent(1, ClientTestData.At, "settings")
                            {
                                DaemonEpoch = "epoch-1",
                            },
                            ct);
                        return;
                    }
                    await connection.SendStreamEndAsync(stream, ct);
                    break;
                }
                case GetSettingsCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingsReply(), ct);
                    break;
                case SetSettingCall set:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.SettingReply(set.Key, set.Value), ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();
        var watch = client.WatchStateAsync(new StateCursor(0, "catalog-1", "epoch-1"));
        await using var enumerator = watch.GetAsyncEnumerator();

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        enumerator.Current.Revision.Should().Be(1);

        daemon.CatalogGeneration = "catalog-2";
        daemon.CatalogDigest = "digest-2";
        daemon.StateRevision = 7;
        daemon.CloseAllConnections();

        (await enumerator.MoveNextAsync().AsTask().WaitAsync(Timeout)).Should().BeTrue();
        var resync = enumerator.Current.Should().BeOfType<ResyncRequiredEvent>().Subject;
        resync.Reason.Should().Be(StateResyncReasons.CatalogChanged);
        resync.Revision.Should().Be(7);
        resync.CatalogGeneration.Should().Be("catalog-2");
        resync.DaemonEpoch.Should().Be("epoch-1");

        (await enumerator.MoveNextAsync().AsTask().WaitAsync(Timeout)).Should().BeFalse();
        client.RequiresResync.Should().BeTrue();

        var blocked = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync("theme", "light", WriteGrant));
        blocked.Error.Code.Should().Be(DaemonErrorCodes.ReloadRequired);
        await client.GetSettingsAsync().WaitAsync(Timeout);

        await foreach (var _ in client.WatchStateAsync(
                           new StateCursor(7, "catalog-2", "epoch-1")))
        {
        }
        client.RequiresResync.Should().BeFalse();
        var view = await client.SetSettingAsync("theme", "light", WriteGrant).WaitAsync(Timeout);
        view.Value.Should().Be("light");
    }

    private sealed class AttachCancelingStreamSlot : DaemonStreamSlot
    {
        private readonly CancellationTokenSource _cts;

        internal AttachCancelingStreamSlot(CancellationTokenSource cts)
        {
            _cts = cts;
        }

        internal override void Attach(DaemonConnection connection, uint streamId)
        {
            base.Attach(connection, streamId);
            _cts.Cancel();
        }

        internal override void Enqueue(DaemonStreamEvent evt, int payloadBytes)
        {
        }

        internal override void Complete()
        {
        }

        internal override void Fail(ApiException error)
        {
        }
    }
}
