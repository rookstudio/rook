using System.Collections.Concurrent;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class ReconnectAndRetryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static ConsentGrant WriteGrant => new(Granted: [EffectKind.Write]);

    [Fact]
    public async Task Retryable_read_reconnects_and_succeeds_after_connection_loss()
    {
        await using var daemon = new TestDaemon();
        var calls = new ConcurrentQueue<DaemonCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            calls.Enqueue(call);
            if (connection.Id == 1)
            {
                connection.Close();
                return;
            }
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingsReply(), ct);
        };
        await using var client = daemon.CreateClient();

        var settings = await client.GetSettingsAsync().WaitAsync(Timeout);

        settings.CatalogGeneration.Should().Be("catalog-1");
        daemon.ConnectCount.Should().Be(2);
        calls.Should().HaveCount(2);
        calls.Should().OnlyContain(call => call is GetSettingsCall);
    }

    [Fact]
    public async Task Non_retryable_mutation_fails_connection_closed_without_resend()
    {
        await using var daemon = new TestDaemon();
        var setCalls = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is SetSettingCall)
            {
                Interlocked.Increment(ref setCalls);
                if (connection.Id == 1)
                {
                    connection.Close();
                    return;
                }
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingReply("theme", "light"), ct);
                return;
            }
            if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SetSettingAsync("theme", "light", WriteGrant));
        error.Error.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        setCalls.Should().Be(1);
        daemon.ConnectCount.Should().Be(1);

        await client.GetSettingsAsync().WaitAsync(Timeout);
        daemon.ConnectCount.Should().Be(2);
        setCalls.Should().Be(1);
    }

    [Fact]
    public async Task Non_retryable_surface_edit_fails_connection_closed_without_resend()
    {
        await using var daemon = new TestDaemon();
        var editCalls = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is EditSurfaceCall)
            {
                Interlocked.Increment(ref editCalls);
                connection.Close();
            }
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.EditSurfaceAsync(
                new SurfaceEdit("library.catalog", SurfaceEditKinds.SetFavorite)
                {
                    ItemId = "fixture:game",
                    Value = true,
                }));

        error.Error.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        editCalls.Should().Be(1);
        daemon.ConnectCount.Should().Be(1);
    }

    [Fact]
    public async Task Non_retryable_control_call_is_not_resent_after_connection_loss()
    {
        await using var daemon = new TestDaemon();
        var drainCalls = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is DrainCall)
            {
                Interlocked.Increment(ref drainCalls);
                connection.Close();
            }
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.DrainForUpdateAsync(TimeSpan.FromSeconds(1)));

        error.Error.Code.Should().Be(DaemonErrorCodes.ConnectionClosed);
        drainCalls.Should().Be(1);
    }

    [Fact]
    public async Task Reconnect_exhaustion_throws_typed_unavailable()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is GetSettingsCall)
            {
                daemon.Accepting = false;
                connection.Close();
            }
        };
        var options = daemon.CreateOptions() with
        {
            ReconnectAttempts = 2,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(1),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(2),
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());

        error.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
        daemon.ConnectCount.Should().Be(1);
    }

    [Fact]
    public async Task Reconnect_handshake_skew_is_not_retried()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (connection.Id == 1)
            {
                daemon.WireVersion = 2;
                connection.Close();
                return;
            }
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingsReply(), ct);
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingsAsync());

        error.Error.Code.Should().Be(DaemonErrorCodes.ProtocolMismatch);
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public async Task Operation_watch_reopen_retries_unavailable_with_backoff_and_recovers()
    {
        await using var daemon = new TestDaemon();
        var watches = new ConcurrentQueue<WatchOperationCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is not WatchOperationCall watch)
                return;
            watches.Enqueue(watch);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            if (watch.AfterSequence == 0)
            {
                await connection.SendOperationEventAsync(
                    stream,
                    new OperationLogEvent(
                        "op_restart", 1, ClientTestData.At, "info", "one"),
                    ct);
                daemon.FailNextConnects = 2;
                connection.Close();
                return;
            }
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_restart", 2, ClientTestData.At, "info", "two"),
                ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationFinishedEvent(
                    "op_restart",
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
        var options = daemon.CreateOptions() with
        {
            ReconnectAttempts = 3,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(2),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(8),
        };
        await using var client = new DaemonClient(options);

        var events = new List<OperationEvent>();
        await foreach (var evt in client.WatchOperationAsync("op_restart", 0))
            events.Add(evt);

        events.Select(evt => evt.Sequence).Should().Equal(1, 2, 3);
        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[1].AfterSequence.Should().Be(1);
        daemon.ConnectAttempts.Should().Be(4, "the initial connect, two unavailable reopens and one success");
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public async Task State_watch_reopen_retries_unavailable_with_backoff_and_resumes_cursor()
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
                    new DomainChangedEvent(1, ClientTestData.At, "settings")
                    {
                        DaemonEpoch = "epoch-1",
                    },
                    ct);
                daemon.FailNextConnects = 2;
                connection.Close();
                return;
            }
            await connection.SendStateEventAsync(
                stream,
                new DomainChangedEvent(2, ClientTestData.At, "settings")
                {
                    DaemonEpoch = "epoch-1",
                },
                ct);
            await connection.SendStreamEndAsync(stream, ct);
        };
        var options = daemon.CreateOptions() with
        {
            ReconnectAttempts = 3,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(2),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(8),
        };
        await using var client = new DaemonClient(options);

        var events = new List<StateEvent>();
        await foreach (var evt in client.WatchStateAsync(
                           new StateCursor(0, "catalog-1", "epoch-1")))
        {
            events.Add(evt);
        }

        events.Select(evt => evt.Revision).Should().Equal(1, 2);
        var calls = watches.ToArray();
        calls.Should().HaveCount(2);
        calls[1].Cursor.Should().Be(new StateCursor(1, "catalog-1", "epoch-1"));
        daemon.ConnectAttempts.Should().Be(4);
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public async Task Watch_reopen_exhaustion_counts_unavailable_against_loss_budget()
    {
        await using var daemon = new TestDaemon();
        var watches = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is not WatchOperationCall)
                return;
            Interlocked.Increment(ref watches);
            var stream = connection.NextStreamId();
            await connection.OpenStreamAsync(correlation, stream, ct);
            await connection.SendOperationEventAsync(
                stream,
                new OperationLogEvent("op_down", 1, ClientTestData.At, "info", "one"),
                ct);
            daemon.Accepting = false;
            connection.Close();
        };
        var options = daemon.CreateOptions() with
        {
            ReconnectAttempts = 2,
            ReconnectBaseDelay = TimeSpan.FromMilliseconds(2),
            ReconnectMaxDelay = TimeSpan.FromMilliseconds(4),
        };
        await using var client = new DaemonClient(options);

        var seen = 0;
        var error = await ClientTestData.CaptureApiExceptionAsync(async () =>
        {
            await foreach (var _ in client.WatchOperationAsync("op_down", 0))
                Interlocked.Increment(ref seen);
        });

        error.Error.Code.Should().Be(DaemonErrorCodes.Unavailable);
        seen.Should().Be(1);
        watches.Should().Be(1);
        daemon.ConnectAttempts.Should().Be(
            3,
            "one initial connection plus two bounded unavailable reopen attempts");
    }

    [Fact]
    public async Task Retryable_read_with_server_error_does_not_retry()
    {
        await using var daemon = new TestDaemon();
        var calls = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            Interlocked.Increment(ref calls);
            await connection.SendErrorAsync(
                correlation,
                new ApiError(
                    ApiErrorCodes.StaleCursor,
                    "The page cursor belongs to an older generation."),
                ct);
        };
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.QueryOperationsAsync(new OperationsQuery()));

        error.Error.Code.Should().Be(ApiErrorCodes.StaleCursor);
        calls.Should().Be(1);
    }
}
