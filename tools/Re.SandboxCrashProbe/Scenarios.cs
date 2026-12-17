using System.Globalization;
using System.Text;
using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.SandboxCrashProbe;

internal sealed record BrokerRig(
    string StateRoot,
    string EpochPath,
    string ApprovalPath,
    CrashController Crash,
    CrashApprovalStore ApprovalStore,
    SandboxBroker Broker);

internal sealed record PrepareOutcome(Handoff? Handoff, SandboxBrokerRefusal? Refusal);

internal static class Scenarios
{
    internal static async Task<int> RunAsync(Options options)
    {
        switch (options.Command)
        {
            case "run-operation":
                await RunOperationAsync(options).ConfigureAwait(false);
                return 0;
            case "prepare-operation":
                PrepareOperation(options);
                return 0;
            case "execute-operation":
                await ExecuteOperationAsync(options).ConfigureAwait(false);
                return 0;
            case "recover":
                Recover(options);
                return 0;
            case "inspect":
                Inspect(options);
                return 0;
            case "open-check":
                OpenCheck(options);
                return 0;
            case "setup-checkpoint":
                SetupCheckpoint(options);
                return 0;
            case "issue-continuation":
                IssueContinuation(options);
                return 0;
            case "consume-continuation":
                ConsumeContinuation(options);
                return 0;
            case "revoke-continuation":
                RevokeContinuation(options);
                return 0;
            case "apply-revocation":
                ApplyRevocation(options);
                return 0;
            case "revocation-gate":
                RevocationGate(options);
                return 0;
            case "advance-epoch":
                AdvanceEpoch(options);
                return 0;
            default:
                Console.Error.WriteLine($"sandbox-crash-probe: unknown command '{options.Command}'");
                return 2;
        }
    }

    private static BrokerRig CreateRig(Options options)
    {
        var stateRoot = Path.GetFullPath(options.StateRoot);
        Directory.CreateDirectory(stateRoot);
        var crash = new CrashController(options.MarkersDir, options.CrashPoint, options.HoldSeconds);
        var ledgerPath = Path.Combine(stateRoot, "ledger.json");
        var journalPath = Path.Combine(stateRoot, "journal.jsonl");
        var epochPath = Path.Combine(stateRoot, "policy-epoch.json");
        var approvalPath = Path.Combine(stateRoot, "approvals.json");
        var checkpointPath = Path.Combine(stateRoot, "checkpoints.json");

        var ledger = new CrashLedger(new SandboxFileOperationLedger(ledgerPath), crash);
        var journal = new CrashJournal(new SandboxFileOperationJournal(journalPath), crash);
        var epochStore = new CrashEpochStore(new SandboxFilePolicyEpochStore(epochPath), crash);
        var approvalStore = new CrashApprovalStore(new SandboxFileApprovalStore(approvalPath), crash);
        var checkpointStore = new CrashCheckpointStore(
            new SandboxFileCheckpointStore(checkpointPath),
            crash);
        var broker = new SandboxBroker(
            ledger: ledger,
            journal: journal,
            tokenGenerator: ProbeTokens.Create(options.TokenSeed),
            policyEpochStore: epochStore,
            approvalStore: approvalStore,
            checkpointStore: checkpointStore);
        return new BrokerRig(
            stateRoot,
            epochPath,
            approvalPath,
            crash,
            approvalStore,
            broker);
    }

    private static async Task RunOperationAsync(Options options)
    {
        var rig = CreateRig(options);
        var prepared = EnsurePrepared(rig, options);
        var handoff = prepared.Handoff;
        if (prepared.Refusal is not null || handoff is null)
        {
            ProbeJson.Write(PrepareRefusalOutput("run-operation", prepared.Refusal, rig));
            return;
        }

        var output = await ExecuteOperationCoreAsync(rig, handoff, options).ConfigureAwait(false);
        ProbeJson.Write(output);
    }

    private static void PrepareOperation(Options options)
    {
        var rig = CreateRig(options);
        var prepared = EnsurePrepared(rig, options);
        var handoff = prepared.Handoff;
        if (prepared.Refusal is not null || handoff is null)
        {
            ProbeJson.Write(PrepareRefusalOutput("prepare-operation", prepared.Refusal, rig));
            return;
        }

        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "prepare-operation",
            outcome = "prepared",
            status = "Prepared",
            handoff = HandoffSummary(handoff),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static async Task ExecuteOperationAsync(Options options)
    {
        var rig = CreateRig(options);
        if (!File.Exists(options.HandoffPath))
            throw new InvalidDataException($"Handoff '{options.HandoffPath}' does not exist.");
        var handoff = Handoff.Load(options.HandoffPath);
        if (handoff.Ticket is null)
            throw new InvalidDataException("Handoff does not contain an approval ticket.");
        var output = await ExecuteOperationCoreAsync(rig, handoff, options).ConfigureAwait(false);
        ProbeJson.Write(output);
    }

    private static Handoff LoadOrCreateHandoff(Options options)
    {
        if (File.Exists(options.HandoffPath))
            return Handoff.Load(options.HandoffPath);
        var handoff = new Handoff
        {
            Step = options.Step ?? "step-1",
            DirectTicket = options.DirectTicket,
            Operation = options.Operation,
            InputDigest = options.InputDigest ?? new string('1', 64),
            PlanDigest = options.PlanDigest ?? new string('a', 64),
        };
        handoff.Save(options.HandoffPath);
        return handoff;
    }

    private static PrepareOutcome EnsurePrepared(BrokerRig rig, Options options)
    {
        var handoff = LoadOrCreateHandoff(options);
        if (handoff.Ticket is not null)
            return new PrepareOutcome(handoff, null);

        var invocation = BuildInvocation(rig, handoff);
        if (handoff.DirectTicket)
        {
            var snapshot = rig.ApprovalStore.Read();
            var matches = snapshot.Approvals
                .Where(pair =>
                    pair.Value.PlanToken is null
                    && !pair.Value.Consumed
                    && string.Equals(pair.Value.InvocationId, handoff.InvocationId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.SessionId, handoff.SessionId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.Principal, handoff.Principal, StringComparison.Ordinal)
                    && string.Equals(pair.Value.PlanDigest, handoff.PlanDigest, StringComparison.Ordinal)
                    && pair.Value.PolicyEpoch == invocation.PolicyEpoch)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    "More than one durable unconsumed approval ticket matches the plan.");
            }

            string? ticket = matches.Length == 1 ? matches[0].Key : null;
            if (ticket is null)
            {
                rig.Crash.Phase = "approval-ticket";
                var issued = rig.Broker.IssueApprovalTicket(
                    invocation,
                    handoff.PlanDigest,
                    ProbeConstants.Now,
                    TimeSpan.FromHours(1));
                rig.Crash.Fire(
                    "approval-ticket-after-return",
                    new
                    {
                        succeeded = issued.Succeeded,
                        refusal = issued.Refusal?.Code,
                        ticket = issued.Value?.Value,
                    });
                var issuedTicket = issued.Value;
                if (!issued.Succeeded || issuedTicket is null)
                {
                    return new PrepareOutcome(
                        null,
                        issued.Refusal
                        ?? new SandboxBrokerRefusal(
                            SandboxBrokerRefusalReason.ApprovalChanged,
                            "approval ticket issuance failed"));
                }

                ticket = issuedTicket.Value;
            }

            handoff.Ticket = ticket;
            handoff.Save(options.HandoffPath);
            return new PrepareOutcome(handoff, null);
        }

        var planSnapshot = rig.ApprovalStore.Read();
        if (handoff.PlanHandle is null)
        {
            var planMatches = planSnapshot.Plans
                .Where(pair =>
                    string.Equals(pair.Value.InvocationId, handoff.InvocationId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.SessionId, handoff.SessionId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.Principal, handoff.Principal, StringComparison.Ordinal)
                    && string.Equals(pair.Value.PlanDigest, handoff.PlanDigest, StringComparison.Ordinal)
                    && pair.Value.PolicyEpoch == invocation.PolicyEpoch)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            if (planMatches.Length > 1)
            {
                throw new InvalidOperationException(
                    "More than one durable plan matches the invocation and plan digest.");
            }

            if (planMatches.Length == 1)
            {
                handoff.PlanHandle = planMatches[0].Key;
                handoff.Save(options.HandoffPath);
            }
            else
            {
                rig.Crash.Phase = "plan-prepare";
                var prepared = rig.Broker.PreparePlan(
                    invocation,
                    handoff.PlanDigest,
                    ProbeConstants.Now,
                    TimeSpan.FromHours(1));
                rig.Crash.Fire(
                    "plan-prepare-after-return",
                    new
                    {
                        succeeded = prepared.Succeeded,
                        refusal = prepared.Refusal?.Code,
                        handle = prepared.Value?.Value,
                    });
                var preparedPlan = prepared.Value;
                if (!prepared.Succeeded || preparedPlan is null)
                {
                    return new PrepareOutcome(
                        null,
                        prepared.Refusal
                        ?? new SandboxBrokerRefusal(
                            SandboxBrokerRefusalReason.ApprovalChanged,
                            "plan preparation failed"));
                }

                handoff.PlanHandle = preparedPlan.Value;
                handoff.Save(options.HandoffPath);
            }
        }

        var handle = handoff.PlanHandle;
        if (handle is null)
            throw new InvalidDataException("Plan handle is missing after preparation.");

        planSnapshot = rig.ApprovalStore.Read();
        if (!planSnapshot.Plans.TryGetValue(handle, out var plan))
            throw new InvalidDataException($"Plan '{handle}' is missing from the durable approval store.");

        if (plan.State == SandboxPlanState.Prepared)
        {
            rig.Crash.Phase = "plan-freeze";
            var frozen = rig.Broker.FreezePlan(
                new SandboxPlanHandle(handle),
                invocation,
                handoff.PlanDigest,
                ProbeConstants.Now);
            rig.Crash.Fire(
                "plan-freeze-after-return",
                new
                {
                    succeeded = frozen.Succeeded,
                    refusal = frozen.Refusal?.Code,
                    handle = frozen.Value?.Handle,
                });
            if (!frozen.Succeeded)
            {
                return new PrepareOutcome(
                    null,
                    frozen.Refusal
                    ?? new SandboxBrokerRefusal(
                        SandboxBrokerRefusalReason.ApprovalChanged,
                        "plan freeze failed"));
            }

            planSnapshot = rig.ApprovalStore.Read();
            if (!planSnapshot.Plans.TryGetValue(handle, out plan))
                throw new InvalidDataException($"Frozen plan '{handle}' disappeared from the approval store.");
        }

        if (plan.State == SandboxPlanState.Frozen)
        {
            var existing = planSnapshot.Approvals
                .Where(pair =>
                    string.Equals(pair.Value.PlanToken, handle, StringComparison.Ordinal)
                    && string.Equals(pair.Value.InvocationId, handoff.InvocationId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.SessionId, handoff.SessionId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.Principal, handoff.Principal, StringComparison.Ordinal)
                    && string.Equals(pair.Value.PlanDigest, handoff.PlanDigest, StringComparison.Ordinal)
                    && pair.Value.PolicyEpoch == invocation.PolicyEpoch)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            if (existing.Length > 1)
                throw new InvalidOperationException("More than one approval ticket is linked to the plan.");

            string? ticket = existing.Length == 1 ? existing[0].Key : null;
            if (ticket is null)
            {
                rig.Crash.Phase = "plan-approve";
                var frozenPlan = new SandboxFrozenPlan(
                    plan.Handle,
                    plan.PlanDigest,
                    plan.PolicyEpoch,
                    plan.ExpiresAt);
                var approved = rig.Broker.ApprovePlan(
                    frozenPlan,
                    invocation,
                    ProbeConstants.Now,
                    TimeSpan.FromHours(1));
                rig.Crash.Fire(
                    "plan-approve-after-return",
                    new
                    {
                        succeeded = approved.Succeeded,
                        refusal = approved.Refusal?.Code,
                        ticket = approved.Value?.Value,
                    });
                var approvedTicket = approved.Value;
                if (!approved.Succeeded || approvedTicket is null)
                {
                    return new PrepareOutcome(
                        null,
                        approved.Refusal
                        ?? new SandboxBrokerRefusal(
                            SandboxBrokerRefusalReason.ApprovalChanged,
                            "plan approval failed"));
                }

                ticket = approvedTicket.Value;
            }

            handoff.Ticket = ticket;
            handoff.Save(options.HandoffPath);
            return new PrepareOutcome(handoff, null);
        }

        if (plan.State is SandboxPlanState.Approved or SandboxPlanState.Committed)
        {
            var existing = planSnapshot.Approvals
                .Where(pair =>
                    string.Equals(pair.Value.PlanToken, handle, StringComparison.Ordinal)
                    && string.Equals(pair.Value.InvocationId, handoff.InvocationId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.SessionId, handoff.SessionId, StringComparison.Ordinal)
                    && string.Equals(pair.Value.Principal, handoff.Principal, StringComparison.Ordinal)
                    && string.Equals(pair.Value.PlanDigest, handoff.PlanDigest, StringComparison.Ordinal)
                    && pair.Value.PolicyEpoch == invocation.PolicyEpoch)
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToArray();
            if (existing.Length != 1)
            {
                throw new InvalidDataException(
                    $"Plan '{handle}' in state {plan.State} has {existing.Length} linked approval tickets.");
            }

            handoff.Ticket = existing[0].Key;
            handoff.Save(options.HandoffPath);
            return new PrepareOutcome(handoff, null);
        }

        throw new InvalidDataException($"Plan '{handle}' is in an unexpected state {plan.State}.");
    }

    private static async Task<object> ExecuteOperationCoreAsync(
        BrokerRig rig,
        Handoff handoff,
        Options options)
    {
        var ticket = handoff.Ticket;
        if (ticket is null)
            throw new InvalidDataException("Approval ticket is missing.");
        var operation = handoff.Operation;
        var step = options.Step ?? handoff.Step;
        var resource = handoff.Resource;
        var invocation = BuildInvocation(rig, handoff);
        var request = new SandboxOperationRequest(
            operation,
            step,
            handoff.InputDigest,
            handoff.PlanDigest,
            new SandboxApprovalTicket(ticket))
        {
            Resource = resource,
        };
        var authority = BuildAuthority(operation, resource);
        var handshake = new SandboxHandshake(
            handoff.ProfileId,
            1,
            new string('d', 64),
            invocation.InvocationId,
            invocation.SessionId);
        var dispatcher = new EffectDispatcher(rig, options, operation, step, ticket);
        var session = new SandboxBrokerSession(rig.Broker, invocation, handshake, dispatcher);
        rig.Crash.Phase = "operation";
        rig.Crash.Fire("operation-before-execute", new { operation, step });
        var result = await session.ExecuteAsync(
                request,
                authority,
                operation + ProbeConstants.WorkerOperationSuffix,
                ProbeConstants.Now,
                flow: PublicFlow())
            .ConfigureAwait(false);
        rig.Crash.Fire(
            "terminal-after-return",
            new { status = result.Status.ToString(), dispatched = dispatcher.Calls });
        return OperationOutput("execute-operation", result, dispatcher.Calls, rig);
    }

    private static object OperationOutput(
        string command,
        SandboxBrokerSessionResult result,
        int dispatched,
        BrokerRig rig) => new
    {
        schema = ProbeConstants.Schema,
        command,
        outcome = Outcome(result.Status),
        status = result.Status.ToString(),
        succeeded = result.Succeeded,
        value = result.Value,
        refusal = RefusalObject(result.Refusal),
        entry = EntryObject(result.Entry),
        dispatched,
        guestCode = result.GuestCode,
        guestMessage = result.GuestMessage,
        protocolError = result.ProtocolError,
        policyEpoch = rig.Broker.PolicyEpoch,
    };

    private static object PrepareRefusalOutput(
        string command,
        SandboxBrokerRefusal? refusal,
        BrokerRig rig) => new
    {
        schema = ProbeConstants.Schema,
        command,
        outcome = "prepare-refused",
        status = "Refused",
        stage = "prepare",
        succeeded = false,
        refusal = RefusalObject(refusal),
        entry = (object?)null,
        dispatched = 0,
        policyEpoch = rig.Broker.PolicyEpoch,
    };

    private static object HandoffSummary(Handoff handoff) => new
    {
        handoff.InvocationId,
        handoff.SessionId,
        handoff.Principal,
        handoff.ProfileId,
        handoff.Operation,
        handoff.Step,
        handoff.InputDigest,
        handoff.PlanDigest,
        handoff.Resource,
        handoff.DirectTicket,
        handoff.PlanHandle,
        handoff.Ticket,
        handoff.CheckpointHandle,
        handoff.ContinuationHandle,
        handoff.ChildInvocationId,
        handoff.ChildSessionId,
        handoff.CheckpointOperation,
        handoff.CheckpointResource,
    };

    private static void Recover(Options options)
    {
        var rig = CreateRig(options);
        rig.Crash.Phase = "recovery";
        rig.Crash.Fire("recovery-before");
        var recovered = rig.Broker.RecoverLedger(ProbeConstants.Now);
        rig.Crash.Fire("recovery-after", new { count = recovered.Count });
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "recover",
            outcome = "recovered",
            status = "Recovered",
            recovered = recovered.Select(entry => new
            {
                operation = entry.Operation,
                step = entry.Step,
                state = entry.State.ToString(),
                policyEpoch = entry.PolicyEpoch,
                ticketId = entry.TicketId,
                principal = entry.Principal,
                invocationId = entry.InvocationId,
                flowLabels = (int)entry.FlowLabels,
            }).ToArray(),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void SetupCheckpoint(Options options)
    {
        var rig = CreateRig(options);
        var invocation = new SandboxInvocationBinding(
            ProbeConstants.InvocationId,
            ProbeConstants.SessionId,
            ProbeConstants.Principal,
            ProbeConstants.ProfileId,
            rig.Broker.PolicyEpoch);
        rig.Crash.Phase = "setup-checkpoint";
        AdmitFlow(rig.Broker, invocation.SessionId, SandboxFlowLabels.Private);
        var resource = rig.Broker.IssueResource(
            invocation,
            BuildAuthority(ProbeConstants.CheckpointOperation, ProbeConstants.Resource),
            new SandboxResourceRequest(
                ProbeConstants.CheckpointOperation,
                ProbeConstants.Resource,
                "read",
                MaxUses: 2,
                ExpiresAt: ProbeConstants.Now.AddMinutes(30))
            {
                FlowLabels = SandboxFlowLabels.Private,
            },
            ProbeConstants.Now);
        var resourceHandle = resource.Value;
        if (!resource.Succeeded || resourceHandle is null)
        {
            ProbeJson.Write(new
            {
                schema = ProbeConstants.Schema,
                command = "setup-checkpoint",
                outcome = "refused",
                status = "Refused",
                stage = "resource",
                refusal = RefusalObject(resource.Refusal),
                policyEpoch = rig.Broker.PolicyEpoch,
            });
            return;
        }

        rig.Crash.Phase = "checkpoint-record";
        var checkpoint = rig.Broker.RecordCheckpoint(
            invocation,
            new SandboxCheckpointRequest(
                ProbeConstants.CheckpointOperation,
                resourceHandle,
                1,
                new string('c', 64),
                128,
                SandboxFlowLabels.Private,
                ProbeConstants.Now.AddMinutes(10)),
            ProbeConstants.Now);
        rig.Crash.Fire(
            "checkpoint-record-after-return",
            new { succeeded = checkpoint.Succeeded, refusal = checkpoint.Refusal?.Code });
        var checkpointHandle = checkpoint.Value;
        if (!checkpoint.Succeeded || checkpointHandle is null)
        {
            ProbeJson.Write(new
            {
                schema = ProbeConstants.Schema,
                command = "setup-checkpoint",
                outcome = "refused",
                status = "Refused",
                stage = "checkpoint",
                refusal = RefusalObject(checkpoint.Refusal),
                policyEpoch = rig.Broker.PolicyEpoch,
            });
            return;
        }

        AdmitFlow(rig.Broker, ProbeConstants.ChildSessionId, SandboxFlowLabels.Private);
        var handoff = new Handoff
        {
            InvocationId = ProbeConstants.InvocationId,
            SessionId = ProbeConstants.SessionId,
            Principal = ProbeConstants.Principal,
            ProfileId = ProbeConstants.ProfileId,
            Operation = ProbeConstants.CheckpointOperation,
            Step = "step-1",
            CheckpointHandle = checkpointHandle.Value,
            ChildInvocationId = ProbeConstants.ChildInvocationId,
            ChildSessionId = ProbeConstants.ChildSessionId,
            CheckpointOperation = ProbeConstants.CheckpointOperation,
            CheckpointResource = ProbeConstants.Resource,
        };

        if (options.WithContinuation)
        {
            var child = new SandboxInvocationBinding(
                ProbeConstants.ChildInvocationId,
                ProbeConstants.ChildSessionId,
                ProbeConstants.Principal,
                ProbeConstants.ProfileId,
                rig.Broker.PolicyEpoch);
            rig.Crash.Phase = "continuation-issue";
            var continuation = rig.Broker.IssueContinuation(
                checkpointHandle,
                child,
                BuildAuthority(ProbeConstants.CheckpointOperation, ProbeConstants.Resource),
                new SandboxContinuationRequest(ProbeConstants.Now.AddMinutes(5)),
                ProbeConstants.Now.AddSeconds(1));
            rig.Crash.Fire(
                "continuation-issue-after-return",
                new
                {
                    succeeded = continuation.Succeeded,
                    refusal = continuation.Refusal?.Code,
                    continuation = continuation.Value?.Value,
                });
            var continuationHandle = continuation.Value;
            if (!continuation.Succeeded || continuationHandle is null)
            {
                ProbeJson.Write(new
                {
                    schema = ProbeConstants.Schema,
                    command = "setup-checkpoint",
                    outcome = "refused",
                    status = "Refused",
                    stage = "continuation",
                    refusal = RefusalObject(continuation.Refusal),
                    policyEpoch = rig.Broker.PolicyEpoch,
                });
                return;
            }

            handoff.ContinuationHandle = continuationHandle.Value;
        }

        handoff.Save(options.HandoffPath);
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "setup-checkpoint",
            outcome = "prepared",
            status = "Prepared",
            checkpoint = handoff.CheckpointHandle,
            continuation = handoff.ContinuationHandle,
            resource = resourceHandle.Value,
            handoff = HandoffSummary(handoff),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void IssueContinuation(Options options)
    {
        var rig = CreateRig(options);
        var handoff = Handoff.Load(options.HandoffPath);
        var checkpointHandle = handoff.CheckpointHandle;
        if (checkpointHandle is null)
            throw new InvalidDataException("Handoff does not contain a checkpoint handle.");
        var child = new SandboxInvocationBinding(
            handoff.ChildInvocationId ?? ProbeConstants.ChildInvocationId,
            handoff.ChildSessionId ?? ProbeConstants.ChildSessionId,
            handoff.Principal,
            handoff.ProfileId,
            rig.Broker.PolicyEpoch);
        rig.Crash.Phase = "continuation-issue";
        rig.Crash.Fire("continuation-issue-before");
        var result = rig.Broker.IssueContinuation(
            new SandboxCheckpointHandle(checkpointHandle),
            child,
            BuildAuthority(
                handoff.CheckpointOperation ?? ProbeConstants.CheckpointOperation,
                handoff.CheckpointResource ?? ProbeConstants.Resource),
            new SandboxContinuationRequest(ProbeConstants.Now.AddMinutes(5)),
            ProbeConstants.Now.AddSeconds(1));
        rig.Crash.Fire(
            "continuation-issue-after",
            new { succeeded = result.Succeeded, refusal = result.Refusal?.Code });
        if (result.Succeeded && result.Value is { } issuedContinuation)
        {
            handoff.ContinuationHandle = issuedContinuation.Value;
            handoff.Save(options.HandoffPath);
        }

        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "issue-continuation",
            outcome = result.Succeeded ? "issued" : "refused",
            status = result.Succeeded ? "Issued" : "Refused",
            succeeded = result.Succeeded,
            continuation = result.Value?.Value,
            refusal = RefusalObject(result.Refusal),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void ConsumeContinuation(Options options)
    {
        var rig = CreateRig(options);
        var handoff = Handoff.Load(options.HandoffPath);
        var handle = options.ContinuationOverride ?? handoff.ContinuationHandle;
        if (handle is null)
            throw new InvalidDataException("Continuation handle is missing.");
        var child = new SandboxInvocationBinding(
            handoff.ChildInvocationId ?? ProbeConstants.ChildInvocationId,
            handoff.ChildSessionId ?? ProbeConstants.ChildSessionId,
            handoff.Principal,
            handoff.ProfileId,
            rig.Broker.PolicyEpoch);
        rig.Crash.Phase = "continuation-consume";
        rig.Crash.Fire("continuation-consume-before");
        var result = rig.Broker.ConsumeContinuation(
            new SandboxContinuationHandle(handle),
            child,
            BuildAuthority(
                handoff.CheckpointOperation ?? ProbeConstants.CheckpointOperation,
                handoff.CheckpointResource ?? ProbeConstants.Resource),
            ProbeConstants.Now.AddSeconds(2));
        rig.Crash.Fire(
            "continuation-consume-after",
            new { succeeded = result.Succeeded, refusal = result.Refusal?.Code });
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "consume-continuation",
            outcome = result.Succeeded ? "consumed" : "refused",
            status = result.Succeeded ? "Consumed" : "Refused",
            succeeded = result.Succeeded,
            resumed = result.Value is { } resumedCheckpoint
                ? new
                {
                    operation = resumedCheckpoint.Operation,
                    sourceIdentity = resumedCheckpoint.SourceIdentity,
                    sequence = resumedCheckpoint.Sequence,
                    contentDigest = resumedCheckpoint.ContentDigest,
                    payloadBytes = resumedCheckpoint.PayloadBytes,
                    flowLabels = (int)resumedCheckpoint.FlowLabels,
                    expiresAt = FormatTimestamp(resumedCheckpoint.ExpiresAt),
                }
                : null,
            refusal = RefusalObject(result.Refusal),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void RevokeContinuation(Options options)
    {
        var rig = CreateRig(options);
        var handoff = Handoff.Load(options.HandoffPath);
        var handle = options.ContinuationOverride ?? handoff.ContinuationHandle;
        if (handle is null)
            throw new InvalidDataException("Continuation handle is missing.");
        rig.Crash.Phase = "continuation-revoke";
        var revoked = rig.Broker.RevokeContinuation(new SandboxContinuationHandle(handle));
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "revoke-continuation",
            outcome = revoked ? "revoked" : "missing",
            status = revoked ? "Revoked" : "Missing",
            revoked,
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void ApplyRevocation(Options options)
    {
        var rig = CreateRig(options);
        var revocations = CreateRevocations(rig, options);
        var coordinator = new SandboxBrokerRevocationCoordinator(rig.Broker, revocations);
        var metadata = new SandboxRevocationMetadata(
            options.Domain,
            options.Sequence,
            options.Digest,
            ProbeConstants.Now,
            ProbeConstants.Now.AddHours(1),
            options.Revoked.ToArray());
        rig.Crash.Phase = "revocation";
        rig.Crash.Fire(
            "revocation-before",
            new { domain = options.Domain, sequence = options.Sequence, digest = options.Digest });
        var result = coordinator.ApplyRevocation(metadata, ProbeConstants.Now);
        rig.Crash.Fire(
            "revocation-after",
            new
            {
                succeeded = result.Succeeded,
                outcome = result.Outcome?.ToString(),
                refusal = result.Refusal?.Code,
            });
        var watermark = result.Watermark;
        var durableEpoch = new SandboxFilePolicyEpochStore(rig.EpochPath).Read();
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "apply-revocation",
            outcome = result.Succeeded ? "accepted" : "refused",
            status = result.Succeeded ? "Accepted" : "Refused",
            succeeded = result.Succeeded,
            acceptOutcome = result.Outcome?.ToString(),
            refusal = RevocationRefusalObject(result.Refusal),
            watermark = watermark is { } acceptedWatermark
                ? new
                {
                    domain = acceptedWatermark.Domain,
                    sequence = acceptedWatermark.Sequence,
                    digest = acceptedWatermark.Digest,
                    issuedAt = FormatTimestamp(acceptedWatermark.IssuedAt),
                    expiresAt = FormatTimestamp(acceptedWatermark.ExpiresAt),
                    revoked = acceptedWatermark.Revoked.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                    deploymentDeadline = acceptedWatermark.DeploymentDeadline is { } deadline
                        ? FormatTimestamp(deadline)
                        : null,
                }
                : null,
            policyEpoch = rig.Broker.PolicyEpoch,
            durableEpoch,
        });
    }

    private static void RevocationGate(Options options)
    {
        var rig = CreateRig(options);
        var revocations = CreateRevocations(rig, options);
        var coordinator = new SandboxBrokerRevocationCoordinator(rig.Broker, revocations);
        var module = string.IsNullOrEmpty(options.Module) ? null : options.Module;
        var gate = coordinator.AcquireDispatch(
            new[] { options.Domain },
            module,
            ProbeConstants.Now.AddSeconds(1));
        if (gate.Succeeded)
            gate.Scope!.Dispose();
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "revocation-gate",
            outcome = gate.Succeeded ? "allowed" : "refused",
            status = gate.Succeeded ? "Allowed" : "Refused",
            allowed = gate.Succeeded,
            refusal = RevocationRefusalObject(gate.Refusal),
            policyEpoch = rig.Broker.PolicyEpoch,
        });
    }

    private static void AdvanceEpoch(Options options)
    {
        var rig = CreateRig(options);
        rig.Crash.Phase = "epoch-advance";
        rig.Crash.Fire("epoch-advance-before");
        var epochs = new List<long>();
        for (var index = 0; index < options.Count; index++)
            epochs.Add(rig.Broker.AdvancePolicyEpoch());
        rig.Crash.Fire("epoch-advance-after", new { epochs = epochs.ToArray() });
        var durableEpoch = new SandboxFilePolicyEpochStore(rig.EpochPath).Read();
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "advance-epoch",
            outcome = "advanced",
            status = "Advanced",
            epochs = epochs.ToArray(),
            finalEpoch = rig.Broker.PolicyEpoch,
            durableEpoch,
        });
    }

    private static SandboxRevocationState CreateRevocations(BrokerRig rig, Options options)
    {
        var known = new HashSet<string>(options.KnownDomains, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(options.Domain))
            known.Add(options.Domain);
        return new SandboxRevocationState(
            Path.Combine(rig.StateRoot, "revocations"),
            known.ToArray(),
            TimeSpan.FromSeconds(5));
    }

    private static void AdmitFlow(
        SandboxBroker broker,
        string sessionId,
        SandboxFlowLabels labels)
    {
        var isPrivate = labels == SandboxFlowLabels.Private;
        var decision = broker.BeginFlowCall(
            sessionId,
            new SandboxFlowRequest(
                labels,
                labels,
                isPrivate ? SandboxFlowMode.PrivateOffline : SandboxFlowMode.Pure,
                SandboxFlowSink.HostView));
        if (!decision.Allowed)
            throw new InvalidOperationException(decision.Detail ?? "flow admission refused");
        broker.EndFlowCall(sessionId);
    }

    private static SandboxInvocationBinding BuildInvocation(BrokerRig rig, Handoff handoff) => new(
        handoff.InvocationId,
        handoff.SessionId,
        handoff.Principal,
        handoff.ProfileId,
        rig.Broker.PolicyEpoch);

    private static SandboxAuthorityLayers BuildAuthority(string operation, string resource)
    {
        var scope = SandboxScope.Allowed(
            new[] { operation },
            new[] { resource },
            maxCalls: 16,
            expiresAt: ProbeConstants.Now.AddMinutes(15));
        return new SandboxAuthorityLayers(scope, scope, scope, scope);
    }

    private static SandboxFlowRequest PublicFlow() => new(
        SandboxFlowLabels.Public,
        SandboxFlowLabels.Public,
        SandboxFlowMode.Pure,
        SandboxFlowSink.HostView);

    private static object? RefusalObject(SandboxBrokerRefusal? refusal) =>
        refusal is null
            ? null
            : new
            {
                code = refusal.Code,
                reason = refusal.Reason.ToString(),
                detail = refusal.Detail,
            };

    private static object? RevocationRefusalObject(SandboxRevocationRefusal? refusal) =>
        refusal is null
            ? null
            : new
            {
                code = refusal.Code,
                reason = refusal.Reason.ToString(),
                detail = refusal.Detail,
            };

    private static object? EntryObject(SandboxLedgerEntry? entry) =>
        entry is null
            ? null
            : new
            {
                operation = entry.Operation,
                step = entry.Step,
                inputDigest = entry.InputDigest,
                planDigest = entry.PlanDigest,
                ticketId = entry.TicketId,
                principal = entry.Principal,
                invocationId = entry.InvocationId,
                policyEpoch = entry.PolicyEpoch,
                state = entry.State.ToString(),
                flowLabels = (int)entry.FlowLabels,
            };

    private static string Outcome(SandboxBrokerSessionStatus status) => status switch
    {
        SandboxBrokerSessionStatus.Completed => "completed",
        SandboxBrokerSessionStatus.ExistingSuccess => "existing-success",
        SandboxBrokerSessionStatus.ExistingInFlight => "existing-in-flight",
        SandboxBrokerSessionStatus.ExistingIndeterminate => "existing-indeterminate",
        SandboxBrokerSessionStatus.Refused => "refused",
        SandboxBrokerSessionStatus.Failed => "failed",
        SandboxBrokerSessionStatus.Cancelled => "cancelled",
        SandboxBrokerSessionStatus.Indeterminate => "indeterminate",
        _ => "unknown",
    };

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private sealed class EffectDispatcher : ISandboxWorkerDispatcher
    {
        private readonly BrokerRig _rig;
        private readonly Options _options;
        private readonly string _operation;
        private readonly string _step;
        private readonly string _ticketId;
        private int _calls;

        internal EffectDispatcher(
            BrokerRig rig,
            Options options,
            string operation,
            string step,
            string ticketId)
        {
            _rig = rig;
            _options = options;
            _operation = operation;
            _step = step;
            _ticketId = ticketId;
        }

        internal int Calls => Volatile.Read(ref _calls);

        public Task<SandboxWorkerDispatchResult> InvokeAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return RunAsync(request, ct);
        }

        private async Task<SandboxWorkerDispatchResult> RunAsync(
            SandboxWorkerDispatchRequest request,
            CancellationToken ct)
        {
            // Let the synchronous claim callback return and the broker persist the consumed
            // approval snapshot before the guest-side effect occurs.
            await Task.Yield();
            var approvalDeadline = Environment.TickCount64 + 5_000L;
            while (!ApprovalConsumed())
            {
                if (Environment.TickCount64 >= approvalDeadline)
                {
                    throw new TimeoutException(
                        "approval consumption was not durable before dispatch effect");
                }

                await Task.Delay(5, ct).ConfigureAwait(false);
            }

            _rig.Crash.Fire(
                "effect-before",
                new { operation = _operation, step = _step, invocationId = request.InvocationId });
            WriteEffect(request);
            _rig.Crash.Fire("effect-after", new { operation = _operation, step = _step });
            if (!string.IsNullOrEmpty(_options.EffectGateReady))
            {
                CrashController.AtomicWriteText(
                    _options.EffectGateReady,
                    JsonSerializer.Serialize(
                        new
                        {
                            operation = _operation,
                            step = _step,
                            invocationId = request.InvocationId,
                        },
                        ProbeJson.Compact));
            }

            if (!string.IsNullOrEmpty(_options.DispatchReleaseFile))
            {
                var deadline = Environment.TickCount64 + 30_000L;
                while (!File.Exists(_options.DispatchReleaseFile))
                {
                    if (Environment.TickCount64 >= deadline)
                        throw new TimeoutException("Dispatch release file was not created in time.");
                    await Task.Delay(10, ct).ConfigureAwait(false);
                }
            }

            if (_options.DispatchDelayMs > 0)
                await Task.Delay(_options.DispatchDelayMs, ct).ConfigureAwait(false);
            return SandboxWorkerDispatchResult.Success("effect-ok");
        }

        private bool ApprovalConsumed()
        {
            try
            {
                var snapshot = _rig.ApprovalStore.Read();
                return snapshot.Approvals.TryGetValue(_ticketId, out var approval)
                    && approval.Consumed;
            }
            catch (Exception exception) when (exception is IOException
                or InvalidDataException
                or JsonException)
            {
                return false;
            }
        }

        private void WriteEffect(SandboxWorkerDispatchRequest request)
        {
            var effects = Path.Combine(_rig.StateRoot, "effects");
            Directory.CreateDirectory(effects);
            var content = JsonSerializer.Serialize(
                new
                {
                    schema = ProbeConstants.EffectSchema,
                    operation = _operation,
                    step = _step,
                    invocationId = request.InvocationId,
                    sessionId = request.SessionId,
                    value = "effect-ok",
                },
                ProbeJson.Compact);
            var name = $"effect-{Sanitize(_operation)}-{Sanitize(_step)}-{Environment.ProcessId}-{Guid.NewGuid():n}.json";
            CrashController.AtomicWrite(
                Path.Combine(effects, name),
                Encoding.UTF8.GetBytes(content));
        }

        private static string Sanitize(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                builder.Append(character is >= 'a' and <= 'z'
                    or >= 'A' and <= 'Z'
                    or >= '0' and <= '9'
                    or '-'
                    or '_'
                    or '.'
                    ? character
                    : '_');
            }

            var result = builder.ToString();
            if (result.Length == 0)
                return "x";
            return result.Length <= 48 ? result : result[..48];
        }
    }

    private static void Inspect(Options options)
    {
        var stateRoot = Path.GetFullPath(options.StateRoot);
        var state = InspectState(stateRoot, options);
        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "inspect",
            outcome = "inspected",
            state,
        });
    }

    private static Dictionary<string, object> InspectState(string stateRoot, Options options)
    {
        var ledgerPath = Path.Combine(stateRoot, "ledger.json");
        var journalPath = Path.Combine(stateRoot, "journal.jsonl");
        var epochPath = Path.Combine(stateRoot, "policy-epoch.json");
        var approvalPath = Path.Combine(stateRoot, "approvals.json");
        var checkpointPath = Path.Combine(stateRoot, "checkpoints.json");
        var state = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["epoch"] = new SandboxFilePolicyEpochStore(epochPath).Read(),
            ["ledger"] = InspectLedger(ledgerPath),
            ["journal"] = InspectJournal(journalPath),
            ["approvals"] = InspectApprovals(approvalPath),
            ["checkpoints"] = InspectCheckpoints(checkpointPath),
            ["revocations"] = InspectRevocations(stateRoot, options),
            ["effects"] = InspectEffects(Path.Combine(stateRoot, "effects")),
        };
        return state;
    }

    private static object InspectLedger(string path)
    {
        var entries = new List<object>();
        var bindings = new List<object>();
        if (File.Exists(path))
        {
            _ = new SandboxFileOperationLedger(path);
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = document.RootElement;
            foreach (var element in root.GetProperty("entries").EnumerateArray())
            {
                entries.Add(new
                {
                    operation = element.GetProperty("operation").GetString() ?? string.Empty,
                    step = element.GetProperty("step").GetString() ?? string.Empty,
                    inputDigest = element.GetProperty("inputDigest").GetString() ?? string.Empty,
                    planDigest = element.GetProperty("planDigest").GetString() ?? string.Empty,
                    ticketId = element.GetProperty("ticketId").GetString() ?? string.Empty,
                    principal = element.GetProperty("principal").GetString() ?? string.Empty,
                    invocationId = element.GetProperty("invocationId").GetString() ?? string.Empty,
                    policyEpoch = element.GetProperty("policyEpoch").GetInt64(),
                    state = element.GetProperty("state").GetString() switch
                    {
                        "intent" => SandboxLedgerState.Intent.ToString(),
                        "success" => SandboxLedgerState.Success.ToString(),
                        "indeterminate" => SandboxLedgerState.Indeterminate.ToString(),
                        var other => other ?? string.Empty,
                    },
                    flowLabels = element.GetProperty("flowLabels").GetInt32(),
                });
            }

            foreach (var element in root.GetProperty("bindings").EnumerateArray())
            {
                bindings.Add(new
                {
                    operation = element.GetProperty("operation").GetString() ?? string.Empty,
                    principal = element.GetProperty("principal").GetString() ?? string.Empty,
                    inputDigest = element.GetProperty("inputDigest").GetString() ?? string.Empty,
                    planDigest = element.GetProperty("planDigest").GetString() ?? string.Empty,
                    invocationId = element.GetProperty("invocationId").GetString() ?? string.Empty,
                });
            }
        }

        return new
        {
            entries = entries
                .OrderBy(item => JsonSerializer.Serialize(item, ProbeJson.Compact), StringComparer.Ordinal)
                .ToArray(),
            bindings = bindings
                .OrderBy(item => JsonSerializer.Serialize(item, ProbeJson.Compact), StringComparer.Ordinal)
                .ToArray(),
        };
    }

    private static object[] InspectJournal(string path)
    {
        var records = new SandboxFileOperationJournal(path).ReadAll();
        return records.Select(record => (object)new
        {
            kind = record.Kind.ToString(),
            at = FormatTimestamp(record.At),
            policyEpoch = record.PolicyEpoch,
            entry = new
            {
                operation = record.Entry.Operation,
                step = record.Entry.Step,
                inputDigest = record.Entry.InputDigest,
                planDigest = record.Entry.PlanDigest,
                ticketId = record.Entry.TicketId,
                principal = record.Entry.Principal,
                invocationId = record.Entry.InvocationId,
                policyEpoch = record.Entry.PolicyEpoch,
                state = record.Entry.State.ToString(),
                flowLabels = (int)record.Entry.FlowLabels,
            },
        }).ToArray();
    }

    private static object InspectApprovals(string path)
    {
        var snapshot = new SandboxFileApprovalStore(path).Read();
        return new
        {
            resources = snapshot.Resources
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    handle = pair.Key,
                    operation = pair.Value.Operation,
                    objectIdentity = pair.Value.ObjectIdentity,
                    accessMode = pair.Value.AccessMode,
                    invocationId = pair.Value.InvocationId,
                    sessionId = pair.Value.SessionId,
                    principal = pair.Value.Principal,
                    policyEpoch = pair.Value.PolicyEpoch,
                    maxUses = pair.Value.MaxUses,
                    usageCount = pair.Value.UsageCount,
                    expiresAt = pair.Value.ExpiresAt is { } expiresAt
                        ? FormatTimestamp(expiresAt)
                        : null,
                    flowLabels = (int)pair.Value.FlowLabels,
                })
                .ToArray(),
            approvals = snapshot.Approvals
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    ticket = pair.Key,
                    invocationId = pair.Value.InvocationId,
                    sessionId = pair.Value.SessionId,
                    principal = pair.Value.Principal,
                    planDigest = pair.Value.PlanDigest,
                    policyEpoch = pair.Value.PolicyEpoch,
                    expiresAt = FormatTimestamp(pair.Value.ExpiresAt),
                    planToken = pair.Value.PlanToken,
                    consumed = pair.Value.Consumed,
                })
                .ToArray(),
            plans = snapshot.Plans
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    handle = pair.Key,
                    invocationId = pair.Value.InvocationId,
                    sessionId = pair.Value.SessionId,
                    principal = pair.Value.Principal,
                    planDigest = pair.Value.PlanDigest,
                    policyEpoch = pair.Value.PolicyEpoch,
                    expiresAt = FormatTimestamp(pair.Value.ExpiresAt),
                    state = pair.Value.State.ToString(),
                })
                .ToArray(),
            delegations = snapshot.Delegations
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    handle = pair.Key,
                    parentInvocationId = pair.Value.ParentInvocationId,
                    childInvocationId = pair.Value.ChildInvocationId,
                    operation = pair.Value.Operation,
                    resource = pair.Value.Resource,
                    maxCalls = pair.Value.MaxCalls,
                    usedCalls = pair.Value.UsedCalls,
                    expiresAt = FormatTimestamp(pair.Value.ExpiresAt),
                    policyEpoch = pair.Value.PolicyEpoch,
                    revoked = pair.Value.Revoked,
                })
                .ToArray(),
            flowSessions = snapshot.FlowSessions
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    sessionId = pair.Key,
                    labels = (int)pair.Value.Labels,
                })
                .ToArray(),
        };
    }

    private static object InspectCheckpoints(string path)
    {
        var snapshot = new SandboxFileCheckpointStore(path).Read();
        return new
        {
            checkpoints = snapshot.Checkpoints
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    handle = pair.Key,
                    invocationId = pair.Value.InvocationId,
                    sessionId = pair.Value.SessionId,
                    principal = pair.Value.Principal,
                    profileId = pair.Value.ProfileId,
                    operation = pair.Value.Operation,
                    sourceIdentity = pair.Value.SourceIdentity,
                    sequence = pair.Value.Sequence,
                    contentDigest = pair.Value.ContentDigest,
                    payloadBytes = pair.Value.PayloadBytes,
                    flowLabels = (int)pair.Value.FlowLabels,
                    policyEpoch = pair.Value.PolicyEpoch,
                    recordedAt = FormatTimestamp(pair.Value.RecordedAt),
                    expiresAt = FormatTimestamp(pair.Value.ExpiresAt),
                })
                .ToArray(),
            continuations = snapshot.Continuations
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => (object)new
                {
                    handle = pair.Key,
                    checkpointHandle = pair.Value.CheckpointHandle,
                    invocationId = pair.Value.InvocationId,
                    sessionId = pair.Value.SessionId,
                    principal = pair.Value.Principal,
                    profileId = pair.Value.ProfileId,
                    operation = pair.Value.Operation,
                    sourceIdentity = pair.Value.SourceIdentity,
                    flowLabels = (int)pair.Value.FlowLabels,
                    policyEpoch = pair.Value.PolicyEpoch,
                    createdAt = FormatTimestamp(pair.Value.CreatedAt),
                    expiresAt = FormatTimestamp(pair.Value.ExpiresAt),
                    consumed = pair.Value.Consumed,
                    revoked = pair.Value.Revoked,
                })
                .ToArray(),
        };
    }

    private static object[] InspectRevocations(string stateRoot, Options options)
    {
        var known = new HashSet<string>(options.KnownDomains, StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(options.Domain))
            known.Add(options.Domain);
        var revocations = new SandboxRevocationState(
            Path.Combine(stateRoot, "revocations"),
            known.ToArray(),
            TimeSpan.FromSeconds(5));
        var results = new List<object>();
        foreach (var domain in known.OrderBy(item => item, StringComparer.Ordinal))
        {
            var read = revocations.Read(domain);
            if (read.Succeeded && read.Watermark is { } watermark)
            {
                results.Add(new
                {
                    domain,
                    present = true,
                    sequence = watermark.Sequence,
                    digest = watermark.Digest,
                    issuedAt = FormatTimestamp(watermark.IssuedAt),
                    expiresAt = FormatTimestamp(watermark.ExpiresAt),
                    revoked = watermark.Revoked.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
                    deploymentDeadline = watermark.DeploymentDeadline is { } deadline
                        ? FormatTimestamp(deadline)
                        : null,
                    refusal = (object?)null,
                });
            }
            else
            {
                results.Add(new
                {
                    domain,
                    present = false,
                    sequence = 0L,
                    digest = string.Empty,
                    issuedAt = string.Empty,
                    expiresAt = string.Empty,
                    revoked = Array.Empty<string>(),
                    deploymentDeadline = (string?)null,
                    refusal = RevocationRefusalObject(read.Refusal),
                });
            }
        }

        return results.ToArray();
    }

    private static object[] InspectEffects(string effectsPath)
    {
        if (!Directory.Exists(effectsPath))
            return [];
        var grouped = new Dictionary<(string Operation, string Step), List<string>>();
        foreach (var file in Directory.EnumerateFiles(effectsPath, "*.json").OrderBy(
                     item => item,
                     StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = document.RootElement;
            var operation = root.TryGetProperty("operation", out var operationElement)
                && operationElement.ValueKind == JsonValueKind.String
                ? operationElement.GetString() ?? string.Empty
                : string.Empty;
            var step = root.TryGetProperty("step", out var stepElement)
                && stepElement.ValueKind == JsonValueKind.String
                ? stepElement.GetString() ?? string.Empty
                : string.Empty;
            var value = root.TryGetProperty("value", out var valueElement)
                && valueElement.ValueKind == JsonValueKind.String
                ? valueElement.GetString() ?? string.Empty
                : string.Empty;
            if (!grouped.TryGetValue((operation, step), out var values))
            {
                values = new List<string>();
                grouped[(operation, step)] = values;
            }

            values.Add(value);
        }

        return grouped
            .OrderBy(pair => pair.Key.Operation, StringComparer.Ordinal)
            .ThenBy(pair => pair.Key.Step, StringComparer.Ordinal)
            .Select(pair => (object)new
            {
                operation = pair.Key.Operation,
                step = pair.Key.Step,
                count = pair.Value.Count,
                values = pair.Value.OrderBy(item => item, StringComparer.Ordinal).ToArray(),
            })
            .ToArray();
    }

    private static void OpenCheck(Options options)
    {
        var stateRoot = Path.GetFullPath(options.StateRoot);
        var ledgerPath = Path.Combine(stateRoot, "ledger.json");
        var journalPath = Path.Combine(stateRoot, "journal.jsonl");
        var epochPath = Path.Combine(stateRoot, "policy-epoch.json");
        var approvalPath = Path.Combine(stateRoot, "approvals.json");
        var checkpointPath = Path.Combine(stateRoot, "checkpoints.json");
        var checks = new Dictionary<string, object>(StringComparer.Ordinal);
        var allOk = true;

        void RunStore(string name, Func<object?> probe)
        {
            try
            {
                var value = probe();
                checks[name] = new { ok = true, value };
            }
            catch (StoreRejectedException exception)
            {
                allOk = false;
                checks[name] = new
                {
                    ok = false,
                    error = "Refused",
                    refusal = exception.Code,
                    detail = exception.Message,
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                allOk = false;
                checks[name] = new
                {
                    ok = false,
                    error = exception is JsonException
                        ? "JsonException"
                        : exception.GetType().Name,
                    detail = exception.Message,
                };
            }
        }

        RunStore("ledger", () =>
        {
            _ = new SandboxFileOperationLedger(ledgerPath);
            return "opened";
        });
        RunStore("journal", () =>
        {
            _ = new SandboxFileOperationJournal(journalPath).ReadAll();
            return "opened";
        });
        RunStore("epoch", () => new SandboxFilePolicyEpochStore(epochPath).Read());
        RunStore("approvals", () =>
        {
            var snapshot = new SandboxFileApprovalStore(approvalPath).Read();
            return new
            {
                resources = snapshot.Resources.Count,
                approvals = snapshot.Approvals.Count,
                plans = snapshot.Plans.Count,
                delegations = snapshot.Delegations.Count,
                flowSessions = snapshot.FlowSessions.Count,
            };
        });
        RunStore("checkpoints", () =>
        {
            var snapshot = new SandboxFileCheckpointStore(checkpointPath).Read();
            return new
            {
                checkpoints = snapshot.Checkpoints.Count,
                continuations = snapshot.Continuations.Count,
            };
        });
        RunStore("revocations", () =>
        {
            var known = new HashSet<string>(options.KnownDomains, StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(options.Domain))
                known.Add(options.Domain);
            var revocations = new SandboxRevocationState(
                Path.Combine(stateRoot, "revocations"),
                known.ToArray(),
                TimeSpan.FromSeconds(2));
            var module = string.IsNullOrEmpty(options.Module) ? null : options.Module;
            var check = revocations.Check(options.Domain, module, ProbeConstants.Now.AddSeconds(1));
            if (check.Succeeded)
                return new { allowed = true, refusal = (string?)null };
            var code = check.Refusal?.Code ?? SandboxRefusalCodes.RevocationInvalid;
            if (string.Equals(code, SandboxRefusalCodes.RevocationMissing, StringComparison.Ordinal))
                return new { allowed = false, refusal = code };
            throw new StoreRejectedException(
                code,
                check.Refusal?.Detail ?? "revocation state was rejected");
        });
        RunStore("broker", () =>
        {
            var broker = new SandboxBroker(
                ledger: new SandboxFileOperationLedger(ledgerPath),
                journal: new SandboxFileOperationJournal(journalPath),
                policyEpochStore: new SandboxFilePolicyEpochStore(epochPath),
                approvalStore: new SandboxFileApprovalStore(approvalPath),
                checkpointStore: new SandboxFileCheckpointStore(checkpointPath));
            return new { policyEpoch = broker.PolicyEpoch };
        });

        ProbeJson.Write(new
        {
            schema = ProbeConstants.Schema,
            command = "open-check",
            outcome = allOk ? "opened" : "refused",
            checks,
        });
    }
}
