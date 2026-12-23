using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using FluentAssertions;
using Re.Host.Sandbox;
using Re.LauncherHost;
using Re.Platform.Local.Sandbox;
using Re.Product.Api;

namespace Re.Cli.Tests;

/// <summary>Shared seam used by launcher generation tests that never admit a sandboxed module.
/// Any dispatch through it is a test bug, not an in-process fallback.</summary>
internal sealed class NoSandboxModuleDispatcher : ISandboxModuleDispatcher
{
    internal int Calls { get; private set; }

    public Task<SandboxModuleDispatchResult> DispatchAsync(
        SandboxModuleDispatchRequest request,
        CancellationToken ct)
    {
        Calls++;
        throw new InvalidOperationException("No sandboxed module operation was expected.");
    }
}

public sealed class SandboxModuleDispatcherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PlacementRoutesSandboxedModulesOnlyThroughInjectedSeamAndNeverInProcess()
    {
        var map = new ModulePlacementMap(
            new Dictionary<string, ModuleOperationPlacement>(StringComparer.Ordinal)
            {
                ["isolated.mod"] = ModuleOperationPlacement.Sandboxed,
            });
        var refusal = new RecordingSandboxModuleDispatcher(
            SandboxModuleDispatchResult.Refused("sandbox.unavailable", "no controls"));
        var dispatcher = new ModuleOperationDispatcher(map, refusal);
        var inProcessCalls = 0;
        Func<CancellationToken, Task<int>> inProcess = ct =>
        {
            inProcessCalls++;
            return Task.FromResult(7);
        };

        var denied = () => dispatcher.DispatchAsync("isolated.mod", "test.op", inProcess);
        (await denied.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("sandbox.unavailable");
        inProcessCalls.Should().Be(0);
        refusal.Requests.Should().ContainSingle(request =>
            request.ModuleId == "isolated.mod" && request.Operation == "test.op");

        var success = new RecordingSandboxModuleDispatcher(
            SandboxModuleDispatchResult.Completed("fixture-ok"));
        var successDispatcher = new ModuleOperationDispatcher(map, success);
        var undecoded = () => successDispatcher.DispatchAsync("isolated.mod", "test.op", inProcess);
        (await undecoded.Should().ThrowAsync<ApiException>())
            .Which.Error.Code.Should().Be("module.operation.unavailable");
        inProcessCalls.Should().Be(0);
        success.Requests.Should().ContainSingle();

        var authorize = () => successDispatcher.AuthorizeContribution(
            new object(),
            "test.op",
            declaredModuleId: "isolated.mod");
        authorize.Should().Throw<ApiException>()
            .Which.Error.Code.Should().Be("sandbox.unavailable");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = () => successDispatcher.DispatchAsync(
            "isolated.mod",
            "test.op",
            inProcess,
            cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        inProcessCalls.Should().Be(0);
    }

    [Fact]
    public async Task ProductionDispatcherRefusesUnqualifiedHostBeforeBrokerOrInProcessWork()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-dispatch-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var releaseRoot = Path.Combine(root, "release");
            var host = new LinuxSandboxWorkerHost(
                releaseRoot,
                () => UnqualifiedSnapshot());
            var dispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                host,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-1", "ses-1"));
            var map = new ModulePlacementMap(
                new Dictionary<string, ModuleOperationPlacement>(StringComparer.Ordinal)
                {
                    ["isolated.mod"] = ModuleOperationPlacement.Sandboxed,
                });
            var placement = new ModuleOperationDispatcher(map, dispatcher);
            var inProcessCalls = 0;

            var refused = await dispatcher.DispatchAsync(
                new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869"),
                CancellationToken.None);
            refused.Succeeded.Should().BeFalse();
            refused.Code.Should().Be("sandbox.unavailable");
            refused.Message.Should().Contain("cpu");

            var dispatch = () => placement.DispatchAsync(
                "isolated.mod",
                "worker.echo@1:6869",
                ct =>
                {
                    inProcessCalls++;
                    return Task.FromResult(1);
                });
            (await dispatch.Should().ThrowAsync<ApiException>())
                .Which.Error.Code.Should().Be("sandbox.unavailable");
            inProcessCalls.Should().Be(0);
            Directory.Exists(stateRoot).Should().BeFalse(
                "admission must fail before durable broker state is created");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ProductionDispatcherBridgesAdmittedRequestThroughDurableBrokerSessionAndLedger()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-durable-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
            var admission = CreateAdmission(request);
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(admission, ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "worker-ok"));
            var nextIdentity = 0;
            var dispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                host,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity(
                    $"inv-{++nextIdentity}",
                    $"ses-{nextIdentity}"));

            var first = await dispatcher.DispatchAsync(request, CancellationToken.None);
            first.Succeeded.Should().BeTrue();
            first.Value.Should().Be("worker-ok");
            host.AdmitCalls.Should().Be(1);
            host.InvokeCalls.Should().Be(1);
            host.InvokedAdmission.Should().BeSameAs(admission);
            host.ProfileId.Should().Be(admission.Plan.Profile.Id);
            host.ProfileVersion.Should().Be(admission.Plan.Profile.Version);
            host.DescriptorDigest.Should().Be(admission.DescriptorDigest);
            host.InvocationId.Should().Be("inv-1");
            host.SessionId.Should().Be("ses-1");

            var ledgerPath = Path.Combine(stateRoot, "ledger.json");
            var journalPath = Path.Combine(stateRoot, "journal.jsonl");
            var approvalsPath = Path.Combine(stateRoot, "approvals.json");
            File.Exists(ledgerPath).Should().BeTrue();
            File.Exists(journalPath).Should().BeTrue();
            File.Exists(approvalsPath).Should().BeTrue();
            using (var ledger = JsonDocument.Parse(File.ReadAllText(ledgerPath)))
            {
                var entries = ledger.RootElement.GetProperty("entries");
                entries.GetArrayLength().Should().Be(1);
                var entry = entries[0];
                entry.GetProperty("operation").GetString().Should().Be("worker.inv-1");
                entry.GetProperty("step").GetString().Should().Be("step-1");
                entry.GetProperty("state").GetString().Should().Be("success");
                entry.GetProperty("inputDigest").GetString().Should().Be(admission.InputDigest);
                entry.GetProperty("planDigest").GetString().Should().Be(admission.PlanDigest);
                entry.GetProperty("principal").GetString().Should().Be("sandbox.worker@1");
                entry.GetProperty("invocationId").GetString().Should().Be("inv-1");
                entry.GetProperty("ticketId").GetString().Should().NotBeNullOrWhiteSpace();
            }

            var journalKinds = File.ReadLines(journalPath)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("kind").GetString())
                .ToArray();
            journalKinds.Should().Equal("intent", "success");

            using (var approvals = JsonDocument.Parse(File.ReadAllText(approvalsPath)))
            {
                var records = approvals.RootElement.GetProperty("approvals");
                records.GetArrayLength().Should().Be(1);
                records[0].GetProperty("invocationId").GetString().Should().Be("inv-1");
                records[0].GetProperty("consumed").GetBoolean().Should().BeTrue();
                var plans = approvals.RootElement.GetProperty("plans");
                plans.GetArrayLength().Should().Be(1);
                plans[0].GetProperty("state").GetString().Should().Be("Committed");
            }

            var second = await dispatcher.DispatchAsync(request, CancellationToken.None);
            second.Succeeded.Should().BeTrue();
            host.InvokeCalls.Should().Be(2);
            host.InvocationId.Should().Be("inv-2");
            using (var ledger = JsonDocument.Parse(File.ReadAllText(ledgerPath)))
            {
                var entries = ledger.RootElement.GetProperty("entries");
                entries.GetArrayLength().Should().Be(2);
                entries.EnumerateArray().Should().OnlyContain(entry =>
                    entry.GetProperty("state").GetString() == "success");
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ProductionDispatcherMapsFailureCancellationAndTransportToIndeterminateLedger()
    {
        var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
        var cases = new[]
        {
            (
                new SandboxWorkerBridgeResult(
                    SandboxWorkerBridge.FailureKind,
                    Code: "request.invalid",
                    Message: "bad op"),
                "request.invalid",
                "bad op"),
            (
                new SandboxWorkerBridgeResult(
                    SandboxWorkerBridge.CancelledKind,
                    Code: "sandbox.cancelled"),
                "sandbox.cancelled",
                "sandboxed worker operation was cancelled."),
            (
                new SandboxWorkerBridgeResult(
                    SandboxWorkerBridge.TransportFailureKind,
                    Code: "protocol.invalid",
                    Message: "transport failed"),
                "protocol.invalid",
                "transport failed"),
        };
        foreach (var (outcome, expectedCode, expectedMessage) in cases)
        {
            var admission = CreateAdmission(request);
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(admission, ImmutableArray<SandboxRefusal>.Empty),
                outcome);
            var broker = new SandboxBroker();
            var dispatcher = new LinuxSandboxModuleDispatcher(
                host,
                () => broker,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-1", "ses-1"));

            var result = await dispatcher.DispatchAsync(request, CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Code.Should().Be(expectedCode);
            result.Message.Should().Be(expectedMessage);
            host.InvokeCalls.Should().Be(1);
            broker.TryGetLedgerEntry("worker.inv-1", "step-1", out var entry).Should().BeTrue();
            entry.State.Should().Be(SandboxLedgerState.Indeterminate);
        }

        var cancelledHost = new FakeWorkerHost(
            new SandboxWorkerAdmissionResult(
                CreateAdmission(request),
                ImmutableArray<SandboxRefusal>.Empty),
            new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "unused"));
        var cancelledBroker = new SandboxBroker();
        var cancelledDispatcher = new LinuxSandboxModuleDispatcher(
            cancelledHost,
            () => cancelledBroker,
            new FixedTimeProvider(Now),
            () => new SandboxWorkerInvocationIdentity("inv-cancel", "ses-cancel"));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = () => cancelledDispatcher.DispatchAsync(request, cts.Token);
        await cancelled.Should().ThrowAsync<OperationCanceledException>();
        cancelledHost.AdmitCalls.Should().Be(0);
        cancelledHost.InvokeCalls.Should().Be(0);
        cancelledBroker.TryGetLedgerEntry("worker.inv-cancel", "step-1", out _).Should().BeFalse();
    }

    [Fact]
    public async Task DurableRecoverySealsAbandonedIntentIndeterminateOnNextOpen()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-recovery-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            Directory.CreateDirectory(stateRoot);
            var ledgerPath = Path.Combine(stateRoot, "ledger.json");
            var journalPath = Path.Combine(stateRoot, "journal.jsonl");
            var oldBroker = new SandboxBroker(
                new SandboxFileOperationLedger(ledgerPath),
                new SandboxFileOperationJournal(journalPath),
                policyEpochStore: new SandboxFilePolicyEpochStore(
                    Path.Combine(stateRoot, "epoch.json")),
                approvalStore: new SandboxFileApprovalStore(
                    Path.Combine(stateRoot, "approvals.json")));
            var oldInvocation = new SandboxInvocationBinding(
                "inv-dead",
                "ses-dead",
                "sandbox.worker@1",
                "linux-x64-managed",
                oldBroker.PolicyEpoch);
            var planDigest = new string('d', 64);
            var inputDigest = new string('e', 64);
            var ticket = oldBroker.IssueApprovalTicket(
                oldInvocation,
                planDigest,
                Now,
                TimeSpan.FromMinutes(5));
            ticket.Succeeded.Should().BeTrue();
            var claimed = oldBroker.BeginOperation(
                oldInvocation,
                new SandboxOperationRequest(
                    "worker.inv-dead",
                    "step-1",
                    inputDigest,
                    planDigest,
                    ticket.Value!)
                {
                    Resource = "isolated.mod",
                },
                Now);
            claimed.Succeeded.Should().BeTrue();
            claimed.Value!.Kind.Should().Be(SandboxOperationClaimKind.Claimed);
            claimed.Value.Entry.State.Should().Be(SandboxLedgerState.Intent);
            var staleLease = SandboxModuleDispatchLeases.LeaseFilePath(
                stateRoot,
                "worker.inv-dead",
                "step-1");
            Directory.CreateDirectory(Path.GetDirectoryName(staleLease)!);
            File.WriteAllText(staleLease, string.Empty);

            var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(
                    CreateAdmission(request),
                    ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "new-ok"));
            var dispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                host,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-new", "ses-new"));

            var result = await dispatcher.DispatchAsync(request, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            result.Value.Should().Be("new-ok");
            var ledger = new SandboxFileOperationLedger(ledgerPath);
            ledger.TryGetEntry("worker.inv-dead", "step-1", out var recovered).Should().BeTrue();
            recovered.State.Should().Be(SandboxLedgerState.Indeterminate);
            ledger.TryGetEntry("worker.inv-new", "step-1", out var fresh).Should().BeTrue();
            fresh.State.Should().Be(SandboxLedgerState.Success);
            var journalKinds = new SandboxFileOperationJournal(journalPath)
                .ReadAll()
                .Select(record => record.Kind)
                .ToArray();
            journalKinds.Should().Equal(
                SandboxJournalKind.Intent,
                SandboxJournalKind.Indeterminate,
                SandboxJournalKind.Intent,
                SandboxJournalKind.Success);
            File.Exists(staleLease).Should().BeFalse(
                "recovery removes an unlocked stale lease after sealing the intent");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task RecoverySkipsIntentWithLiveActiveDispatchLease()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-live-lease-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
            var entered = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var firstHost = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(
                    CreateAdmission(request),
                    ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind),
                async ct =>
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(ct).ConfigureAwait(false);
                    return new SandboxWorkerBridgeResult(
                        SandboxWorkerBridge.ResultKind,
                        Value: "first-ok");
                });
            var firstDispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                firstHost,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-live", "ses-live"));
            var firstTask = firstDispatcher.DispatchAsync(request, CancellationToken.None);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var secondHost = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(
                    CreateAdmission(request),
                    ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "second-ok"));
            var secondDispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                secondHost,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-second", "ses-second"));
            var second = await secondDispatcher.DispatchAsync(request, CancellationToken.None);

            second.Succeeded.Should().BeTrue();
            second.Value.Should().Be("second-ok");
            var ledgerPath = Path.Combine(stateRoot, "ledger.json");
            var journalPath = Path.Combine(stateRoot, "journal.jsonl");
            var during = new SandboxFileOperationLedger(ledgerPath);
            during.TryGetEntry("worker.inv-live", "step-1", out var live).Should().BeTrue();
            live.State.Should().Be(SandboxLedgerState.Intent);
            during.TryGetEntry("worker.inv-second", "step-1", out var finished).Should().BeTrue();
            finished.State.Should().Be(SandboxLedgerState.Success);

            release.TrySetResult();
            var first = await firstTask.WaitAsync(TimeSpan.FromSeconds(5));
            first.Succeeded.Should().BeTrue();
            first.Value.Should().Be("first-ok");
            var after = new SandboxFileOperationLedger(ledgerPath);
            after.TryGetEntry("worker.inv-live", "step-1", out live).Should().BeTrue();
            live.State.Should().Be(SandboxLedgerState.Success);
            new SandboxFileOperationJournal(journalPath)
                .ReadAll()
                .Select(record => record.Kind)
                .Should()
                .NotContain(SandboxJournalKind.Indeterminate);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ConcurrentLeaseAcquireCleanupAndDisposeNeverUnlinksLiveLeaseOrLeavesOrphans()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-lease-race-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var leases = new SandboxModuleDispatchLeases(stateRoot);
            var orphanPath = SandboxModuleDispatchLeases.LeaseFilePath(
                stateRoot,
                "worker.orphan",
                "step-1");
            Directory.CreateDirectory(Path.GetDirectoryName(orphanPath)!);
            File.WriteAllText(orphanPath, string.Empty);
            leases.CleanupStaleOrphans();
            File.Exists(orphanPath).Should().BeFalse();

            var failures = new ConcurrentBag<string>();
            var tasks = new List<Task>();
            for (var worker = 0; worker < 6; worker++)
            {
                var workerId = worker;
                tasks.Add(Task.Run(() =>
                {
                    for (var iteration = 0; iteration < 15; iteration++)
                    {
                        var operation = $"worker.lease-{workerId}-{iteration}";
                        var path = SandboxModuleDispatchLeases.LeaseFilePath(
                            stateRoot,
                            operation,
                            "step-1");
                        using (leases.Acquire(operation, "step-1"))
                        {
                            if (!leases.IsActive(operation, "step-1"))
                                failures.Add(operation + ": inactive");
                            if (!File.Exists(path))
                                failures.Add(operation + ": missing before cleanup");
                            leases.CleanupStaleOrphans();
                            if (!File.Exists(path))
                                failures.Add(operation + ": unlinked by cleanup");
                            if (!leases.IsActive(operation, "step-1"))
                                failures.Add(operation + ": inactive after cleanup");
                        }
                    }
                }));
                tasks.Add(Task.Run(() =>
                {
                    for (var iteration = 0; iteration < 40; iteration++)
                        leases.CleanupStaleOrphans();
                }));
            }

            await Task.WhenAll(tasks);
            failures.Should().BeEmpty();
            leases.CleanupStaleOrphans();
            var activeDirectory = Path.Combine(stateRoot, "active");
            if (Directory.Exists(activeDirectory))
                Directory.EnumerateFiles(activeDirectory).Should().BeEmpty();
            var statePrefix = Path.GetFullPath(stateRoot) + Path.DirectorySeparatorChar;
            StaticMap(typeof(SandboxModuleDispatchLeases), "ProcessStateGates")
                .Keys.Cast<string>().Should().NotContain(
                    key => key.StartsWith(statePrefix, StringComparison.Ordinal));
            StaticMap(typeof(SandboxModuleDispatchLeases), "ProcessLeases")
                .Keys.Cast<string>().Should().NotContain(
                    key => key.StartsWith(statePrefix, StringComparison.Ordinal));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void DispatchLeaseStateGatesAreRemovedAfterEachStateRootUse()
    {
        var firstRoot = Directory.CreateTempSubdirectory("rook-lease-gate-a-").FullName;
        var secondRoot = Directory.CreateTempSubdirectory("rook-lease-gate-b-").FullName;
        try
        {
            var first = new SandboxModuleDispatchLeases(firstRoot);
            using (first.Acquire("worker.gate", "step-1"))
            {
                first.IsActive("worker.gate", "step-1").Should().BeTrue();
                using (first.Acquire("worker.gate-2", "step-1"))
                    first.IsActive("worker.gate-2", "step-1").Should().BeTrue();
            }
            first.IsActive("worker.gate", "step-1").Should().BeFalse();
            first.CleanupStaleOrphans();

            var second = new SandboxModuleDispatchLeases(secondRoot);
            using (second.Acquire("worker.gate", "step-1"))
                second.IsActive("worker.gate", "step-1").Should().BeTrue();
            second.CleanupStaleOrphans();

            var gates = StaticMap(typeof(SandboxModuleDispatchLeases), "ProcessStateGates");
            var firstPrefix = Path.GetFullPath(firstRoot) + Path.DirectorySeparatorChar;
            var secondPrefix = Path.GetFullPath(secondRoot) + Path.DirectorySeparatorChar;
            gates.Keys.Cast<string>().Should().NotContain(key =>
                key.StartsWith(firstPrefix, StringComparison.Ordinal)
                || key.StartsWith(secondPrefix, StringComparison.Ordinal));
        }
        finally
        {
            TryDelete(firstRoot);
            TryDelete(secondRoot);
        }
    }

    [Fact]
    public void DomainLockGatesAreRemovedAfterReleaseAndTimeout()
    {
        var root = Directory.CreateTempSubdirectory("rook-domain-gates-").FullName;
        try
        {
            var first = new SandboxDomainLockCoordinator(root, TimeSpan.FromMilliseconds(500));
            var second = new SandboxDomainLockCoordinator(root, TimeSpan.FromMilliseconds(50));
            var held = first.Acquire(["a.domain", "b.domain"]).Scope;
            held.Should().NotBeNull();
            var blocked = second.Acquire(["a.domain"]);
            blocked.Succeeded.Should().BeFalse();
            blocked.Refusal!.Reason.Should().Be(SandboxRevocationRefusalReason.Busy);
            held!.Dispose();
            using (var reacquired = first.Acquire(["a.domain", "b.domain"]).Scope)
                reacquired.Should().NotBeNull();

            var gates = StaticMap(typeof(SandboxDomainLockCoordinator), "ProcessGates");
            var lockRoot = Path.Combine(
                Path.GetFullPath(root),
                SandboxRevocationPaths.DirectoryName) + Path.DirectorySeparatorChar;
            gates.Keys.Cast<string>().Should().NotContain(
                key => key.StartsWith(lockRoot, StringComparison.Ordinal));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public async Task PreClaimCancellationDuringDurableWritesLeavesNoConsumedTicketOrLedgerIntent(
        int cancelOnWrite)
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-cancel-stage-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            Directory.CreateDirectory(stateRoot);
            var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(
                    CreateAdmission(request),
                    ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "unused"));
            using var cts = new CancellationTokenSource();
            var innerStore = new SandboxFileApprovalStore(
                Path.Combine(stateRoot, "approvals.json"));
            var approvalStore = new CancelingApprovalStore(
                innerStore,
                cancelOnWrite,
                cts.Cancel);
            var ledgerPath = Path.Combine(stateRoot, "ledger.json");
            var journalPath = Path.Combine(stateRoot, "journal.jsonl");
            var broker = new SandboxBroker(
                new SandboxFileOperationLedger(ledgerPath),
                new SandboxFileOperationJournal(journalPath),
                policyEpochStore: new SandboxFilePolicyEpochStore(
                    Path.Combine(stateRoot, "epoch.json")),
                approvalStore: approvalStore);
            var dispatcher = new LinuxSandboxModuleDispatcher(
                host,
                () => broker,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-stage", "ses-stage"),
                new SandboxModuleDispatchLeases(stateRoot));

            var dispatch = () => dispatcher.DispatchAsync(request, cts.Token);
            await dispatch.Should().ThrowAsync<OperationCanceledException>();

            cts.IsCancellationRequested.Should().BeTrue();
            approvalStore.Writes.Should().BeGreaterOrEqualTo(cancelOnWrite);
            host.InvokeCalls.Should().Be(0);
            var snapshot = innerStore.Read();
            snapshot.Approvals.Should().ContainSingle();
            snapshot.Approvals.Values.Single().Consumed.Should().BeFalse();
            snapshot.Plans.Should().ContainSingle();
            snapshot.Plans.Values.Single().State.Should().Be(SandboxPlanState.Approved);
            snapshot.FlowSessions.Should().BeEmpty();
            new SandboxFileOperationLedger(ledgerPath)
                .TryGetEntry("worker.inv-stage", "step-1", out _)
                .Should()
                .BeFalse();
            new SandboxFileOperationJournal(journalPath).ReadAll().Should().BeEmpty();
            File.Exists(SandboxModuleDispatchLeases.LeaseFilePath(
                    stateRoot,
                    "worker.inv-stage",
                    "step-1"))
                .Should()
                .BeFalse();
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ExpiredApprovalsAndPlansArePrunedAndSessionsRetired()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-prune-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var request = new SandboxModuleDispatchRequest("isolated.mod", "worker.echo@1:6869");
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(
                    CreateAdmission(request),
                    ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "worker-ok"));
            var time = new MutableTimeProvider(Now);
            var nextIdentity = 0;
            var dispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                host,
                time,
                () => new SandboxWorkerInvocationIdentity(
                    $"inv-{++nextIdentity}",
                    $"ses-{nextIdentity}"));

            var first = await dispatcher.DispatchAsync(request, CancellationToken.None);
            first.Succeeded.Should().BeTrue();
            var approvalsPath = Path.Combine(stateRoot, "approvals.json");
            using (var approvals = JsonDocument.Parse(File.ReadAllText(approvalsPath)))
            {
                approvals.RootElement.GetProperty("approvals").GetArrayLength().Should().Be(1);
                approvals.RootElement.GetProperty("plans").GetArrayLength().Should().Be(1);
                approvals.RootElement.GetProperty("flowSessions").GetArrayLength().Should().Be(0);
            }

            time.Advance(TimeSpan.FromMinutes(2));
            var second = await dispatcher.DispatchAsync(request, CancellationToken.None);
            second.Succeeded.Should().BeTrue();
            using (var approvals = JsonDocument.Parse(File.ReadAllText(approvalsPath)))
            {
                var records = approvals.RootElement.GetProperty("approvals");
                records.GetArrayLength().Should().Be(1);
                records[0].GetProperty("invocationId").GetString().Should().Be("inv-2");
                var plans = approvals.RootElement.GetProperty("plans");
                plans.GetArrayLength().Should().Be(1);
                plans[0].GetProperty("invocationId").GetString().Should().Be("inv-2");
                approvals.RootElement.GetProperty("flowSessions").GetArrayLength().Should().Be(0);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task ProductionDispatcherPlumbsRequestHostCallsIntoWorkerAdmission()
    {
        var root = Directory.CreateTempSubdirectory("rook-sandbox-hostcalls-").FullName;
        try
        {
            var stateRoot = Path.Combine(root, "state");
            var hostCallsProperty = typeof(SandboxModuleDispatchRequest).GetProperty(
                "HostCalls",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            hostCallsProperty.Should().NotBeNull();
            var delegateType = hostCallsProperty!.PropertyType;
            var invoke = delegateType.GetMethod("Invoke")!;
            var callType = invoke.GetParameters()[0].ParameterType;
            var replyType = invoke.ReturnType.GetGenericArguments()[0];
            var factory = typeof(SandboxModuleDispatcherTests)
                .GetMethod(
                    nameof(CreateHostCalls),
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                .MakeGenericMethod(callType, replyType);
            var handler = Delegate.CreateDelegate(delegateType, factory);
            var request = new SandboxModuleDispatchRequest(
                "isolated.mod",
                "worker.echo@1:6869");
            hostCallsProperty.SetValue(request, handler);
            var admission = CreateAdmission(request);
            admission.HostCalls.Should().BeNull();
            var host = new FakeWorkerHost(
                new SandboxWorkerAdmissionResult(admission, ImmutableArray<SandboxRefusal>.Empty),
                new SandboxWorkerBridgeResult(SandboxWorkerBridge.ResultKind, Value: "worker-ok"));
            var dispatcher = LinuxSandboxModuleDispatcher.CreateDurable(
                stateRoot,
                host,
                new FixedTimeProvider(Now),
                () => new SandboxWorkerInvocationIdentity("inv-host", "ses-host"));

            var result = await dispatcher.DispatchAsync(request, CancellationToken.None);

            result.Succeeded.Should().BeTrue();
            result.Value.Should().Be("worker-ok");
            host.InvokedAdmission.Should().NotBeNull();
            ReferenceEquals(host.InvokedAdmission!.HostCalls, handler).Should().BeTrue();
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void ExistingSuccessMapsToTypedReplayRefusal()
    {
        var mapped = LinuxSandboxModuleDispatcher.MapSessionOutcome(
            new SandboxBrokerSessionResult(SandboxBrokerSessionStatus.ExistingSuccess));

        mapped.Succeeded.Should().BeFalse();
        mapped.Code.Should().Be("ledger.reuse");
        mapped.Message.Should().Contain("already completed");
    }

    private static System.Collections.IDictionary StaticMap(Type type, string fieldName) =>
        (System.Collections.IDictionary)type
            .GetField(
                fieldName,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;

    private static Task<TReply> CreateHostCalls<TCall, TReply>(
        TCall call,
        CancellationToken ct) =>
        Task.FromResult(default(TReply)!);

    private static SandboxWorkerAdmission CreateAdmission(SandboxModuleDispatchRequest request)
    {
        var profile = SandboxProfiles.LinuxX64ManagedV1;
        var probe = LinuxSandboxProbe.Evaluate(QualifiedSnapshot(), profile);
        probe.IsAvailable.Should().BeTrue();
        const string runtimeRoot = "/tmp/rook-sandbox-fixture/worker";
        var launchRequest = new SandboxLaunchRequest(
            runtimeRoot + "/Re.Sandbox.Worker",
            runtimeRoot,
            ImmutableArray.Create(runtimeRoot),
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot));
        var plan = new SandboxLaunchPlan(
            profile,
            profile.Limits,
            launchRequest.Executable,
            launchRequest.PrivateRuntimeRoot,
            launchRequest.ReadOnlyRoots,
            launchRequest.Environment,
            probe);
        return new SandboxWorkerAdmission(
            request,
            plan,
            launchRequest,
            request.Operation,
            new string('a', 64),
            new string('b', 64),
            new string('c', 64));
    }

    private static LinuxSandboxHostSnapshot QualifiedSnapshot() => new(
        true,
        Architecture.X64,
        Architecture.X64,
        "6.17.9-arch1-1",
        new LandlockSnapshot(6, null),
        SeccompMode.Filter,
        new UserNamespaceSnapshot(true, 65536, true, true),
        new AppArmorSnapshot(true, "unconfined", false, false),
        new CgroupV2Snapshot(
            true,
            "/user.slice/test",
            ImmutableArray.Create("cpu", "memory", "pids"),
            true,
            true,
            null));

    private static LinuxSandboxHostSnapshot UnqualifiedSnapshot()
    {
        var baseline = QualifiedSnapshot();
        return baseline with
        {
            CgroupV2 = baseline.CgroupV2 with
            {
                AvailableControllers = ImmutableArray.Create("memory", "pids"),
            },
        };
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        internal void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class CancelingApprovalStore(
        ISandboxApprovalStore inner,
        int cancelOnWrite,
        Action cancel) : ISandboxApprovalStore
    {
        private int _writes;

        internal int Writes => Volatile.Read(ref _writes);

        public SandboxApprovalSnapshot Read() => inner.Read();

        public void Write(SandboxApprovalSnapshot snapshot)
        {
            var write = Interlocked.Increment(ref _writes);
            inner.Write(snapshot);
            if (write == cancelOnWrite)
                cancel();
        }
    }

    private sealed class RecordingSandboxModuleDispatcher(
        SandboxModuleDispatchResult result) : ISandboxModuleDispatcher
    {
        internal List<SandboxModuleDispatchRequest> Requests { get; } = [];

        public Task<SandboxModuleDispatchResult> DispatchAsync(
            SandboxModuleDispatchRequest request,
            CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(result);
        }
    }

    private sealed class FakeWorkerHost(
        SandboxWorkerAdmissionResult admission,
        SandboxWorkerBridgeResult result,
        Func<CancellationToken, Task<SandboxWorkerBridgeResult>>? invokeHandler = null)
        : ISandboxWorkerHost
    {
        internal int AdmitCalls { get; private set; }
        internal int InvokeCalls { get; private set; }
        internal SandboxWorkerAdmission? InvokedAdmission { get; private set; }
        internal string? ProfileId { get; private set; }
        internal int ProfileVersion { get; private set; }
        internal string? DescriptorDigest { get; private set; }
        internal string? InvocationId { get; private set; }
        internal string? SessionId { get; private set; }

        public SandboxWorkerAdmissionResult Admit(SandboxModuleDispatchRequest request)
        {
            AdmitCalls++;
            return admission;
        }

        public Task<SandboxWorkerBridgeResult> InvokeAsync(
            SandboxWorkerAdmission admitted,
            string profileId,
            int profileVersion,
            string descriptorDigest,
            string invocationId,
            string sessionId,
            CancellationToken ct = default)
        {
            InvokeCalls++;
            InvokedAdmission = admitted;
            ProfileId = profileId;
            ProfileVersion = profileVersion;
            DescriptorDigest = descriptorDigest;
            InvocationId = invocationId;
            SessionId = sessionId;
            return invokeHandler is null
                ? Task.FromResult(result)
                : invokeHandler(ct);
        }
    }
}
