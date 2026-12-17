using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Application.Api;
using Re.Application.Operations;
using Re.Application.Product;
using Re.Product;
using Re.Product.Api;
using Re.Testing;

namespace Re.Application.Tests.Api;

public sealed class OperationTerminalAndStoreFailureTests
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

    private static OperationRecord Record(
        string operationId,
        string idempotencyKey,
        DateTimeOffset? startedAt = null) => new()
    {
        OperationId = operationId,
        IdempotencyKey = idempotencyKey,
        RequestFingerprint = "fp-" + operationId,
        Kind = "test",
        Title = "Record " + operationId,
        ResultContract = OperationResultContracts.For(typeof(int)),
        Status = OperationStatus.Pending,
        StartedAt = startedAt ?? ApiFixtures.Start,
        CatalogGeneration = "gen-1",
        CatalogDigest = "digest-1",
    };

    private static EntityRef BindingRef(string idempotencyKey)
    {
        var hash = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)));
        return new EntityRef(StoredOperationIdempotency.ComponentId, hash);
    }

    [Fact]
    public void Store_components_are_registered_with_declared_ids_and_versions()
    {
        var recordAttribute = typeof(StoredOperationRecord)
            .GetCustomAttribute<ComponentAttribute>();
        recordAttribute.Should().NotBeNull();
        recordAttribute!.Id.Should().Be(StoredOperationRecord.ComponentId);
        recordAttribute.Version.Should().Be(StoredOperationRecord.SchemaVersion);

        var idempotencyAttribute = typeof(StoredOperationIdempotency)
            .GetCustomAttribute<ComponentAttribute>();
        idempotencyAttribute.Should().NotBeNull();
        idempotencyAttribute!.Id.Should().Be(StoredOperationIdempotency.ComponentId);
        idempotencyAttribute.Version.Should().Be(StoredOperationIdempotency.SchemaVersion);

        StoreOperationStore.ComponentIds.Should().BeEquivalentTo(
            StoredOperationRecord.ComponentId,
            StoredOperationIdempotency.ComponentId);
    }

    [Fact]
    public async Task Prune_failure_after_terminal_commit_preserves_committed_success()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.FailPrune = true;
        var pruneBefore = hooked.PruneCalls;
        var handle = await runtime.Operations.StartAsync(
            "key-prune-failure",
            "fp-prune-failure",
            "Prune failure",
            "test",
            (context, ct) =>
            {
                context.Log("info", "before prune failure");
                return Task.FromResult(OperationRunResult<int>.Success(7));
            });
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(7);
        outcome.Error.Should().BeNull();
        hooked.PruneCalls.Should().BeGreaterThan(pruneBefore);
        hooked.CompleteCalls.Should().Be(1);

        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.Succeeded);
        summary.Error.Should().BeNull();
        summary.ErrorCode.Should().BeNull();
        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        var finishedEvents = events.OfType<OperationFinishedEvent>().ToArray();
        finishedEvents.Should().ContainSingle(
            "a prune failure must not synthesize a failed terminal at the committed sequence");
        finishedEvents[0].Status.Should().Be(OperationStatus.Succeeded);
        finishedEvents[0].Sequence.Should().Be(summary.LastSequence);
        events.Select(item => item.Sequence).Should().OnlyHaveUniqueItems();
        events[^1].Should().BeSameAs(finishedEvents[0]);

        var durable = await inner.LoadAsync(handle.OperationId);
        durable.Should().NotBeNull();
        durable!.Status.Should().Be(OperationStatus.Succeeded);
        durable.IsTerminal.Should().BeTrue();

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), inner);
        var reopenedSummary = await reopened.Api.GetOperationAsync(handle.OperationId);
        reopenedSummary!.Status.Should().Be(OperationStatus.Succeeded);
        var reopenedOutcome = await reopened.Api.GetOperationOutcomeAsync<int>(handle.OperationId);
        reopenedOutcome.Should().NotBeNull();
        reopenedOutcome!.Status.Should().Be(OperationStatus.Succeeded);
        reopenedOutcome.Value.Should().Be(7);
        ApiFixtures.CollectSync(reopened.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Terminal_commit_failure_is_reconciled_and_recovered_as_interrupted()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.FailComplete = true;
        var handle = await runtime.Operations.StartAsync(
            "key-complete-failure",
            "fp-complete-failure",
            "Complete failure",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(9)));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Failed);
        outcome.Value.Should().Be(0, "a failed non-nullable result exposes default, never the uncommitted 9");
        outcome.Error!.Code.Should().Be(ApiErrorCodes.Failed);
        outcome.Error.Details!["reason"].Should().NotContain("commit-secret");
        outcome.Diagnostics.Should().Contain(item => item.Code == ApiErrorCodes.Failed);
        hooked.CompleteCalls.Should().Be(1);

        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary!.Status.Should().Be(OperationStatus.Failed,
            "an uncommitted success must never remain visible to callers");
        summary.Error!.Code.Should().Be(ApiErrorCodes.Failed);
        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        var terminal = events.OfType<OperationFinishedEvent>().Should().ContainSingle().Subject;
        terminal.Status.Should().Be(OperationStatus.Failed);
        terminal.Error!.Code.Should().Be(ApiErrorCodes.Failed);
        terminal.Sequence.Should().Be(summary.LastSequence);

        var durable = await inner.LoadAsync(handle.OperationId);
        durable.Should().NotBeNull();
        durable!.IsTerminal.Should().BeFalse(
            "CompleteAsync failed before writing a terminal row");

        var reopened = await ApplicationRuntime.CreateAsync(Deps(), inner);
        var recovered = await reopened.Api.GetOperationAsync(handle.OperationId);
        recovered!.Status.Should().Be(OperationStatus.RecoveryRequired);
        recovered.ErrorCode.Should().Be(ApiErrorCodes.OperationInterrupted);
        var recoveredOutcome = await reopened.Api
            .GetOperationOutcomeAsync<int>(handle.OperationId);
        recoveredOutcome!.Status.Should().Be(OperationStatus.RecoveryRequired);
        recoveredOutcome.Value.Should().Be(0);
        recoveredOutcome.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);
    }

    [Fact]
    public async Task Complete_failure_after_durable_commit_adopts_committed_success()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.ThrowAfterCompleteCommit = true;
        var handle = await runtime.Operations.StartAsync(
            "key-ambiguous-commit",
            "fp-ambiguous-commit",
            "Ambiguous commit",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(9)));
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(9);
        outcome.Error.Should().BeNull();
        hooked.CompleteCalls.Should().Be(1);
        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary!.Status.Should().Be(OperationStatus.Succeeded);
        var durable = await inner.LoadAsync(handle.OperationId);
        durable!.Status.Should().Be(OperationStatus.Succeeded);
        ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Duplicate_concurrent_terminal_completion_commits_and_publishes_once()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await runtime.Operations.StartAsync(
            "key-duplicate-completion",
            "fp-duplicate-completion",
            "Duplicate completion",
            "test",
            async (context, ct) =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(ct).ConfigureAwait(false);
                return OperationRunResult<int>.Success(1);
            });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var entries = (System.Collections.IDictionary)typeof(OperationCoordinator)
            .GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(runtime.Operations)!;
        var entry = entries[handle.OperationId]!;
        var complete = typeof(OperationCoordinator).GetMethod(
            "CompleteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object?[] arguments = [entry, OperationStatus.Succeeded, 5, null, Array.Empty<ApiDiagnostic>()];
        var first = (Task)complete.Invoke(runtime.Operations, arguments)!;
        var duplicate = (Task)complete.Invoke(runtime.Operations, arguments)!;
        await Task.WhenAll(first, duplicate).WaitAsync(TimeSpan.FromSeconds(5));
        hooked.CompleteCalls.Should().Be(1);

        release.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(5);
        hooked.CompleteCalls.Should().Be(1);
        ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Start_failure_leaves_no_entry_work_or_idempotency_binding()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.FailStart = true;
        var work = 0;
        var start = () => runtime.Operations.StartAsync(
            "key-start-failure",
            "fp-start-failure",
            "Start failure",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref work);
                return Task.FromResult(OperationRunResult<int>.Success(1));
            });
        (await start.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("start failed");
        hooked.StartCalls.Should().Be(1);
        work.Should().Be(0);
        (await runtime.Api.QueryOperationsAsync(new OperationsQuery())).Items.Should().BeEmpty();
        (await inner.QueryAsync(new OperationsQuery())).Should().BeEmpty();
        (await inner.FindIdempotentAsync("key-start-failure")).Should().BeNull();

        hooked.FailStart = false;
        var retried = await runtime.Operations.StartAsync(
            "key-start-failure",
            "fp-start-failure",
            "Start failure retry",
            "test",
            (context, ct) =>
            {
                Interlocked.Increment(ref work);
                return Task.FromResult(OperationRunResult<int>.Success(5));
            });
        var outcome = await retried.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Value.Should().Be(5);
        work.Should().Be(1);
    }

    [Fact]
    public async Task Prompt_event_append_failure_returns_a_typed_failure()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.FailAppend = true;
        var handle = await runtime.Operations.StartAsync(
            "key-append-failure",
            "fp-append-failure",
            "Append failure",
            "test",
            async (context, ct) =>
            {
                try
                {
                    await context.PromptAsync(
                        new OperationPrompt(
                            string.Empty, PromptKind.Confirm, "Proceed?", RequiresAnswer: true),
                        ct).ConfigureAwait(false);
                    return OperationRunResult<int>.Success(1);
                }
                catch (ApiException exception)
                {
                    return OperationRunResult<int>.Failure(exception.Error);
                }
            });
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Failed);
        outcome.Error!.Code.Should().Be(ApiErrorCodes.Failed);
        outcome.Error.Message.Should().Be("The prompt event could not be persisted.");
        outcome.Error.Details!["reason"].Should().NotContain("append-secret");
        hooked.AppendCalls.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Progress_and_log_append_failures_do_not_block_terminal_commit()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        hooked.FailAppend = true;
        var handle = await runtime.Operations.StartAsync(
            "key-append-observed",
            "fp-append-observed",
            "Append observed",
            "test",
            (context, ct) =>
            {
                context.ReportProgress(new OperationProgress(
                    "x", OperationStatus.Running, "stage", "Stage", 0.5, 1, 2, 0, 0));
                context.Log("info", "line");
                return Task.FromResult(OperationRunResult<int>.Success(11));
            });
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(11);
        hooked.AppendCalls.Should().BeGreaterThanOrEqualTo(2);
        var terminal = ApiFixtures.CollectSync(
                runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle().Subject;
        terminal.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task While_terminal_commit_is_pending_entry_is_not_success_and_cancel_answer_are_rejected()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hooked.BeforeComplete = async () =>
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
        };
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        OperationContext? captured = null;
        var handle = await runtime.Operations.StartAsync(
            "key-terminal-gate",
            "fp-terminal-gate",
            "Terminal gate",
            "test",
            (context, ct) =>
            {
                captured = context;
                return Task.FromResult(OperationRunResult<int>.Success(42));
            });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var duringCommit = await runtime.Api.GetOperationAsync(handle.OperationId);
        duringCommit.Should().NotBeNull();
        duringCommit!.Status.Should().NotBe(OperationStatus.Succeeded);
        duringCommit.CompletedAt.Should().BeNull();

        var cancel = await runtime.Api.CancelOperationAsync(handle.OperationId);
        cancel.Accepted.Should().BeFalse();
        cancel.Code.Should().Be(ApiErrorCodes.OperationFinished);
        var answer = () => runtime.Api.AnswerPromptAsync(
            handle.OperationId, new PromptAnswer("p1", Confirmed: true));
        (await answer.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var sequence = duringCommit.LastSequence;
        captured!.ReportProgress(new OperationProgress(
            "x", OperationStatus.Running, "ignored", "Ignored", 0.1, 0, 1, 0, 0));
        captured.Log("info", "ignored while completing");
        (await runtime.Api.GetOperationAsync(handle.OperationId))!.LastSequence.Should().Be(sequence);

        release.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(42);
        hooked.CompleteCalls.Should().Be(1);
        var events = ApiFixtures.CollectSync(
            runtime.Api.WatchOperationAsync(handle.OperationId, 0));
        events.Should().ContainSingle(item => item is OperationFinishedEvent)
            .Which.Sequence.Should().Be(1);
        events[^1].Should().BeOfType<OperationFinishedEvent>()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Cancellation_after_terminal_commit_cannot_override_committed_success()
    {
        var inner = new StoreOperationStore(new InMemoryStore());
        var hooked = new HookedOperationStore(inner);
        var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hooked.AfterComplete = async () =>
        {
            committed.TrySetResult();
            await release.Task.ConfigureAwait(false);
        };
        var runtime = await ApplicationRuntime.CreateAsync(Deps(), hooked);
        var handle = await runtime.Operations.StartAsync(
            "key-cancel-after-commit",
            "fp-cancel-after-commit",
            "Cancel after commit",
            "test",
            (context, ct) => Task.FromResult(OperationRunResult<int>.Success(5)));
        await committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var durable = await inner.LoadAsync(handle.OperationId);
        durable!.Status.Should().Be(OperationStatus.Succeeded);
        durable.IsTerminal.Should().BeTrue();

        var cancel = await runtime.Api.CancelOperationAsync(handle.OperationId);
        cancel.Accepted.Should().BeFalse();
        cancel.Code.Should().Be(ApiErrorCodes.OperationFinished);
        release.SetResult();
        var outcome = await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        outcome.Status.Should().Be(OperationStatus.Succeeded);
        outcome.Value.Should().Be(5);
        hooked.CompleteCalls.Should().Be(1);
        var summary = await runtime.Api.GetOperationAsync(handle.OperationId);
        summary!.Status.Should().Be(OperationStatus.Succeeded);
        ApiFixtures.CollectSync(runtime.Api.WatchOperationAsync(handle.OperationId, 0))
            .OfType<OperationFinishedEvent>()
            .Should().ContainSingle()
            .Which.Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Dangling_idempotency_binding_is_treated_as_absent_and_repaired()
    {
        var inner = new InMemoryStore();
        var store = new StoreOperationStore(inner);
        const string key = "key-dangling";
        await inner.SetAsync(
            BindingRef(key),
            new StoredOperationIdempotency
            {
                IdempotencyKey = key,
                OperationId = "op-missing",
            });

        (await store.FindIdempotentAsync(key)).Should().BeNull();
        (await inner.GetAsync<StoredOperationIdempotency>(BindingRef(key))).Should().BeNull(
            "a dangling binding whose operation row is missing must be removed");

        var record = Record("op-existing", key);
        await inner.SetAsync(
            new EntityRef(StoredOperationRecord.ComponentId, record.OperationId),
            new StoredOperationRecord { Record = record, Events = [] });
        await inner.SetAsync(
            BindingRef(key),
            new StoredOperationIdempotency
            {
                IdempotencyKey = key,
                OperationId = "op-missing",
            });

        var found = await store.FindIdempotentAsync(key);
        found.Should().NotBeNull();
        found!.OperationId.Should().Be(record.OperationId);
        var repaired = await inner.GetAsync<StoredOperationIdempotency>(BindingRef(key));
        repaired!.OperationId.Should().Be(record.OperationId);

        await inner.SetAsync(
            BindingRef(key),
            new StoredOperationIdempotency
            {
                IdempotencyKey = key,
                OperationId = "op-missing",
            });
        await store.SaveIdempotencyAsync(key, record.OperationId);
        (await inner.GetAsync<StoredOperationIdempotency>(BindingRef(key)))!
            .OperationId.Should().Be(record.OperationId,
                "SaveIdempotency must replace an orphan binding rather than first-binding-wins");
    }

    [Fact]
    public async Task Start_cleanup_never_leaves_a_committed_binding_without_its_operation()
    {
        var inner = new InMemoryStore();
        var throwing = new ThrowAfterBindingCommitStore(inner);
        var store = new StoreOperationStore(throwing);
        var record = Record("op-start-cleanup", "key-start-cleanup");
        var start = () => store.StartAsync(record);
        await start.Should().ThrowAsync<OperationCanceledException>();
        var binding = await inner.GetAsync<StoredOperationIdempotency>(
            BindingRef(record.IdempotencyKey));
        var operation = await store.LoadAsync(record.OperationId);
        if (binding is not null)
        {
            operation.Should().NotBeNull(
                "a binding must never point at a missing operation row");
            binding.OperationId.Should().Be(record.OperationId);
        }
        (binding is null || operation is not null).Should().BeTrue();

        await store.StartAsync(record);
        (await inner.GetAsync<StoredOperationIdempotency>(BindingRef(record.IdempotencyKey)))!
            .OperationId.Should().Be(record.OperationId);
        (await store.LoadAsync(record.OperationId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Prune_removes_orphan_bindings_and_repairs_bindings_to_missing_rows()
    {
        var inner = new InMemoryStore();
        var store = new StoreOperationStore(inner);
        var live = Record("op-prune-live", "key-prune-live");
        await inner.SetAsync(
            new EntityRef(StoredOperationRecord.ComponentId, live.OperationId),
            new StoredOperationRecord { Record = live, Events = [] });
        await inner.SetAsync(
            BindingRef("key-prune-live"),
            new StoredOperationIdempotency
            {
                IdempotencyKey = "key-prune-live",
                OperationId = "op-gone",
            });
        await inner.SetAsync(
            BindingRef("key-prune-ghost"),
            new StoredOperationIdempotency
            {
                IdempotencyKey = "key-prune-ghost",
                OperationId = "op-gone",
            });

        await store.PruneAsync(maxRetainedOperations: 10, maxEventsPerOperation: 10);

        (await inner.GetAsync<StoredOperationIdempotency>(BindingRef("key-prune-live")))!
            .OperationId.Should().Be(live.OperationId);
        (await inner.GetAsync<StoredOperationIdempotency>(BindingRef("key-prune-ghost")))
            .Should().BeNull();
    }

    [Fact]
    public async Task Recovery_repairs_an_orphan_binding_to_its_operation()
    {
        var inner = new InMemoryStore();
        var store = new StoreOperationStore(inner);
        var record = Record("op-recovery-repair", "key-recovery-repair");
        await store.StartAsync(record);
        var terminal = new OperationFinishedEvent(
            record.OperationId,
            1,
            ApiFixtures.Start,
            OperationStatus.Succeeded,
            null,
            null,
            record.ResultContract,
            []);
        await store.CompleteAsync(
            record with
            {
                Status = OperationStatus.Succeeded,
                CompletedAt = ApiFixtures.Start,
                LastSequence = 1,
                ResultPayload = "1",
            },
            [terminal],
            terminal,
            historyLimit: 10);
        await inner.SetAsync(
            BindingRef(record.IdempotencyKey),
            new StoredOperationIdempotency
            {
                IdempotencyKey = record.IdempotencyKey,
                OperationId = "op-gone",
            });

        var runtime = await ApplicationRuntime.CreateAsync(Deps(), store);
        var repaired = await inner.GetAsync<StoredOperationIdempotency>(
            BindingRef(record.IdempotencyKey));
        repaired!.OperationId.Should().Be(record.OperationId);
        (await runtime.Api.GetOperationOutcomeAsync<int>(record.OperationId))!
            .Status.Should().Be(OperationStatus.Succeeded);
    }

    [Fact]
    public async Task Two_writers_sharing_one_store_start_only_one_operation_for_a_key()
    {
        var innerStore = new InMemoryStore();
        var core = new StoreOperationStore(innerStore);
        var barrier = new FindBarrierStore(core);
        var state = new StateHub("gen-1", "digest-1", "permissive", "4",
            new FixedTimeProvider(ApiFixtures.Start));
        var firstCoordinator = new OperationCoordinator(state, barrier);
        var secondCoordinator = new OperationCoordinator(state, barrier);
        var workCount = 0;

        async Task<(bool Started, string? Code)> RunAsync(OperationCoordinator coordinator)
        {
            try
            {
                var handle = await coordinator.StartAsync(
                    "key-two-writers",
                    "fp-two-writers",
                    "Two writers",
                    "test",
                    async (context, ct) =>
                    {
                        Interlocked.Increment(ref workCount);
                        await Task.Yield();
                        return OperationRunResult<int>.Success(7);
                    });
                await handle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                return (true, null);
            }
            catch (ApiException exception)
            {
                return (false, exception.Error.Code);
            }
        }

        var results = await Task.WhenAll(
                Task.Run(() => RunAsync(firstCoordinator)),
                Task.Run(() => RunAsync(secondCoordinator)))
            .WaitAsync(TimeSpan.FromSeconds(10));
        results.Count(item => item.Started).Should().Be(1);
        results.Single(item => !item.Started).Code.Should().Be(ApiErrorCodes.OperationIdConflict);
        workCount.Should().Be(1);
        (await core.QueryAsync(new OperationsQuery())).Should().ContainSingle();
    }

    private sealed class HookedOperationStore(IOperationStore inner) : IOperationStore
    {
        public bool FailStart { get; set; }
        public bool FailAppend { get; set; }
        public bool FailComplete { get; set; }
        public bool ThrowAfterCompleteCommit { get; set; }
        public bool FailPrune { get; set; }
        public int StartCalls { get; private set; }
        public int AppendCalls { get; private set; }
        public int CompleteCalls { get; private set; }
        public int PruneCalls { get; private set; }
        public Func<Task>? BeforeComplete { get; set; }
        public Func<Task>? AfterComplete { get; set; }

        public Task<OperationRecord?> FindIdempotentAsync(
            string idempotencyKey, CancellationToken ct = default) =>
            inner.FindIdempotentAsync(idempotencyKey, ct);

        public Task SaveIdempotencyAsync(
            string idempotencyKey, string operationId, CancellationToken ct = default) =>
            inner.SaveIdempotencyAsync(idempotencyKey, operationId, ct);

        public Task StartAsync(OperationRecord record, CancellationToken ct = default)
        {
            StartCalls++;
            if (FailStart)
                throw new InvalidOperationException("start failed password=start-secret");
            return inner.StartAsync(record, ct);
        }

        public Task UpdateAsync(OperationRecord record, CancellationToken ct = default) =>
            inner.UpdateAsync(record, ct);

        public Task AppendEventAsync(
            OperationRecord record,
            OperationEvent evt,
            int historyLimit,
            CancellationToken ct = default)
        {
            AppendCalls++;
            if (FailAppend)
                throw new InvalidOperationException("append failed password=append-secret");
            return inner.AppendEventAsync(record, evt, historyLimit, ct);
        }

        public async Task CompleteAsync(
            OperationRecord record,
            IReadOnlyList<OperationEvent> history,
            OperationFinishedEvent terminal,
            int historyLimit,
            CancellationToken ct = default)
        {
            CompleteCalls++;
            if (FailComplete)
                throw new InvalidOperationException("complete failed password=commit-secret");
            if (BeforeComplete is not null)
                await BeforeComplete().ConfigureAwait(false);
            await inner.CompleteAsync(record, history, terminal, historyLimit, ct)
                .ConfigureAwait(false);
            if (ThrowAfterCompleteCommit)
                throw new InvalidOperationException("commit surfaced error password=commit-secret");
            if (AfterComplete is not null)
                await AfterComplete().ConfigureAwait(false);
        }

        public Task<IReadOnlyList<OperationRecord>> LoadInflightAsync(
            CancellationToken ct = default) => inner.LoadInflightAsync(ct);

        public Task<OperationRecord?> LoadAsync(
            string operationId, CancellationToken ct = default) =>
            inner.LoadAsync(operationId, ct);

        public Task<IReadOnlyList<OperationRecord>> QueryAsync(
            OperationsQuery query, CancellationToken ct = default) =>
            inner.QueryAsync(query, ct);

        public Task<IReadOnlyList<OperationEvent>> LoadEventsAsync(
            string operationId, long afterSequence, CancellationToken ct = default) =>
            inner.LoadEventsAsync(operationId, afterSequence, ct);

        public Task<int> PruneAsync(
            int maxRetainedOperations,
            int maxEventsPerOperation,
            CancellationToken ct = default)
        {
            PruneCalls++;
            if (FailPrune)
                throw new InvalidOperationException("prune failed password=prune-secret");
            return inner.PruneAsync(maxRetainedOperations, maxEventsPerOperation, ct);
        }
    }

    private sealed class ThrowAfterBindingCommitStore(IStore inner) : IStore
    {
        private bool _throwOnce = true;

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => inner.GetAsync<T>(entity, ct);

        public async Task SetAsync<T>(
            EntityRef entity, T value, CancellationToken ct = default) where T : class
        {
            await inner.SetAsync(entity, value, ct).ConfigureAwait(false);
            if (_throwOnce && entity.Kind == StoredOperationIdempotency.ComponentId)
            {
                _throwOnce = false;
                throw new OperationCanceledException(
                    "cancellation after the idempotency binding committed");
            }
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => inner.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class => inner.QueryAsync<T>(ct);
    }

    private sealed class FindBarrierStore(IOperationStore inner) : IOperationStore
    {
        private int _arrived;
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<OperationRecord?> FindIdempotentAsync(
            string idempotencyKey, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _arrived) >= 2)
                _release.TrySetResult();
            await _release.Task.WaitAsync(ct).ConfigureAwait(false);
            return await inner.FindIdempotentAsync(idempotencyKey, ct).ConfigureAwait(false);
        }

        public Task SaveIdempotencyAsync(
            string idempotencyKey, string operationId, CancellationToken ct = default) =>
            inner.SaveIdempotencyAsync(idempotencyKey, operationId, ct);

        public Task StartAsync(OperationRecord record, CancellationToken ct = default) =>
            inner.StartAsync(record, ct);

        public Task UpdateAsync(OperationRecord record, CancellationToken ct = default) =>
            inner.UpdateAsync(record, ct);

        public Task AppendEventAsync(
            OperationRecord record,
            OperationEvent evt,
            int historyLimit,
            CancellationToken ct = default) =>
            inner.AppendEventAsync(record, evt, historyLimit, ct);

        public Task CompleteAsync(
            OperationRecord record,
            IReadOnlyList<OperationEvent> history,
            OperationFinishedEvent terminal,
            int historyLimit,
            CancellationToken ct = default) =>
            inner.CompleteAsync(record, history, terminal, historyLimit, ct);

        public Task<IReadOnlyList<OperationRecord>> LoadInflightAsync(
            CancellationToken ct = default) => inner.LoadInflightAsync(ct);

        public Task<OperationRecord?> LoadAsync(
            string operationId, CancellationToken ct = default) =>
            inner.LoadAsync(operationId, ct);

        public Task<IReadOnlyList<OperationRecord>> QueryAsync(
            OperationsQuery query, CancellationToken ct = default) =>
            inner.QueryAsync(query, ct);

        public Task<IReadOnlyList<OperationEvent>> LoadEventsAsync(
            string operationId, long afterSequence, CancellationToken ct = default) =>
            inner.LoadEventsAsync(operationId, afterSequence, ct);

        public Task<int> PruneAsync(
            int maxRetainedOperations,
            int maxEventsPerOperation,
            CancellationToken ct = default) =>
            inner.PruneAsync(maxRetainedOperations, maxEventsPerOperation, ct);
    }
}
