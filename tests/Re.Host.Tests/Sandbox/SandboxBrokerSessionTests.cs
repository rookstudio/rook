using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxBrokerSessionTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly SandboxHandshake Handshake = new(
        "linux-x64-managed",
        1,
        Digest('d'),
        "inv-1",
        "ses-1");

    [Fact]
    public async Task SessionEvaluatesScopeClaimsLedgerAndDispatchesOnceThroughBoundHandshake()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var layers = Authority("worker.echo", "fixture:input");
        var dispatcher = new RecordingDispatcher(SandboxWorkerDispatchResult.Success("ok"));
        var session = new SandboxBrokerSession(broker, invocation, Handshake, dispatcher);
        var plan = Digest('a');
        var ticket = Succeeded(broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest(
            "worker.echo",
            "step-1",
            Digest('1'),
            plan,
            ticket)
        {
            Resource = "fixture:input",
        };

        var result = await session.ExecuteAsync(
            request,
            layers,
            "worker.echo@1",
            Now, flow: Flow());

        Assert.Equal(SandboxBrokerSessionStatus.Completed, result.Status);
        Assert.True(result.Succeeded);
        Assert.Equal("ok", result.Value);
        Assert.Equal(SandboxLedgerState.Success, result.Entry!.State);
        var call = Assert.Single(dispatcher.Requests);
        Assert.Equal(invocation.InvocationId, call.InvocationId);
        Assert.Equal(invocation.SessionId, call.SessionId);
        Assert.Equal(invocation.ProfileId, call.ProfileId);
        Assert.Equal(Handshake.DescriptorDigest, call.DescriptorDigest);
        Assert.Equal("worker.echo@1", call.Operation);

        var duplicate = await session.ExecuteAsync(
            request,
            layers,
            "worker.echo@1",
            Now.AddSeconds(1), flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.ExistingSuccess, duplicate.Status);
        Assert.True(duplicate.Succeeded);
        Assert.Single(dispatcher.Requests);
        Assert.True(broker.TryGetLedgerEntry("worker.echo", "step-1", out var entry));
        Assert.Equal(SandboxLedgerState.Success, entry.State);

        var secondStep = request with
        {
            Step = "step-2",
            Ticket = ticket,
            PredecessorStep = "step-1",
        };
        var reused = await session.ExecuteAsync(secondStep, layers, "worker.echo@1", Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Refused, reused.Status);
        Assert.Equal(SandboxRefusalCodes.ApprovalReused, reused.Refusal!.Code);
        Assert.Single(dispatcher.Requests);
    }

    [Fact]
    public async Task SessionRefusesMismatchedHandshakeAndOutOfScopeRequestBeforeDispatch()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var layers = Authority("worker.echo", "fixture:input");
        var dispatcher = new RecordingDispatcher(SandboxWorkerDispatchResult.Success("ok"));
        var plan = Digest('a');
        var ticket = Succeeded(broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest(
            "worker.echo",
            "step-1",
            Digest('1'),
            plan,
            ticket)
        {
            Resource = "fixture:input",
        };
        var mismatched = Handshake with { SessionId = "ses-other" };
        var wrongSession = new SandboxBrokerSession(broker, invocation, mismatched, dispatcher);

        var refusedSession = await wrongSession.ExecuteAsync(
            request,
            layers,
            "worker.echo@1",
            Now, flow: Flow());

        Assert.Equal(SandboxBrokerSessionStatus.Refused, refusedSession.Status);
        Assert.Equal(SandboxRefusalCodes.GrantScope, refusedSession.Refusal!.Code);
        Assert.Empty(dispatcher.Requests);
        Assert.False(broker.TryGetLedgerEntry("worker.echo", "step-1", out _));

        var session = new SandboxBrokerSession(broker, invocation, Handshake, dispatcher);
        var deniedScope = await session.ExecuteAsync(
            request,
            Authority("other", "fixture:input"),
            "worker.echo@1",
            Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Refused, deniedScope.Status);
        Assert.Equal(SandboxRefusalCodes.GrantScope, deniedScope.Refusal!.Code);
        Assert.Empty(dispatcher.Requests);
        Assert.False(broker.TryGetLedgerEntry("worker.echo", "step-1", out _));

        var completed = await session.ExecuteAsync(
            request,
            layers,
            "worker.echo@1",
            Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Completed, completed.Status);
        Assert.Single(dispatcher.Requests);
    }

    [Fact]
    public async Task SessionMarksCancelFailureProtocolAndEpochChangeIndeterminateAndNeverRedispatches()
    {
        foreach (var outcome in new[]
                 {
                     SandboxWorkerDispatchResult.Failure("worker.invalid", "guest refused"),
                     SandboxWorkerDispatchResult.Cancelled("sandbox.cancelled"),
                     SandboxWorkerDispatchResult.TransportFailure(
                         SandboxRefusalCodes.ProtocolInvalid,
                         "malformed terminal frame"),
                     SandboxWorkerDispatchResult.Success(new string('x', 70_000)),
                 })
        {
            var broker = new SandboxBroker();
            var invocation = Invocation(broker);
            var layers = Authority("worker.echo", "fixture:input");
            var dispatcher = new RecordingDispatcher(outcome);
            var session = new SandboxBrokerSession(broker, invocation, Handshake, dispatcher);
            var request = Request(broker, invocation);

            var result = await session.ExecuteAsync(
                request,
                layers,
                "worker.echo@1",
                Now, flow: Flow());

            Assert.NotEqual(SandboxBrokerSessionStatus.Completed, result.Status);
            Assert.Equal(SandboxLedgerState.Indeterminate, result.Entry!.State);
            Assert.Single(dispatcher.Requests);
            var replay = await session.ExecuteAsync(
                request,
                layers,
                "worker.echo@1",
                Now.AddSeconds(1), flow: Flow());
            Assert.Equal(SandboxBrokerSessionStatus.ExistingIndeterminate, replay.Status);
            Assert.Equal(SandboxRefusalCodes.LedgerReuse, replay.Refusal!.Code);
            Assert.Single(dispatcher.Requests);
        }

        var epochBroker = new SandboxBroker();
        var epochInvocation = Invocation(epochBroker);
        var epochDispatcher = new RecordingDispatcher(
            SandboxWorkerDispatchResult.Success("ok"),
            beforeReturn: () => epochBroker.AdvancePolicyEpoch());
        var epochSession = new SandboxBrokerSession(
            epochBroker,
            epochInvocation,
            Handshake,
            epochDispatcher);
        var epochRequest = Request(epochBroker, epochInvocation);
        var changed = await epochSession.ExecuteAsync(
            epochRequest,
            Authority("worker.echo", "fixture:input"),
            "worker.echo@1",
            Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Refused, changed.Status);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, changed.Refusal!.Code);
        Assert.Equal(SandboxLedgerState.Indeterminate, changed.Entry!.State);
        Assert.Single(epochDispatcher.Requests);
    }

    [Fact]
    public async Task SessionMapsCancellationAndWorkerExceptionToIndeterminate()
    {
        var broker = new SandboxBroker();
        var invocation = Invocation(broker);
        var layers = Authority("worker.echo", "fixture:input");
        var request = Request(broker, invocation);

        var cancelledDispatcher = new ThrowingDispatcher(new OperationCanceledException());
        var cancelled = await new SandboxBrokerSession(
                broker,
                invocation,
                Handshake,
                cancelledDispatcher)
            .ExecuteAsync(request, layers, "worker.echo@1", Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Cancelled, cancelled.Status);
        Assert.Equal(SandboxLedgerState.Indeterminate, cancelled.Entry!.State);
        Assert.Equal(1, cancelledDispatcher.Calls);

        var broker2 = new SandboxBroker();
        var invocation2 = Invocation(broker2);
        var throwingDispatcher = new ThrowingDispatcher(new InvalidOperationException("broken pipe"));
        var failed = await new SandboxBrokerSession(
                broker2,
                invocation2,
                Handshake,
                throwingDispatcher)
            .ExecuteAsync(
                Request(broker2, invocation2),
                layers,
                "worker.echo@1",
                Now, flow: Flow());
        Assert.Equal(SandboxBrokerSessionStatus.Indeterminate, failed.Status);
        Assert.Equal(SandboxLedgerState.Indeterminate, failed.Entry!.State);
        Assert.Equal(1, throwingDispatcher.Calls);
    }

    private static SandboxOperationRequest Request(
        SandboxBroker broker,
        SandboxInvocationBinding invocation)
    {
        var plan = Digest('a');
        var ticket = Succeeded(broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60)));
        return new SandboxOperationRequest(
            "worker.echo",
            "step-1",
            Digest('1'),
            plan,
            ticket)
        {
            Resource = "fixture:input",
        };
    }

    private static SandboxInvocationBinding Invocation(SandboxBroker broker) => new(
        "inv-1",
        "ses-1",
        "profile-a/package-a@1",
        "linux-x64-managed",
        broker.PolicyEpoch);

    private static SandboxAuthorityLayers Authority(string operation, string resource)
    {
        var scope = SandboxScope.Allowed([operation], [resource], maxCalls: 2, Now.AddMinutes(5));
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private static SandboxFlowRequest Flow() => new(
        SandboxFlowLabels.Public,
        SandboxFlowLabels.Public,
        SandboxFlowMode.Pure,
        SandboxFlowSink.HostView);

    private static string Digest(char value) => new(value, 64);

    private static T Succeeded<T>(SandboxBrokerResult<T> result)
        where T : class
    {
        Assert.True(result.Succeeded, result.Refusal?.Detail);
        return result.Value!;
    }

    private sealed class RecordingDispatcher(
        SandboxWorkerDispatchResult result,
        Action? beforeReturn = null) : ISandboxWorkerDispatcher
    {
        internal List<SandboxWorkerDispatchRequest> Requests { get; } = [];

        public Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Requests.Add(request);
            beforeReturn?.Invoke();
            return Task.FromResult(result);
        }
    }

    private sealed class ThrowingDispatcher(Exception exception) : ISandboxWorkerDispatcher
    {
        internal int Calls { get; private set; }

        public Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Calls++;
            return Task.FromException<SandboxWorkerDispatchResult>(exception);
        }
    }
}
