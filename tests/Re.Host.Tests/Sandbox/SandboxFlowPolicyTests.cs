using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxFlowPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LabelsNormalizeJoinAndRequireEverySensitivity()
    {
        Assert.True(SandboxFlowPolicy.TryNormalize(SandboxFlowLabels.Public, out var publicLabel));
        Assert.Equal(SandboxFlowLabels.Public, publicLabel);

        Assert.True(SandboxFlowPolicy.TryNormalize(
            SandboxFlowLabels.Public | SandboxFlowLabels.Private,
            out var privateLabel));
        Assert.Equal(SandboxFlowLabels.Private, privateLabel);

        Assert.True(SandboxFlowPolicy.TryNormalize(
            SandboxFlowLabels.Private | SandboxFlowLabels.Secret,
            out var combined));
        Assert.Equal(SandboxFlowLabels.Private | SandboxFlowLabels.Secret, combined);

        Assert.False(SandboxFlowPolicy.TryNormalize(SandboxFlowLabels.None, out _));
        Assert.False(SandboxFlowPolicy.TryNormalize((SandboxFlowLabels)8, out _));
        Assert.False(SandboxFlowPolicy.TryNormalize(SandboxFlowLabels.Public | (SandboxFlowLabels)8, out _));

        Assert.True(SandboxFlowPolicy.TryJoin(
            [SandboxFlowLabels.Public, SandboxFlowLabels.Private, SandboxFlowLabels.Public],
            out var joined));
        Assert.Equal(SandboxFlowLabels.Private, joined);
        Assert.False(SandboxFlowPolicy.TryJoin([], out _));
        Assert.False(SandboxFlowPolicy.TryJoin([SandboxFlowLabels.Public, SandboxFlowLabels.None], out _));

        Assert.True(SandboxFlowPolicy.AtLeast(
            SandboxFlowLabels.Private | SandboxFlowLabels.Secret,
            SandboxFlowLabels.Private));
        Assert.True(SandboxFlowPolicy.AtLeast(SandboxFlowLabels.Private, SandboxFlowLabels.Public));
        Assert.False(SandboxFlowPolicy.AtLeast(SandboxFlowLabels.Private, SandboxFlowLabels.Secret));
        Assert.False(SandboxFlowPolicy.AtLeast(SandboxFlowLabels.Public, SandboxFlowLabels.Private));
        Assert.False(SandboxFlowPolicy.AtLeast(SandboxFlowLabels.None, SandboxFlowLabels.Public));
        Assert.False(SandboxFlowPolicy.AtLeast(SandboxFlowLabels.Public, (SandboxFlowLabels)8));
    }

    [Fact]
    public void EvaluateEnforcesTaintDowngradeSecretAndSinkRules()
    {
        var allowed = SandboxFlowPolicy.Evaluate(
            SandboxFlowLabels.Public,
            new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Public,
                SandboxFlowMode.Pure,
                SandboxFlowSink.HostView));
        Assert.True(allowed.Allowed);
        Assert.Equal(SandboxFlowLabels.Public, allowed.Result);
        Assert.Null(allowed.RefusalReason);

        var privateHost = SandboxFlowPolicy.Evaluate(
            SandboxFlowLabels.Public,
            new SandboxFlowRequest(
                SandboxFlowLabels.Private,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.True(privateHost.Allowed);
        Assert.Equal(SandboxFlowLabels.Private, privateHost.Result);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Private,
                    SandboxFlowLabels.Public,
                    SandboxFlowMode.Draft,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowDowngrade,
            SandboxRefusalCodes.FlowDowngrade);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Private,
                    SandboxFlowLabels.Private,
                    SandboxFlowMode.Draft,
                    SandboxFlowSink.Public)),
            SandboxBrokerRefusalReason.FlowSinkDenied,
            SandboxRefusalCodes.FlowSinkDenied);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Private,
                    SandboxFlowLabels.Private,
                    SandboxFlowMode.PublicLookup,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowPrivateMode,
            SandboxRefusalCodes.FlowPrivateMode);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Secret,
                    SandboxFlowLabels.Private,
                    SandboxFlowMode.PrivateOffline,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowSecretBoundary,
            SandboxRefusalCodes.FlowSecretBoundary);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Secret,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Public,
                    SandboxFlowLabels.Public,
                    SandboxFlowMode.Pure,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowSecretBoundary,
            SandboxRefusalCodes.FlowSecretBoundary);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.None,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Public,
                    SandboxFlowLabels.Public,
                    SandboxFlowMode.Pure,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowLabelMissing,
            SandboxRefusalCodes.FlowLabelMissing);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(SandboxFlowLabels.Public, null),
            SandboxBrokerRefusalReason.FlowLabelMissing,
            SandboxRefusalCodes.FlowLabelMissing);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Public,
                    SandboxFlowLabels.None,
                    SandboxFlowMode.Pure,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowLabelMissing,
            SandboxRefusalCodes.FlowLabelMissing);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Public,
                    SandboxFlowLabels.Public,
                    (SandboxFlowMode)99,
                    SandboxFlowSink.HostView)),
            SandboxBrokerRefusalReason.FlowModeUnknown,
            SandboxRefusalCodes.FlowModeUnknown);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Public,
                    SandboxFlowLabels.Public,
                    SandboxFlowMode.Pure,
                    (SandboxFlowSink)99)),
            SandboxBrokerRefusalReason.FlowSinkUnknown,
            SandboxRefusalCodes.FlowSinkUnknown);

        AssertDenied(
            SandboxFlowPolicy.Evaluate(
                SandboxFlowLabels.Public,
                new SandboxFlowRequest(
                    SandboxFlowLabels.Private,
                    SandboxFlowLabels.Private,
                    SandboxFlowMode.Pure,
                    SandboxFlowSink.HostView,
                    External: true)),
            SandboxBrokerRefusalReason.FlowMode,
            SandboxRefusalCodes.FlowMode);

        var externalDraft = SandboxFlowPolicy.Evaluate(
            SandboxFlowLabels.Public,
            new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Public,
                SandboxFlowMode.Draft,
                SandboxFlowSink.HostView,
                External: true));
        Assert.True(externalDraft.Allowed);

        var taintedPublicLookup = SandboxFlowPolicy.Evaluate(
            SandboxFlowLabels.Private,
            new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PublicLookup,
                SandboxFlowSink.HostView));
        Assert.True(taintedPublicLookup.Allowed);
        Assert.Equal(SandboxFlowLabels.Private, taintedPublicLookup.Result);

        var combinedSecret = SandboxFlowPolicy.Evaluate(
            SandboxFlowLabels.Public,
            new SandboxFlowRequest(
                SandboxFlowLabels.Private | SandboxFlowLabels.Secret,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        AssertDenied(
            combinedSecret,
            SandboxBrokerRefusalReason.FlowSecretBoundary,
            SandboxRefusalCodes.FlowSecretBoundary);
    }

    [Fact]
    public void DerivePreservesSessionLabelAndRefusesSecretBoundary()
    {
        Assert.True(SandboxFlowPolicy.Derive(
            SandboxFlowLabels.Public,
            SandboxFlowLabels.Public).Allowed);
        var privateDerived = SandboxFlowPolicy.Derive(
            SandboxFlowLabels.Private,
            SandboxFlowLabels.Private);
        Assert.True(privateDerived.Allowed);
        Assert.Equal(SandboxFlowLabels.Private, privateDerived.Result);

        AssertDenied(
            SandboxFlowPolicy.Derive(SandboxFlowLabels.Private, SandboxFlowLabels.Public),
            SandboxBrokerRefusalReason.FlowDowngrade,
            SandboxRefusalCodes.FlowDowngrade);
        AssertDenied(
            SandboxFlowPolicy.Derive(
                SandboxFlowLabels.Private,
                SandboxFlowLabels.Private | SandboxFlowLabels.Secret),
            SandboxBrokerRefusalReason.FlowSecretBoundary,
            SandboxRefusalCodes.FlowSecretBoundary);
        AssertDenied(
            SandboxFlowPolicy.Derive(SandboxFlowLabels.None, SandboxFlowLabels.Public),
            SandboxBrokerRefusalReason.FlowLabelMissing,
            SandboxRefusalCodes.FlowLabelMissing);
    }

    [Fact]
    public void ResourceHandlesBindNormalizedFlowLabels()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var privateRequest = new SandboxResourceRequest(
            "worker.echo",
            "fixture:input",
            "read")
        {
            FlowLabels = SandboxFlowLabels.Public | SandboxFlowLabels.Private,
        };
        var issued = broker.IssueResource(invocation, Authority(), privateRequest, Now);
        Assert.True(issued.Succeeded, issued.Refusal?.Code);
        var used = broker.UseResource(
            issued.Value!,
            invocation,
            "worker.echo",
            "read",
            Now);
        Assert.True(used.Succeeded, used.Refusal?.Code);
        Assert.Equal(SandboxFlowLabels.Private, used.Value!.FlowLabels);

        var invalid = broker.IssueResource(
            invocation,
            Authority(),
            new SandboxResourceRequest("worker.echo", "fixture:input", "read")
            {
                FlowLabels = (SandboxFlowLabels)8,
            },
            Now);
        Assert.False(invalid.Succeeded);
        Assert.Equal(SandboxRefusalCodes.FlowLabelMissing, invalid.Refusal!.Code);

        var missing = broker.IssueResource(
            invocation,
            Authority(),
            new SandboxResourceRequest("worker.echo", "fixture:input", "read")
            {
                FlowLabels = SandboxFlowLabels.None,
            },
            Now);
        Assert.False(missing.Succeeded);
        Assert.Equal(SandboxRefusalCodes.FlowLabelMissing, missing.Refusal!.Code);
    }

    [Fact]
    public async Task SessionRetainsTaintAndRefusesDowngradeSecretAndNonHostSink()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var dispatcher = new RecordingDispatcher();
        var session = new SandboxBrokerSession(
            broker,
            invocation,
            Handshake,
            dispatcher);

        var privateResult = await session.ExecuteAsync(
            Request(broker, invocation, "step-1"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: new SandboxFlowRequest(
                SandboxFlowLabels.Private,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.Equal(SandboxBrokerSessionStatus.Completed, privateResult.Status);
        Assert.True(broker.TryGetLedgerEntry("worker.echo", "step-1", out var privateEntry));
        Assert.Equal(SandboxFlowLabels.Private, privateEntry.FlowLabels);

        var downgrade = await session.ExecuteAsync(
            Request(broker, invocation, "step-2"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Public,
                SandboxFlowMode.PublicLookup,
                SandboxFlowSink.HostView));
        Assert.Equal(SandboxBrokerSessionStatus.Refused, downgrade.Status);
        Assert.Equal(SandboxRefusalCodes.FlowDowngrade, downgrade.Refusal!.Code);
        Assert.False(broker.TryGetLedgerEntry("worker.echo", "step-2", out _));

        var hostPrivate = await session.ExecuteAsync(
            Request(broker, invocation, "step-3"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.Equal(SandboxBrokerSessionStatus.Completed, hostPrivate.Status);

        var publicSink = await session.ExecuteAsync(
            Request(broker, invocation, "step-4"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Private,
                SandboxFlowMode.Draft,
                SandboxFlowSink.Public));
        Assert.Equal(SandboxBrokerSessionStatus.Refused, publicSink.Status);
        Assert.Equal(SandboxRefusalCodes.FlowSinkDenied, publicSink.Refusal!.Code);

        var secret = await session.ExecuteAsync(
            Request(broker, invocation, "step-5"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: new SandboxFlowRequest(
                SandboxFlowLabels.Secret,
                SandboxFlowLabels.Private,
                SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.Equal(SandboxBrokerSessionStatus.Refused, secret.Status);
        Assert.Equal(SandboxRefusalCodes.FlowSecretBoundary, secret.Refusal!.Code);

        var missing = await session.ExecuteAsync(
            Request(broker, invocation, "step-6"),
            Authority(),
            "worker.echo@1",
            Now);
        Assert.Equal(SandboxBrokerSessionStatus.Refused, missing.Status);
        Assert.Equal(SandboxRefusalCodes.FlowLabelMissing, missing.Refusal!.Code);

        Assert.Equal(2, dispatcher.Calls);
    }

    [Fact]
    public async Task SessionDeniesConcurrentCallsWithoutHoldingAHostLockAcrossDispatch()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var dispatcher = new BlockingDispatcher();
        var session = new SandboxBrokerSession(
            broker,
            invocation,
            Handshake,
            dispatcher);
        var publicFlow = new SandboxFlowRequest(
            SandboxFlowLabels.Public,
            SandboxFlowLabels.Public,
            SandboxFlowMode.Pure,
            SandboxFlowSink.HostView);

        var first = session.ExecuteAsync(
            Request(broker, invocation, "step-1"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: publicFlow);
        await dispatcher.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var second = await session.ExecuteAsync(
            Request(broker, invocation, "step-2"),
            Authority(),
            "worker.echo@1",
            Now,
            flow: publicFlow);
        Assert.Equal(SandboxBrokerSessionStatus.Refused, second.Status);
        Assert.Equal(SandboxRefusalCodes.FlowDenied, second.Refusal!.Code);

        dispatcher.Release.TrySetResult(true);
        var firstResult = await first.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SandboxBrokerSessionStatus.Completed, firstResult.Status);
        Assert.Equal(1, dispatcher.Calls);
        Assert.False(broker.TryGetLedgerEntry("worker.echo", "step-2", out _));
    }

    private static void AssertDenied(
        SandboxFlowDecision decision,
        SandboxBrokerRefusalReason reason,
        string code)
    {
        Assert.False(decision.Allowed);
        Assert.Equal(reason, decision.RefusalReason);
        Assert.Equal(code, new SandboxBrokerRefusal(decision.RefusalReason!.Value, decision.Detail).Code);
        Assert.Equal(SandboxFlowLabels.None, decision.Result);
    }

    private static SandboxInvocationBinding Invocation(SandboxBroker broker) => new(
        "inv-flow",
        "ses-flow",
        "profile-a/package-a@1",
        "linux-x64-managed",
        broker.PolicyEpoch);

    private static SandboxHandshake Handshake { get; } = new(
        "linux-x64-managed",
        1,
        Digest('d'),
        "inv-flow",
        "ses-flow");

    private static SandboxAuthorityLayers Authority()
    {
        var scope = SandboxScope.Allowed(
            ["worker.echo"],
            ["fixture:input"],
            maxCalls: 16,
            Now.AddMinutes(5));
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private static SandboxOperationRequest Request(
        SandboxBroker broker,
        SandboxInvocationBinding invocation,
        string step)
    {
        var plan = Digest('a');
        var ticket = broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60));
        Assert.True(ticket.Succeeded, ticket.Refusal?.Code);
        return new SandboxOperationRequest(
            "worker.echo",
            step,
            Digest('1'),
            plan,
            ticket.Value)
        {
            Resource = "fixture:input",
        };
    }

    private static string Digest(char value) => new(value, 64);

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

    private sealed class BlockingDispatcher : ISandboxWorkerDispatcher
    {
        internal TaskCompletionSource<bool> Entered { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<bool> Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Calls { get; private set; }

        public async Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Calls++;
            Entered.TrySetResult(true);
            await Release.Task.ConfigureAwait(false);
            return SandboxWorkerDispatchResult.Success("ok");
        }
    }
}
