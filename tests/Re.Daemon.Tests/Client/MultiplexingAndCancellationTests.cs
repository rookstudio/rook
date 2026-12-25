using System.Collections.Concurrent;
using FluentAssertions;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class MultiplexingAndCancellationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Concurrent_unary_calls_are_correlated_out_of_order()
    {
        await using var daemon = new TestDaemon();
        var correlations = new ConcurrentDictionary<string, uint>();
        var bothReceived = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gateA = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var gateB = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var bReplied = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var set = (GetSettingCall)call;
            correlations[set.Key] = correlation;
            if (Interlocked.Increment(ref entered) == 2)
                bothReceived.TrySetResult();
            await bothReceived.Task.WaitAsync(ct);
            if (set.Key == "a")
                await gateA.Task.WaitAsync(ct);
            else
                await gateB.Task.WaitAsync(ct);
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, "value-" + set.Key), ct);
            if (set.Key == "b")
                bReplied.TrySetResult();
        };
        await using var client = daemon.CreateClient();

        var first = client.GetSettingAsync("a");
        var second = client.GetSettingAsync("b");
        await bothReceived.Task.WaitAsync(Timeout);
        gateB.TrySetResult();
        await bReplied.Task.WaitAsync(Timeout);
        gateA.TrySetResult();

        var results = await Task.WhenAll(first, second).WaitAsync(Timeout);
        results[0].Key.Should().Be("a");
        results[0].Value.Should().Be("value-a");
        results[1].Key.Should().Be("b");
        results[1].Value.Should().Be("value-b");
        correlations["a"].Should().NotBe(0);
        correlations["b"].Should().NotBe(0);
        correlations["a"].Should().NotBe(correlations["b"]);
    }

    [Fact]
    public async Task Bounded_outstanding_calls_reject_excess_before_sending()
    {
        await using var daemon = new TestDaemon { MaxInFlightCalls = 2 };
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var bothReceived = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var received = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var set = (GetSettingCall)call;
            if (Interlocked.Increment(ref received) == 2)
                bothReceived.TrySetResult();
            await release.Task.WaitAsync(ct);
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, "ok"), ct);
        };
        await using var client = daemon.CreateClient();

        var first = client.GetSettingAsync("a");
        var second = client.GetSettingAsync("b");
        await bothReceived.Task.WaitAsync(Timeout);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingAsync("c"));
        error.Error.Code.Should().Be(DaemonErrorCodes.Overloaded);
        error.Error.Details!["maxInFlightCalls"].Should().Be("2");
        received.Should().Be(2);

        release.TrySetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(Timeout);
        results.Should().OnlyContain(view => view.Value == "ok");
    }

    [Fact]
    public async Task Caller_cancellation_abandons_only_that_call()
    {
        await using var daemon = new TestDaemon();
        var slowReceived = new TaskCompletionSource<uint>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var set = (GetSettingCall)call;
            if (set.Key == "slow")
            {
                slowReceived.TrySetResult(correlation);
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return;
            }
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, "ok"), ct);
        };
        await using var client = daemon.CreateClient();
        using var cts = new CancellationTokenSource();

        var slow = client.GetSettingAsync("slow", cts.Token);
        var slowCorrelation = await slowReceived.Task.WaitAsync(Timeout);
        cts.Cancel();
        try
        {
            await slow;
            Assert.Fail("The cancelled call must throw OperationCanceledException.");
        }
        catch (OperationCanceledException)
        {
        }

        var fast = await client.GetSettingAsync("fast").WaitAsync(Timeout);
        fast.Value.Should().Be("ok");

        var connection = daemon.Connections.Should().ContainSingle().Subject;
        await connection.SendReplyAsync(
            slowCorrelation, ClientTestData.SettingReply("slow", "late"));
        var after = await client.GetSettingAsync("after").WaitAsync(Timeout);
        after.Value.Should().Be("ok");
    }

    [Fact]
    public async Task Call_timeout_maps_to_typed_cancelled_and_keeps_connection_usable()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var set = (GetSettingCall)call;
            if (set.Key == "slow")
            {
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                return;
            }
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, "ok"), ct);
        };
        var options = daemon.CreateOptions() with
        {
            CallTimeout = TimeSpan.FromMilliseconds(100),
        };
        await using var client = new DaemonClient(options);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingAsync("slow"));
        error.Error.Code.Should().Be(DaemonErrorCodes.Cancelled);
        error.Error.Details!["timeoutMs"].Should().Be("100");
        error.Message.Should().Contain("timed out");

        var fast = await client.GetSettingAsync("fast").WaitAsync(Timeout);
        fast.Value.Should().Be("ok");
    }

    [Fact]
    public async Task Surface_transfer_waits_for_commit_beyond_the_unary_deadline()
    {
        await using var daemon = new TestDaemon();
        var started = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = (_, call, id, _) =>
        {
            if (call is SubmitSurfaceExchangeCall) started.TrySetResult(id);
            return Task.CompletedTask;
        };
        await using var client = new DaemonClient(daemon.CreateOptions() with
        {
            CallTimeout = TimeSpan.FromMilliseconds(100),
        });
        using var stop = new CancellationTokenSource(Timeout);
        var transfer = client.SubmitSurfaceExchangeAsync(Protocol.ProtocolTestData.SurfaceExchange(),
            new ConsentGrant("plan", "hash", [EffectKind.Write, EffectKind.Network]), stop.Token);
        if (await Task.WhenAny(transfer, started.Task) == transfer)
        {
            await transfer;
            Assert.Fail("The transfer returned before the daemon replied.");
        }
        var correlation = await started.Task.WaitAsync(stop.Token);
        // The later read must time out before the transfer receives its one reply.
        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.GetSettingAsync("slow", stop.Token));
        error.Error.Details!["timeoutMs"].Should().Be("100");
        await daemon.Connections.Single().SendReplyAsync(correlation,
            new SurfaceExchangeReply(new SurfaceExchangeResult("created")), stop.Token);
        (await transfer).Output.Should().Be("created");
    }

    [Fact]
    public async Task Concurrent_retryable_calls_share_one_reconnect()
    {
        await using var daemon = new TestDaemon();
        var firstConnectionCalls = 0;
        var allFirstCallsReceived = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var set = (GetSettingCall)call;
            if (connection.Id == 1)
            {
                if (Interlocked.Increment(ref firstConnectionCalls) == 3)
                    allFirstCallsReceived.TrySetResult();
                await allFirstCallsReceived.Task.WaitAsync(ct);
                connection.Close();
                return;
            }
            await connection.SendReplyAsync(
                correlation, ClientTestData.SettingReply(set.Key, "ok"), ct);
        };
        await using var client = daemon.CreateClient();

        var calls = Enumerable.Range(0, 3)
            .Select(index => client.GetSettingAsync("k" + index))
            .ToArray();
        var results = await Task.WhenAll(calls).WaitAsync(Timeout);

        results.Should().OnlyContain(view => view.Value == "ok");
        daemon.ConnectCount.Should().Be(2);
    }
}
