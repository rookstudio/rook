using System.Collections.Concurrent;
using FluentAssertions;
using Re.Application;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Product;
using Re.Product.Api;

namespace Re.Daemon.Tests.Client;

public sealed class OperationHandleAndOutcomeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Start_operation_returns_handle_and_completion_decodes_typed_outcome()
    {
        await using var daemon = new TestDaemon();
        var started = new TaskCompletionSource<SelectTargetCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var outcomeCall = new TaskCompletionSource<GetOperationOutcomeCall>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall select:
                    started.TrySetResult(select);
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.Started("op_1"),
                        ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    outcomeCall.TrySetResult(outcome);
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target("t1")),
                            targetContract),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var handle = await client.SelectTargetAsync(
            new TargetSelectCommand("game-1", "target-1", new ConsentGrant()),
            idempotencyKey: "my-key").WaitAsync(Timeout);

        handle.OperationId.Should().Be("op_1");
        handle.AlreadyRunning.Should().BeFalse();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.OperationId.Should().Be("op_1");
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value!.Id.Should().Be("t1");
        outcome.Error.Should().BeNull();
        outcome.Diagnostics.Should().BeEmpty();

        var selectCall = await started.Task.WaitAsync(Timeout);
        selectCall.IdempotencyKey.Should().Be("my-key");
        selectCall.Command.GameId.Should().Be("game-1");
        var outcomeRequest = await outcomeCall.Task.WaitAsync(Timeout);
        outcomeRequest.OperationId.Should().Be("op_1");
        outcomeRequest.ExpectedContract.Should().Be(targetContract);
    }

    [Fact]
    public async Task Module_install_operation_roundtrips_typed_outcome_over_the_client()
    {
        await using var daemon = new TestDaemon();
        var contract = OperationResultContracts.For(typeof(ModuleInstallOutcome));
        var outcome = new ModuleInstallOutcome(
            "external-sample",
            "1.0.0",
            null,
            Installed: true,
            Changed: true,
            Activated: true,
            RestartRequired: false,
            OfficialAddon: true,
            CatalogGeneration: "catalog-2",
            ReloadDiagnostics:
            [
                new ApiDiagnostic(
                    "module.install.reload-completed",
                    ApiSeverity.Info,
                    "Catalog generation 'catalog-2' was published."),
            ],
            Warnings: ["installed warning"]);
        GetOperationOutcomeCall? outcomeCall = null;
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case InstallModuleCall install:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.Started("op-module-install"),
                        ct);
                    break;
                case GetOperationOutcomeCall request:
                    outcomeCall = request;
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<ModuleInstallOutcome>(
                            request.OperationId,
                            OperationStatus.Succeeded,
                            new ModuleInstallOutcomeValue(outcome),
                            contract),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();
        var request = new ModuleInstallRequest("external-sample", Version: "1.0.0");
        var consent = new ConsentGrant(
            "module-plan", "module-hash", [EffectKind.Write, EffectKind.Network, EffectKind.Execute]);

        var handle = await client.InstallModuleAsync(request, consent, "module-key")
            .WaitAsync(Timeout);
        var result = await handle.WaitAsync().WaitAsync(Timeout);

        result.Status.Should().Be(OperationStatus.Succeeded);
        result.IsSuccess.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Value.Should().BeEquivalentTo(outcome);
        outcomeCall.Should().NotBeNull();
        outcomeCall!.ExpectedContract.Should().Be(contract);
        var direct = await client.GetOperationOutcomeAsync<ModuleInstallOutcome>("op-module-install")
            .WaitAsync(Timeout);
        direct.Should().NotBeNull();
        direct!.Value.Should().BeEquivalentTo(outcome);
    }

    [Fact]
    public async Task Start_failure_maps_domain_error_without_creating_a_handle()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = (connection, call, correlation, ct) =>
            connection.SendErrorAsync(
                correlation,
                new ApiError(
                    ApiErrorCodes.ConsentPlanMismatch,
                    "The consent grant does not match the reviewed plan."),
                ct);
        await using var client = daemon.CreateClient();

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => client.SelectTargetAsync(
                new TargetSelectCommand("game-1", "target-1", new ConsentGrant())));

        error.Error.Code.Should().Be(ApiErrorCodes.ConsentPlanMismatch);
        daemon.Calls.Should().ContainSingle(call => call is SelectTargetCall);
    }

    [Fact]
    public async Task Start_retry_reuses_generated_idempotency_key_and_preserves_already_running()
    {
        await using var daemon = new TestDaemon();
        var keys = new ConcurrentQueue<string>();
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall select:
                    keys.Enqueue(select.IdempotencyKey);
                    if (connection.Id == 1)
                    {
                        connection.Close();
                        return;
                    }
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.Started("op_2", alreadyRunning: true),
                        ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target("t2")),
                            targetContract),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var handle = await client.SelectTargetAsync(
            new TargetSelectCommand("game-1", "target-1", new ConsentGrant()))
            .WaitAsync(Timeout);

        handle.OperationId.Should().Be("op_2");
        handle.AlreadyRunning.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Value!.Id.Should().Be("t2");

        var captured = keys.ToArray();
        captured.Should().HaveCount(2);
        captured[0].Should().StartWith("act_");
        captured[0].Length.Should().Be(36);
        captured[1].Should().Be(captured[0], "the same logical start reuses its idempotency key");
        daemon.ConnectCount.Should().Be(2);
    }

    [Fact]
    public async Task Separate_starts_generate_distinct_keys_and_caller_key_is_trimmed()
    {
        await using var daemon = new TestDaemon();
        var keys = new ConcurrentQueue<string>();
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall select:
                    keys.Enqueue(select.IdempotencyKey);
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.Started("op_" + keys.Count),
                        ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target()),
                            targetContract),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();
        var command = new TargetSelectCommand("game-1", "target-1", new ConsentGrant());

        var first = await client.SelectTargetAsync(command).WaitAsync(Timeout);
        var second = await client.SelectTargetAsync(command).WaitAsync(Timeout);
        var third = await client.SelectTargetAsync(command, "  supplied  ").WaitAsync(Timeout);
        await Task.WhenAll(first.WaitAsync(), second.WaitAsync(), third.WaitAsync())
            .WaitAsync(Timeout);

        var captured = keys.ToArray();
        captured.Should().HaveCount(3);
        captured[0].Should().MatchRegex("^act_[0-9a-f]{32}$");
        captured[1].Should().MatchRegex("^act_[0-9a-f]{32}$");
        captured[0].Should().NotBe(captured[1]);
        captured[2].Should().Be("supplied");
    }

    [Fact]
    public async Task Started_handle_completion_throws_not_found_when_operation_is_unknown()
    {
        await using var daemon = new TestDaemon();
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.Started("op_missing"), ct);
                    break;
                case GetOperationOutcomeCall:
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationOutcomeReply(
                            false,
                            null,
                            OperationStatus.Pending,
                            null,
                            null,
                            null,
                            []),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var handle = await client.SelectTargetAsync(
            new TargetSelectCommand("game-1", "target-1", new ConsentGrant()))
            .WaitAsync(Timeout);

        var error = await ClientTestData.CaptureApiExceptionAsync(
            () => handle.WaitAsync().WaitAsync(Timeout));
        error.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Outcome_decode_handles_failures_contract_mismatch_value_mismatch_and_unknown()
    {
        await using var daemon = new TestDaemon();
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        var intContract = OperationResultContracts.For(typeof(int));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var outcome = (GetOperationOutcomeCall)call;
            switch (outcome.OperationId)
            {
                case "op_failed":
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationOutcomeReply(
                            true,
                            "op_failed",
                            OperationStatus.Failed,
                            targetContract,
                            null,
                            new ApiError(
                                "domain.failed",
                                "The target could not be selected. token=secret-value",
                                new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    ["token"] = "secret-value",
                                    ["reason"] = "busy",
                                }),
                            [new ApiDiagnostic("domain.failed", ApiSeverity.Error, "failure")]),
                        ct);
                    break;
                case "op_mismatch":
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            "op_mismatch",
                            OperationStatus.Succeeded,
                            new Int32Value(5),
                            intContract),
                        ct);
                    break;
                case "op_value_mismatch":
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            "op_value_mismatch",
                            OperationStatus.Succeeded,
                            new StringValue("wrong"),
                            targetContract),
                        ct);
                    break;
                case "op_int":
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<int>(
                            "op_int",
                            OperationStatus.Succeeded,
                            new Int32Value(42),
                            intContract),
                        ct);
                    break;
                case "op_unregistered":
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationOutcomeReply(
                            true,
                            "op_unregistered",
                            OperationStatus.Succeeded,
                            null,
                            null,
                            null,
                            []),
                        ct);
                    break;
                default:
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationOutcomeReply(
                            false, null, OperationStatus.Pending, null, null, null, []),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();

        var failed = await client.GetOperationOutcomeAsync<GameTarget>("op_failed")
            .WaitAsync(Timeout);
        failed.Should().NotBeNull();
        failed!.Status.Should().Be(OperationStatus.Failed);
        failed.Value.Should().BeNull();
        failed.Error!.Code.Should().Be("domain.failed");
        failed.Error.Message.Should().NotContain("secret-value");
        failed.Error.Details!["token"].Should().Be("***");
        failed.Error.Details!["reason"].Should().Be("busy");
        failed.Diagnostics.Should().ContainSingle();

        var mismatch = await client.GetOperationOutcomeAsync<GameTarget>("op_mismatch")
            .WaitAsync(Timeout);
        mismatch!.Status.Should().Be(OperationStatus.Failed);
        mismatch.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        mismatch.Diagnostics.Should().Contain(diag =>
            diag.Code == ApiErrorCodes.OperationResultUnsupported);

        var valueMismatch = await client.GetOperationOutcomeAsync<GameTarget>("op_value_mismatch")
            .WaitAsync(Timeout);
        valueMismatch!.Status.Should().Be(OperationStatus.Failed);
        valueMismatch.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnserializable);

        var intOutcome = await client.GetOperationOutcomeAsync<int>("op_int").WaitAsync(Timeout);
        intOutcome!.Status.Should().Be(OperationStatus.Succeeded);
        intOutcome.Value.Should().Be(42);

        var unregistered = await client.GetOperationOutcomeAsync<UnregisteredResult>("op_unregistered")
            .WaitAsync(Timeout);
        unregistered!.Status.Should().Be(OperationStatus.Failed);
        unregistered.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        unregistered.Error.Details!["resultType"].Should().Be(nameof(UnregisteredResult));

        var unknown = await client.GetOperationOutcomeAsync<GameTarget>("op_unknown")
            .WaitAsync(Timeout);
        unknown.Should().BeNull();
    }

    [Fact]
    public async Task Outcome_read_cancellation_abandons_wait_without_cancelling_operation()
    {
        await using var daemon = new TestDaemon();
        var requested = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            if (call is GetOperationOutcomeCall)
            {
                requested.TrySetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
            }
            else if (call is GetSettingsCall)
            {
                await connection.SendReplyAsync(
                    correlation, ClientTestData.SettingsReply(), ct);
            }
        };
        await using var client = daemon.CreateClient();
        using var cts = new CancellationTokenSource();

        var wait = client.GetOperationOutcomeAsync<int>("op_wait", cts.Token);
        await requested.Task.WaitAsync(Timeout);
        cts.Cancel();
        try
        {
            await wait;
            Assert.Fail("The cancelled outcome read must throw OperationCanceledException.");
        }
        catch (OperationCanceledException)
        {
        }

        await client.GetSettingsAsync().WaitAsync(Timeout);
        daemon.Calls.Should().NotContain(call => call is CancelOperationCall);
    }

    [Fact]
    public async Task Outcome_read_retries_after_connection_loss_with_same_request()
    {
        await using var daemon = new TestDaemon();
        var outcomes = new ConcurrentQueue<GetOperationOutcomeCall>();
        var longContract = OperationResultContracts.For(typeof(long));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var outcome = (GetOperationOutcomeCall)call;
            outcomes.Enqueue(outcome);
            if (connection.Id == 1)
            {
                connection.Close();
                return;
            }
            await connection.SendReplyAsync(
                correlation,
                ClientTestData.OutcomeReply<long>(
                    outcome.OperationId,
                    OperationStatus.Succeeded,
                    new Int64Value(7),
                    longContract),
                ct);
        };
        await using var client = daemon.CreateClient();

        var result = await client.GetOperationOutcomeAsync<long>("op_long").WaitAsync(Timeout);

        result!.Value.Should().Be(7);
        daemon.ConnectCount.Should().Be(2);
        var requests = outcomes.ToArray();
        requests.Should().HaveCount(2);
        requests[1].Should().Be(requests[0]);
        requests[0].ExpectedContract.Should().Be(longContract);
    }

    [Fact]
    public async Task Handle_watch_uses_operation_stream_and_returns_events()
    {
        await using var daemon = new TestDaemon();
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.Started("op_watch"), ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target()),
                            targetContract),
                        ct);
                    break;
                case WatchOperationCall watch:
                    {
                        var stream = connection.NextStreamId();
                        await connection.OpenStreamAsync(correlation, stream, ct);
                        await connection.SendOperationEventAsync(
                            stream,
                            new OperationLogEvent(
                                watch.OperationId, 1, ClientTestData.At, "info", "started"),
                            ct);
                        await connection.SendOperationEventAsync(
                            stream,
                            new OperationFinishedEvent(
                                watch.OperationId,
                                2,
                                ClientTestData.At,
                                OperationStatus.Succeeded,
                                "done",
                                null,
                                targetContract,
                                []),
                            ct);
                        await connection.SendStreamEndAsync(stream, ct);
                        break;
                    }
            }
        };
        await using var client = daemon.CreateClient();

        var handle = await client.SelectTargetAsync(
            new TargetSelectCommand("game-1", "target-1", new ConsentGrant()))
            .WaitAsync(Timeout);
        var events = new List<OperationEvent>();
        await foreach (var evt in handle.Watch(0, CancellationToken.None))
            events.Add(evt);

        events.Should().HaveCount(2);
        events[0].Should().BeOfType<OperationLogEvent>();
        events[1].Should().BeOfType<OperationFinishedEvent>();
        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Creating_handles_issues_no_outcome_calls_and_handles_more_than_max_in_flight_operations()
    {
        await using var daemon = new TestDaemon();
        var operationCount = DaemonLimits.MaxConcurrentCallsPerConnection + 1;
        var nextOperation = 0;
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.Started(
                            "op_" + Interlocked.Increment(ref nextOperation)),
                        ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target("target-out")),
                            targetContract),
                        ct);
                    break;
                case CancelOperationCall cancel:
                    await connection.SendReplyAsync(
                        correlation,
                        new CancelReply(new CancelResult(cancel.OperationId.Length > 0)),
                        ct);
                    break;
                case AnswerPromptCall answer:
                    await connection.SendReplyAsync(
                        correlation,
                        new PromptAnswerReply(new PromptAnswerResult(answer.OperationId.Length > 0)),
                        ct);
                    break;
                case QueryOperationsCall:
                    await connection.SendReplyAsync(
                        correlation,
                        new OperationsPageReply(
                            new Page<OperationSummary>(
                                [ClientTestData.Summary("op_any")],
                                null,
                                "catalog-1",
                                1,
                                "epoch-1")),
                        ct);
                    break;
                case WatchOperationCall watch:
                    {
                        var stream = connection.NextStreamId();
                        await connection.OpenStreamAsync(correlation, stream, ct);
                        await connection.SendOperationEventAsync(
                            stream,
                            new OperationLogEvent(
                                watch.OperationId, 1, ClientTestData.At, "info", "line"),
                            ct);
                        await connection.SendStreamEndAsync(stream, ct);
                        break;
                    }
            }
        };
        await using var client = daemon.CreateClient();
        var command = new TargetSelectCommand("game-1", "target-1", new ConsentGrant());

        var handles = new List<OperationHandle<GameTarget>>();
        for (var index = 0; index < operationCount; index++)
            handles.Add(await client.SelectTargetAsync(command).WaitAsync(Timeout));

        handles.Select(handle => handle.OperationId).Should().OnlyHaveUniqueItems();
        handles.Should().HaveCount(operationCount);
        daemon.Calls.Should().NotContain(call => call is GetOperationOutcomeCall);

        var canceled = await client.CancelOperationAsync(handles[0].OperationId)
            .WaitAsync(Timeout);
        canceled.Accepted.Should().BeTrue();
        var answered = await client.AnswerPromptAsync(
                handles[1].OperationId,
                new PromptAnswer("prompt-1", Confirmed: true))
            .WaitAsync(Timeout);
        answered.Accepted.Should().BeTrue();
        var operations = await client.QueryOperationsAsync(new OperationsQuery())
            .WaitAsync(Timeout);
        operations.Items.Should().ContainSingle();
        var watched = new List<OperationEvent>();
        await foreach (var evt in client.WatchOperationAsync(handles[2].OperationId, 0))
            watched.Add(evt);
        watched.Should().ContainSingle().Which.Should().BeOfType<OperationLogEvent>();

        var outcome = await handles[0].WaitAsync().WaitAsync(Timeout);
        outcome.OperationId.Should().Be(handles[0].OperationId);
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Id.Should().Be("target-out");
        var outcomeCalls = daemon.Calls.OfType<GetOperationOutcomeCall>().ToArray();
        outcomeCalls.Should().ContainSingle();
        outcomeCalls[0].OperationId.Should().Be(handles[0].OperationId);
        daemon.Calls.Count(call => call is SelectTargetCall).Should().Be(operationCount);
    }

    [Fact]
    public async Task Handle_wait_cancellation_can_be_retried_without_cancelling_the_operation()
    {
        await using var daemon = new TestDaemon();
        var firstRequested = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var outcomeCalls = 0;
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            switch (call)
            {
                case SelectTargetCall:
                    await connection.SendReplyAsync(
                        correlation, ClientTestData.Started("op_wait_retry"), ct);
                    break;
                case GetOperationOutcomeCall outcome:
                    if (Interlocked.Increment(ref outcomeCalls) == 1)
                    {
                        firstRequested.TrySetResult();
                        await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, ct);
                        return;
                    }
                    await connection.SendReplyAsync(
                        correlation,
                        ClientTestData.OutcomeReply<GameTarget>(
                            outcome.OperationId,
                            OperationStatus.Succeeded,
                            new GameTargetValue(ClientTestData.Target("target-retry")),
                            targetContract),
                        ct);
                    break;
            }
        };
        await using var client = daemon.CreateClient();
        var handle = await client.SelectTargetAsync(
                new TargetSelectCommand("game-1", "target-1", new ConsentGrant()))
            .WaitAsync(Timeout);
        using var cts = new CancellationTokenSource();

        var wait = handle.WaitAsync(cts.Token);
        await firstRequested.Task.WaitAsync(Timeout);
        cts.Cancel();
        try
        {
            await wait.WaitAsync(Timeout);
            Assert.Fail("Cancelling a handle wait must throw OperationCanceledException.");
        }
        catch (OperationCanceledException)
        {
        }

        var outcome = await handle.WaitAsync().WaitAsync(Timeout);
        outcome.OperationId.Should().Be("op_wait_retry");
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value!.Id.Should().Be("target-retry");
        outcomeCalls.Should().Be(2);
        daemon.Calls.Should().NotContain(call => call is CancelOperationCall);
    }

    [Fact]
    public async Task Outcome_decode_failure_paths_redact_wire_diagnostics()
    {
        await using var daemon = new TestDaemon();
        var targetContract = OperationResultContracts.For(typeof(GameTarget));
        var intContract = OperationResultContracts.For(typeof(int));
        daemon.CallHandler = async (connection, call, correlation, ct) =>
        {
            var outcome = (GetOperationOutcomeCall)call;
            var reply = outcome.OperationId == "op_value_mismatch"
                ? new OperationOutcomeReply(
                    true,
                    outcome.OperationId,
                    OperationStatus.Succeeded,
                    targetContract,
                    new StringValue("wrong"),
                    null,
                    SecretDiagnostics())
                : new OperationOutcomeReply(
                    true,
                    outcome.OperationId,
                    OperationStatus.Succeeded,
                    intContract,
                    new Int32Value(1),
                    null,
                    SecretDiagnostics());
            await connection.SendReplyAsync(correlation, reply, ct);
        };
        await using var client = daemon.CreateClient();

        foreach (var (operationId, expectedCode) in new[]
                 {
                     ("op_contract_mismatch", ApiErrorCodes.OperationResultUnsupported),
                     ("op_value_mismatch", ApiErrorCodes.OperationResultUnserializable),
                 })
        {
            var outcome = await client.GetOperationOutcomeAsync<GameTarget>(operationId)
                .WaitAsync(Timeout);
            outcome.Should().NotBeNull();
            outcome!.Status.Should().Be(OperationStatus.Failed);
            outcome.Error!.Code.Should().Be(expectedCode);
            outcome.Diagnostics.Should().HaveCount(2);
            outcome.Diagnostics.Should().OnlyContain(diagnostic =>
                !diagnostic.Message.Contains("secret-diag", StringComparison.Ordinal));
            outcome.Diagnostics.Should().OnlyContain(diagnostic =>
                diagnostic.Details == null
                || diagnostic.Details.Values.All(value =>
                    !value.Contains("secret-diag", StringComparison.Ordinal)));
            outcome.Diagnostics[0].Details!["token"].Should().Be("***");
            outcome.Diagnostics[0].Details!["safe"].Should().Be("visible");
        }

        static IReadOnlyList<ApiDiagnostic> SecretDiagnostics() =>
        [
            new ApiDiagnostic(
                "domain.failed",
                ApiSeverity.Error,
                "The value failed: token=secret-diag",
                Details: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["token"] = "secret-diag",
                    ["safe"] = "visible",
                }),
        ];
    }

    private sealed record UnregisteredResult(string Value);
}
