using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxCheckpointBrokerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-checkpoint-broker-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxCheckpointBrokerTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void BrokerRecordsBindsAndConsumesOneFreshContinuation()
    {
        var storePath = Path.Combine(_directory, "checkpoints.json");
        var broker = new SandboxBroker(
            checkpointStore: new SandboxFileCheckpointStore(storePath));
        var parent = Invocation(broker, "inv-parent", "ses-parent");
        AdmitFlow(broker, parent.SessionId, SandboxFlowLabels.Private);
        var resource = IssueResource(broker, parent, SandboxFlowLabels.Private);
        Assert.True(resource.Succeeded, resource.Refusal?.Code);

        var checkpoint = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                2,
                Digest('b'),
                512,
                SandboxFlowLabels.Private,
                Now.AddMinutes(10)),
            Now);
        Assert.True(checkpoint.Succeeded, checkpoint.Refusal?.Code);
        Assert.False(string.IsNullOrWhiteSpace(checkpoint.Value!.Value));

        var read = broker.ReadCheckpoint(checkpoint.Value!, parent, Now.AddSeconds(1));
        Assert.True(read.Succeeded, read.Refusal?.Code);
        Assert.Equal("write/step", read.Value!.Operation);
        Assert.Equal("fixture:input", read.Value.SourceIdentity);
        Assert.Equal(2, read.Value.Sequence);
        Assert.Equal(Digest('b'), read.Value.ContentDigest);
        Assert.Equal(512, read.Value.PayloadBytes);
        Assert.Equal(SandboxFlowLabels.Private, read.Value.FlowLabels);

        var child = Invocation(broker, "inv-child", "ses-child");
        AdmitFlow(broker, child.SessionId, SandboxFlowLabels.Private);
        var continuation = broker.IssueContinuation(
            checkpoint.Value!,
            child,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(2));
        Assert.True(continuation.Succeeded, continuation.Refusal?.Code);
        Assert.False(string.IsNullOrWhiteSpace(continuation.Value!.Value));

        var resumed = broker.ConsumeContinuation(
            continuation.Value!,
            child,
            Authority(),
            Now.AddSeconds(3));
        Assert.True(resumed.Succeeded, resumed.Refusal?.Code);
        Assert.Equal(Digest('b'), resumed.Value!.ContentDigest);
        Assert.Equal(SandboxFlowLabels.Private, resumed.Value.FlowLabels);

        var replay = broker.ConsumeContinuation(
            continuation.Value!,
            child,
            Authority(),
            Now.AddSeconds(4));
        Assert.False(replay.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationReplay, replay.Refusal!.Code);

        var snapshot = new SandboxFileCheckpointStore(storePath).Read();
        Assert.Single(snapshot.Checkpoints);
        Assert.Single(snapshot.Continuations);
        Assert.True(snapshot.Continuations[continuation.Value!.Value].Consumed);
        Assert.Equal("fixture:input", snapshot.Checkpoints[checkpoint.Value!.Value].SourceIdentity);
    }

    [Fact]
    public void ContinuationRequiresFreshScopeAuthorityLabelsAndNoReplayBeforeConsumption()
    {
        var broker = new SandboxBroker();
        var parent = Invocation(broker, "inv-parent", "ses-parent");
        AdmitFlow(broker, parent.SessionId, SandboxFlowLabels.Private);
        var resource = IssueResource(broker, parent, SandboxFlowLabels.Private);
        var checkpoint = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('c'),
                64,
                SandboxFlowLabels.Private,
                Now.AddMinutes(10)),
            Now);
        Assert.True(checkpoint.Succeeded, checkpoint.Refusal?.Code);

        var sameInvocation = broker.IssueContinuation(
            checkpoint.Value!,
            parent,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.False(sameInvocation.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationInvalid, sameInvocation.Refusal!.Code);

        var publicChild = Invocation(broker, "inv-child-public", "ses-child-public");
        AdmitFlow(broker, publicChild.SessionId, SandboxFlowLabels.Public);
        var downgrade = broker.IssueContinuation(
            checkpoint.Value!,
            publicChild,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.False(downgrade.Succeeded);
        Assert.Equal(SandboxRefusalCodes.FlowDowngrade, downgrade.Refusal!.Code);

        var child = Invocation(broker, "inv-child", "ses-child");
        AdmitFlow(broker, child.SessionId, SandboxFlowLabels.Private);
        var wrongScope = broker.IssueContinuation(
            checkpoint.Value!,
            child,
            RestrictedAuthority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.False(wrongScope.Succeeded);
        Assert.Equal(SandboxRefusalCodes.GrantScope, wrongScope.Refusal!.Code);

        var continuation = broker.IssueContinuation(
            checkpoint.Value!,
            child,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.True(continuation.Succeeded, continuation.Refusal?.Code);
        var duplicate = broker.IssueContinuation(
            checkpoint.Value!,
            Invocation(broker, "inv-child-2", "ses-child-2"),
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(2));
        Assert.False(duplicate.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationReplay, duplicate.Refusal!.Code);

        var child2 = Invocation(broker, "inv-foreign", "ses-foreign");
        AdmitFlow(broker, child2.SessionId, SandboxFlowLabels.Private);
        var foreign = broker.ConsumeContinuation(
            continuation.Value!,
            child2,
            Authority(),
            Now.AddSeconds(3));
        Assert.False(foreign.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationInvalid, foreign.Refusal!.Code);

        Assert.True(broker.RevokeContinuation(continuation.Value!));
        Assert.True(broker.RevokeContinuation(continuation.Value!));
        Assert.False(broker.RevokeContinuation(new SandboxContinuationHandle("missing")));
        var revoked = broker.ConsumeContinuation(
            continuation.Value!,
            child,
            Authority(),
            Now.AddSeconds(3));
        Assert.False(revoked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationInvalid, revoked.Refusal!.Code);
    }

    [Fact]
    public void BrokerRefusesSecretDowngradeStaleEpochAndExpiredCheckpoints()
    {
        var broker = new SandboxBroker();
        var parent = Invocation(broker, "inv-parent", "ses-parent");
        AdmitFlow(broker, parent.SessionId, SandboxFlowLabels.Private);
        var resource = IssueResource(broker, parent, SandboxFlowLabels.Private);

        var downgraded = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('d'),
                1,
                SandboxFlowLabels.Public,
                Now.AddMinutes(10)),
            Now);
        Assert.False(downgraded.Succeeded);
        Assert.Equal(SandboxRefusalCodes.FlowDowngrade, downgraded.Refusal!.Code);

        var secret = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('d'),
                1,
                SandboxFlowLabels.Private | SandboxFlowLabels.Secret,
                Now.AddMinutes(10)),
            Now);
        Assert.False(secret.Succeeded);
        Assert.Equal(SandboxRefusalCodes.FlowSecretBoundary, secret.Refusal!.Code);

        var expired = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('d'),
                1,
                SandboxFlowLabels.Private,
                Now),
            Now);
        Assert.False(expired.Succeeded);
        Assert.Equal(SandboxRefusalCodes.CheckpointExpired, expired.Refusal!.Code);

        var checkpoint = broker.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('d'),
                128,
                SandboxFlowLabels.Private,
                Now.AddMinutes(10)),
            Now);
        Assert.True(checkpoint.Succeeded, checkpoint.Refusal?.Code);
        var child = Invocation(broker, "inv-child", "ses-child", broker.PolicyEpoch + 1);
        AdmitFlow(broker, child.SessionId, SandboxFlowLabels.Private);
        var stale = broker.IssueContinuation(
            checkpoint.Value!,
            child,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);

        broker.AdvancePolicyEpoch();
        var staleRead = broker.ReadCheckpoint(checkpoint.Value!, parent, Now.AddSeconds(2));
        Assert.False(staleRead.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, staleRead.Refusal!.Code);
    }

    [Fact]
    public void DurableCheckpointsAndContinuationsReloadUnderPolicyLockAcrossBrokers()
    {
        var approvalPath = Path.Combine(_directory, "approvals.json");
        var ledgerPath = Path.Combine(_directory, "ledger.json");
        var epochPath = Path.Combine(_directory, "epoch.json");
        var checkpointPath = Path.Combine(_directory, "checkpoints.json");

        SandboxBroker NewBroker() => new(
            new SandboxFileOperationLedger(ledgerPath),
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath),
            approvalStore: new SandboxFileApprovalStore(approvalPath),
            checkpointStore: new SandboxFileCheckpointStore(checkpointPath));

        var first = NewBroker();
        var parent = Invocation(first, "inv-parent", "ses-parent");
        AdmitFlow(first, parent.SessionId, SandboxFlowLabels.Private);
        var resource = IssueResource(first, parent, SandboxFlowLabels.Private);
        var checkpoint = first.RecordCheckpoint(
            parent,
            new SandboxCheckpointRequest(
                "write/step",
                resource.Value,
                1,
                Digest('e'),
                96,
                SandboxFlowLabels.Private,
                Now.AddMinutes(10)),
            Now);
        Assert.True(checkpoint.Succeeded, checkpoint.Refusal?.Code);
        var child = Invocation(first, "inv-child", "ses-child");
        AdmitFlow(first, child.SessionId, SandboxFlowLabels.Private);
        var continuation = first.IssueContinuation(
            checkpoint.Value!,
            child,
            Authority(),
            new SandboxContinuationRequest(Now.AddMinutes(5)),
            Now.AddSeconds(1));
        Assert.True(continuation.Succeeded, continuation.Refusal?.Code);

        var second = NewBroker();
        var reloadedChild = Invocation(second, "inv-child", "ses-child");
        var reloadedContinuation = second.ConsumeContinuation(
            continuation.Value!,
            reloadedChild,
            Authority(),
            Now.AddSeconds(2));
        Assert.True(reloadedContinuation.Succeeded, reloadedContinuation.Refusal?.Code);
        Assert.Equal(Digest('e'), reloadedContinuation.Value!.ContentDigest);
        Assert.Equal(SandboxFlowLabels.Private, reloadedContinuation.Value.FlowLabels);

        var third = NewBroker();
        var replay = third.ConsumeContinuation(
            continuation.Value!,
            Invocation(third, "inv-child", "ses-child"),
            Authority(),
            Now.AddSeconds(3));
        Assert.False(replay.Succeeded);
        Assert.Equal(SandboxRefusalCodes.ContinuationReplay, replay.Refusal!.Code);
    }

    private static void AdmitFlow(SandboxBroker broker, string sessionId, SandboxFlowLabels labels)
    {
        var decision = broker.BeginFlowCall(
            sessionId,
            new SandboxFlowRequest(
                labels,
                labels,
                labels == SandboxFlowLabels.Public ? SandboxFlowMode.Pure : SandboxFlowMode.PrivateOffline,
                SandboxFlowSink.HostView));
        Assert.True(decision.Allowed, decision.Detail);
        broker.EndFlowCall(sessionId);
    }

    private static SandboxBrokerResult<SandboxResourceHandle> IssueResource(
        SandboxBroker broker,
        SandboxInvocationBinding invocation,
        SandboxFlowLabels labels) => broker.IssueResource(
            invocation,
            Authority(),
            new SandboxResourceRequest("write/step", "fixture:input", "read")
            {
                FlowLabels = labels,
                ExpiresAt = Now.AddMinutes(30),
            },
            Now);

    private static SandboxInvocationBinding Invocation(
        SandboxBroker broker,
        string invocationId,
        string sessionId,
        long? policyEpoch = null) => new(
            invocationId,
            sessionId,
            "profile-a/package-a@1",
            "linux-x64-managed",
            policyEpoch ?? broker.PolicyEpoch);

    private static SandboxAuthorityLayers Authority()
    {
        var scope = SandboxScope.Allowed(
            ["write/step"],
            ["fixture:input"],
            maxCalls: 16,
            Now.AddMinutes(15));
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private static SandboxAuthorityLayers RestrictedAuthority()
    {
        var scope = SandboxScope.Allowed(
            ["other/step"],
            ["fixture:input"],
            maxCalls: 16,
            Now.AddMinutes(15));
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private static string Digest(char value) => new(value, 64);
}
