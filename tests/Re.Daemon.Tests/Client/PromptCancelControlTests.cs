using System.Collections.Concurrent;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class PromptCancelControlTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Answer_prompt_sends_typed_answer_and_returns_result()
    {
        await using var daemon = new TestDaemon();
        var received = new ConcurrentQueue<AnswerPromptCall>();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var answer = (AnswerPromptCall)call;
            received.Enqueue(answer);
            await connection.SendReplyAsync(
                correlation,
                new PromptAnswerReply(new PromptAnswerResult(answer.OperationId == "op_open")),
                ct);
        };
        await using var client = daemon.CreateClient();
        var answer = new PromptAnswer(
            "prompt-1", Confirmed: true, Text: "secret-answer", SelectedIndex: 2);

        var accepted = await client.AnswerPromptAsync("op_open", answer).WaitAsync(Timeout);
        var stale = await client.AnswerPromptAsync("op_closed", answer).WaitAsync(Timeout);

        accepted.Accepted.Should().BeTrue();
        stale.Accepted.Should().BeFalse();
        var calls = received.ToArray();
        calls.Should().HaveCount(2);
        calls[0].OperationId.Should().Be("op_open");
        calls[0].Answer.Should().Be(answer);
    }

    [Fact]
    public async Task Cancel_operation_maps_accepted_and_finished_results()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var cancel = (CancelOperationCall)call;
            await connection.SendReplyAsync(
                correlation,
                new CancelReply(cancel.OperationId == "op_active"
                    ? new CancelResult(true)
                    : new CancelResult(
                        false,
                        ApiErrorCodes.OperationFinished,
                        "The operation already reached a terminal state.")),
                ct);
        };
        await using var client = daemon.CreateClient();

        var active = await client.CancelOperationAsync("op_active").WaitAsync(Timeout);
        var finished = await client.CancelOperationAsync("op_done").WaitAsync(Timeout);

        active.Accepted.Should().BeTrue();
        finished.Accepted.Should().BeFalse();
        finished.Code.Should().Be(ApiErrorCodes.OperationFinished);
        finished.Message.Should().Contain("terminal");
    }

    [Fact]
    public async Task Operation_queries_map_pages_and_missing_summary()
    {
        await using var daemon = new TestDaemon();
        var summary = ClientTestData.Summary("op_1");
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case QueryOperationsCall:
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationsPageReply(
                            new Page<OperationSummary>(
                                [summary], null, "catalog-1", 1, "epoch-1")),
                        ct);
                    break;
                case GetOperationCall get:
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationSummaryReply(get.OperationId == "op_1" ? summary : null),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var page = await client.QueryOperationsAsync(
            new OperationsQuery(IncludeFinished: true)).WaitAsync(Timeout);
        var found = await client.GetOperationAsync("op_1").WaitAsync(Timeout);
        var missing = await client.GetOperationAsync("op_unknown").WaitAsync(Timeout);

        page.Items.Should().ContainSingle().Which.Should().Be(summary);
        found.Should().Be(summary);
        missing.Should().BeNull();
    }

    [Fact]
    public async Task Control_calls_roundtrip_drain_cancel_drain_and_reload()
    {
        await using var daemon = new TestDaemon();
        var drains = new ConcurrentQueue<DrainCall>();
        var reloads = 0;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case DrainCall drain:
                    drains.Enqueue(drain);
                    await connection.SendReplyAsync(
                        correlation, new DrainReply(drain.TimeoutSeconds <= 5), ct);
                    break;
                case CancelDrainCall:
                    await connection.SendReplyAsync(correlation, new ControlOkReply(), ct);
                    break;
                case ReloadCall:
                    Interlocked.Increment(ref reloads);
                    await connection.SendReplyAsync(
                        correlation,
                        new ReloadReply(
                            "gen-2", "digest-2", "permissive", "4", ["mod"]),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var drained = await client.DrainForUpdateAsync(TimeSpan.FromSeconds(5))
            .WaitAsync(Timeout);
        drained.Should().BeTrue();
        await client.CancelDrainAsync().WaitAsync(Timeout);
        var reload = await client.ReloadAsync().WaitAsync(Timeout);

        reload.CatalogGeneration.Should().Be("gen-2");
        reload.ChangedModules.Should().Equal("mod");
        var drainCalls = drains.ToArray();
        drainCalls.Should().ContainSingle().Which.TimeoutSeconds.Should().Be(5);
        reloads.Should().Be(1);
    }

    [Fact]
    public async Task Drain_busy_and_reload_failure_surface_typed_api_errors()
    {
        await using var daemon = new TestDaemon();
        var busy = true;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is DrainCall)
            {
                if (busy)
                {
                    await connection.SendErrorAsync(
                        correlation,
                        new ApiError(
                            ApiErrorCodes.DaemonBusy,
                            "Active operations are still running.",
                            new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["activeOperationIds"] = "op_1,op_2",
                                ["activeCount"] = "2",
                            }),
                        ct);
                }
                else
                {
                    await connection.SendReplyAsync(correlation, new DrainReply(false), ct);
                }
            }
            else if (call is ReloadCall)
            {
                await connection.SendErrorAsync(
                    correlation,
                    new ApiError(
                        ApiErrorCodes.CatalogReloadFailed,
                        "The catalog generation could not be reloaded."),
                    ct);
            }
        };
        await using var client = daemon.CreateClient();

        var drainError = await ClientTestData.CaptureApiExceptionAsync(
            () => client.DrainForUpdateAsync(TimeSpan.FromSeconds(1)));
        drainError.Error.Code.Should().Be(ApiErrorCodes.DaemonBusy);
        drainError.Error.Details!["activeOperationIds"].Should().Be("op_1,op_2");
        drainError.Error.Details!["activeCount"].Should().Be("2");

        busy = false;
        var notDrained = await client.DrainForUpdateAsync(TimeSpan.FromSeconds(1))
            .WaitAsync(Timeout);
        notDrained.Should().BeFalse();

        var reloadError = await ClientTestData.CaptureApiExceptionAsync(
            () => client.ReloadAsync());
        reloadError.Error.Code.Should().Be(ApiErrorCodes.CatalogReloadFailed);
    }

    [Fact]
    public async Task Control_status_call_returns_snapshot()
    {
        await using var daemon = new TestDaemon();
        var snapshot = new DaemonStatusSnapshot(
            "daemon-test",
            DaemonWire.WireVersion,
            ApplicationApiVersion.Major,
            ApplicationApiVersion.Minor,
            "epoch-1",
            4242,
            "4",
            "catalog-1",
            "digest-1",
            "permissive",
            1,
            ClientTestData.At,
            0,
            1,
            0,
            false,
            daemon.Capabilities,
            DaemonLimits.MaxFrameBytes,
            DaemonLimits.MaxEventHistory,
            DaemonLimits.MaxRetainedOperations,
            DaemonLimits.MaxConcurrentCallsPerConnection,
            DaemonLimits.MaxStreamsPerConnection);
        daemon.CallHandler = (connection, call, correlation, ct) =>
            call is StatusCall
                ? connection.SendReplyAsync(correlation, new StatusReply(snapshot), ct)
                : Task.CompletedTask;
        await using var client = daemon.CreateClient();

        var status = await client.GetStatusAsync().WaitAsync(Timeout);

        status.Listening.Should().BeTrue();
        status.Compatible.Should().BeTrue();
        status.Running.Should().BeTrue();
        status.Snapshot.Should().Be(snapshot);
        status.Pid.Should().BeNull();
        status.PidAlive.Should().BeFalse();
        status.Endpoint.Should().Be(daemon.Paths.Endpoint);
    }
}
