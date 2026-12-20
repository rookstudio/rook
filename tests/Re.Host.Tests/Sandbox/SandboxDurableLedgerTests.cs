using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxDurableLedgerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-ledger-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxDurableLedgerTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void IntentSurvivesReloadAndRecoveryBecomesIndeterminateInBothStores()
    {
        var ledgerPath = Path.Combine(_directory, "ledger.json");
        var journalPath = Path.Combine(_directory, "journal.jsonl");
        var invocation = Invocation();
        var plan = Digest('a');
        var input = Digest('1');

        var first = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath));
        var ticket = Succeeded(first.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("recover", "step-1", input, plan, ticket);
        var claimed = first.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Intent, claimed.Value!.Entry.State);

        var reopenedLedger = new SandboxFileOperationLedger(ledgerPath);
        Assert.True(reopenedLedger.TryGetEntry("recover", "step-1", out var stored));
        Assert.Equal(SandboxLedgerState.Intent, stored.State);
        var reopenedJournal = new SandboxFileOperationJournal(journalPath);
        Assert.Equal(SandboxJournalKind.Intent, Assert.Single(reopenedJournal.ReadAll()).Kind);

        var second = new SandboxBroker(reopenedLedger, reopenedJournal);
        var recovered = second.RecoverLedger(Now.AddSeconds(5));
        Assert.Equal(SandboxLedgerState.Indeterminate, Assert.Single(recovered).State);
        var journal = reopenedJournal.ReadAll();
        Assert.Equal(
            new[] { SandboxJournalKind.Intent, SandboxJournalKind.Indeterminate },
            journal.Select(record => record.Kind));

        var duplicate = second.BeginOperation(invocation, request, Now.AddSeconds(6));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Indeterminate, duplicate.Value.Entry.State);
        Assert.Equal(2, new SandboxFileOperationJournal(journalPath).ReadAll().Count);
    }

    [Fact]
    public void SuccessSurvivesReloadAndBlocksChangedReuse()
    {
        var ledgerPath = Path.Combine(_directory, "ledger.json");
        var journalPath = Path.Combine(_directory, "journal.jsonl");
        var invocation = Invocation();
        var plan = Digest('b');
        var input = Digest('2');
        var first = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath));
        var ticket = Succeeded(first.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("write", "step-1", input, plan, ticket);
        var claimed = first.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        var completed = first.CompleteOperation(claimed.Value!, Now.AddSeconds(1));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Success, completed.Value!.State);
        var journal = new SandboxFileOperationJournal(journalPath).ReadAll();
        Assert.Equal(
            new[] { SandboxJournalKind.Intent, SandboxJournalKind.Success },
            journal.Select(record => record.Kind));

        var second = new SandboxBroker(new SandboxFileOperationLedger(ledgerPath));
        Assert.True(second.TryGetLedgerEntry("write", "step-1", out var stored));
        Assert.Equal(SandboxLedgerState.Success, stored.State);
        var duplicate = second.BeginOperation(invocation, request, Now.AddSeconds(2));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);

        var changed = second.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-1", Digest('3'), plan, ticket),
            Now.AddSeconds(2));
        Assert.False(changed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerReuse, changed.Refusal!.Code);
    }

    [Fact]
    public void DurablePolicyEpochIsSharedAcrossBrokersAndInvalidatesOldInvocation()
    {
        var epochPath = Path.Combine(_directory, "policy-epoch.json");
        var firstStore = new SandboxFilePolicyEpochStore(epochPath);
        var first = new SandboxBroker(policyEpochStore: firstStore);
        var second = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        Assert.Equal(1, first.PolicyEpoch);
        Assert.Equal(1, second.PolicyEpoch);

        Assert.Equal(2, first.AdvancePolicyEpoch());
        Assert.Equal(2, new SandboxFilePolicyEpochStore(epochPath).Read());
        Assert.Equal(3, second.AdvancePolicyEpoch());
        Assert.Equal(3, new SandboxFilePolicyEpochStore(epochPath).Read());
        var third = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        Assert.Equal(3, third.PolicyEpoch);
        var stale = first.EvaluateAuthority(
            Invocation(),
            Authority(),
            "worker.echo",
            "fixture:input",
            Now);
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);
    }

    [Fact]
    public void DurableApprovalStoreKeepsPlanAndTicketSingleUseAcrossReload()
    {
        var approvalPath = Path.Combine(_directory, "approvals.json");
        var ledgerPath = Path.Combine(_directory, "approval-ledger.json");
        var epochPath = Path.Combine(_directory, "approval-epoch.json");
        var first = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var invocation = Invocation();
        var plan = Digest('a');
        var prepared = Succeeded(first.PreparePlan(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var frozen = Succeeded(first.FreezePlan(prepared, invocation, plan, Now));

        var second = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var approved = Succeeded(second.ApprovePlan(
            frozen,
            invocation,
            Now,
            TimeSpan.FromSeconds(30)));
        var request = new SandboxOperationRequest(
            "write",
            "step-durable-plan",
            Digest('3'),
            plan,
            approved);
        var claimed = Succeeded(second.BeginOperation(invocation, request, Now));
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Kind);
        var completed = second.CompleteOperation(claimed, Now.AddSeconds(1));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);

        var third = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var replayApprove = third.ApprovePlan(
            frozen,
            invocation,
            Now.AddSeconds(2),
            TimeSpan.FromSeconds(30));
        Assert.False(replayApprove.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, replayApprove.Refusal!.Code);
        var replay = third.BeginOperation(invocation, request, Now.AddSeconds(3));
        Assert.True(replay.Succeeded, replay.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, replay.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Success, replay.Value.Entry.State);
    }

    [Fact]
    public void PreClaimCancellationAfterConsumptionFlushRestoresApprovalPlanAndLeavesNoIntent()
    {
        var approvalPath = Path.Combine(_directory, "cancel-claim-approvals.json");
        var ledgerPath = Path.Combine(_directory, "cancel-claim-ledger.json");
        var journalPath = Path.Combine(_directory, "cancel-claim-journal.jsonl");
        var epochPath = Path.Combine(_directory, "cancel-claim-epoch.json");
        var broker = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath),
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath),
            approvalStore: new SandboxFileApprovalStore(approvalPath));
        var invocation = Invocation();
        var plan = Digest('a');
        var prepared = Succeeded(broker.PreparePlan(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var frozen = Succeeded(broker.FreezePlan(prepared, invocation, plan, Now));
        var approved = Succeeded(broker.ApprovePlan(
            frozen,
            invocation,
            Now,
            TimeSpan.FromSeconds(30)));
        var request = new SandboxOperationRequest(
            "write",
            "step-cancel-claim",
            Digest('3'),
            plan,
            approved);
        using var cts = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() => broker.BeginOperation(
            invocation,
            request,
            Now,
            ct: cts.Token,
            beforeClaimCommit: cts.Cancel));

        Assert.True(cts.IsCancellationRequested);
        var snapshot = new SandboxFileApprovalStore(approvalPath).Read();
        Assert.False(Assert.Single(snapshot.Approvals.Values).Consumed);
        Assert.Equal(SandboxPlanState.Approved, Assert.Single(snapshot.Plans.Values).State);
        Assert.False(new SandboxFileOperationLedger(ledgerPath)
            .TryGetEntry("write", "step-cancel-claim", out _));
        Assert.Empty(new SandboxFileOperationJournal(journalPath).ReadAll());

        var claimed = Succeeded(broker.BeginOperation(invocation, request, Now));
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Kind);
    }

    [Fact]
    public void DurableResourceUsageSurvivesReloadAndStaleEpochInvalidatesIt()
    {
        var approvalPath = Path.Combine(_directory, "resource-approvals.json");
        var ledgerPath = Path.Combine(_directory, "resource-ledger.json");
        var epochPath = Path.Combine(_directory, "resource-epoch.json");
        var first = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var invocation = Invocation();
        var issued = first.IssueResource(
            invocation,
            ResourceAuthority(),
            new SandboxResourceRequest("lookup", "selected", "read")
            {
                FlowLabels = SandboxFlowLabels.Private,
            },
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);

        var second = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var used = second.UseResource(issued.Value!, invocation, "lookup", "read", Now);
        Assert.True(used.Succeeded, used.Refusal?.Code);
        Assert.Equal(1, used.Value!.Uses);
        Assert.Equal(SandboxFlowLabels.Private, used.Value.FlowLabels);
        var replayed = second.UseResource(issued.Value!, invocation, "lookup", "read", Now);
        Assert.False(replayed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceReplay, replayed.Refusal!.Code);

        var third = NewFileBroker(approvalPath, ledgerPath, epochPath);
        Assert.Equal(2, third.AdvancePolicyEpoch());
        var stale = second.UseResource(issued.Value!, invocation, "lookup", "read", Now);
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);
    }

    [Fact]
    public void MalformedApprovalStoreFailsClosed()
    {
        var approvalPath = Path.Combine(_directory, "malformed-approvals.json");
        File.WriteAllText(
            approvalPath,
            "{\"schemaVersion\":2,\"resources\":[],\"approvals\":[],\"plans\":[]}");
        Assert.Throws<InvalidDataException>(
            () => new SandboxBroker(
                approvalStore: new SandboxFileApprovalStore(approvalPath)));

        File.WriteAllText(approvalPath, "{not json");
        Assert.ThrowsAny<JsonException>(
            () => new SandboxBroker(
                approvalStore: new SandboxFileApprovalStore(approvalPath)));

        File.WriteAllText(
            approvalPath,
            "{\"schemaVersion\":1,\"resources\":[],\"approvals\":[],\"plans\":["
            + "{\"handle\":\"plan-1\",\"invocationId\":\"inv-1\",\"sessionId\":\"ses-1\","
            + "\"principal\":\"p\",\"planDigest\":\"" + Digest('a') + "\","
            + "\"policyEpoch\":1,\"expiresAt\":\"2026-01-01T00:01:00+00:00\","
            + "\"state\":\"Bogus\"}]}");
        Assert.Throws<InvalidDataException>(
            () => new SandboxBroker(
                approvalStore: new SandboxFileApprovalStore(approvalPath)));
    }

    [Fact]
    public void LiveBrokersShareLedgerAndApprovalFileUnderPolicyLock()
    {
        var approvalPath = Path.Combine(_directory, "live-approvals.json");
        var ledgerPath = Path.Combine(_directory, "live-ledger.json");
        var epochPath = Path.Combine(_directory, "live-epoch.json");
        var first = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var second = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var invocation = Invocation();
        var plan = Digest('a');
        var prepared = Succeeded(first.PreparePlan(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var frozen = Succeeded(first.FreezePlan(prepared, invocation, plan, Now));
        var approved = Succeeded(second.ApprovePlan(
            frozen,
            invocation,
            Now,
            TimeSpan.FromSeconds(30)));
        var request = new SandboxOperationRequest(
            "write",
            "step-live",
            Digest('4'),
            plan,
            approved);

        var claimed = Succeeded(second.BeginOperation(invocation, request, Now));
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Kind);
        var duplicate = first.BeginOperation(invocation, request, Now.AddSeconds(1));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Intent, duplicate.Value.Entry.State);

        var completed = first.CompleteOperation(claimed, Now.AddSeconds(2));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);
        var afterComplete = second.BeginOperation(invocation, request, Now.AddSeconds(3));
        Assert.True(afterComplete.Succeeded, afterComplete.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, afterComplete.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Success, afterComplete.Value.Entry.State);
    }

    [Fact]
    public void DurableDelegationUsageAndRevocationSurviveReload()
    {
        var approvalPath = Path.Combine(_directory, "delegation-approvals.json");
        var ledgerPath = Path.Combine(_directory, "delegation-ledger.json");
        var epochPath = Path.Combine(_directory, "delegation-epoch.json");
        var first = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var parent = Invocation();
        var request = new SandboxDelegationRequest(
            "inv-child",
            "ses-child",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "lookup",
            "selected",
            MaxCalls: 2,
            ExpiresAt: Now.AddSeconds(60));
        var issued = first.IssueDelegation(parent, ResourceAuthority(), request, Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var child = new SandboxInvocationBinding(
            "inv-child",
            "ses-child",
            "profile-a/package-b@1",
            "linux-x64-managed",
            1);

        var second = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var firstUse = second.EvaluateDelegatedAuthority(
            child,
            issued.Value!,
            ResourceAuthority(),
            "lookup",
            "selected",
            Now);
        Assert.True(firstUse.Succeeded, firstUse.Refusal?.Code);
        Assert.Equal((int?)2, firstUse.Value!.MaxCalls);

        var third = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var secondUse = third.EvaluateDelegatedAuthority(
            child,
            issued.Value!,
            ResourceAuthority(),
            "lookup",
            "selected",
            Now);
        Assert.True(secondUse.Succeeded, secondUse.Refusal?.Code);
        Assert.Equal((int?)1, secondUse.Value!.MaxCalls);

        var fourth = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var exhausted = fourth.EvaluateDelegatedAuthority(
            child,
            issued.Value!,
            ResourceAuthority(),
            "lookup",
            "selected",
            Now);
        Assert.False(exhausted.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationBudget, exhausted.Refusal!.Code);

        var revokeRequest = request with
        {
            ChildInvocationId = "inv-child-revoke",
            ChildSessionId = "ses-child-revoke",
            ChildPrincipal = "profile-a/package-c@1",
        };
        var revocable = fourth.IssueDelegation(parent, ResourceAuthority(), revokeRequest, Now);
        Assert.True(revocable.Succeeded, revocable.Refusal?.Code);
        var fifth = NewFileBroker(approvalPath, ledgerPath, epochPath);
        Assert.True(fifth.RevokeDelegation(revocable.Value!));
        var sixth = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var childRevoke = new SandboxInvocationBinding(
            "inv-child-revoke",
            "ses-child-revoke",
            "profile-a/package-c@1",
            "linux-x64-managed",
            1);
        var revoked = sixth.EvaluateDelegatedAuthority(
            childRevoke,
            revocable.Value!,
            ResourceAuthority(),
            "lookup",
            "selected",
            Now);
        Assert.False(revoked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationRevoked, revoked.Refusal!.Code);

        File.WriteAllText(
            approvalPath,
            "{\"schemaVersion\":2,\"resources\":[],\"approvals\":[],\"plans\":[],"
            + "\"delegations\":[{\"handle\":\"bad\"}]}");
        Assert.Throws<InvalidDataException>(
            () => new SandboxBroker(
                approvalStore: new SandboxFileApprovalStore(approvalPath)));
    }

    [Fact]
    public void DurableFlowSessionTaintSurvivesReloadAndRefusesConcurrentCalls()
    {
        var approvalPath = Path.Combine(_directory, "flow-approvals.json");
        var ledgerPath = Path.Combine(_directory, "flow-ledger.json");
        var epochPath = Path.Combine(_directory, "flow-epoch.json");
        var first = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var privateFlow = new SandboxFlowRequest(
            SandboxFlowLabels.Private,
            SandboxFlowLabels.Private,
            SandboxFlowMode.PrivateOffline,
            SandboxFlowSink.HostView);
        var publicFlow = new SandboxFlowRequest(
            SandboxFlowLabels.Public,
            SandboxFlowLabels.Public,
            SandboxFlowMode.Pure,
            SandboxFlowSink.HostView);

        var admitted = first.BeginFlowCall("ses-taint", privateFlow);
        Assert.True(admitted.Allowed, admitted.Detail);
        Assert.Equal(SandboxFlowLabels.Private, admitted.Result);
        first.EndFlowCall("ses-taint");
        var active = first.BeginFlowCall("ses-taint", privateFlow);
        Assert.True(active.Allowed, active.Detail);
        var concurrent = first.BeginFlowCall("ses-taint", privateFlow);
        Assert.False(concurrent.Allowed);
        Assert.Equal(SandboxBrokerRefusalReason.FlowDenied, concurrent.RefusalReason);
        first.EndFlowCall("ses-taint");

        var second = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var downgrade = second.BeginFlowCall("ses-taint", publicFlow);
        Assert.False(downgrade.Allowed);
        Assert.Equal(SandboxBrokerRefusalReason.FlowDowngrade, downgrade.RefusalReason);
        var retained = second.BeginFlowCall(
            "ses-taint",
            new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.True(retained.Allowed, retained.Detail);
        Assert.Equal(SandboxFlowLabels.Private, retained.Result);
        second.EndFlowCall("ses-taint");

        var third = NewFileBroker(approvalPath, ledgerPath, epochPath);
        var stillPrivate = third.BeginFlowCall("ses-taint", publicFlow);
        Assert.False(stillPrivate.Allowed);
        Assert.Equal(SandboxBrokerRefusalReason.FlowDowngrade, stillPrivate.RefusalReason);

        File.WriteAllText(
            approvalPath,
            "{\"schemaVersion\":2,\"resources\":[],\"approvals\":[],\"plans\":[],"
            + "\"delegations\":[],\"flowSessions\":[{\"sessionId\":\"ses-1\",\"labels\":99}]}");
        Assert.Throws<InvalidDataException>(
            () => new SandboxBroker(
                approvalStore: new SandboxFileApprovalStore(approvalPath)));
    }

    private static SandboxBroker NewFileBroker(
        string approvalPath,
        string ledgerPath,
        string epochPath) => new(
            new SandboxFileOperationLedger(ledgerPath),
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath),
            approvalStore: new SandboxFileApprovalStore(approvalPath));

    [Fact]
    public void DurablePolicyEpochRefusesMalformedStateAndBusyLock()
    {
        var epochPath = Path.Combine(_directory, "policy-epoch.json");
        File.WriteAllText(epochPath, "{\"schemaVersion\":1,\"policyEpoch\":0}");
        Assert.Throws<InvalidDataException>(() => new SandboxFilePolicyEpochStore(epochPath));

        File.Delete(epochPath);
        var store = new SandboxFilePolicyEpochStore(epochPath);
        using var held = new FileStream(
            epochPath + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);
        Assert.Throws<IOException>(() => store.Advance());
        held.Dispose();
        Assert.Equal(2, store.Advance());
    }

    [Fact]
    public async Task DispatchStartsAfterDurableIntentCommit()
    {
        var ledgerPath = Path.Combine(_directory, "dispatch-ledger.json");
        var journalPath = Path.Combine(_directory, "dispatch-journal.jsonl");
        var epochPath = Path.Combine(_directory, "dispatch-epoch.json");
        var ledger = new SandboxFileOperationLedger(ledgerPath);
        var journal = new SandboxFileOperationJournal(journalPath);
        var broker = new SandboxBroker(
            ledger,
            journal,
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var invocation = Invocation();
        var plan = Digest('a');
        var ticket = Succeeded(broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest(
            "worker.echo",
            "step-dispatch",
            Digest('4'),
            plan,
            ticket)
        {
            Resource = "fixture:input",
        };
        var sawIntent = false;
        var dispatcher = new StartDispatcher(() =>
        {
            sawIntent = broker.TryGetLedgerEntry("worker.echo", "step-dispatch", out var entry)
                && entry.State == SandboxLedgerState.Intent;
            Assert.Equal(
                SandboxJournalKind.Intent,
                new SandboxFileOperationJournal(journalPath).ReadAll()[^1].Kind);
        });
        var session = new SandboxBrokerSession(
            broker,
            invocation,
            new SandboxHandshake("linux-x64-managed", 1, Digest('d'), "inv-1", "ses-1"),
            dispatcher);

        var result = await session.ExecuteAsync(
            request,
            Authority(),
            "worker.echo@1",
            Now, flow: Flow());

        Assert.Equal(SandboxBrokerSessionStatus.Completed, result.Status);
        Assert.True(sawIntent);
        Assert.Equal(1, dispatcher.Calls);
        Assert.True(broker.TryGetLedgerEntry("worker.echo", "step-dispatch", out var stored));
        Assert.Equal(SandboxLedgerState.Success, stored.State);
    }

    [Fact]
    public void PlanLifecycleRequiresPrepareFreezeApproveBeforeCommit()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var plan = Digest('a');
        var prepared = Succeeded(broker.PreparePlan(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        Assert.False(string.IsNullOrWhiteSpace(prepared.Value));

        var pretendFrozen = new SandboxFrozenPlan(
            prepared.Value,
            plan,
            1,
            Now.AddSeconds(60));
        var approveBeforeFreeze = broker.ApprovePlan(
            pretendFrozen,
            invocation,
            Now,
            TimeSpan.FromSeconds(30));
        Assert.False(approveBeforeFreeze.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, approveBeforeFreeze.Refusal!.Code);

        var wrongDigest = broker.FreezePlan(prepared, invocation, Digest('b'), Now);
        Assert.False(wrongDigest.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, wrongDigest.Refusal!.Code);

        var frozen = Succeeded(broker.FreezePlan(prepared, invocation, plan, Now));
        Assert.Equal(plan, frozen.PlanDigest);
        Assert.Equal(Now.AddSeconds(60), frozen.ExpiresAt);
        var duplicateFreeze = broker.FreezePlan(prepared, invocation, plan, Now);
        Assert.False(duplicateFreeze.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, duplicateFreeze.Refusal!.Code);

        var tampered = frozen with { PlanDigest = Digest('b') };
        var tamperedApprove = broker.ApprovePlan(tampered, invocation, Now, TimeSpan.FromSeconds(30));
        Assert.False(tamperedApprove.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, tamperedApprove.Refusal!.Code);

        var approved = Succeeded(broker.ApprovePlan(
            frozen,
            invocation,
            Now,
            TimeSpan.FromSeconds(30)));
        var duplicateApprove = broker.ApprovePlan(frozen, invocation, Now, TimeSpan.FromSeconds(30));
        Assert.False(duplicateApprove.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, duplicateApprove.Refusal!.Code);

        var request = new SandboxOperationRequest("write", "step-plan", Digest('1'), plan, approved);
        var claimed = Succeeded(broker.BeginOperation(invocation, request, Now));
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Kind);
        var completed = broker.CompleteOperation(claimed, Now.AddSeconds(1));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);

        var afterCommit = broker.ApprovePlan(frozen, invocation, Now.AddSeconds(1), TimeSpan.FromSeconds(30));
        Assert.False(afterCommit.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, afterCommit.Refusal!.Code);
    }

    [Fact]
    public void PlanExpiryAndExternalEpochAdvanceBlockFreezeApproveAndCommit()
    {
        var epochPath = Path.Combine(_directory, "plan-epoch.json");
        var first = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var second = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var invocation = Invocation();
        var plan = Digest('c');
        var expiring = Succeeded(first.PreparePlan(invocation, plan, Now, TimeSpan.FromSeconds(1)));
        var expiredFreeze = first.FreezePlan(expiring, invocation, plan, Now.AddSeconds(2));
        Assert.False(expiredFreeze.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalExpired, expiredFreeze.Refusal!.Code);

        var prepared = Succeeded(first.PreparePlan(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var frozen = Succeeded(first.FreezePlan(prepared, invocation, plan, Now));
        var approved = Succeeded(first.ApprovePlan(frozen, invocation, Now, TimeSpan.FromSeconds(30)));
        Assert.Equal(2, second.AdvancePolicyEpoch());
        var request = new SandboxOperationRequest("write", "step-plan-epoch", Digest('2'), plan, approved);
        var stale = first.BeginOperation(invocation, request, Now);
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);
    }

    [Fact]
    public void ExternalEpochAdvanceRejectsResourceAndApprovalOperations()
    {
        var epochPath = Path.Combine(_directory, "operations-epoch.json");
        var first = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var second = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var invocation = Invocation();
        var layers = ResourceAuthority();
        var resource = first.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read"),
            Now);
        Assert.True(resource.Succeeded, resource.Refusal?.Code);

        Assert.Equal(2, second.AdvancePolicyEpoch());
        var staleUse = first.UseResource(
            resource.Value!,
            invocation,
            "lookup",
            "read",
            Now);
        Assert.False(staleUse.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleUse.Refusal!.Code);

        var plan = Digest('a');
        var staleIssue = first.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60));
        Assert.False(staleIssue.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleIssue.Refusal!.Code);

        var fresh = invocation with { PolicyEpoch = 2 };
        var ticket = first.IssueApprovalTicket(fresh, plan, Now, TimeSpan.FromSeconds(60));
        Assert.True(ticket.Succeeded, ticket.Refusal?.Code);
        Assert.Equal(3, second.AdvancePolicyEpoch());
        var staleConsume = first.ConsumeApprovalTicket(ticket.Value!, fresh, plan, Now);
        Assert.False(staleConsume.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleConsume.Refusal!.Code);
    }

    [Fact]
    public void ExternalEpochAdvanceFencesClaimCompletionAndNewBegin()
    {
        var epochPath = Path.Combine(_directory, "shared-policy-epoch.json");
        var ledgerPath = Path.Combine(_directory, "shared-ledger.json");
        var first = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var second = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        var invocation = Invocation();
        var plan = Digest('a');
        var ticket = Succeeded(first.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("write", "step-shared", Digest('9'), plan, ticket);
        var claimed = first.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);

        Assert.Equal(2, second.AdvancePolicyEpoch());
        var completed = first.CompleteOperation(claimed.Value!, Now.AddSeconds(1));
        Assert.False(completed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, completed.Refusal!.Code);
        Assert.True(first.TryGetLedgerEntry("write", "step-shared", out var stored));
        Assert.Equal(SandboxLedgerState.Indeterminate, stored.State);

        var freshTicket = Succeeded(first.IssueApprovalTicket(
            invocation with { PolicyEpoch = 2 },
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var staleBegin = first.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-stale", Digest('8'), plan, freshTicket),
            Now.AddSeconds(2));
        Assert.False(staleBegin.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleBegin.Refusal!.Code);
    }

    [Fact]
    public void CompletingAClaimAfterPolicyEpochChangeCannotRecordSuccess()
    {
        var journal = new SandboxInMemoryOperationJournal();
        var broker = new SandboxBroker(journal: journal);
        var invocation = Invocation();
        var plan = Digest('c');
        var ticket = Succeeded(broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var claimed = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-epoch", Digest('7'), plan, ticket),
            Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        broker.AdvancePolicyEpoch();

        var completed = broker.CompleteOperation(claimed.Value!, Now.AddSeconds(1));
        Assert.False(completed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, completed.Refusal!.Code);
        Assert.True(broker.TryGetLedgerEntry("write", "step-epoch", out var stored));
        Assert.Equal(SandboxLedgerState.Indeterminate, stored.State);
        Assert.Equal(SandboxJournalKind.Indeterminate, journal.Records[^1].Kind);
    }

    [Fact]
    public void DurableLedgerAndJournalCarryFlowLabels()
    {
        var ledgerPath = Path.Combine(_directory, "flow-ledger.json");
        var journalPath = Path.Combine(_directory, "flow-journal.jsonl");
        var broker = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath));
        var invocation = Invocation();
        var plan = Digest('a');
        var ticket = Succeeded(broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest(
            "write",
            "step-flow",
            Digest('3'),
            plan,
            ticket);
        var claimed = broker.BeginOperation(
            invocation,
            request,
            Now,
            flowLabels: SandboxFlowLabels.Private);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        Assert.Equal(SandboxFlowLabels.Private, claimed.Value!.Entry.FlowLabels);

        var reopened = new SandboxFileOperationLedger(ledgerPath);
        Assert.True(reopened.TryGetEntry("write", "step-flow", out var stored));
        Assert.Equal(SandboxFlowLabels.Private, stored.FlowLabels);
        var journal = new SandboxFileOperationJournal(journalPath).ReadAll();
        Assert.Equal(SandboxJournalKind.Intent, Assert.Single(journal).Kind);
        Assert.Equal(SandboxFlowLabels.Private, journal[0].Entry.FlowLabels);
    }

    [Fact]
    public void MalformedLedgerFailsClosed()
    {
        var path = Path.Combine(_directory, "ledger.json");
        File.WriteAllText(path, "{\"schemaVersion\":2,\"entries\":[],\"bindings\":[]}");
        Assert.False(new SandboxFileOperationLedger(path).TryGetBinding("write", out _));

        File.WriteAllText(path, "{not json");
        Assert.ThrowsAny<JsonException>(() => new SandboxFileOperationLedger(path));

        File.WriteAllText(
            path,
            "{\"schemaVersion\":2,\"entries\":[{\"operation\":\"x\",\"step\":\"s\","
            + "\"inputDigest\":\"" + Digest('1') + "\",\"planDigest\":\"" + Digest('2')
            + "\",\"ticketId\":\"t\",\"principal\":\"p\",\"invocationId\":\"i\","
            + "\"policyEpoch\":1,\"state\":\"intent\"}],\"bindings\":[]}");
        Assert.Throws<InvalidDataException>(() => new SandboxFileOperationLedger(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private static T Succeeded<T>(SandboxBrokerResult<T> result) where T : class
    {
        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.NotNull(result.Value);
        return result.Value!;
    }

    private static SandboxInvocationBinding Invocation() => new(
        "inv-1",
        "ses-1",
        "profile-a/package-a@1",
        "linux-x64-managed",
        1);

    private static SandboxAuthorityLayers Authority() => new(
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }));

    private static SandboxAuthorityLayers ResourceAuthority() => new(
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }));

    private static SandboxFlowRequest Flow() => new(
        SandboxFlowLabels.Public,
        SandboxFlowLabels.Public,
        SandboxFlowMode.Pure,
        SandboxFlowSink.HostView);

    private static string Digest(char value) => new(value, 64);

    private sealed class StartDispatcher(Action onStart) : ISandboxWorkerDispatcher
    {
        internal int Calls { get; private set; }

        public Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Calls++;
            onStart();
            return Task.FromResult(SandboxWorkerDispatchResult.Success("ok"));
        }
    }
}
