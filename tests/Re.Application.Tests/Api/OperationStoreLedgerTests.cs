using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Application.Tests.Api;

public sealed class OperationStoreLedgerTests
{
    private static ApplicationApiDependencies Deps(
        Action<ApplicationApiDependencies>? configure = null)
    {
        var registry = new GameStatusRegistry();
        registry.Add(new ApiFakeGame(ApiFixtures.Status()));
        var deps = new ApplicationApiDependencies
        {
            Games = registry,
            Targets = new GameTargetRegistry(registry),
            Settings = new ApiFakeSettings(),
            LocalIdentities = new ApiFakeLocalIdentities(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
            TrustMode = "permissive",
            ModuleContractVersion = "4",
            Time = new FixedTimeProvider(ApiFixtures.Start),
        };
        configure?.Invoke(deps);
        return deps;
    }

    [Fact]
    public async Task Durable_record_exists_before_work_and_terminal_commit_is_atomic()
    {
        var inner = new InMemoryStore();
        var recording = new RecordingStore(inner);
        var store = new StoreOperationStore(recording);
        var time = new FixedTimeProvider(ApiFixtures.Start);
        var state = new StateHub("gen-1", "digest-1", "permissive", "4", time);
        var coordinator = new OperationCoordinator(state, store, time);
        var allowWork = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handle = await coordinator.StartAsync(
            "key-atomic",
            "fp-atomic",
            "Atomic",
            "test",
            async (context, ct) =>
            {
                await allowWork.Task.WaitAsync(ct);
                workEntered.TrySetResult();
                context.Log("info", "before-terminal");
                await workGate.Task.WaitAsync(ct);
                return OperationRunResult<GameTarget>.Success(ApiFixtures.Status().Targets[0]);
            });

        (await store.LoadInflightAsync()).Should().ContainSingle(record =>
            record.OperationId == handle.OperationId
            && record.IdempotencyKey == "key-atomic"
            && record.RequestFingerprint == "fp-atomic"
            && record.CatalogGeneration == "gen-1");
        (await store.LoadEventsAsync(handle.OperationId, 0)).Should().BeEmpty(
            "the start row must be written before work runs");
        allowWork.SetResult();
        await workEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        workGate.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue();

        var terminalRecord = await store.LoadAsync(handle.OperationId);
        terminalRecord.Should().NotBeNull();
        terminalRecord!.IsTerminal.Should().BeTrue();
        terminalRecord.Status.Should().Be(OperationStatus.Succeeded);
        terminalRecord.ResultPayload.Should().NotContain("password");
        terminalRecord.ResultContract.Should().Be(
            OperationResultContracts.For(typeof(GameTarget)));
        (await store.LoadInflightAsync()).Should().BeEmpty();
        var events = await store.LoadEventsAsync(handle.OperationId, 0);
        events.Select(item => item.Sequence).Should().Equal(1, 2);
        events[0].Should().BeOfType<OperationLogEvent>();
        events[1].Should().BeOfType<OperationFinishedEvent>().Which.Status
            .Should().Be(OperationStatus.Succeeded);

        var writes = recording.Writes
            .Where(write => write.Entity.Kind == StoredOperationRecord.ComponentId
                && write.Entity.Id == handle.OperationId)
            .Select(write => write.Value.Should().BeOfType<StoredOperationRecord>().Subject)
            .ToArray();
        writes.Should().NotBeEmpty();
        var terminalWrites = writes.Where(snapshot => snapshot.Record.IsTerminal).ToArray();
        terminalWrites.Should().ContainSingle("terminal state and event commit in one write");
        var terminalSnapshot = terminalWrites.Single();
        terminalSnapshot.Record.Status.Should().Be(OperationStatus.Succeeded);
        terminalSnapshot.Record.ResultPayload.Should().NotBeNull();
        terminalSnapshot.Events.Should().ContainSingle(item => item is OperationFinishedEvent);
        terminalSnapshot.Events[^1].Sequence.Should().Be(terminalSnapshot.Record.LastSequence);
        writes.All(snapshot =>
                !snapshot.Record.IsTerminal
                || (snapshot.Events.Count > 0
                    && snapshot.Events[snapshot.Events.Count - 1] is OperationFinishedEvent))
            .Should().BeTrue();

        // Component-store serialization compatibility: default JSON round-trips the aggregate with
        // polymorphic events preserved.
        var json = JsonSerializer.Serialize(terminalSnapshot);
        var roundTrip = JsonSerializer.Deserialize<StoredOperationRecord>(json);
        roundTrip.Should().NotBeNull();
        roundTrip!.Record.OperationId.Should().Be(handle.OperationId);
        roundTrip.Events[^1].Should().BeOfType<OperationFinishedEvent>().Which.ResultContract
            .Should().Be(terminalSnapshot.Record.ResultContract);
    }

    [Fact]
    public async Task Terminal_replay_and_typed_result_survive_reopen()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(
            Deps(), store, daemonEpoch: "epoch-a");
        var target = ApiFixtures.Status().Targets[0];
        var handle = await runtime.Operations.StartAsync(
            "key-replay",
            "fp-replay",
            "Replay durable",
            "test",
            async (context, ct) =>
            {
                context.ReportProgress(new OperationProgress(
                    "x", OperationStatus.Running, "s1", "Stage one", 0.5, 0, 1, 0, 0));
                context.Log("info", "durable line");
                await Task.Yield();
                return OperationRunResult<GameTarget>.Success(target);
            });
        await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        var reopened = await ApplicationRuntime.CreateAsync(
            Deps(), store, daemonEpoch: "epoch-b");
        reopened.State.DaemonEpoch.Should().Be("epoch-b");
        var summary = await reopened.Api.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.Succeeded);
        summary.ResultContract.Should().Be(OperationResultContracts.For(typeof(GameTarget)));
        summary.LastSequence.Should().Be(3);

        var all = ApiFixtures.CollectSync(
            reopened.Api.WatchOperationAsync(handle.OperationId, 0));
        all.Select(item => item.Sequence).Should().Equal(1, 2, 3);
        all[0].Should().BeOfType<OperationProgressEvent>();
        all[1].Should().BeOfType<OperationLogEvent>().Which.Message.Should().Be("durable line");
        var finished = all[2].Should().BeOfType<OperationFinishedEvent>().Subject;
        finished.Status.Should().Be(OperationStatus.Succeeded);
        finished.ResultContract.Should().Be(OperationResultContracts.For(typeof(GameTarget)));

        var tail = ApiFixtures.CollectSync(
            reopened.Api.WatchOperationAsync(handle.OperationId, 1));
        tail.Select(item => item.Sequence).Should().Equal(2, 3);

        var recorded = await reopened.Core.Operations
            .GetOperationOutcomeAsync<GameTarget>(handle.OperationId);
        recorded.Should().NotBeNull();
        recorded!.IsSuccess.Should().BeTrue();
        recorded.Value.Should().BeEquivalentTo(target);

        var stored = await store.LoadAsync(handle.OperationId);
        stored!.ResultPayload.Should().NotBeNull();
        OperationResultContracts.TryDeserialize<GameTarget>(
                stored.ResultPayload, stored.ResultContract, out var decoded, out var error)
            .Should().BeTrue();
        error.Should().BeNull();
        decoded.Should().BeEquivalentTo(target);
        (await store.LoadInflightAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task History_retention_trim_and_resync_survive_reopen()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var time = new FixedTimeProvider(ApiFixtures.Start);
        var state = new StateHub("gen-1", "digest-1", "permissive", "4", time);
        var coordinator = new OperationCoordinator(state, store, time, historyLimit: 3);
        var handle = await coordinator.StartAsync(
            "key-trim",
            "fp-trim",
            "Trimmed durable",
            "test",
            (context, ct) =>
            {
                for (var index = 0; index < 10; index++)
                {
                    context.ReportProgress(new OperationProgress(
                        "x", OperationStatus.Running, "stage", "Stage", index / 10.0, index, 10, 0, 0));
                }
                return Task.FromResult(OperationRunResult<int>.Success(1));
            });
        await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        (await store.LoadEventsAsync(handle.OperationId, 0))
            .Select(item => item.Sequence).Should().Equal(9, 10, 11);

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        await using (var watcher = reopened.Api
            .WatchOperationAsync(handle.OperationId, 0)
            .GetAsyncEnumerator())
        {
            var error = (await FluentActions.Awaiting(() => watcher.MoveNextAsync().AsTask())
                .Should().ThrowAsync<ApiException>()).Which.Error;
            error.Code.Should().Be(ApiErrorCodes.OperationResyncRequired);
            error.Details!["earliestSequence"].Should().Be("9");
            error.Details["lastSequence"].Should().Be("11");
        }
        var tail = ApiFixtures.CollectSync(
            reopened.Api.WatchOperationAsync(handle.OperationId, 9));
        tail.Select(item => item.Sequence).Should().Equal(10, 11);
        tail[^1].Should().BeOfType<OperationFinishedEvent>();
        (await reopened.Api.GetOperationAsync(handle.OperationId))!.LastSequence.Should().Be(11);
    }

    [Fact]
    public async Task Retention_eviction_removes_oldest_terminal_rows_and_expires_idempotency()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var time = new FixedTimeProvider(ApiFixtures.Start);
        var state = new StateHub("gen-1", "digest-1", "permissive", "4", time);
        var coordinator = new OperationCoordinator(state, store, time, retention: 2);
        var handles = new List<OperationHandle<int>>();
        foreach (var index in new[] { 1, 2, 3 })
        {
            var handle = await coordinator.StartAsync(
                $"key-retain-{index}",
                $"fp-retain-{index}",
                $"Retain {index}",
                "test",
                (context, ct) => Task.FromResult(OperationRunResult<int>.Success(index)));
            await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            handles.Add(handle);
        }

        (await store.QueryAsync(new OperationsQuery())).Should().HaveCount(2);
        (await store.LoadAsync(handles[0].OperationId)).Should().BeNull();
        (await store.FindIdempotentAsync("key-retain-1")).Should().BeNull();
        (await coordinator.GetOperationAsync(handles[0].OperationId)).Should().BeNull();
        var watch = async () =>
        {
            await foreach (var _ in coordinator.WatchOperationAsync(handles[0].OperationId, 0))
            {
            }
        };
        (await watch.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);

        // The expired key can be used for a new operation after eviction.
        var again = await coordinator.StartAsync(
            "key-retain-1",
            "fp-retain-1",
            "Retain again",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(9)));
        again.OperationId.Should().NotBe(handles[0].OperationId);
        (await again.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(9);
        (await store.QueryAsync(new OperationsQuery())).Should().HaveCount(2);
    }

    [Fact]
    public async Task Store_prune_trims_events_while_keeping_the_terminal_event()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var time = new FixedTimeProvider(ApiFixtures.Start);
        var record = new OperationRecord
        {
            OperationId = "op-prune",
            IdempotencyKey = "key-prune",
            RequestFingerprint = "fp-prune",
            Kind = "test",
            Title = "Prune",
            ResultContract = OperationResultContracts.For(typeof(int)),
            StartedAt = time.GetUtcNow(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
        };
        await store.StartAsync(record);
        var history = new List<OperationEvent>();
        for (var sequence = 1; sequence <= 4; sequence++)
        {
            var progress = record with { Status = OperationStatus.Running, LastSequence = sequence };
            var evt = new OperationProgressEvent(
                record.OperationId, sequence, time.GetUtcNow(),
                new OperationProgress(record.OperationId, OperationStatus.Running, "s", "S", 0.1, 0, 1, 0, 0));
            history.Add(evt);
            await store.AppendEventAsync(progress, evt, historyLimit: 10);
        }
        var terminal = new OperationFinishedEvent(
            record.OperationId, 5, time.GetUtcNow(), OperationStatus.Succeeded,
            null, null, record.ResultContract, []);
        history.Add(terminal);
        var terminalRecord = record with
        {
            Status = OperationStatus.Succeeded,
            CompletedAt = time.GetUtcNow(),
            LastSequence = 5,
            ResultPayload = "5",
        };
        await store.CompleteAsync(terminalRecord, history, terminal, historyLimit: 10);
        (await store.LoadEventsAsync(record.OperationId, 0)).Select(item => item.Sequence)
            .Should().Equal(1, 2, 3, 4, 5);

        await store.PruneAsync(maxRetainedOperations: 10, maxEventsPerOperation: 2);
        var trimmed = await store.LoadEventsAsync(record.OperationId, 0);
        trimmed.Select(item => item.Sequence).Should().Equal(4, 5);
        trimmed[^1].Should().BeOfType<OperationFinishedEvent>();
        (await store.LoadAsync(record.OperationId))!.IsTerminal.Should().BeTrue();
    }

    [Fact]
    public async Task Idempotency_duplicates_and_conflicts_survive_restart()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var workCount = 0;
        var first = await runtime.Operations.StartAsync(
            "key-1",
            "fp-1",
            "Idempotent",
            "test",
            async (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                await Task.Yield();
                return OperationRunResult<int>.Success(11);
            });
        var liveDuplicate = await runtime.Operations.StartAsync(
            "key-1",
            "fp-1",
            "Idempotent",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                return Task.FromResult(OperationRunResult<int>.Success(99));
            });
        liveDuplicate.AlreadyRunning.Should().BeTrue();
        liveDuplicate.OperationId.Should().Be(first.OperationId);
        var firstOutcome = await first.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        firstOutcome.Value.Should().Be(11);

        var terminalDuplicate = await runtime.Operations.StartAsync(
            "key-1",
            "fp-1",
            "Idempotent",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                return Task.FromResult(OperationRunResult<int>.Success(99));
            });
        terminalDuplicate.AlreadyRunning.Should().BeTrue();
        terminalDuplicate.OperationId.Should().Be(first.OperationId);
        (await terminalDuplicate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5)))
            .Value.Should().Be(11);
        workCount.Should().Be(1);

        var conflictFingerprint = () => runtime.Operations.StartAsync(
            "key-1",
            "fp-other",
            "Conflict",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
        (await conflictFingerprint.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
        var conflictType = () => runtime.Operations.StartAsync(
            "key-1",
            "fp-1",
            "Conflict type",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<long>.Success(1)));
        (await conflictType.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        var second = await runtime.Operations.StartAsync(
            "key-2",
            "fp-1",
            "New action",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                return Task.FromResult(OperationRunResult<int>.Success(12));
            });
        second.OperationId.Should().NotBe(first.OperationId);
        (await second.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(12);
        workCount.Should().Be(2);

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), store);
        var replayed = await reopened.Operations.StartAsync(
            "key-1",
            "fp-1",
            "Idempotent",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                return Task.FromResult(OperationRunResult<int>.Success(77));
            });
        replayed.AlreadyRunning.Should().BeTrue();
        replayed.OperationId.Should().Be(first.OperationId);
        var replayedOutcome = await replayed.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        replayedOutcome.IsSuccess.Should().BeTrue();
        replayedOutcome.Value.Should().Be(11);
        workCount.Should().Be(2);

        var reopenedConflict = () => reopened.Operations.StartAsync(
            "key-1",
            "fp-other",
            "Conflict",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
        (await reopenedConflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);
        var fresh = await reopened.Operations.StartAsync(
            "key-3",
            "fp-1",
            "Fresh",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref workCount);
                return Task.FromResult(OperationRunResult<int>.Success(13));
            });
        fresh.OperationId.Should().NotBe(first.OperationId);
        (await fresh.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5))).Value.Should().Be(13);
        workCount.Should().Be(3);
    }

    [Fact]
    public async Task Concurrent_starts_are_safe_and_single_flight_by_key()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workCount = 0;
        var duplicates = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            runtime.Operations.StartAsync(
                "key-concurrent",
                "fp-concurrent",
                "Concurrent",
                "test",
                async (context, ct) =>
                {
                    Interlocked.Increment(ref workCount);
                    await gate.Task.WaitAsync(ct);
                    return OperationRunResult<int>.Success(5);
                })));
        duplicates.Select(handle => handle.OperationId).Distinct().Should().ContainSingle();
        duplicates.Count(handle => !handle.AlreadyRunning).Should().Be(1);
        gate.SetResult();
        await Task.WhenAll(duplicates.Select(handle => handle.WaitAsync()))
            .WaitAsync(TimeSpan.FromSeconds(5));
        workCount.Should().Be(1);

        var distinct = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            runtime.Operations.StartAsync(
                $"key-distinct-{index}",
                $"fp-distinct-{index}",
                "Distinct",
                "test",
                (context, ct) =>
                {
                    Interlocked.Increment(ref workCount);
                    return Task.FromResult(OperationRunResult<int>.Success(index));
                })));
        distinct.Select(handle => handle.OperationId).Distinct().Should().HaveCount(8);
        await Task.WhenAll(distinct.Select(handle => handle.WaitAsync()))
            .WaitAsync(TimeSpan.FromSeconds(5));
        workCount.Should().Be(9);
        (await store.QueryAsync(new OperationsQuery())).Should().HaveCount(9);
        foreach (var handle in distinct)
        {
            var events = await store.LoadEventsAsync(handle.OperationId, 0);
            events.Select(item => item.Sequence).Should().OnlyHaveUniqueItems();
            events[^1].Should().BeOfType<OperationFinishedEvent>();
        }
    }

    [Fact]
    public async Task Restart_recovery_seals_inflight_operations_without_replay_or_prompt_answers()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var started = ApiFixtures.Start;
        var pending = new OperationRecord
        {
            OperationId = "op-inflight-pending",
            IdempotencyKey = "key-inflight-1",
            RequestFingerprint = "fp-inflight-1",
            Kind = "test",
            Title = "Interrupted pending",
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            Status = OperationStatus.Pending,
            StartedAt = started,
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
        };
        await store.StartAsync(pending);
        var prompt = new OperationPromptEvent(
            pending.OperationId,
            1,
            started,
            new OperationPrompt(pending.OperationId + ":p1", PromptKind.Confirm, "Proceed?"));
        await store.AppendEventAsync(pending with { LastSequence = 1 }, prompt, historyLimit: 32);

        var running = new OperationRecord
        {
            OperationId = "op-inflight-running",
            IdempotencyKey = "key-inflight-2",
            RequestFingerprint = "fp-inflight-2",
            Kind = "test",
            Title = "Interrupted running",
            ResultContract = OperationResultContracts.For(typeof(int)),
            Status = OperationStatus.Running,
            Fraction = 0.4,
            Stage = "midway",
            StartedAt = started.AddSeconds(1),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
        };
        await store.StartAsync(running);
        var progress = new OperationProgressEvent(
            running.OperationId,
            1,
            started,
            new OperationProgress(running.OperationId, OperationStatus.Running, "s", "Midway", 0.4, 0, 1, 0, 0));
        await store.AppendEventAsync(running with { LastSequence = 1 }, progress, historyLimit: 32);

        var runtime = await ApplicationRuntime.CreateAsync(
            Deps(), store, daemonEpoch: "epoch-recovery");
        runtime.State.DaemonEpoch.Should().Be("epoch-recovery");

        foreach (var (id, key, fp) in new[]
                 {
                     ("op-inflight-pending", "key-inflight-1", "fp-inflight-1"),
                     ("op-inflight-running", "key-inflight-2", "fp-inflight-2"),
                 })
        {
            var summary = await runtime.Api.GetOperationAsync(id);
            summary.Should().NotBeNull();
            summary!.Status.Should().Be(OperationStatus.RecoveryRequired);
            summary.CompletedAt.Should().NotBeNull();
            summary.LastSequence.Should().Be(2);
            summary.ErrorCode.Should().Be(ApiErrorCodes.OperationInterrupted);
            var events = ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(id, 0));
            events.Select(item => item.Sequence).Should().Equal(1, 2);
            var terminal = events[^1].Should().BeOfType<OperationFinishedEvent>().Subject;
            terminal.Status.Should().Be(OperationStatus.RecoveryRequired);
            terminal.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);
            terminal.Diagnostics.Should().Contain(item => item.Code == ApiErrorCodes.OperationInterrupted);
            (await store.LoadInflightAsync()).Should().NotContain(record => record.OperationId == id);
            (await store.LoadAsync(id))!.IsTerminal.Should().BeTrue();
        }

        var staleAnswer = () => runtime.Api.AnswerPromptAsync(
            pending.OperationId,
            new PromptAnswer(pending.OperationId + ":p1", Confirmed: true));
        (await staleAnswer.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var work = 0;
        var duplicate = await runtime.Operations.StartAsync(
            "key-inflight-1",
            "fp-inflight-1",
            "Interrupted pending",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref work);
                return Task.FromResult(OperationRunResult<GameTarget>.Success(
                    ApiFixtures.Status().Targets[0]));
            });
        duplicate.AlreadyRunning.Should().BeTrue();
        duplicate.OperationId.Should().Be(pending.OperationId);
        var outcome = await duplicate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.RecoveryRequired);
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);
        outcome.Value.Should().BeNull();
        work.Should().Be(0);

        var conflict = () => runtime.Operations.StartAsync(
            "key-inflight-1",
            "fp-different",
            "Conflict",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<GameTarget>.Success(
                ApiFixtures.Status().Targets[0])));
        (await conflict.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationIdConflict);

        // Recovery is idempotent: a second pass does not append a duplicate terminal event.
        await runtime.Operations.RecoverAsync();
        (await store.LoadEventsAsync(pending.OperationId, 0))
            .Select(item => item.Sequence).Should().Equal(1, 2);
    }

    [Fact]
    public async Task Prompt_secret_answer_and_secret_fields_never_reach_the_store()
    {
        var inner = new InMemoryStore();
        var recording = new RecordingStore(inner);
        var store = new StoreOperationStore(recording);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        const string secretAnswer = "super-secret-answer-value";
        const string secretDefault = "secret-default-leak";
        var handle = await runtime.Operations.StartAsync(
            "key-secret",
            "fp-secret",
            "Secret password=title-secret",
            "test",
            async (context, ct) =>
            {
                context.Log("info", "password=log-secret");
                context.ReportProgress(new OperationProgress(
                    "x", OperationStatus.Running, "stage", "token: progress-secret", 0.5, 0, 1, 0, 0));
                var answer = await context.PromptAsync(
                    new OperationPrompt(
                        string.Empty,
                        PromptKind.Secret,
                        "Token for password=label-secret",
                        DefaultText: secretDefault,
                        RequiresAnswer: true),
                    ct);
                context.Log("info", $"raw answer is {answer.Text}");
                return OperationRunResult<string>.Success($"echo:{answer.Text}");
            });

        var prompt = await WaitForPromptAsync(runtime.Api, handle.OperationId);
        prompt.Prompt.DefaultText.Should().BeNull("secret defaults are stripped from prompt events");
        await runtime.Api.AnswerPromptAsync(
            handle.OperationId,
            new PromptAnswer(prompt.Prompt.PromptId, Text: secretAnswer));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.IsSuccess.Should().BeTrue();
        outcome.Value.Should().Be("echo:***",
            "live outcomes decode the canonical redacted payload just like reopened ones");

        var captured = new StringBuilder();
        foreach (var write in recording.Writes)
            captured.Append(JsonSerializer.Serialize(write.Value)).Append('\n');
        var storedText = captured.ToString();
        storedText.Should().NotContain(secretAnswer)
            .And.NotContain(secretDefault)
            .And.NotContain("title-secret")
            .And.NotContain("log-secret")
            .And.NotContain("progress-secret")
            .And.NotContain("label-secret");

        var eventsJson = JsonSerializer.Serialize(
            await store.LoadEventsAsync(handle.OperationId, 0));
        eventsJson.Should().NotContain(secretAnswer)
            .And.NotContain(secretDefault)
            .And.NotContain("log-secret")
            .And.NotContain("progress-secret");
    }

    [Fact]
    public async Task Cancel_cleanup_persists_terminal_state_and_rejects_stale_requests()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = false;
        var handle = await runtime.Operations.StartAsync(
            "key-cancel",
            "fp-cancel",
            "Cancel durable",
            "test",
            async (context, ct) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    cleanup = true;
                }
                return OperationRunResult<int>.Success(1);
            });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        (await runtime.Api.CancelOperationAsync(handle.OperationId)).Accepted.Should().BeTrue();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Canceled);
        cleanup.Should().BeTrue();

        var stored = await store.LoadAsync(handle.OperationId);
        stored!.Status.Should().Be(OperationStatus.Canceled);
        stored.IsTerminal.Should().BeTrue();
        (await store.LoadInflightAsync()).Should().BeEmpty();
        var terminal = ApiFixtures.CollectSync(
                runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Single();
        terminal.Status.Should().Be(OperationStatus.Canceled);
        terminal.Sequence.Should().Be(stored.LastSequence);

        var again = await runtime.Api.CancelOperationAsync(handle.OperationId);
        again.Accepted.Should().BeFalse();
        again.Code.Should().Be(ApiErrorCodes.OperationFinished);
        var unknown = () => runtime.Api.CancelOperationAsync("missing");
        (await unknown.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationNotFound);
    }

    [Fact]
    public async Task Unknown_result_contract_on_replay_yields_typed_unsupported_failure()
    {
        var store = new StoreOperationStore(new InMemoryStore());
        var time = new FixedTimeProvider(ApiFixtures.Start);
        var record = new OperationRecord
        {
            OperationId = "op-unknown-contract",
            IdempotencyKey = "key-unknown-contract",
            RequestFingerprint = "fp-unknown-contract",
            Kind = "test",
            Title = "Unknown contract",
            ResultContract = new OperationResultContract("re.application.result.unknown"),
            Status = OperationStatus.Pending,
            StartedAt = time.GetUtcNow(),
            CatalogGeneration = "gen-1",
            CatalogDigest = "digest-1",
        };
        await store.StartAsync(record);
        var terminal = new OperationFinishedEvent(
            record.OperationId,
            1,
            time.GetUtcNow(),
            OperationStatus.Succeeded,
            null,
            null,
            record.ResultContract,
            []);
        await store.CompleteAsync(
            record with
            {
                Status = OperationStatus.Succeeded,
                CompletedAt = time.GetUtcNow(),
                LastSequence = 1,
                ResultPayload = "{}",
            },
            [terminal],
            terminal,
            historyLimit: 10);

        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var outcome = await runtime.Core.Operations
            .GetOperationOutcomeAsync<GameTarget>(record.OperationId);
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be(OperationStatus.Failed);
        outcome.Value.Should().BeNull();
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationResultUnsupported);
        outcome.Diagnostics.Should().Contain(item =>
            item.Code == ApiErrorCodes.OperationResultUnsupported);
        var replayed = ApiFixtures.CollectSync(
                runtime.Api.WatchOperationAsync(record.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Single();
        replayed.ResultContract.Should().Be(record.ResultContract);
    }

    [Fact]
    public async Task Application_core_shares_one_coordinator_and_state_across_generations()
    {
        var deps = Deps();
        var runtime = ApplicationRuntime.Create(deps);
        runtime.Core.Operations.Should().BeSameAs(runtime.Operations);
        runtime.Core.State.Should().BeSameAs(runtime.State);
        var second = runtime.Core.CreateApi(deps with { });
        var handle = await runtime.Operations.StartAsync(
            "key-shared",
            "fp-shared",
            "Shared",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(1)));
        await handle.WaitAsync();
        (await second.GetOperationAsync(handle.OperationId)).Should().NotBeNull();
        (await second.QueryOperationsAsync(new OperationsQuery()))
            .Items.Should().ContainSingle(item => item.OperationId == handle.OperationId);

        runtime.NotifyCatalogChanged("gen-2", "digest-2", "pinned", "4");
        var snapshot = await second.GetSettingsAsync();
        snapshot.CatalogGeneration.Should().Be("gen-2");
        snapshot.StateRevision.Should().Be(runtime.State.Snapshot().Revision);
        var targets = await second.QueryTargetsAsync(
            new TargetsQuery(GameId: "eco:test", Page: new PageRequest(1)));
        targets.Generation.Should().Be("gen-2");
        targets.DaemonEpoch.Should().Be(runtime.State.DaemonEpoch);
        runtime.Dependencies.CatalogGeneration.Should().Be("gen-1",
            "generation dependencies are construction inputs, not the current identity");
    }

    private static async Task<OperationPromptEvent> WaitForPromptAsync(
        IApplicationApi api, string operationId)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var watcher = api.WatchOperationAsync(operationId, 0, cts.Token)
            .GetAsyncEnumerator(cts.Token);
        while (await watcher.MoveNextAsync())
        {
            if (watcher.Current is OperationPromptEvent prompt)
                return prompt;
        }
        throw new InvalidOperationException("No prompt event was replayed.");
    }

    private sealed class RecordingStore : IStore
    {
        private readonly IStore _inner;
        private readonly object _gate = new();
        private readonly List<(EntityRef Entity, object Value)> _writes = [];

        public RecordingStore(IStore inner) => _inner = inner;

        public IReadOnlyList<(EntityRef Entity, object Value)> Writes
        {
            get
            {
                lock (_gate)
                    return _writes.ToArray();
            }
        }

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            _inner.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
        {
            lock (_gate)
                _writes.Add((entity, value));
            return _inner.SetAsync(entity, value, ct);
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class =>
            _inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class =>
            _inner.QueryAsync<T>(ct);
    }
}
