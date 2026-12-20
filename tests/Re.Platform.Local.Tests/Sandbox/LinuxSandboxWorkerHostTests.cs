using System.Collections.Immutable;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class LinuxSandboxWorkerHostTests
{
    [Fact]
    public void AdmissionRefusesUnqualifiedHostWithoutCallingExecutor()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareWorkerRelease();
        var executor = new FakeChannelExecutor(_ => throw new InvalidOperationException(
            "an unqualified host must not call the executor"));
        var host = new LinuxSandboxWorkerHost(
            fixture.HelperReleaseRoot,
            UnqualifiedSnapshot,
            executor);

        var admission = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "worker.metadata@1"));

        Assert.False(admission.IsAllowed);
        Assert.Null(admission.Admission);
        Assert.NotEmpty(admission.Refusals);
        Assert.Contains(admission.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.CgroupControllersMissing);
        Assert.All(admission.Refusals, refusal =>
            Assert.Equal(SandboxRefusals.Unavailable, refusal.Code));
        Assert.Equal(0, executor.Calls);
    }

    [Fact]
    public void AdmissionRequiresReleaseHelperWorkerAndClosedFixtureOperation()
    {
        using var fixture = new SandboxFixture();
        var executor = new FakeChannelExecutor(_ => throw new InvalidOperationException(
            "admission must not invoke the executor"));
        var host = new LinuxSandboxWorkerHost(
            fixture.HelperReleaseRoot,
            SandboxTestSupport.AvailableSnapshot,
            executor);

        var missingHelper = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "worker.metadata@1"));
        Assert.False(missingHelper.IsAllowed);
        Assert.Contains(missingHelper.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.HelperMissing &&
            refusal.Code == SandboxRefusals.Unavailable);

        fixture.WriteHelper("exit 0\n");
        var missingWorker = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "worker.metadata@1"));
        Assert.False(missingWorker.IsAllowed);
        Assert.NotEmpty(missingWorker.Refusals);
        Assert.All(missingWorker.Refusals, refusal =>
            Assert.True(
                refusal.Code.StartsWith("sandbox.plan.", StringComparison.Ordinal),
                refusal.Code));

        var worker = fixture.PrepareWorkerRelease();
        var admitted = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "worker.echo@1:6869"));
        Assert.True(admitted.IsAllowed, Describe(admitted.Refusals));
        var admission = Assert.IsType<SandboxWorkerAdmission>(admitted.Admission);
        Assert.Equal("linux-x64-managed", admission.Plan.Profile.Id);
        Assert.Equal(worker, admission.LaunchRequest.Executable);
        Assert.Equal(Path.GetDirectoryName(worker), admission.LaunchRequest.PrivateRuntimeRoot);
        Assert.Contains(admission.LaunchRequest.PrivateRuntimeRoot, admission.LaunchRequest.ReadOnlyRoots);
        Assert.Equal("worker.echo@1:6869", admission.WorkerOperation);
        Assert.Matches("^[0-9a-f]{64}$", admission.DescriptorDigest);
        Assert.Matches("^[0-9a-f]{64}$", admission.PlanDigest);
        Assert.Matches("^[0-9a-f]{64}$", admission.InputDigest);

        var unsupported = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "module.status"));
        Assert.False(unsupported.IsAllowed);
        Assert.Contains(unsupported.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid &&
            refusal.Code == SandboxRefusals.PlanInvalid);

        var invalidModule = host.Admit(new SandboxModuleDispatchRequest(
            "invalid module id",
            "worker.echo@1:6869"));
        Assert.False(invalidModule.IsAllowed);
        Assert.Contains(invalidModule.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.PlanInvalid);

        Assert.Equal(0, executor.Calls);
    }

    [Fact]
    public async Task InvokeBridgesExactPlanRequestAndIdentityAndMapsTypedOutcomes()
    {
        using var fixture = new SandboxFixture();
        fixture.PrepareWorkerRelease();
        var executor = new FakeChannelExecutor(handshake => Success(handshake, "ok"));

        var host = new LinuxSandboxWorkerHost(
            fixture.HelperReleaseRoot,
            SandboxTestSupport.AvailableSnapshot,
            executor);
        var admitted = host.Admit(new SandboxModuleDispatchRequest(
            "module.alpha",
            "worker.echo@1:6869"));
        Assert.True(admitted.IsAllowed, Describe(admitted.Refusals));
        var admission = Assert.IsType<SandboxWorkerAdmission>(admitted.Admission);
        using var cts = new CancellationTokenSource();

        var result = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-1",
            "ses-1",
            cts.Token);

        Assert.Equal(SandboxWorkerBridge.ResultKind, result.Kind);
        Assert.Equal("ok", result.Value);
        Assert.Same(admission.Plan, executor.Plan);
        Assert.Same(admission.LaunchRequest, executor.Request);
        var handshake = Assert.IsType<SandboxHandshake>(executor.Handshake);
        Assert.Equal(admission.Plan.Profile.Id, handshake.ProfileId);
        Assert.Equal(admission.Plan.Profile.Version, handshake.ProfileVersion);
        Assert.Equal(admission.DescriptorDigest, handshake.DescriptorDigest);
        Assert.Equal("inv-1", handshake.InvocationId);
        Assert.Equal("ses-1", handshake.SessionId);
        Assert.Equal("worker.echo@1:6869", executor.Operation);
        Assert.Equal(cts.Token, executor.Token);

        var calls = executor.Calls;
        var mismatch = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            new string('f', 64),
            "inv-1",
            "ses-1");
        Assert.Equal(SandboxWorkerBridge.TransportFailureKind, mismatch.Kind);
        Assert.Equal("protocol.handshake", mismatch.Code);
        Assert.Equal(calls, executor.Calls);

        executor.Handler = handshake => ChannelResult(
            SandboxExecutionStatus.Exited,
            handshake,
            SandboxFrames.Failure(handshake.InvocationId, 1, "request.invalid", "bad op", 2),
            exitCode: 0);
        var failure = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-2",
            "ses-2");
        Assert.Equal(SandboxWorkerBridge.FailureKind, failure.Kind);
        Assert.Equal("request.invalid", failure.Code);
        Assert.Equal("bad op", failure.Message);

        executor.Handler = handshake => ChannelResult(
            SandboxExecutionStatus.Exited,
            handshake,
            SandboxFrames.Cancelled(handshake.InvocationId, 1, "sandbox.cancelled", 2),
            exitCode: 0);
        var cancelled = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-3",
            "ses-3");
        Assert.Equal(SandboxWorkerBridge.CancelledKind, cancelled.Kind);
        Assert.Equal("sandbox.cancelled", cancelled.Code);

        executor.Handler = _ => new SandboxChannelExecutionResult(
            SandboxExecutionStatus.Cancelled,
            null,
            null,
            null,
            string.Empty,
            false,
            TimeSpan.Zero,
            ImmutableArray<SandboxRefusal>.Empty);
        var cancelledStatus = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-4",
            "ses-4");
        Assert.Equal(SandboxWorkerBridge.CancelledKind, cancelledStatus.Kind);
        Assert.Equal("sandbox.cancelled", cancelledStatus.Code);

        executor.Handler = _ => new SandboxChannelExecutionResult(
            SandboxExecutionStatus.TimedOut,
            null,
            null,
            null,
            string.Empty,
            false,
            TimeSpan.Zero,
            ImmutableArray<SandboxRefusal>.Empty);
        var timedOut = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-5",
            "ses-5");
        Assert.Equal(SandboxWorkerBridge.TransportFailureKind, timedOut.Kind);
        Assert.Equal("sandbox.timeout", timedOut.Code);

        executor.Handler = _ => new SandboxChannelExecutionResult(
            SandboxExecutionStatus.Refused,
            null,
            new SandboxChannelError(SandboxChannelErrorReason.InvalidFrame, "bad frame"),
            null,
            string.Empty,
            false,
            TimeSpan.Zero,
            ImmutableArray<SandboxRefusal>.Empty);
        var protocol = await host.InvokeAsync(
            admission,
            admission.Plan.Profile.Id,
            admission.Plan.Profile.Version,
            admission.DescriptorDigest,
            "inv-6",
            "ses-6");
        Assert.Equal(SandboxWorkerBridge.TransportFailureKind, protocol.Kind);
        Assert.Equal("protocol.invalid", protocol.Code);
    }

    private static LinuxSandboxHostSnapshot UnqualifiedSnapshot()
    {
        var baseline = SandboxTestSupport.AvailableSnapshot();
        return baseline with
        {
            CgroupV2 = baseline.CgroupV2 with
            {
                AvailableControllers = ImmutableArray.Create("memory", "pids"),
            },
        };
    }

    private static SandboxChannelExecutionResult Success(
        SandboxHandshake handshake,
        string value) =>
        ChannelResult(
            SandboxExecutionStatus.Exited,
            handshake,
            SandboxFrames.Result(handshake.InvocationId, 1, value, 2),
            exitCode: 0);

    private static SandboxChannelExecutionResult ChannelResult(
        SandboxExecutionStatus status,
        SandboxHandshake handshake,
        SandboxFrame terminal,
        int? exitCode) =>
        new(
            status,
            terminal,
            null,
            exitCode,
            string.Empty,
            false,
            TimeSpan.Zero,
            ImmutableArray<SandboxRefusal>.Empty);

    private static string Describe(ImmutableArray<SandboxRefusal> refusals) =>
        refusals.IsDefaultOrEmpty
            ? "no refusals"
            : string.Join("; ", refusals.Select(refusal => refusal.Reason + ":" + refusal.Detail));

    private sealed class FakeChannelExecutor : ISandboxChannelExecutor
    {
        internal FakeChannelExecutor(Func<SandboxHandshake, SandboxChannelExecutionResult> handler)
        {
            Handler = handler;
        }

        internal Func<SandboxHandshake, SandboxChannelExecutionResult> Handler { get; set; }

        internal int Calls { get; private set; }
        internal SandboxLaunchPlan? Plan { get; private set; }
        internal SandboxLaunchRequest? Request { get; private set; }
        internal SandboxHandshake? Handshake { get; private set; }
        internal string? Operation { get; private set; }
        internal CancellationToken Token { get; private set; }

        public Task<SandboxChannelExecutionResult> ExecuteChannelAsync(
            SandboxLaunchPlan? plan,
            SandboxLaunchRequest? request,
            SandboxHandshake? handshake,
            string operation,
            CancellationToken ct = default)
        {
            Calls++;
            Plan = plan;
            Request = request;
            Handshake = handshake;
            Operation = operation;
            Token = ct;
            var actual = handshake ?? throw new InvalidOperationException("handshake is missing");
            return Task.FromResult(Handler(actual));
        }
    }
}
