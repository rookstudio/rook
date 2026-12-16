using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxBrokerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void EffectiveScopeIntersectsAllLayersAndTakesSmallestQuotaAndEarliestExpiry()
    {
        var layers = Authority();
        var effective = layers.Intersect();

        Assert.Equal(new[] { "c" }, effective.Operations.OrderBy(item => item, StringComparer.Ordinal));
        Assert.Equal(new[] { "r2" }, effective.Resources.OrderBy(item => item, StringComparer.Ordinal));
        Assert.Equal((int?)1, effective.MaxCalls);
        Assert.NotNull(effective.ExpiresAt);
        Assert.Equal(Now.AddSeconds(60), effective.ExpiresAt!.Value);

        var withoutDelegation = layers with { DelegationCeiling = null };
        var undelegated = withoutDelegation.Intersect();
        Assert.Equal((int?)2, undelegated.MaxCalls);
        Assert.NotNull(undelegated.ExpiresAt);
        Assert.Equal(Now.AddSeconds(70), undelegated.ExpiresAt!.Value);

        var emptyLayer = layers with { DeploymentCeiling = SandboxScope.Empty };
        Assert.True(emptyLayer.Intersect().IsEmpty);
    }

    [Fact]
    public void BrokerDecisionUsesEffectiveScopeAndRejectsExpiredOrOutOfScopeTargets()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var layers = Authority();

        var allowed = broker.EvaluateAuthority(invocation, layers, "c", "r2", Now);
        Assert.True(allowed.Succeeded, allowed.Refusal?.Code);
        Assert.Equal((int?)1, allowed.Value!.MaxCalls);

        var wrongOperation = broker.EvaluateAuthority(invocation, layers, "a", "r2", Now);
        Assert.False(wrongOperation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, wrongOperation.Refusal!.Code);

        var wrongResource = broker.EvaluateAuthority(invocation, layers, "c", "r3", Now);
        Assert.False(wrongResource.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, wrongResource.Refusal!.Code);

        var empty = broker.EvaluateAuthority(
            invocation,
            layers with { ProfileGrants = SandboxScope.Empty },
            "c",
            "r2",
            Now);
        Assert.False(empty.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, empty.Refusal!.Code);

        var expired = broker.EvaluateAuthority(invocation, layers, "c", "r2", Now.AddSeconds(60));
        Assert.False(expired.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantExpired, expired.Refusal!.Code);

        broker.AdvancePolicyEpoch();
        var staleInvocation = broker.EvaluateAuthority(invocation, layers, "c", "r2", Now);
        Assert.False(staleInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleInvocation.Refusal!.Code);

        var freshInvocation = invocation with { PolicyEpoch = broker.PolicyEpoch };
        var fresh = broker.EvaluateAuthority(freshInvocation, layers, "c", "r2", Now);
        Assert.True(fresh.Succeeded, fresh.Refusal?.Code);
    }

    [Fact]
    public void ResourceHandlesAreOpaqueInvocationScopedAndRejectReplayAndScope()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var layers = ResourceAuthority();

        var issued = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read"),
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var handle = issued.Value!;
        Assert.NotEqual("selected", handle.Value);
        Assert.NotEqual("lookup", handle.Value);
        Assert.False(string.IsNullOrWhiteSpace(handle.Value));

        var use = broker.UseResource(handle, invocation, "lookup", "read", Now);
        Assert.True(use.Succeeded, use.Refusal?.Code);
        Assert.Equal("selected", use.Value!.ObjectIdentity);
        Assert.Equal(1, use.Value!.Uses);

        var replayed = broker.UseResource(handle, invocation, "lookup", "read", Now);
        Assert.False(replayed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceReplay, replayed.Refusal!.Code);

        var multi = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read", MaxUses: 2),
            Now);
        Assert.True(multi.Succeeded, multi.Refusal?.Code);
        Assert.True(broker.UseResource(multi.Value!, invocation, "lookup", "read", Now).Succeeded);
        Assert.True(broker.UseResource(multi.Value!, invocation, "lookup", "read", Now).Succeeded);
        var exhausted = broker.UseResource(multi.Value!, invocation, "lookup", "read", Now);
        Assert.False(exhausted.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceExhausted, exhausted.Refusal!.Code);

        var scoped = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read"),
            Now);
        Assert.True(scoped.Succeeded, scoped.Refusal?.Code);
        var wrongOperation = broker.UseResource(scoped.Value!, invocation, "other", "read", Now);
        Assert.False(wrongOperation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceScope, wrongOperation.Refusal!.Code);
        var wrongMode = broker.UseResource(scoped.Value!, invocation, "lookup", "write", Now);
        Assert.False(wrongMode.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceScope, wrongMode.Refusal!.Code);

        var otherInvocation = invocation with { InvocationId = "inv-2" };
        var crossInvocation = broker.UseResource(scoped.Value!, otherInvocation, "lookup", "read", Now);
        Assert.False(crossInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceScope, crossInvocation.Refusal!.Code);

        var unknown = broker.UseResource(
            new SandboxResourceHandle(new string('f', 64)),
            invocation,
            "lookup",
            "read",
            Now);
        Assert.False(unknown.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceInvalid, unknown.Refusal!.Code);

        var deniedIssue = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "sibling", "read"),
            Now);
        Assert.False(deniedIssue.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, deniedIssue.Refusal!.Code);
    }

    [Fact]
    public void ResourceHandlesExpireAndAreInvalidatedByPolicyEpoch()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var layers = ResourceAuthority();

        var expiring = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest(
                "lookup",
                "selected",
                "read",
                ExpiresAt: Now.AddSeconds(10)),
            Now);
        Assert.True(expiring.Succeeded, expiring.Refusal?.Code);
        var expired = broker.UseResource(
            expiring.Value!,
            invocation,
            "lookup",
            "read",
            Now.AddSeconds(10));
        Assert.False(expired.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ResourceExpired, expired.Refusal!.Code);

        var stale = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read"),
            Now);
        Assert.True(stale.Succeeded, stale.Refusal?.Code);
        broker.AdvancePolicyEpoch();
        var freshInvocation = invocation with { PolicyEpoch = broker.PolicyEpoch };
        var staleUse = broker.UseResource(stale.Value!, freshInvocation, "lookup", "read", Now);
        Assert.False(staleUse.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleUse.Refusal!.Code);

        var staleIssue = broker.IssueResource(
            invocation,
            layers,
            new SandboxResourceRequest("lookup", "selected", "read"),
            Now);
        Assert.False(staleIssue.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleIssue.Refusal!.Code);
    }

    [Fact]
    public void ApprovalTicketsArePlanAndInvocationBoundSingleUseAndExpire()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var planA = Digest('a');
        var planB = Digest('b');

        var issued = broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(10));
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var ticket = issued.Value!;
        Assert.NotEqual(planA, ticket.Value);
        Assert.False(string.IsNullOrWhiteSpace(ticket.Value));

        var mismatchedPlan = broker.ConsumeApprovalTicket(ticket, invocation, planB, Now);
        Assert.False(mismatchedPlan.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, mismatchedPlan.Refusal!.Code);

        var consumed = broker.ConsumeApprovalTicket(ticket, invocation, planA, Now.AddSeconds(1));
        Assert.True(consumed.Succeeded, consumed.Refusal?.Code);
        Assert.Equal(planA, consumed.Value!.PlanDigest);
        Assert.Equal(1L, consumed.Value!.PolicyEpoch);

        var reused = broker.ConsumeApprovalTicket(ticket, invocation, planA, Now.AddSeconds(1));
        Assert.False(reused.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalReused, reused.Refusal!.Code);

        var crossIssued = broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(10));
        Assert.True(crossIssued.Succeeded, crossIssued.Refusal?.Code);
        var otherInvocation = invocation with { InvocationId = "inv-2" };
        var crossInvocation = broker.ConsumeApprovalTicket(
            crossIssued.Value!,
            otherInvocation,
            planA,
            Now);
        Assert.False(crossInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, crossInvocation.Refusal!.Code);

        var otherPrincipal = invocation with { Principal = "profile-b/package-b@1" };
        var crossPrincipal = broker.ConsumeApprovalTicket(
            crossIssued.Value!,
            otherPrincipal,
            planA,
            Now);
        Assert.False(crossPrincipal.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalChanged, crossPrincipal.Refusal!.Code);

        var expiring = broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(10));
        Assert.True(expiring.Succeeded, expiring.Refusal?.Code);
        var expired = broker.ConsumeApprovalTicket(
            expiring.Value!,
            invocation,
            planA,
            Now.AddSeconds(10));
        Assert.False(expired.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalExpired, expired.Refusal!.Code);

        var missing = broker.ConsumeApprovalTicket(
            new SandboxApprovalTicket("unknown-ticket"),
            invocation,
            planA,
            Now);
        Assert.False(missing.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalMissing, missing.Refusal!.Code);
        var nullMissing = broker.ConsumeApprovalTicket(null, invocation, planA, Now);
        Assert.False(nullMissing.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalMissing, nullMissing.Refusal!.Code);
    }

    [Fact]
    public void PolicyEpochInvalidatesOldTicketsAndInvocationBindings()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation();
        var plan = Digest('a');

        var issued = broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(10));
        Assert.True(issued.Succeeded, issued.Refusal?.Code);

        Assert.Equal(2L, broker.AdvancePolicyEpoch());

        var staleInvocation = broker.ConsumeApprovalTicket(issued.Value!, invocation, plan, Now);
        Assert.False(staleInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleInvocation.Refusal!.Code);

        var freshInvocation = invocation with { PolicyEpoch = broker.PolicyEpoch };
        var staleTicket = broker.ConsumeApprovalTicket(issued.Value!, freshInvocation, plan, Now);
        Assert.False(staleTicket.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleTicket.Refusal!.Code);

        var freshIssued = broker.IssueApprovalTicket(
            freshInvocation,
            plan,
            Now,
            TimeSpan.FromSeconds(10));
        Assert.True(freshIssued.Succeeded, freshIssued.Refusal?.Code);
        var freshConsumed = broker.ConsumeApprovalTicket(freshIssued.Value!, freshInvocation, plan, Now);
        Assert.True(freshConsumed.Succeeded, freshConsumed.Refusal?.Code);
    }

    [Fact]
    public void OperationLedgerFencesReplayChangedInputsAndPredecessorsWithJournalHook()
    {
        var journal = new SandboxInMemoryOperationJournal();
        var broker = new SandboxBroker(journal: journal);
        var invocation = Invocation();
        var planA = Digest('a');
        var inputA = Digest('1');
        var inputB = Digest('2');

        var ticket1 = Succeeded(broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("write", "step-1", inputA, planA, ticket1);

        var claimed = broker.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Intent, claimed.Value!.Entry.State);
        Assert.Equal(invocation.Principal, claimed.Value!.Entry.Principal);
        Assert.Equal(invocation.InvocationId, claimed.Value!.Entry.InvocationId);
        Assert.Single(journal.Records);
        Assert.Equal(SandboxJournalKind.Intent, journal.Records[0].Kind);
        Assert.Equal(SandboxLedgerState.Intent, journal.Records[0].Entry.State);

        var duplicate = broker.BeginOperation(invocation, request, Now.AddSeconds(1));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Intent, duplicate.Value!.Entry.State);
        Assert.Single(journal.Records);

        var predecessorTicket = Succeeded(
            broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(60)));
        var blockedPredecessor = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-2", inputA, planA, predecessorTicket, "step-1"),
            Now);
        Assert.False(blockedPredecessor.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerPredecessor, blockedPredecessor.Refusal!.Code);

        var reusedTicket = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-2", inputA, planA, ticket1),
            Now);
        Assert.False(reusedTicket.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ApprovalReused, reusedTicket.Refusal!.Code);

        var completed = broker.CompleteOperation(claimed.Value!, Now.AddSeconds(2));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Success, completed.Value!.State);
        Assert.Equal(2, journal.Records.Count);
        Assert.Equal(SandboxJournalKind.Success, journal.Records[1].Kind);
        Assert.Equal(SandboxLedgerState.Success, journal.Records[1].Entry.State);

        var duplicateAfterComplete = broker.BeginOperation(invocation, request, Now.AddSeconds(3));
        Assert.True(duplicateAfterComplete.Succeeded, duplicateAfterComplete.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicateAfterComplete.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Success, duplicateAfterComplete.Value!.Entry.State);
        Assert.Equal(2, journal.Records.Count);

        var secondStep = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-2", inputA, planA, predecessorTicket, "step-1"),
            Now.AddSeconds(3));
        Assert.True(secondStep.Succeeded, secondStep.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Claimed, secondStep.Value!.Kind);

        var planB = Digest('b');
        var changedTicket = Succeeded(
            broker.IssueApprovalTicket(invocation, planA, Now, TimeSpan.FromSeconds(60)));
        var changedInput = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-3", inputB, planA, changedTicket),
            Now.AddSeconds(4));
        Assert.False(changedInput.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerReuse, changedInput.Refusal!.Code);

        var sameStepChanged = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-1", inputB, planA, changedTicket),
            Now.AddSeconds(4));
        Assert.False(sameStepChanged.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerReuse, sameStepChanged.Refusal!.Code);

        var differentPlanTicket = Succeeded(
            broker.IssueApprovalTicket(invocation, planB, Now, TimeSpan.FromSeconds(60)));
        var changedPlan = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-4", inputA, planB, differentPlanTicket),
            Now.AddSeconds(4));
        Assert.False(changedPlan.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerReuse, changedPlan.Refusal!.Code);
    }

    [Fact]
    public void RecoveryMarksUnfinishedIntentIndeterminateAndNeverReplaysIt()
    {
        var journal = new SandboxInMemoryOperationJournal();
        var broker = new SandboxBroker(journal: journal);
        var invocation = Invocation();
        var plan = Digest('a');
        var input = Digest('1');

        var ticket = Succeeded(broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("recover", "step-1", input, plan, ticket);
        var claimed = broker.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Claimed, claimed.Value!.Kind);
        Assert.Equal(SandboxJournalKind.Intent, journal.Records[0].Kind);

        var recovered = broker.RecoverLedger(Now.AddSeconds(5));
        Assert.Single(recovered);
        Assert.Equal(SandboxLedgerState.Indeterminate, recovered[0].State);
        Assert.Equal(SandboxJournalKind.Indeterminate, journal.Records[^1].Kind);
        Assert.True(broker.TryGetLedgerEntry("recover", "step-1", out var stored));
        Assert.Equal(SandboxLedgerState.Indeterminate, stored.State);

        var duplicate = broker.BeginOperation(invocation, request, Now.AddSeconds(6));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Indeterminate, duplicate.Value!.Entry.State);
        var journalCount = journal.Records.Count;

        var completedExisting = broker.CompleteOperation(duplicate.Value!, Now.AddSeconds(7));
        Assert.True(completedExisting.Succeeded, completedExisting.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Indeterminate, completedExisting.Value!.State);
        Assert.Equal(journalCount, journal.Records.Count);

        var nextTicket = Succeeded(broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var blockedNext = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("recover", "step-2", input, plan, nextTicket, "step-1"),
            Now.AddSeconds(7));
        Assert.False(blockedNext.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerPredecessor, blockedNext.Refusal!.Code);
    }

    private static T Succeeded<T>(SandboxBrokerResult<T> result) where T : class
    {
        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.NotNull(result.Value);
        return result.Value!;
    }

    private static SandboxInvocationBinding Invocation(long policyEpoch = 1) => new(
        "inv-1",
        "ses-1",
        "profile-a/package-a@1",
        "linux-x64-managed",
        policyEpoch);

    private static SandboxAuthorityLayers ResourceAuthority() => new(
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }),
        SandboxScope.Allowed(new[] { "lookup" }, new[] { "selected" }));

    private static SandboxAuthorityLayers Authority() => new(
        SandboxScope.Allowed(
            new[] { "a", "b", "c" },
            new[] { "r1", "r2" },
            maxCalls: 5,
            expiresAt: Now.AddSeconds(100)),
        SandboxScope.Allowed(
            new[] { "b", "c", "d" },
            new[] { "r2", "r3" },
            maxCalls: 3,
            expiresAt: Now.AddSeconds(80)),
        SandboxScope.Allowed(
            new[] { "a", "c", "d" },
            new[] { "r2", "r3", "r4" },
            maxCalls: 4,
            expiresAt: Now.AddSeconds(90)),
        SandboxScope.Allowed(
            new[] { "c", "d" },
            new[] { "r2", "r4" },
            maxCalls: 2,
            expiresAt: Now.AddSeconds(70)),
        SandboxScope.Allowed(
            new[] { "c", "d", "e" },
            new[] { "r2", "r5" },
            maxCalls: 1,
            expiresAt: Now.AddSeconds(60)));

    private static string Digest(char value) => new(value, 64);
}
