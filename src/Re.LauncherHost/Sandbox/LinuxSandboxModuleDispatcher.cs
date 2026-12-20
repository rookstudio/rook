using System.Collections.Immutable;
using System.Security.Cryptography;
using Re.Host.Sandbox;
using Re.Platform.Local.Sandbox;

namespace Re.LauncherHost;

/// <summary>Supervisor-owned invocation identity for one fresh sandboxed worker. Production
/// generates a fresh random identity per dispatch; tests may inject deterministic values.</summary>
internal sealed record SandboxWorkerInvocationIdentity(
    string InvocationId,
    string SessionId);

/// <summary>Production Linux x86-64 sandbox module dispatcher. It composes the platform worker
/// host (real host probe, profile validation, helper locator, launch planner, executor and strict
/// worker bridge) with the host-owned broker session and durable ledger/journal/epoch stores.
/// Admission runs before any broker state or process is created; a refused host never executes a
/// worker or falls back in-process. The only admitted guest operations are the closed
/// <c>Re.Sandbox.Worker</c> fixture instructions; arbitrary guest-module assembly execution is
/// not defined by this slice.</summary>
internal sealed class LinuxSandboxModuleDispatcher : ISandboxModuleDispatcher
{
    private const string Principal = "sandbox.worker@1";
    private const string OperationPrefix = "worker.";
    private const string OperationStep = "step-1";
    private const string LedgerReuseCode = "ledger.reuse";
    private const int MaxMessageChars = 512;

    private readonly ISandboxWorkerHost _workerHost;
    private readonly Func<SandboxBroker> _brokerFactory;
    private readonly TimeProvider _time;
    private readonly Func<SandboxWorkerInvocationIdentity> _identityFactory;
    private readonly SandboxModuleDispatchLeases _leases;
    private readonly object _brokerGate = new();
    private SandboxBroker? _broker;

    internal LinuxSandboxModuleDispatcher(
        ISandboxWorkerHost workerHost,
        Func<SandboxBroker> brokerFactory,
        TimeProvider? time = null,
        Func<SandboxWorkerInvocationIdentity>? identityFactory = null,
        SandboxModuleDispatchLeases? leases = null)
    {
        _workerHost = workerHost ?? throw new ArgumentNullException(nameof(workerHost));
        _brokerFactory = brokerFactory ?? throw new ArgumentNullException(nameof(brokerFactory));
        _time = time ?? TimeProvider.System;
        _identityFactory = identityFactory ?? CreateIdentity;
        _leases = leases ?? new SandboxModuleDispatchLeases(null);
    }

    /// <summary>Production factory over the release image's fixed helper/worker layout and a
    /// profile-owned durable sandbox state root.</summary>
    internal static LinuxSandboxModuleDispatcher Create(string stateRoot, string releaseRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseRoot);
        return CreateDurable(stateRoot, new LinuxSandboxWorkerHost(releaseRoot));
    }

    /// <summary>Durable-state factory with an injected platform host seam for tests.</summary>
    internal static LinuxSandboxModuleDispatcher CreateDurable(
        string stateRoot,
        ISandboxWorkerHost workerHost,
        TimeProvider? time = null,
        Func<SandboxWorkerInvocationIdentity>? identityFactory = null)
    {
        ArgumentNullException.ThrowIfNull(workerHost);
        var normalizedStateRoot = NormalizeStateRoot(stateRoot);
        return new LinuxSandboxModuleDispatcher(
            workerHost,
            () => OpenDurableBroker(normalizedStateRoot),
            time,
            identityFactory,
            new SandboxModuleDispatchLeases(normalizedStateRoot));
    }

    public async Task<SandboxModuleDispatchResult> DispatchAsync(
        SandboxModuleDispatchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        SandboxWorkerAdmission admission;
        try
        {
            var admitted = _workerHost.Admit(request);
            if (!admitted.IsAllowed || admitted.Admission is null)
                return RefuseAdmission(admitted.Refusals);
            admission = admitted.Admission;
            if (admission.HostCalls is null && request.HostCalls is not null)
                admission = admission with { HostCalls = request.HostCalls };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return SandboxModuleDispatchResult.Refused(
                SandboxRefusals.Unavailable,
                "sandbox worker admission could not be evaluated.");
        }

        ct.ThrowIfCancellationRequested();
        try
        {
            var now = _time.GetUtcNow();
            ct.ThrowIfCancellationRequested();
            var broker = GetBroker(now);
            ct.ThrowIfCancellationRequested();
            broker.RetireSessionAndPruneExpired(null, now);
            ct.ThrowIfCancellationRequested();
            var identity = _identityFactory();
            var operation = OperationPrefix + identity.InvocationId;
            var profile = admission.Plan.Profile;
            var wallTime = admission.Plan.Limits.WallTime;
            if (wallTime <= TimeSpan.Zero || wallTime > TimeSpan.FromHours(24))
            {
                return SandboxModuleDispatchResult.Refused(
                    SandboxRefusals.PlanInvalid,
                    "launch plan wall time is out of range.");
            }

            var approvalLifetime = wallTime + TimeSpan.FromSeconds(30);
            var invocation = new SandboxInvocationBinding(
                identity.InvocationId,
                identity.SessionId,
                Principal,
                profile.Id,
                broker.PolicyEpoch);
            var handshake = SandboxBrokerHandshakes.Create(
                profile.Id,
                profile.Version,
                admission.DescriptorDigest,
                identity.InvocationId,
                identity.SessionId);
            ct.ThrowIfCancellationRequested();
            var prepared = broker.PreparePlan(
                invocation,
                admission.PlanDigest,
                now,
                approvalLifetime);
            if (!prepared.Succeeded || prepared.Value is null)
                return RefuseBroker(prepared.Refusal?.Code, prepared.Refusal?.Detail);
            ct.ThrowIfCancellationRequested();
            var frozen = broker.FreezePlan(
                prepared.Value,
                invocation,
                admission.PlanDigest,
                now);
            if (!frozen.Succeeded || frozen.Value is null)
                return RefuseBroker(frozen.Refusal?.Code, frozen.Refusal?.Detail);
            ct.ThrowIfCancellationRequested();
            var ticketResult = broker.ApprovePlan(
                frozen.Value,
                invocation,
                now,
                approvalLifetime);
            if (!ticketResult.Succeeded || ticketResult.Value is null)
                return RefuseBroker(ticketResult.Refusal?.Code, ticketResult.Refusal?.Detail);
            ct.ThrowIfCancellationRequested();

            var expiresAt = now + approvalLifetime;
            var scope = SandboxScope.Allowed(
                [operation],
                [request.ModuleId],
                maxCalls: 1,
                expiresAt: expiresAt);
            var authority = new SandboxAuthorityLayers(scope, scope, scope, scope);
            var operationRequest = new SandboxOperationRequest(
                operation,
                OperationStep,
                admission.InputDigest,
                admission.PlanDigest,
                ticketResult.Value)
            {
                Resource = request.ModuleId,
            };
            var flow = new SandboxFlowRequest(
                SandboxFlowLabels.Public,
                SandboxFlowLabels.Public,
                SandboxFlowMode.Pure,
                SandboxFlowSink.HostView);
            var dispatcher = new WorkerBridgeDispatcher(
                _workerHost,
                admission,
                identity,
                profile.Id,
                profile.Version);
            using var lease = _leases.Acquire(operation, OperationStep);
            ct.ThrowIfCancellationRequested();
            var session = new SandboxBrokerSession(broker, invocation, handshake, dispatcher);
            try
            {
                var outcome = await session.ExecuteAsync(
                        operationRequest,
                        authority,
                        admission.WorkerOperation,
                        now,
                        ct,
                        flow)
                    .ConfigureAwait(false);
                return MapSessionOutcome(outcome);
            }
            finally
            {
                try
                {
                    broker.RetireSessionAndPruneExpired(
                        identity.SessionId,
                        _time.GetUtcNow());
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                }

                _leases.CleanupStaleOrphans();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return SandboxModuleDispatchResult.Refused(
                SandboxRefusals.Unavailable,
                "sandbox worker admission or broker state is unavailable.");
        }
    }

    private SandboxBroker GetBroker(DateTimeOffset now)
    {
        var broker = Volatile.Read(ref _broker);
        if (broker is not null)
            return broker;
        lock (_brokerGate)
        {
            if (_broker is not null)
                return _broker;
            var created = _brokerFactory();
            created.RecoverLedger(
                now,
                entry => !_leases.IsActive(entry.Operation, entry.Step));
            _leases.CleanupStaleOrphans();
            created.RetireSessionAndPruneExpired(null, now);
            _broker = created;
            return created;
        }
    }

    private static SandboxWorkerInvocationIdentity CreateIdentity()
    {
        var invocation = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var session = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        return new SandboxWorkerInvocationIdentity("inv-" + invocation, "ses-" + session);
    }

    private static string NormalizeStateRoot(string stateRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateRoot);
        return Path.GetFullPath(stateRoot);
    }

    private static SandboxBroker OpenDurableBroker(string stateRoot)
    {
        Directory.CreateDirectory(stateRoot);
        var ledger = new SandboxFileOperationLedger(Path.Combine(stateRoot, "ledger.json"));
        var journal = new SandboxFileOperationJournal(Path.Combine(stateRoot, "journal.jsonl"));
        var epoch = new SandboxFilePolicyEpochStore(Path.Combine(stateRoot, "epoch.json"));
        var approvals = new SandboxFileApprovalStore(Path.Combine(stateRoot, "approvals.json"));
        return new SandboxBroker(
            ledger,
            journal,
            policyEpochStore: epoch,
            approvalStore: approvals);
    }

    private static SandboxModuleDispatchResult RefuseAdmission(
        ImmutableArray<SandboxRefusal> refusals)
    {
        if (refusals.IsDefaultOrEmpty)
        {
            return SandboxModuleDispatchResult.Refused(
                SandboxRefusals.Unavailable,
                "sandbox worker admission is unavailable.");
        }

        var primary = refusals[0];
        var details = refusals
            .Select(refusal => string.IsNullOrWhiteSpace(refusal.Detail)
                ? refusal.Reason.ToString()
                : refusal.Detail!)
            .Where(detail => !string.IsNullOrWhiteSpace(detail))
            .Distinct(StringComparer.Ordinal)
            .Take(4)
            .ToArray();
        var message = details.Length == 0
            ? "sandbox worker admission was refused."
            : "sandbox worker admission refused: " + string.Join("; ", details);
        return SandboxModuleDispatchResult.Refused(primary.Code, BoundMessage(message));
    }

    private static SandboxModuleDispatchResult RefuseBroker(string? code, string? detail)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return SandboxModuleDispatchResult.Refused(
                SandboxRefusals.Unavailable,
                "sandbox broker refused the worker operation.");
        }

        return SandboxModuleDispatchResult.Refused(
            code,
            BoundMessage(detail ?? "sandbox broker refused the worker operation."));
    }

    internal static SandboxModuleDispatchResult MapSessionOutcome(
        SandboxBrokerSessionResult outcome)
    {
        switch (outcome.Status)
        {
            case SandboxBrokerSessionStatus.Completed:
                return SandboxModuleDispatchResult.Completed(outcome.Value ?? string.Empty);
            case SandboxBrokerSessionStatus.ExistingSuccess:
                return SandboxModuleDispatchResult.Refused(
                    LedgerReuseCode,
                    "sandboxed worker operation was already completed and its original result "
                    + "is unavailable.");
            case SandboxBrokerSessionStatus.Refused:
            case SandboxBrokerSessionStatus.ExistingInFlight:
            case SandboxBrokerSessionStatus.ExistingIndeterminate:
                return RefuseBroker(outcome.Refusal?.Code, outcome.Refusal?.Detail);
            case SandboxBrokerSessionStatus.Failed:
                return SandboxModuleDispatchResult.Refused(
                    outcome.GuestCode ?? SandboxRefusals.Unavailable,
                    BoundMessage(outcome.GuestMessage ?? "sandboxed worker operation failed."));
            case SandboxBrokerSessionStatus.Cancelled:
                return SandboxModuleDispatchResult.Refused(
                    outcome.GuestCode ?? "sandbox.cancelled",
                    "sandboxed worker operation was cancelled.");
            case SandboxBrokerSessionStatus.Indeterminate:
                return SandboxModuleDispatchResult.Refused(
                    outcome.ProtocolError
                        ?? outcome.Refusal?.Code
                        ?? SandboxRefusals.Unavailable,
                    BoundMessage(
                        outcome.Refusal?.Detail
                            ?? outcome.GuestMessage
                            ?? "sandboxed worker outcome is indeterminate."));
            default:
                return SandboxModuleDispatchResult.Refused(
                    SandboxRefusals.Unavailable,
                    "sandboxed worker outcome is unavailable.");
        }
    }

    private static SandboxWorkerDispatchResult MapBridgeResult(SandboxWorkerBridgeResult result)
    {
        switch (result.Kind)
        {
            case SandboxWorkerBridge.ResultKind when result.Value is not null:
                return SandboxWorkerDispatchResult.Success(result.Value);
            case SandboxWorkerBridge.ResultKind:
                return SandboxWorkerDispatchResult.TransportFailure(
                    "protocol.invalid",
                    "worker result value is missing.");
            case SandboxWorkerBridge.FailureKind:
                return SandboxWorkerDispatchResult.Failure(
                    BridgeCode(result.Code, SandboxRefusals.Unavailable),
                    BoundMessage(result.Message ?? "sandboxed worker operation failed."));
            case SandboxWorkerBridge.CancelledKind:
                return SandboxWorkerDispatchResult.Cancelled(
                    BridgeCode(result.Code, "sandbox.cancelled"));
            default:
                return SandboxWorkerDispatchResult.TransportFailure(
                    BridgeCode(result.Code, SandboxRefusals.Unavailable),
                    result.Message);
        }
    }

    private static string BridgeCode(string? code, string fallback) =>
        string.IsNullOrWhiteSpace(code) ? fallback : code;

    private static string BoundMessage(string message) =>
        message.Length <= MaxMessageChars ? message : message[..MaxMessageChars];

    private sealed class WorkerBridgeDispatcher(
        ISandboxWorkerHost workerHost,
        SandboxWorkerAdmission admission,
        SandboxWorkerInvocationIdentity identity,
        string profileId,
        int profileVersion) : ISandboxWorkerDispatcher
    {
        public async Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            if (request is null
                || !string.Equals(request.ProfileId, profileId, StringComparison.Ordinal)
                || request.ProfileVersion != profileVersion
                || !string.Equals(
                    request.DescriptorDigest,
                    admission.DescriptorDigest,
                    StringComparison.Ordinal)
                || !string.Equals(
                    request.InvocationId,
                    identity.InvocationId,
                    StringComparison.Ordinal)
                || !string.Equals(
                    request.SessionId,
                    identity.SessionId,
                    StringComparison.Ordinal)
                || !string.Equals(
                    request.Operation,
                    admission.WorkerOperation,
                    StringComparison.Ordinal))
            {
                return SandboxWorkerDispatchResult.TransportFailure(
                    "protocol.handshake",
                    "worker dispatch does not match the admitted request.");
            }

            if (ct.IsCancellationRequested)
                return SandboxWorkerDispatchResult.Cancelled("sandbox.cancelled");

            var result = await workerHost.InvokeAsync(
                    admission,
                    request.ProfileId,
                    request.ProfileVersion,
                    request.DescriptorDigest,
                    request.InvocationId,
                    request.SessionId,
                    ct)
                .ConfigureAwait(false);
            return MapBridgeResult(result);
        }
    }
}
