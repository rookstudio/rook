using System.Globalization;
using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.Operations;
using Re.Daemon.Client;
using Re.Daemon.Protocol;
using Re.Daemon.Tests.Client;
using Re.LauncherHost;
using Re.Platform.Local;
using Re.Product;
using Re.Product.Api;
using ClientLifecycle = Re.Daemon.Client.DaemonLifecycle;

namespace Re.Daemon.Tests.Server;

public sealed class RecoveryTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(25);

    [Fact]
    public async Task Legacy_daemon_rows_are_inert_and_do_not_block_startup_or_migrate()
    {
        await using var fixture = await ServerFixture.CreateAsync();
        var store = fixture.Runtime.Store;
        var legacyOperation = new Dictionary<string, string>(StringComparer.Ordinal) { ["value"] = "old" };
        var legacyHistory = new Dictionary<string, string>(StringComparer.Ordinal) { ["value"] = "old" };
        await store.SetAsync(new EntityRef("re.daemon/operation", "op_legacy"), legacyOperation);
        await store.SetAsync(new EntityRef("re.daemon/command-history", "cmd_legacy"), legacyHistory);

        await fixture.StartServerAsync();
        await using (var client = fixture.CreateClient())
        {
            var status = await client.GetStatusAsync().WaitAsync(Timeout);
            status.Running.Should().BeTrue();
            var operations = await client.QueryOperationsAsync(new OperationsQuery())
                .WaitAsync(Timeout);
            operations.Items.Should().BeEmpty(
                "legacy rows are ignored instead of being migrated into the typed operation store");
            var typed = new StoreOperationStore(await fixture.ComponentStoreAsync());
            (await typed.LoadAsync("op_legacy")).Should().BeNull();
            (await typed.LoadAsync("cmd_legacy")).Should().BeNull();
        }
        (await fixture.StopServerAsync(graceSeconds: 0, cancelActive: false)).Should().Be(0);
        (await store.GetAsync<Dictionary<string, string>>(
                new EntityRef("re.daemon/operation", "op_legacy")))
            .Should().NotBeNull("legacy rows are left untouched rather than migrated or deleted");
        (await store.GetAsync<Dictionary<string, string>>(
                new EntityRef("re.daemon/command-history", "cmd_legacy")))
            .Should().NotBeNull();
    }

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
}
