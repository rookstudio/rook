using System.Globalization;
using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.Operations;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Product;
using Re.Product.Api;
using ClientLifecycle = Re.Daemon.Client.DaemonLifecycle;

namespace Re.Daemon.Tests.Server;

public sealed class RecoveryAndMigrationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    [Fact]
    public async Task Typed_inflight_rows_are_sealed_recovery_required_with_kernel_recovery_summary()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var componentStore = await fixture.ComponentStoreAsync();
        var store = new StoreOperationStore(componentStore);
        var startedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var record = new OperationRecord
        {
            OperationId = "op_seeded_inflight",
            IdempotencyKey = "seeded-inflight-key",
            RequestFingerprint = "seeded-inflight-fp",
            Kind = "test.inflight",
            Title = "Interrupted seeded operation",
            ResultContract = OperationResultContracts.For(typeof(GameTarget)),
            Status = OperationStatus.Pending,
            StartedAt = startedAt,
            CatalogGeneration = "catalog-old",
            CatalogDigest = "digest-old",
        };
        await store.StartAsync(record);

        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        var summary = await client.GetOperationAsync("op_seeded_inflight").WaitAsync(Timeout);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.RecoveryRequired);
        summary.ErrorCode.Should().Be(ApiErrorCodes.OperationInterrupted);
        summary.Diagnostics.Should().NotBeNull();
        var diagnosticCodes = summary.Diagnostics!.Select(item => item.Code).ToArray();
        diagnosticCodes.Should().Contain(ApiErrorCodes.OperationInterrupted);
        diagnosticCodes.Should().Contain("recovery.kernel");
        diagnosticCodes.Should().Contain("recovery.module");

        var outcome = await client.GetOperationOutcomeAsync<GameTarget>("op_seeded_inflight")
            .WaitAsync(Timeout);
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be(OperationStatus.RecoveryRequired);
        outcome.IsSuccess.Should().BeFalse();
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);
        outcome.Diagnostics.Select(item => item.Code).Should().Contain("recovery.kernel");

        var events = new List<OperationEvent>();
        using (var cts = new CancellationTokenSource(Timeout))
        {
            await foreach (var evt in client.WatchOperationAsync(
                               "op_seeded_inflight", 0, cts.Token))
            {
                events.Add(evt);
            }
        }
        var terminal = events.Should().ContainSingle()
            .Subject.Should().BeOfType<OperationFinishedEvent>().Subject;
        terminal.Status.Should().Be(OperationStatus.RecoveryRequired);
        terminal.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);

        var cancel = await client.CancelOperationAsync("op_seeded_inflight").WaitAsync(Timeout);
        cancel.Accepted.Should().BeFalse();
        cancel.Code.Should().Be(ApiErrorCodes.OperationFinished);
        var answer = await ClientTestData.CaptureApiExceptionAsync(
            () => client.AnswerPromptAsync(
                "op_seeded_inflight", new PromptAnswer("missing", Text: "x")).WaitAsync(Timeout));
        answer.Error.Code.Should().Be(ApiErrorCodes.OperationFinished);

        var stored = await store.LoadAsync("op_seeded_inflight");
        stored.Should().NotBeNull();
        stored!.Status.Should().Be(OperationStatus.RecoveryRequired);
        stored.ResultPayload.Should().BeNull();
        stored.LastSequence.Should().Be(1);
        stored.Diagnostics.Select(item => item.Code).Should().Contain("recovery.kernel");
    }

    [Fact]
    public async Task Legacy_rows_migrate_once_and_command_history_is_discarded_without_reconstruction()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var componentStore = await fixture.ComponentStoreAsync();
        var startedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await SeedLegacyOperationAsync(
            componentStore, "legacy-op-1", "Legacy command session", startedAt);
        await SeedLegacyOperationAsync(
            componentStore,
            "legacy-op-2",
            "Legacy repeated migration",
            startedAt.AddMinutes(1));
        await componentStore.SetAsync(
            new EntityRef(DaemonCommandHistoryRecord.ComponentId, "legacy-op-1"),
            new DaemonCommandHistoryRecord
            {
                OperationId = "legacy-op-1",
                Title = "Legacy history",
                Status = OperationStatus.Succeeded,
                StartedAt = startedAt,
                CompletedAt = startedAt.AddSeconds(1),
            });

        // Simulate a crash after the typed row was written but before the legacy row was deleted.
        var typedStore = new StoreOperationStore(componentStore);
        var contract = new OperationResultContract(string.Empty);
        var start = new OperationRecord
        {
            OperationId = "op_pre_migrated_2",
            IdempotencyKey = "legacy:legacy-op-2",
            RequestFingerprint = "legacy:legacy-op-2",
            Kind = "legacy.daemon.kernel",
            Title = "Already migrated typed row",
            ResultContract = contract,
            Status = OperationStatus.Pending,
            StartedAt = startedAt.AddMinutes(1),
        };
        await typedStore.StartAsync(start);
        var error = new ApiError(
            ApiErrorCodes.OperationInterrupted,
            "The legacy daemon operation was interrupted.",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["legacyOperationId"] = "legacy-op-2",
            });
        var terminal = new OperationFinishedEvent(
            start.OperationId,
            1,
            startedAt.AddMinutes(2),
            OperationStatus.RecoveryRequired,
            error.Message,
            error,
            contract,
            []);
        await typedStore.CompleteAsync(
            start with
            {
                Status = OperationStatus.RecoveryRequired,
                CompletedAt = startedAt.AddMinutes(2),
                LastSequence = 1,
                Error = error,
                ResultPayload = null,
            },
            [terminal],
            terminal,
            512);

        await fixture.StartServerAsync();
        await using var client = fixture.CreateClient();

        (await ReadLegacyOperationAsync(componentStore, "legacy-op-1")).Should().BeNull();
        (await ReadLegacyOperationAsync(componentStore, "legacy-op-2")).Should().BeNull();
        (await componentStore.GetAsync<DaemonCommandHistoryRecord>(
            new EntityRef(DaemonCommandHistoryRecord.ComponentId, "legacy-op-1")))
            .Should().BeNull();

        var operations = await client.QueryOperationsAsync(new OperationsQuery(IncludeFinished: true))
            .WaitAsync(Timeout);
        var migrated = operations.Items.Where(item => item.IdempotencyKey == "legacy:legacy-op-1")
            .Should().ContainSingle().Subject;
        migrated.Status.Should().Be(OperationStatus.RecoveryRequired);
        migrated.Kind.Should().Be("legacy.daemon.kernel");
        migrated.Title.Should().Be("Legacy command session");
        migrated.ErrorCode.Should().Be(ApiErrorCodes.OperationInterrupted);
        migrated.ResultContract.Should().NotBeNull();
        migrated.ResultContract!.Id.Should().BeEmpty();
        migrated.Diagnostics.Should().NotBeNull();
        migrated.Diagnostics!.Select(item => item.Code).Should().Contain("recovery.legacy-import");

        var reused = operations.Items.Where(item => item.IdempotencyKey == "legacy:legacy-op-2")
            .Should().ContainSingle().Subject;
        reused.OperationId.Should().Be("op_pre_migrated_2");
        reused.Title.Should().Be("Already migrated typed row");

        await using var raw = await RawDaemonClient.ConnectAsync(fixture.EndpointPaths);
        var outcomeReply = await raw.CallAsync(
                100,
                new GetOperationOutcomeCall(
                    migrated.OperationId,
                    OperationResultContracts.For(typeof(GameTarget)))).WaitAsync(Timeout);
        var outcome = outcomeReply.Should().BeOfType<OperationOutcomeReply>().Subject;
        outcome.Found.Should().BeTrue();
        outcome.Status.Should().Be(OperationStatus.RecoveryRequired);
        outcome.Contract.Should().NotBeNull();
        outcome.Contract!.Id.Should().BeEmpty();
        outcome.Value.Should().BeNull();
        outcome.Error.Should().NotBeNull();
        outcome.Error!.Code.Should().Be(ApiErrorCodes.OperationInterrupted);
        outcome.Error.Details!["legacyOperationId"].Should().Be("legacy-op-1");
        outcome.Error.Details!["legacyComponent"].Should().Be("re.daemon/operation");
        outcome.Diagnostics.Select(item => item.Code).Should().Contain("recovery.legacy-import");

        // Restarting must not create a second migrated operation for either legacy row.
        await fixture.StopServerAsync(graceSeconds: 0, cancelActive: true);
        await fixture.StartServerAsync();
        await using var restarted = fixture.CreateClient();
        var after = await restarted
            .QueryOperationsAsync(new OperationsQuery(IncludeFinished: true))
            .WaitAsync(Timeout);
        after.Items.Where(item => item.IdempotencyKey == "legacy:legacy-op-1")
            .Should().ContainSingle();
        after.Items.Where(item => item.IdempotencyKey == "legacy:legacy-op-2")
            .Should().ContainSingle();
    }

    [Fact]
    public async Task Non_cooperative_inflight_operation_is_left_for_next_start_recovery()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        await fixture.StartServerAsync();
        var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = await fixture.Server!.Launcher.Generations.Current.StartOperationAsync<GameTarget>(
            "noncoop-op-key",
            "noncoop-op-fp",
            "Non-cooperative operation",
            "test.noncoop",
            async (context, _) =>
            {
                context.Log("info", "ignoring cancellation");
                entered.TrySetResult();
                await never.Task.ConfigureAwait(false);
                return HostedOperationOutcome<GameTarget>.Success(ServerFixtureGame.Target());
            });
        await entered.Task.WaitAsync(Timeout);

        await using var client = fixture.CreateClient();
        // The graceful wait expires while the operation ignores cancellation; shutdown is bounded,
        // the row remains in flight and is sealed only by the next startup recovery.
        var stop = await client.StopAsync(graceSeconds: 1, cancelActive: false).WaitAsync(Timeout);
        stop.Should().Be(ClientLifecycle.Stopped);
        (await fixture.ServerTask!.WaitAsync(Timeout)).Should().Be(0);
        var store = new StoreOperationStore(await fixture.ComponentStoreAsync());
        (await store.LoadAsync(handle.OperationId))!.Status.Should().Be(OperationStatus.Pending);

        await fixture.StartServerAsync();
        await using var restarted = fixture.CreateClient();
        var summary = await restarted.GetOperationAsync(handle.OperationId).WaitAsync(Timeout);
        summary.Should().NotBeNull();
        summary!.Status.Should().Be(OperationStatus.RecoveryRequired);
        summary.ErrorCode.Should().Be(ApiErrorCodes.OperationInterrupted);
        summary.Diagnostics!.Select(item => item.Code).Should().Contain("recovery.kernel");

        var terminal = new List<OperationEvent>();
        using var cts = new CancellationTokenSource(Timeout);
        await foreach (var evt in restarted.WatchOperationAsync(
                           handle.OperationId, 0, cts.Token))
        {
            terminal.Add(evt);
        }
        terminal.Should().Contain(evt => evt is OperationFinishedEvent);
        terminal.OfType<OperationFinishedEvent>().Single().Status
            .Should().Be(OperationStatus.RecoveryRequired);
    }

    private const string LegacyOperationComponent = "re.daemon/operation";

    private static Type LegacyOperationType() =>
        typeof(OperationRecord).Assembly.GetType(
            "Re.Application.Operations.DaemonOperationRecord", throwOnError: true)!;

    private static async Task SeedLegacyOperationAsync(
        IStore store, string operationId, string title, DateTimeOffset startedAt)
    {
        var type = LegacyOperationType();
        var record = Activator.CreateInstance(type)!;
        type.GetProperty("OperationId")!.SetValue(record, operationId);
        type.GetProperty("Title")!.SetValue(record, title);
        type.GetProperty("StartedAt")!.SetValue(record, startedAt);
        var set = typeof(IStore).GetMethod(nameof(IStore.SetAsync))!.MakeGenericMethod(type);
        var task = (Task)set.Invoke(
            store,
            [new EntityRef(LegacyOperationComponent, operationId), record, CancellationToken.None])!;
        await task.ConfigureAwait(false);
    }

    private static async Task<object?> ReadLegacyOperationAsync(IStore store, string operationId)
    {
        var type = LegacyOperationType();
        var get = typeof(IStore).GetMethod(nameof(IStore.GetAsync))!.MakeGenericMethod(type);
        var task = (Task)get.Invoke(
            store,
            [new EntityRef(LegacyOperationComponent, operationId), CancellationToken.None])!;
        await task.ConfigureAwait(false);
        return task.GetType().GetProperty("Result")!.GetValue(task);
    }
}
