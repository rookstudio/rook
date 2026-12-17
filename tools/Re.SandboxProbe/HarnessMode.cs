extern alias host;
using System.Collections.Immutable;
using System.Text.Json;
using Re.Platform.Local;
using Re.Platform.Local.Sandbox;

namespace Re.SandboxProbe;

/// <summary>Real-process sandbox broker/channel harness. It drives the release-owned worker
/// through <see cref="SandboxExecutor"/> and the strict channel, records the claim and outcome
/// through the durable broker ledger, and can be killed by a test at an arbitrary dispatch point
/// so the next process recovers the unfinished intent without replaying it. This is transport
/// and durability evidence, not a confinement qualification claim unless a real host snapshot
/// is used and the helper really enforces the profile.</summary>
internal static class HarnessMode
{
    private const string ProfileId = "linux-x64-managed";
    private const string InvocationId = "harness-invocation";
    private const string SessionId = "harness-session";
    private const string Principal = "harness/principal@1";
    private const string Resource = "fixture:input";
    private const string DefaultOperation = "worker.echo@1:6869";

    internal static async Task<int> RunAsync(string[] args)
    {
        var options = Options.Parse(args);
        if (options.Error is not null)
        {
            Console.Error.WriteLine("sandbox-harness: " + options.Error);
            return 2;
        }

        try
        {
            return await RunCoreAsync(options).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            WriteResult(new
            {
                schema = "rook.sandbox.harness.v1",
                outcome = "error",
                error = exception.GetType().Name,
                detail = exception.Message,
            });
            return 1;
        }
    }

    private static async Task<int> RunCoreAsync(Options options)
    {
        var stateRoot = Path.GetFullPath(options.StateRoot);
        var releaseRoot = Path.GetFullPath(options.ReleaseRoot);
        var workerRoot = Path.GetFullPath(options.WorkerRoot);
        Directory.CreateDirectory(stateRoot);
        if (!Directory.Exists(releaseRoot) || !Directory.Exists(workerRoot))
        {
            WriteResult(new
            {
                schema = "rook.sandbox.harness.v1",
                outcome = "invalid",
                detail = "release or worker root does not exist",
            });
            return 2;
        }

        var ledger = new host::Re.Host.Sandbox.SandboxFileOperationLedger(Path.Combine(stateRoot, "ledger.json"));
        var journal = new host::Re.Host.Sandbox.SandboxFileOperationJournal(Path.Combine(stateRoot, "journal.jsonl"));
        var epochStore = new host::Re.Host.Sandbox.SandboxFilePolicyEpochStore(Path.Combine(stateRoot, "epoch.json"));
        var approvals = new host::Re.Host.Sandbox.SandboxFileApprovalStore(Path.Combine(stateRoot, "approvals.json"));
        var checkpoints = new host::Re.Host.Sandbox.SandboxFileCheckpointStore(Path.Combine(stateRoot, "checkpoints.json"));
        var broker = new host::Re.Host.Sandbox.SandboxBroker(
            ledger,
            journal,
            policyEpochStore: epochStore,
            approvalStore: approvals,
            checkpointStore: checkpoints);

        var now = DateTimeOffset.UtcNow;
        var recovered = broker.RecoverLedger(now);
        var invocation = new host::Re.Host.Sandbox.SandboxInvocationBinding(
            InvocationId,
            SessionId,
            Principal,
            ProfileId,
            broker.PolicyEpoch);

        host::Re.Host.Sandbox.SandboxOperationRequest request;
        if (ledger.TryGetEntry("worker.echo", options.Step, out var existing))
        {
            request = new host::Re.Host.Sandbox.SandboxOperationRequest(
                existing.Operation,
                existing.Step,
                existing.InputDigest,
                existing.PlanDigest,
                new host::Re.Host.Sandbox.SandboxApprovalTicket(existing.TicketId))
            {
                Resource = Resource,
            };
        }
        else
        {
            var planDigest = new string('b', 64);
            var ticket = broker.IssueApprovalTicket(
                invocation,
                planDigest,
                now,
                TimeSpan.FromMinutes(10));
            if (!ticket.Succeeded || ticket.Value is null)
            {
                WriteResult(new
                {
                    schema = "rook.sandbox.harness.v1",
                    outcome = "refused",
                    stage = "approval",
                    refusal = Refusal(ticket.Refusal),
                });
                return 1;
            }

            request = new host::Re.Host.Sandbox.SandboxOperationRequest(
                "worker.echo",
                options.Step,
                new string('c', 64),
                planDigest,
                ticket.Value)
            {
                Resource = Resource,
            };
        }

        var runtimeRoot = workerRoot;
        var executable = Path.Combine(runtimeRoot, "Re.Sandbox.Worker");
        if (!File.Exists(executable))
        {
            WriteResult(new
            {
                schema = "rook.sandbox.harness.v1",
                outcome = "invalid",
                detail = "worker executable is missing",
                executable,
            });
            return 2;
        }

        var readOnlyRoots = Directory.Exists("/usr")
            ? ImmutableArray.Create(Path.GetDirectoryName(runtimeRoot)!, "/usr")
            : ImmutableArray.Create(Path.GetDirectoryName(runtimeRoot)!);
        var launchRequest = new SandboxLaunchRequest(
            executable,
            runtimeRoot,
            readOnlyRoots,
            DotnetDiagnosticsEnvironment.CreateMinimal(runtimeRoot));
        var profile = SandboxProfiles.LinuxX64ManagedV1;
        var planned = options.FixtureSnapshot
            ? LinuxSandboxPlanner.Plan(profile, launchRequest, FixtureSnapshot())
            : LinuxSandboxPlanner.Plan(profile, launchRequest);
        if (!planned.IsAllowed || planned.Plan is null)
        {
            WriteResult(new
            {
                schema = "rook.sandbox.harness.v1",
                outcome = "unavailable",
                stage = "plan",
                refusals = Refusals(planned.Refusals),
            });
            return 3;
        }

        var scope = host::Re.Host.Sandbox.SandboxScope.Allowed(
            ["worker.echo"],
            [Resource],
            maxCalls: 8,
            expiresAt: now.AddMinutes(15));
        var layers = new host::Re.Host.Sandbox.SandboxAuthorityLayers(scope, scope, scope, scope);
        var handshake = new host::Re.Host.Sandbox.SandboxHandshake(
            ProfileId,
            profile.Version,
            new string('a', 64),
            InvocationId,
            SessionId);
        var executor = new SandboxExecutor(new SandboxHelperLocator(releaseRoot));
        var bridge = new SandboxWorkerBridge(executor);
        var dispatcher = new BridgeDispatcher(
            bridge,
            planned.Plan,
            launchRequest,
            options.Operation);
        var session = new host::Re.Host.Sandbox.SandboxBrokerSession(broker, invocation, handshake, dispatcher);
        var result = await session.ExecuteAsync(
                request,
                layers,
                options.Operation,
                now,
                flow: new host::Re.Host.Sandbox.SandboxFlowRequest(
                    host::Re.Host.Sandbox.SandboxFlowLabels.Public,
                    host::Re.Host.Sandbox.SandboxFlowLabels.Public,
                    host::Re.Host.Sandbox.SandboxFlowMode.Pure,
                    host::Re.Host.Sandbox.SandboxFlowSink.HostView))
            .ConfigureAwait(false);

        var outcome = result.Status switch
        {
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Completed => "completed",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.ExistingSuccess => "existing-success",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.ExistingInFlight => "existing-in-flight",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.ExistingIndeterminate => "existing-indeterminate",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Refused => "refused",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Failed => "failed",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Cancelled => "cancelled",
            host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Indeterminate => "indeterminate",
            _ => "unknown",
        };
        WriteResult(new
        {
            schema = "rook.sandbox.harness.v1",
            outcome,
            status = result.Status.ToString(),
            succeeded = result.Succeeded,
            value = result.Value,
            refusal = Refusal(result.Refusal),
            guestCode = result.GuestCode,
            guestMessage = result.GuestMessage,
            protocolError = result.ProtocolError,
            entryState = result.Entry?.State.ToString(),
            entryStep = result.Entry?.Step,
            policyEpoch = broker.PolicyEpoch,
            recovered = recovered.Select(entry => new
            {
                entry.Operation,
                entry.Step,
                state = entry.State.ToString(),
                entry.PolicyEpoch,
            }).ToArray(),
            dispatched = dispatcher.Calls,
        });

        return result.Status is host::Re.Host.Sandbox.SandboxBrokerSessionStatus.Completed
            or host::Re.Host.Sandbox.SandboxBrokerSessionStatus.ExistingSuccess
            ? 0
            : 1;
    }

    private static object? Refusal(host::Re.Host.Sandbox.SandboxBrokerRefusal? refusal) =>
        refusal is null
            ? null
            : new { code = refusal.Code, detail = refusal.Detail };

    private static object[] Refusals(ImmutableArray<SandboxRefusal> refusals) =>
        refusals.IsDefaultOrEmpty
            ? []
            : refusals.Select(refusal => (object)new
            {
                code = refusal.Code,
                reason = refusal.Reason.ToString(),
                detail = refusal.Detail,
            }).ToArray();

    private static void WriteResult(object value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = false }));

    private static LinuxSandboxHostSnapshot FixtureSnapshot() => new(
        true,
        System.Runtime.InteropServices.Architecture.X64,
        System.Runtime.InteropServices.Architecture.X64,
        "6.17.9-arch1-1",
        new LandlockSnapshot(6, null),
        SeccompMode.Filter,
        new UserNamespaceSnapshot(true, 65536, true, true),
        new AppArmorSnapshot(true, "unconfined", false, false),
        new CgroupV2Snapshot(
            true,
            "/user.slice/harness",
            ImmutableArray.Create("cpu", "memory", "pids"),
            true,
            true,
            null));

    private sealed class BridgeDispatcher : host::Re.Host.Sandbox.ISandboxWorkerDispatcher
    {
        private readonly SandboxWorkerBridge _bridge;
        private readonly SandboxLaunchPlan _plan;
        private readonly SandboxLaunchRequest _request;
        private readonly string _operation;

        internal BridgeDispatcher(
            SandboxWorkerBridge bridge,
            SandboxLaunchPlan plan,
            SandboxLaunchRequest request,
            string operation)
        {
            _bridge = bridge;
            _plan = plan;
            _request = request;
            _operation = operation;
        }

        internal int Calls { get; private set; }

        public async Task<host::Re.Host.Sandbox.SandboxWorkerDispatchResult> InvokeAsync(
            host::Re.Host.Sandbox.SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Calls++;
            var result = await _bridge.InvokeAsync(
                    _plan,
                    _request,
                    request.ProfileId,
                    request.ProfileVersion,
                    request.DescriptorDigest,
                    request.InvocationId,
                    request.SessionId,
                    _operation,
                    ct)
                .ConfigureAwait(false);
            return result.Kind switch
            {
                SandboxWorkerBridge.ResultKind =>
                    host::Re.Host.Sandbox.SandboxWorkerDispatchResult.Success(result.Value ?? string.Empty),
                SandboxWorkerBridge.FailureKind =>
                    host::Re.Host.Sandbox.SandboxWorkerDispatchResult.Failure(
                        result.Code ?? "worker.invalid",
                        result.Message),
                SandboxWorkerBridge.CancelledKind =>
                    host::Re.Host.Sandbox.SandboxWorkerDispatchResult.Cancelled(result.Code ?? "sandbox.cancelled"),
                _ => host::Re.Host.Sandbox.SandboxWorkerDispatchResult.TransportFailure(
                    result.Code ?? SandboxRefusals.Unavailable,
                    result.Message),
            };
        }
    }

    private sealed record Options(
        string StateRoot,
        string ReleaseRoot,
        string WorkerRoot,
        string Operation,
        string Step,
        bool FixtureSnapshot,
        string? Error)
    {
        internal static Options Parse(string[] args)
        {
            string? stateRoot = null;
            string? releaseRoot = null;
            string? workerRoot = null;
            var operation = DefaultOperation;
            var step = "step-1";
            var fixtureSnapshot = false;
            for (var index = 0; index < args.Length; index++)
            {
                var arg = args[index];
                string? Next(out string? error)
                {
                    error = null;
                    if (index + 1 >= args.Length)
                    {
                        error = $"missing value after {arg}";
                        return null;
                    }
                    index++;
                    return args[index];
                }

                switch (arg)
                {
                    case "--state-root":
                        stateRoot = Next(out var e1);
                        if (e1 is not null)
                            return Invalid(e1);
                        break;
                    case "--release-root":
                        releaseRoot = Next(out var e2);
                        if (e2 is not null)
                            return Invalid(e2);
                        break;
                    case "--worker-root":
                        workerRoot = Next(out var e3);
                        if (e3 is not null)
                            return Invalid(e3);
                        break;
                    case "--operation":
                        operation = Next(out var e4) ?? operation;
                        if (e4 is not null)
                            return Invalid(e4);
                        break;
                    case "--step":
                        step = Next(out var e5) ?? step;
                        if (e5 is not null)
                            return Invalid(e5);
                        break;
                    case "--fixture-snapshot":
                        fixtureSnapshot = true;
                        break;
                    default:
                        return Invalid($"unknown argument {arg}");
                }
            }

            if (string.IsNullOrWhiteSpace(stateRoot))
                return Invalid("--state-root is required");
            if (string.IsNullOrWhiteSpace(releaseRoot))
                return Invalid("--release-root is required");
            if (string.IsNullOrWhiteSpace(workerRoot))
                return Invalid("--worker-root is required");
            if (string.IsNullOrWhiteSpace(operation) || string.IsNullOrWhiteSpace(step))
                return Invalid("operation and step must not be empty");
            return new Options(
                stateRoot,
                releaseRoot,
                workerRoot,
                operation,
                step,
                fixtureSnapshot,
                null);
        }

        private static Options Invalid(string error) =>
            new(string.Empty, string.Empty, string.Empty, DefaultOperation, "step-1", false, error);
    }
}
