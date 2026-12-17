using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxDelegationTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IssuedDelegationIsOpaqueAndBoundedBySelectedScopeBudgetAndDeadline()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var request = new SandboxDelegationRequest(
            "inv-child-1",
            "ses-child-1",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 3,
            ExpiresAt: Now.AddSeconds(60));

        var issued = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120)),
            request,
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var handle = issued.Value!;
        Assert.False(string.IsNullOrWhiteSpace(handle.Value));
        Assert.NotEqual("read", handle.Value);
        Assert.NotEqual("selected", handle.Value);

        var child = ChildInvocation(broker, request);
        var childLayers = Scope(
            operations: ["read", "write"],
            resources: ["selected", "oblique"],
            maxCalls: 10,
            Now.AddSeconds(90));
        var first = broker.EvaluateDelegatedAuthority(
            child,
            handle,
            childLayers,
            "read",
            "selected",
            Now);
        Assert.True(first.Succeeded, first.Refusal?.Code);
        Assert.Equal(["read"], first.Value!.Operations.OrderBy(item => item, StringComparer.Ordinal));
        Assert.Equal(["selected"], first.Value!.Resources.OrderBy(item => item, StringComparer.Ordinal));
        Assert.Equal((int?)3, first.Value!.MaxCalls);
        Assert.Equal(Now.AddSeconds(60), first.Value!.ExpiresAt);

        var second = broker.EvaluateDelegatedAuthority(child, handle, childLayers, "read", "selected", Now);
        Assert.True(second.Succeeded);
        Assert.Equal((int?)2, second.Value!.MaxCalls);
        var third = broker.EvaluateDelegatedAuthority(child, handle, childLayers, "read", "selected", Now);
        Assert.True(third.Succeeded);
        Assert.Equal((int?)1, third.Value!.MaxCalls);
        var exhausted = broker.EvaluateDelegatedAuthority(
            child,
            handle,
            childLayers,
            "read",
            "selected",
            Now);
        Assert.False(exhausted.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationBudget, exhausted.Refusal!.Code);
    }

    [Fact]
    public void DelegationCannotWidenParentBudgetDeadlineOrChildUnrelatedRights()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var request = new SandboxDelegationRequest(
            "inv-child-2",
            "ses-child-2",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 5,
            ExpiresAt: Now.AddSeconds(60));
        var issued = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 1, Now.AddSeconds(30)),
            request,
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var handle = issued.Value!;
        var child = ChildInvocation(broker, request);
        var broadChild = Scope(
            ["read", "write"],
            ["selected", "other"],
            maxCalls: 10,
            Now.AddSeconds(120));

        var allowed = broker.EvaluateDelegatedAuthority(child, handle, broadChild, "read", "selected", Now);
        Assert.True(allowed.Succeeded);
        Assert.Equal((int?)1, allowed.Value!.MaxCalls);
        Assert.Equal(Now.AddSeconds(30), allowed.Value!.ExpiresAt);
        var budget = broker.EvaluateDelegatedAuthority(child, handle, broadChild, "read", "selected", Now);
        Assert.False(budget.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationBudget, budget.Refusal!.Code);

        var doubleWide = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(30)),
            request with { ChildInvocationId = "inv-child-3", ChildSessionId = "ses-child-3" },
            Now);
        Assert.True(doubleWide.Succeeded, doubleWide.Refusal?.Code);
        var child3 = ChildInvocation(
            broker,
            request with { ChildInvocationId = "inv-child-3", ChildSessionId = "ses-child-3" });

        var wrongOperation = broker.EvaluateDelegatedAuthority(
            child3,
            doubleWide.Value!,
            broadChild,
            "write",
            "selected",
            Now);
        Assert.False(wrongOperation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, wrongOperation.Refusal!.Code);

        var wrongResource = broker.EvaluateDelegatedAuthority(
            child3,
            doubleWide.Value!,
            broadChild,
            "read",
            "other",
            Now);
        Assert.False(wrongResource.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, wrongResource.Refusal!.Code);

        var childLacksScope = broker.EvaluateDelegatedAuthority(
            child3,
            doubleWide.Value!,
            Scope("write", "other", maxCalls: 4, Now.AddSeconds(120)),
            "read",
            "selected",
            Now);
        Assert.False(childLacksScope.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, childLacksScope.Refusal!.Code);

        var expired = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(30)),
            request with { ChildInvocationId = "inv-child-5", ChildSessionId = "ses-child-5" },
            Now);
        Assert.True(expired.Succeeded, expired.Refusal?.Code);
        var expiredChild = ChildInvocation(
            broker,
            request with { ChildInvocationId = "inv-child-5", ChildSessionId = "ses-child-5" });
        var afterDeadline = broker.EvaluateDelegatedAuthority(
            expiredChild,
            expired.Value!,
            broadChild,
            "read",
            "selected",
            Now.AddSeconds(30));
        Assert.False(afterDeadline.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationExpired, afterDeadline.Refusal!.Code);
    }

    [Fact]
    public void SelfCycleDepthAndReusedChildIdentityAreRefused()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var parentScope = Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120));
        var baseRequest = new SandboxDelegationRequest(
            "inv-child",
            "ses-child",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 2,
            ExpiresAt: Now.AddSeconds(60));

        var missingLayers = broker.IssueDelegation(parent, null!, baseRequest, Now);
        Assert.False(missingLayers.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RequestInvalid, missingLayers.Refusal!.Code);

        var self = broker.IssueDelegation(
            parent,
            parentScope,
            baseRequest with { ChildInvocationId = parent.InvocationId },
            Now);
        Assert.False(self.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, self.Refusal!.Code);

        var selfPrincipal = broker.IssueDelegation(
            parent,
            parentScope,
            baseRequest with
            {
                ChildInvocationId = "inv-other",
                ChildSessionId = "ses-other",
                ChildPrincipal = parent.Principal,
            },
            Now);
        Assert.False(selfPrincipal.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, selfPrincipal.Refusal!.Code);

        var issued = broker.IssueDelegation(parent, parentScope, baseRequest, Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var childInvocation = ChildInvocation(broker, baseRequest);

        var depth = broker.IssueDelegation(
            childInvocation,
            parentScope,
            baseRequest with
            {
                ChildInvocationId = "inv-grandchild",
                ChildSessionId = "ses-grandchild",
                ChildPrincipal = "profile-a/package-c@1",
            },
            Now);
        Assert.False(depth.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDepth, depth.Refusal!.Code);

        var reuseChild = broker.IssueDelegation(parent, parentScope, baseRequest, Now);
        Assert.False(reuseChild.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, reuseChild.Refusal!.Code);

        var reusedInvocation = broker.IssueDelegation(
            parent,
            parentScope,
            baseRequest with { ChildSessionId = "ses-child-other" },
            Now);
        Assert.False(reusedInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, reusedInvocation.Refusal!.Code);
    }

    [Fact]
    public void MismatchedUnknownAndRevokedDelegationsAreRefused()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var request = new SandboxDelegationRequest(
            "inv-child",
            "ses-child",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 2,
            ExpiresAt: Now.AddSeconds(60));
        var issued = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120)),
            request,
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var handle = issued.Value!;
        var child = ChildInvocation(broker, request);
        var childScope = Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120));

        var unknown = broker.EvaluateDelegatedAuthority(
            child,
            new SandboxDelegationHandle(new string('f', 64)),
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(unknown.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationInvalid, unknown.Refusal!.Code);

        var nullHandle = broker.EvaluateDelegatedAuthority(
            child,
            null!,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(nullHandle.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationInvalid, nullHandle.Refusal!.Code);

        var wrongChild = broker.EvaluateDelegatedAuthority(
            child with { InvocationId = "inv-other" },
            handle,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(wrongChild.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationDenied, wrongChild.Refusal!.Code);

        Assert.True(broker.RevokeDelegation(handle));
        var revoked = broker.EvaluateDelegatedAuthority(
            child,
            handle,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(revoked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationRevoked, revoked.Refusal!.Code);

        var second = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120)),
            request with
            {
                ChildInvocationId = "inv-child-2",
                ChildSessionId = "ses-child-2",
                ChildPrincipal = "profile-a/package-c@1",
            },
            Now);
        Assert.True(second.Succeeded, second.Refusal?.Code);
        var secondChild = ChildInvocation(
            broker,
            request with
            {
                ChildInvocationId = "inv-child-2",
                ChildSessionId = "ses-child-2",
                ChildPrincipal = "profile-a/package-c@1",
            });
        Assert.Equal(1, broker.RevokeDelegationsForInvocation(parent));
        Assert.Equal(0, broker.RevokeDelegationsForInvocation(parent));
        var descendant = broker.EvaluateDelegatedAuthority(
            secondChild,
            second.Value!,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(descendant.Succeeded);
        Assert.Equal(SandboxRefusalCodes.DelegationRevoked, descendant.Refusal!.Code);
    }

    [Fact]
    public void PolicyEpochAdvanceInvalidatesDelegationsForOldAndFreshChildBindings()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var request = new SandboxDelegationRequest(
            "inv-child",
            "ses-child",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 2,
            ExpiresAt: Now.AddSeconds(60));
        var issued = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120)),
            request,
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var staleChild = ChildInvocation(broker, request);
        var childScope = Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120));

        broker.AdvancePolicyEpoch();
        var stale = broker.EvaluateDelegatedAuthority(
            staleChild,
            issued.Value!,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);

        var freshChild = staleChild with { PolicyEpoch = broker.PolicyEpoch };
        var staleHandle = broker.EvaluateDelegatedAuthority(
            freshChild,
            issued.Value!,
            childScope,
            "read",
            "selected",
            Now);
        Assert.False(staleHandle.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleHandle.Refusal!.Code);
    }

    [Fact]
    public async Task DelegatedSessionDispatchesUnderHandleAndFencesAfterRevocation()
    {
        var broker = new SandboxBroker();
        var parent = ParentInvocation(broker);
        var request = new SandboxDelegationRequest(
            "inv-child-session",
            "ses-child-session",
            "profile-a/package-b@1",
            "linux-x64-managed",
            "read",
            "selected",
            MaxCalls: 2,
            ExpiresAt: Now.AddSeconds(60));
        var issued = broker.IssueDelegation(
            parent,
            Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120)),
            request,
            Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var child = ChildInvocation(broker, request);
        var handshake = new SandboxHandshake(
            "linux-x64-managed",
            1,
            new string('d', 64),
            child.InvocationId,
            child.SessionId);
        var dispatcher = new RecordingDispatcher();
        var session = new SandboxBrokerSession(broker, child, handshake, dispatcher);
        var plan = new string('a', 64);
        var ticket = broker.IssueApprovalTicket(child, plan, Now, TimeSpan.FromSeconds(60));
        Assert.True(ticket.Succeeded, ticket.Refusal?.Code);
        var operation = new SandboxOperationRequest(
            "read",
            "step-1",
            new string('b', 64),
            plan,
            ticket.Value)
        {
            Resource = "selected",
        };
        var childLayers = Scope("read", "selected", maxCalls: 4, Now.AddSeconds(120));
        var flow = new SandboxFlowRequest(
            SandboxFlowLabels.Public,
            SandboxFlowLabels.Public,
            SandboxFlowMode.Pure,
            SandboxFlowSink.HostView);

        var result = await session.ExecuteDelegatedAsync(
            issued.Value!,
            operation,
            childLayers,
            "worker.read@1",
            Now,
            flow: flow);
        Assert.Equal(SandboxBrokerSessionStatus.Completed, result.Status);
        Assert.Equal(1, dispatcher.Calls);
        Assert.True(broker.TryGetLedgerEntry("read", "step-1", out var entry));
        Assert.Equal(SandboxLedgerState.Success, entry.State);

        Assert.True(broker.RevokeDelegation(issued.Value!));
        var secondTicket = broker.IssueApprovalTicket(child, plan, Now, TimeSpan.FromSeconds(60));
        Assert.True(secondTicket.Succeeded, secondTicket.Refusal?.Code);
        var second = await session.ExecuteDelegatedAsync(
            issued.Value!,
            operation with { Step = "step-2", Ticket = secondTicket.Value },
            childLayers,
            "worker.read@1",
            Now,
            flow: flow);
        Assert.Equal(SandboxBrokerSessionStatus.Refused, second.Status);
        Assert.Equal(SandboxRefusalCodes.DelegationRevoked, second.Refusal!.Code);
        Assert.Equal(1, dispatcher.Calls);
        Assert.False(broker.TryGetLedgerEntry("read", "step-2", out _));
    }

    private static SandboxInvocationBinding ParentInvocation(SandboxBroker broker) => new(
        "inv-parent",
        "ses-parent",
        "profile-a/package-a@1",
        "linux-x64-managed",
        broker.PolicyEpoch);

    private static SandboxInvocationBinding ChildInvocation(
        SandboxBroker broker,
        SandboxDelegationRequest request) => new(
        request.ChildInvocationId,
        request.ChildSessionId,
        request.ChildPrincipal,
        request.ChildProfileId,
        broker.PolicyEpoch);

    private static SandboxAuthorityLayers Scope(
        string operation,
        string resource,
        int maxCalls,
        DateTimeOffset expiresAt) =>
        Scope([operation], [resource], maxCalls, expiresAt);

    private static SandboxAuthorityLayers Scope(
        IReadOnlyList<string> operations,
        IReadOnlyList<string> resources,
        int maxCalls,
        DateTimeOffset expiresAt)
    {
        var scope = SandboxScope.Allowed(operations, resources, maxCalls, expiresAt);
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private sealed class RecordingDispatcher : ISandboxWorkerDispatcher
    {
        internal int Calls { get; private set; }

        public Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(SandboxWorkerDispatchResult.Success("ok"));
        }
    }
}
