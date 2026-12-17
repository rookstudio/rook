namespace Re.Host.Tests.Sandbox;

using Re.Host.Sandbox;

public sealed class SandboxRevocationCoordinatorTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-revocation-coordinator-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxRevocationCoordinatorTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void AcceptedAndIdempotentRevocationsAdvanceTheBrokerEpochAndFenceTickets()
    {
        var root = Path.Combine(_directory, "epoch");
        var revocations = new SandboxRevocationState(
            root,
            new[] { "acme" },
            TimeSpan.FromMilliseconds(50));
        var broker = new SandboxBroker();
        var coordinator = new SandboxBrokerRevocationCoordinator(broker, revocations);
        var invocation = new SandboxInvocationBinding(
            "inv-1",
            "ses-1",
            "profile-a/package-a@1",
            "linux-x64-managed",
            1);
        var plan = new string('a', 64);
        var ticket = broker.IssueApprovalTicket(
            invocation,
            plan,
            Now,
            TimeSpan.FromSeconds(60));
        Assert.True(ticket.Succeeded, ticket.Refusal?.Code);
        var metadata = Metadata("acme", 1, 'b', revoked: ["acme/game"]);

        var accepted = coordinator.ApplyRevocation(metadata, Now);
        Assert.True(accepted.Succeeded, accepted.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Accepted, accepted.Outcome);
        Assert.Equal(2, broker.PolicyEpoch);
        var stale = broker.ConsumeApprovalTicket(ticket.Value!, invocation, plan, Now.AddSeconds(1));
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);

        var repeated = coordinator.ApplyRevocation(metadata, Now.AddSeconds(1));
        Assert.True(repeated.Succeeded, repeated.Refusal?.Code);
        Assert.Equal(SandboxRevocationAcceptOutcome.Existing, repeated.Outcome);
        Assert.Equal(3, broker.PolicyEpoch);
        Assert.Equal(1, revocations.Read("acme").Watermark!.Sequence);
    }

    [Fact]
    public void DispatchGateChecksAllDomainsInCanonicalOrderAndReleasesOnRefusal()
    {
        var root = Path.Combine(_directory, "dispatch");
        var revocations = new SandboxRevocationState(
            root,
            lockTimeout: TimeSpan.FromMilliseconds(50));
        var broker = new SandboxBroker();
        var coordinator = new SandboxBrokerRevocationCoordinator(broker, revocations);
        Assert.True(coordinator.ApplyRevocation(Metadata("acme", 1, 'b', "acme/game"), Now).Succeeded);
        Assert.True(coordinator.ApplyRevocation(Metadata("z.acme", 1, 'c'), Now).Succeeded);

        var gate = coordinator.AcquireDispatch(
            new[] { "z.acme", "acme", "z.acme" },
            "acme/other",
            Now.AddSeconds(1));
        Assert.True(gate.Succeeded, gate.Refusal?.Code);
        Assert.NotNull(gate.Scope);
        Assert.Equal(new[] { "acme", "z.acme" }, gate.Scope!.Domains);
        var busy = revocations.AcquireDomains(["acme"]);
        Assert.False(busy.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busy.Refusal!.Code);
        gate.Scope.Dispose();
        var afterRelease = revocations.AcquireDomains(["acme"]);
        Assert.True(afterRelease.Succeeded, afterRelease.Refusal?.Code);
        afterRelease.Scope!.Dispose();

        var missing = coordinator.AcquireDispatch(
            new[] { "acme", "missing.example" },
            "acme/other",
            Now.AddSeconds(1));
        Assert.False(missing.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationMissing, missing.Refusal!.Code);
        Assert.Null(missing.Scope);
        var released = revocations.AcquireDomains(["acme"]);
        Assert.True(released.Succeeded, released.Refusal?.Code);
        released.Scope!.Dispose();

        var revoked = coordinator.AcquireDispatch(
            new[] { "acme", "z.acme" },
            "acme/game",
            Now.AddSeconds(1));
        Assert.False(revoked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationRevoked, revoked.Refusal!.Code);
        var releasedAfterRevoked = revocations.AcquireDomains(["acme"]);
        Assert.True(releasedAfterRevoked.Succeeded, releasedAfterRevoked.Refusal?.Code);
        releasedAfterRevoked.Scope!.Dispose();
    }

    [Fact]
    public void HeldDispatchGateSerializesRevocationAndFencesTheInFlightClaim()
    {
        var root = Path.Combine(_directory, "held-dispatch");
        var revocations = new SandboxRevocationState(
            root,
            new[] { "acme" },
            TimeSpan.FromSeconds(5));
        var broker = new SandboxBroker();
        var coordinator = new SandboxBrokerRevocationCoordinator(broker, revocations);
        Assert.True(coordinator.ApplyRevocation(Metadata("acme", 1, 'b'), Now).Succeeded);

        var invocation = new SandboxInvocationBinding(
            "inv-claim",
            "ses-1",
            "profile-a/package-a@1",
            "linux-x64-managed",
            broker.PolicyEpoch);
        var plan = new string('a', 64);
        var ticket = broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60));
        Assert.True(ticket.Succeeded, ticket.Refusal?.Code);
        var request = new SandboxOperationRequest(
            "op.dispatch",
            "step-1",
            new string('b', 64),
            plan,
            ticket.Value);

        var gate = coordinator.AcquireDispatch(
            new[] { "acme" },
            "acme/other",
            Now.AddSeconds(1));
        Assert.True(gate.Succeeded, gate.Refusal?.Code);
        using var scope = gate.Scope!;

        var advance = Task.Run(() =>
            coordinator.ApplyRevocation(
                Metadata("acme", 2, 'c', "acme/game"),
                Now.AddSeconds(2)));
        Assert.False(advance.Wait(TimeSpan.FromMilliseconds(100)));
        Assert.Equal(2, broker.PolicyEpoch);

        var dispatched = default(SandboxOperationClaim);
        var claim = broker.BeginOperation(
            invocation,
            request,
            Now.AddSeconds(1),
            claimed =>
            {
                Assert.Equal("acme", scope.Domains.Single());
                dispatched = claimed;
            });
        Assert.True(claim.Succeeded, claim.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Claimed, claim.Value!.Kind);
        Assert.NotNull(dispatched);
        Assert.Equal(broker.PolicyEpoch, claim.Value!.Entry!.PolicyEpoch);

        scope.Dispose();
        Assert.True(advance.Wait(TimeSpan.FromSeconds(2)));
        var accepted = advance.Result;
        Assert.True(accepted.Succeeded, accepted.Refusal?.Code);
        Assert.Equal(3, broker.PolicyEpoch);
        Assert.Equal(2, revocations.Read("acme").Watermark!.Sequence);

        var completion = broker.CompleteOperation(claim.Value, Now.AddSeconds(3));
        Assert.False(completion.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, completion.Refusal!.Code);
        Assert.True(broker.TryGetLedgerEntry("op.dispatch", "step-1", out var entry));
        Assert.Equal(SandboxLedgerState.Indeterminate, entry.State);

        var revoked = coordinator.AcquireDispatch(
            new[] { "acme" },
            "acme/game",
            Now.AddSeconds(3));
        Assert.False(revoked.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationRevoked, revoked.Refusal!.Code);
    }

    [Fact]
    public void DispatchGateRejectsEmptyOrInvalidDomainsAndInvalidMetadata()
    {
        var root = Path.Combine(_directory, "invalid");
        var revocations = new SandboxRevocationState(
            root,
            new[] { "acme" },
            TimeSpan.FromMilliseconds(50));
        var broker = new SandboxBroker();
        var coordinator = new SandboxBrokerRevocationCoordinator(broker, revocations);

        Assert.Equal(
            SandboxRefusalCodes.RevocationUnknownDomain,
            coordinator.AcquireDispatch([], null, Now).Refusal!.Code);
        Assert.Equal(
            SandboxRefusalCodes.RevocationUnknownDomain,
            coordinator.AcquireDispatch(["BAD"], null, Now).Refusal!.Code);
        Assert.Equal(
            SandboxRefusalCodes.RevocationInvalid,
            coordinator.ApplyRevocation(null, Now).Refusal!.Code);
        var held = revocations.AcquireDomains(["acme"]).Scope!;
        var busy = coordinator.ApplyRevocation(Metadata("acme", 1, 'b'), Now);
        Assert.False(busy.Succeeded);
        Assert.Equal(SandboxRefusalCodes.RevocationBusy, busy.Refusal!.Code);
        held.Dispose();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private static SandboxRevocationMetadata Metadata(
        string domain,
        long sequence,
        char digest,
        params string[] revoked) => new(
            domain,
            sequence,
            new string(digest, 64),
            Now,
            Now.AddHours(1),
            revoked);
}
