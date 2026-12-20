using System.Collections.Immutable;

namespace Re.Host.Sandbox;

/// <summary>Host-owned authority skeleton for one profile. It computes effective scope by
/// intersection, issues opaque invocation-scoped resource handles, binds single-use approval
/// tickets to a plan digest and invocation, tracks the shared policy epoch and fences effects
/// through the operation ledger and journal hooks. Nothing executes guest code here.</summary>
internal sealed class SandboxBroker
{
    private readonly object _gate = new();
    private readonly ISandboxOperationLedger _ledger;
    private readonly ISandboxOperationJournal? _journal;
    private readonly Func<int, string>? _tokenGenerator;
    private readonly ISandboxPolicyEpochStore? _policyEpochStore;
    private readonly ISandboxApprovalStore? _approvalStore;
    private readonly ISandboxCheckpointStore? _checkpointStore;
    private readonly Dictionary<string, ResourceRecord> _resources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ApprovalRecord> _approvals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlanRecord> _plans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SandboxDelegationRecord> _delegations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SandboxStoredFlowSession> _flowSessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SandboxStoredCheckpoint> _checkpoints = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SandboxStoredContinuation> _continuations = new(StringComparer.Ordinal);
    private readonly HashSet<string> _activeFlowSessions = new(StringComparer.Ordinal);
    private bool _approvalsChanged;
    private bool _checkpointsChanged;
    private long _policyEpoch;

    internal SandboxBroker(
        ISandboxOperationLedger? ledger = null,
        ISandboxOperationJournal? journal = null,
        Func<int, string>? tokenGenerator = null,
        ISandboxPolicyEpochStore? policyEpochStore = null,
        ISandboxApprovalStore? approvalStore = null,
        ISandboxCheckpointStore? checkpointStore = null)
    {
        _ledger = ledger ?? new SandboxInMemoryOperationLedger();
        _journal = journal;
        _tokenGenerator = tokenGenerator;
        _policyEpochStore = policyEpochStore;
        _approvalStore = approvalStore;
        _checkpointStore = checkpointStore;
        _policyEpoch = policyEpochStore?.Read() ?? 1;
        if (approvalStore is not null)
            LoadApprovalStateLocked();
    }

    internal long PolicyEpoch
    {
        get
        {
            lock (_gate)
            {
                return _policyEpoch;
            }
        }
    }

    /// <summary>Advances the shared policy epoch. Existing tickets, handles and invocations from
    /// earlier epochs are refused at use.</summary>
    internal long AdvancePolicyEpoch()
    {
        lock (_gate)
        {
            var next = _policyEpochStore?.Advance() ?? _policyEpoch + 1;
            if (next <= _policyEpoch)
            {
                throw new InvalidOperationException(
                    "The durable sandbox policy epoch did not advance beyond its current value.");
            }

            _policyEpoch = next;
            return _policyEpoch;
        }
    }

    internal SandboxBrokerResult<SandboxEffectiveScope> EvaluateAuthority(
        SandboxInvocationBinding invocation,
        SandboxAuthorityLayers layers,
        string operation,
        string resource,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(layers);
        lock (_gate)
        {
            return EvaluateAuthorityLocked(invocation, layers, operation, resource, now);
        }
    }

    internal SandboxBrokerResult<SandboxResourceHandle> IssueResource(
        SandboxInvocationBinding invocation,
        SandboxAuthorityLayers layers,
        SandboxResourceRequest request,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(layers);
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            if (request is null || !request.IsWellFormed(SandboxChannelLimits.Default))
            {
                return SandboxBrokerResult<SandboxResourceHandle>.Denied(
                    new(SandboxBrokerRefusalReason.InvalidRequest, "resource request is invalid"));
            }

            if (!SandboxFlowPolicy.TryNormalize(request.FlowLabels, out var flowLabels))
            {
                return SandboxBrokerResult<SandboxResourceHandle>.Denied(
                    new(SandboxBrokerRefusalReason.FlowLabelMissing, "resource flow labels are missing or invalid"));
            }

            var decision = EvaluateAuthorityLocked(
                invocation,
                layers,
                request.Operation,
                request.ObjectIdentity,
                now);
            if (!decision.Succeeded)
                return SandboxBrokerResult<SandboxResourceHandle>.Denied(decision.Refusal!);

            if (request.ExpiresAt is { } requestedExpiry && now >= requestedExpiry)
            {
                return SandboxBrokerResult<SandboxResourceHandle>.Denied(
                    new(SandboxBrokerRefusalReason.GrantExpired, "resource expiry is not in the future"));
            }

            var effective = decision.Value!;
            var expiresAt = Earliest(effective.ExpiresAt, request.ExpiresAt);
            var token = TryCreateToken(_resources.ContainsKey);
            if (token is null)
            {
                return SandboxBrokerResult<SandboxResourceHandle>.Denied(
                    new(SandboxBrokerRefusalReason.InvalidRequest, "could not allocate a unique resource handle"));
            }

            _resources[token] = new ResourceRecord
            {
                Operation = request.Operation,
                ObjectIdentity = request.ObjectIdentity,
                AccessMode = request.AccessMode,
                InvocationId = invocation.InvocationId,
                SessionId = invocation.SessionId,
                Principal = invocation.Principal,
                PolicyEpoch = _policyEpoch,
                MaxUses = request.MaxUses,
                ExpiresAt = expiresAt,
                FlowLabels = flowLabels,
            };
            _approvalsChanged = true;
            return SandboxBrokerResult<SandboxResourceHandle>.Success(new SandboxResourceHandle(token));
        });
        }
    }

    internal SandboxBrokerResult<SandboxResourceUse> UseResource(
        SandboxResourceHandle handle,
        SandboxInvocationBinding invocation,
        string operation,
        string accessMode,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            if (handle is null
                || string.IsNullOrEmpty(handle.Value)
                || !_resources.TryGetValue(handle.Value, out var record))
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.ResourceInvalid, "resource handle is unknown or foreign"));
            }

            if (invocation is null || !invocation.IsWellFormed(SandboxChannelLimits.Default))
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.ResourceScope, "invocation binding is invalid"));
            }

            if (!string.Equals(record.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
                || !string.Equals(record.SessionId, invocation.SessionId, StringComparison.Ordinal)
                || !string.Equals(record.Principal, invocation.Principal, StringComparison.Ordinal))
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.ResourceScope, "resource handle belongs to another invocation"));
            }

            if (invocation.PolicyEpoch != _policyEpoch || record.PolicyEpoch != _policyEpoch)
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.PolicyEpochMismatch, "resource handle policy epoch is stale"));
            }

            var maxFieldBytes = SandboxChannelLimits.Default.MaxFieldBytes;
            if (!SandboxFieldValidation.IsField(operation, maxFieldBytes)
                || !SandboxFieldValidation.IsField(accessMode, maxFieldBytes))
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.InvalidRequest, "resource use is invalid"));
            }

            if (record.ExpiresAt is { } expiresAt && now >= expiresAt)
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.ResourceExpired, "resource handle is expired"));
            }

            if (!string.Equals(record.Operation, operation, StringComparison.Ordinal)
                || !string.Equals(record.AccessMode, accessMode, StringComparison.Ordinal))
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    new(SandboxBrokerRefusalReason.ResourceScope, "resource handle is bound to another operation or mode"));
            }

            if (record.UsageCount >= record.MaxUses)
            {
                return SandboxBrokerResult<SandboxResourceUse>.Denied(
                    record.MaxUses == 1
                        ? new(SandboxBrokerRefusalReason.ResourceReplay, "single-use resource handle was replayed")
                        : new(SandboxBrokerRefusalReason.ResourceExhausted, "resource handle usage limit is exhausted"));
            }

            record.UsageCount++;
            _approvalsChanged = true;
            return SandboxBrokerResult<SandboxResourceUse>.Success(new SandboxResourceUse(
                record.Operation,
                record.ObjectIdentity,
                record.AccessMode,
                record.UsageCount,
                record.FlowLabels));
        });
        }
    }

    internal SandboxBrokerResult<SandboxApprovalTicket> IssueApprovalTicket(
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            var invocationRefusal = ValidateInvocationLocked(invocation);
            if (invocationRefusal is not null)
                return SandboxBrokerResult<SandboxApprovalTicket>.Denied(invocationRefusal);
            if (!SandboxFieldValidation.IsDigest(planDigest))
            {
                return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                    new(SandboxBrokerRefusalReason.ApprovalChanged, "plan digest is invalid"));
            }

            if (lifetime <= TimeSpan.Zero)
            {
                return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                    new(SandboxBrokerRefusalReason.ApprovalChanged, "approval lifetime must be positive"));
            }

            DateTimeOffset expiresAt;
            try
            {
                expiresAt = now + lifetime;
            }
            catch (ArgumentOutOfRangeException)
            {
                return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                    new(SandboxBrokerRefusalReason.ApprovalChanged, "approval lifetime is out of range"));
            }

            var token = TryCreateToken(_approvals.ContainsKey);
            if (token is null)
            {
                return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                    new(SandboxBrokerRefusalReason.ApprovalChanged, "could not allocate a unique approval ticket"));
            }

            _approvals[token] = new ApprovalRecord
            {
                InvocationId = invocation.InvocationId,
                SessionId = invocation.SessionId,
                Principal = invocation.Principal,
                PlanDigest = planDigest,
                PolicyEpoch = _policyEpoch,
                ExpiresAt = expiresAt,
            };
            _approvalsChanged = true;
            return SandboxBrokerResult<SandboxApprovalTicket>.Success(new SandboxApprovalTicket(token));
        });
        }
    }

    internal SandboxBrokerResult<SandboxPlanHandle> PreparePlan(
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxPlanHandle>.Denied(invocationRefusal);
                if (!SandboxFieldValidation.IsDigest(planDigest))
                {
                    return SandboxBrokerResult<SandboxPlanHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "plan digest is invalid"));
                }

                if (lifetime <= TimeSpan.Zero)
                {
                    return SandboxBrokerResult<SandboxPlanHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "plan lifetime must be positive"));
                }

                DateTimeOffset expiresAt;
                try
                {
                    expiresAt = now + lifetime;
                }
                catch (ArgumentOutOfRangeException)
                {
                    return SandboxBrokerResult<SandboxPlanHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "plan lifetime is out of range"));
                }

                var token = TryCreateToken(candidate =>
                    _plans.ContainsKey(candidate) || _approvals.ContainsKey(candidate));
                if (token is null)
                {
                    return SandboxBrokerResult<SandboxPlanHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "could not allocate a unique plan handle"));
                }

                _plans[token] = new PlanRecord
                {
                    Handle = token,
                    InvocationId = invocation.InvocationId,
                    SessionId = invocation.SessionId,
                    Principal = invocation.Principal,
                    PlanDigest = planDigest,
                    PolicyEpoch = _policyEpoch,
                    ExpiresAt = expiresAt,
                    State = SandboxPlanState.Prepared,
                };
                _approvalsChanged = true;
                return SandboxBrokerResult<SandboxPlanHandle>.Success(new SandboxPlanHandle(token));
            });
        }
    }

    internal SandboxBrokerResult<SandboxFrozenPlan> FreezePlan(
        SandboxPlanHandle? handle,
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxFrozenPlan>.Denied(invocationRefusal);
                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_plans.TryGetValue(handle.Value, out var plan))
                {
                    return SandboxBrokerResult<SandboxFrozenPlan>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalMissing, "plan handle is missing"));
                }

                var refusal = ValidatePlanLocked(plan, invocation, planDigest, now);
                if (refusal is not null)
                    return SandboxBrokerResult<SandboxFrozenPlan>.Denied(refusal);
                if (plan.State != SandboxPlanState.Prepared)
                {
                    return SandboxBrokerResult<SandboxFrozenPlan>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "plan is not in the prepared state"));
                }

                plan.State = SandboxPlanState.Frozen;
                _approvalsChanged = true;
                return SandboxBrokerResult<SandboxFrozenPlan>.Success(new SandboxFrozenPlan(
                    handle.Value,
                    plan.PlanDigest,
                    plan.PolicyEpoch,
                    plan.ExpiresAt));
            });
        }
    }

    internal SandboxBrokerResult<SandboxApprovalTicket> ApprovePlan(
        SandboxFrozenPlan? frozen,
        SandboxInvocationBinding invocation,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(invocationRefusal);
                if (frozen is null
                    || string.IsNullOrEmpty(frozen.Handle)
                    || !_plans.TryGetValue(frozen.Handle, out var plan))
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalMissing, "frozen plan is missing"));
                }

                if (!string.Equals(plan.PlanDigest, frozen.PlanDigest, StringComparison.Ordinal)
                    || plan.PolicyEpoch != frozen.PolicyEpoch
                    || plan.ExpiresAt != frozen.ExpiresAt)
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "frozen plan does not match host state"));
                }

                var refusal = ValidatePlanLocked(plan, invocation, plan.PlanDigest, now);
                if (refusal is not null)
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(refusal);
                if (plan.State != SandboxPlanState.Frozen)
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "plan is not in the frozen state"));
                }

                if (lifetime <= TimeSpan.Zero)
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "approval lifetime must be positive"));
                }

                DateTimeOffset requestedExpiry;
                try
                {
                    requestedExpiry = now + lifetime;
                }
                catch (ArgumentOutOfRangeException)
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "approval lifetime is out of range"));
                }

                var ticketExpiry = requestedExpiry <= plan.ExpiresAt ? requestedExpiry : plan.ExpiresAt;
                var token = TryCreateToken(candidate =>
                    _plans.ContainsKey(candidate) || _approvals.ContainsKey(candidate));
                if (token is null)
                {
                    return SandboxBrokerResult<SandboxApprovalTicket>.Denied(
                        new(SandboxBrokerRefusalReason.ApprovalChanged, "could not allocate a unique approval ticket"));
                }

                _approvals[token] = new ApprovalRecord
                {
                    InvocationId = invocation.InvocationId,
                    SessionId = invocation.SessionId,
                    Principal = invocation.Principal,
                    PlanDigest = plan.PlanDigest,
                    PolicyEpoch = _policyEpoch,
                    ExpiresAt = ticketExpiry,
                    PlanToken = plan.Handle,
                };
                plan.State = SandboxPlanState.Approved;
                _approvalsChanged = true;
                return SandboxBrokerResult<SandboxApprovalTicket>.Success(new SandboxApprovalTicket(token));
            });
        }
    }

    internal SandboxBrokerResult<SandboxApprovalReceipt> ConsumeApprovalTicket(
        SandboxApprovalTicket? ticket,
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            var invocationRefusal = ValidateInvocationLocked(invocation);
            if (invocationRefusal is not null)
                return SandboxBrokerResult<SandboxApprovalReceipt>.Denied(invocationRefusal);
            var approvalRefusal = ValidateApprovalLocked(
                ticket,
                invocation,
                planDigest,
                now,
                out var approval);
            if (approvalRefusal is not null)
                return SandboxBrokerResult<SandboxApprovalReceipt>.Denied(approvalRefusal);
            approval!.Consumed = true;
            MarkPlanCommitted(approval);
            _approvalsChanged = true;
            return SandboxBrokerResult<SandboxApprovalReceipt>.Success(
                new SandboxApprovalReceipt(ticket!.Value, planDigest, _policyEpoch));
        });
        }
    }

    /// <summary>Claims one operation step. A matching duplicate returns the existing ledger state
    /// without consuming another ticket or dispatching again; changed inputs, plan or principal
    /// reuse is refused.</summary>
    internal SandboxBrokerResult<SandboxOperationClaim> BeginOperation(
        SandboxInvocationBinding invocation,
        SandboxOperationRequest request,
        DateTimeOffset now,
        Action<SandboxOperationClaim>? startDispatch = null,
        SandboxFlowLabels flowLabels = SandboxFlowLabels.Public,
        CancellationToken ct = default,
        Action? beforeClaimCommit = null)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            _journal?.Validate();
            _ledger.Refresh();
            ct.ThrowIfCancellationRequested();
            if (!SandboxFlowPolicy.TryNormalize(flowLabels, out var normalizedFlowLabels))
            {
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                    new(SandboxBrokerRefusalReason.FlowLabelMissing, "operation flow labels are missing or invalid"));
            }
            var invocationRefusal = ValidateInvocationLocked(invocation);
            if (invocationRefusal is not null)
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(invocationRefusal);
            if (request is null || !request.IsWellFormed(SandboxChannelLimits.Default))
            {
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                    new(SandboxBrokerRefusalReason.InvalidRequest, "operation request is invalid"));
            }

            var ticketId = request.Ticket?.Value ?? string.Empty;
            if (_ledger.TryGetEntry(request.Operation, request.Step, out var existing))
            {
                if (string.Equals(existing.InputDigest, request.InputDigest, StringComparison.Ordinal)
                    && string.Equals(existing.PlanDigest, request.PlanDigest, StringComparison.Ordinal)
                    && string.Equals(existing.TicketId, ticketId, StringComparison.Ordinal)
                    && string.Equals(existing.Principal, invocation.Principal, StringComparison.Ordinal)
                    && string.Equals(existing.InvocationId, invocation.InvocationId, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxOperationClaim>.Success(
                        new SandboxOperationClaim(SandboxOperationClaimKind.Existing, existing));
                }

                return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                    new(SandboxBrokerRefusalReason.LedgerReuse, "operation step was already claimed with different inputs"));
            }

            if (_ledger.TryGetBinding(request.Operation, out var binding)
                && (!string.Equals(binding.Principal, invocation.Principal, StringComparison.Ordinal)
                    || !string.Equals(binding.InputDigest, request.InputDigest, StringComparison.Ordinal)
                    || !string.Equals(binding.PlanDigest, request.PlanDigest, StringComparison.Ordinal)
                    || !string.Equals(binding.InvocationId, invocation.InvocationId, StringComparison.Ordinal)))
            {
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                    new(SandboxBrokerRefusalReason.LedgerReuse, "operation is bound to different inputs or plan"));
            }

            if (request.Ticket is null)
            {
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                    new(SandboxBrokerRefusalReason.ApprovalMissing, "operation requires an approval ticket"));
            }

            var approvalRefusal = ValidateApprovalLocked(
                request.Ticket,
                invocation,
                request.PlanDigest,
                now,
                out var approval);
            if (approvalRefusal is not null)
                return SandboxBrokerResult<SandboxOperationClaim>.Denied(approvalRefusal);

            if (request.PredecessorStep is not null)
            {
                if (!_ledger.TryGetEntry(request.Operation, request.PredecessorStep, out var predecessor)
                    || predecessor.State != SandboxLedgerState.Success)
                {
                    return SandboxBrokerResult<SandboxOperationClaim>.Denied(
                        new(SandboxBrokerRefusalReason.LedgerPredecessor, "predecessor step has not succeeded"));
                }
            }

            ct.ThrowIfCancellationRequested();
            approval!.Consumed = true;
            MarkPlanCommitted(approval!);
            _approvalsChanged = true;
            // A crash after the ledger claim or journal intent must not leave the single-use
            // ticket unconsumed; persist consumption before any durable operation intent exists.
            FlushApprovalStateLocked();
            ThrowIfCancelledAfterApprovalConsumption(approval!, ct);
            var entry = new SandboxLedgerEntry(
                request.Operation,
                request.Step,
                request.InputDigest,
                request.PlanDigest,
                request.Ticket.Value,
                invocation.Principal,
                invocation.InvocationId,
                _policyEpoch,
                SandboxLedgerState.Intent)
            {
                FlowLabels = normalizedFlowLabels,
            };
            var operationBinding = new SandboxOperationBinding(
                invocation.Principal,
                request.InputDigest,
                request.PlanDigest,
                invocation.InvocationId);
            beforeClaimCommit?.Invoke();
            ThrowIfCancelledAfterApprovalConsumption(approval!, ct);
            _ledger.CommitClaim(entry, operationBinding);
            _journal?.Append(new SandboxJournalRecord(
                SandboxJournalKind.Intent,
                entry,
                _policyEpoch,
                now));
            var claimed = new SandboxOperationClaim(SandboxOperationClaimKind.Claimed, entry);
            startDispatch?.Invoke(claimed);
            return SandboxBrokerResult<SandboxOperationClaim>.Success(claimed);
        });
        }
    }

    internal SandboxBrokerResult<SandboxLedgerEntry> CompleteOperation(
        SandboxOperationClaim claim,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
        {
            _journal?.Validate();
            _ledger.Refresh();
            if (claim is null || claim.Entry is null)
            {
                return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                    new(SandboxBrokerRefusalReason.InvalidRequest, "operation claim is invalid"));
            }

            var entry = claim.Entry;
            if (claim.Kind == SandboxOperationClaimKind.Existing)
            {
                if (!_ledger.TryGetEntry(entry.Operation, entry.Step, out var current))
                {
                    return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                        new(SandboxBrokerRefusalReason.LedgerReuse, "existing operation claim is missing"));
                }

                return SandboxBrokerResult<SandboxLedgerEntry>.Success(current);
            }

            if (entry.PolicyEpoch != _policyEpoch)
            {
                if (_ledger.TrySetState(
                        entry.Operation,
                        entry.Step,
                        SandboxLedgerState.Indeterminate,
                        out var abandoned))
                {
                    _journal?.Append(new SandboxJournalRecord(
                        SandboxJournalKind.Indeterminate,
                        abandoned,
                        _policyEpoch,
                        now));
                }

                return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                    new(
                        SandboxBrokerRefusalReason.PolicyEpochMismatch,
                        "claimed operation policy epoch is stale"));
            }

            if (!_ledger.TrySetState(
                    entry.Operation,
                    entry.Step,
                    SandboxLedgerState.Success,
                    out var updated))
            {
                if (!_ledger.TryGetEntry(entry.Operation, entry.Step, out var current))
                {
                    return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                        new(SandboxBrokerRefusalReason.LedgerReuse, "claimed operation is missing"));
                }

                return SandboxBrokerResult<SandboxLedgerEntry>.Success(current);
            }

            _journal?.Append(new SandboxJournalRecord(
                SandboxJournalKind.Success,
                updated,
                _policyEpoch,
                now));
            return SandboxBrokerResult<SandboxLedgerEntry>.Success(updated);
        });
        }
    }

    /// <summary>Marks a claimed intent indeterminate without ever recording success. Used when
    /// the channel cancelled, failed or returned malformed output after dispatch, and when the
    /// policy epoch changed while the worker was running.</summary>
    internal SandboxBrokerResult<SandboxLedgerEntry> AbandonOperation(
        SandboxOperationClaim claim,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                _journal?.Validate();
                _ledger.Refresh();
                if (claim is null || claim.Entry is null)
                {
                    return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "operation claim is invalid"));
                }
                if (claim.Kind != SandboxOperationClaimKind.Claimed)
                {
                    return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                        new(SandboxBrokerRefusalReason.LedgerReuse, "existing operation claim is immutable"));
                }

                var entry = claim.Entry;
                if (!_ledger.TrySetState(
                        entry.Operation,
                        entry.Step,
                        SandboxLedgerState.Indeterminate,
                        out var updated))
                {
                    if (_ledger.TryGetEntry(entry.Operation, entry.Step, out var current)
                        && current.State == SandboxLedgerState.Indeterminate)
                    {
                        return SandboxBrokerResult<SandboxLedgerEntry>.Success(current);
                    }
                    return SandboxBrokerResult<SandboxLedgerEntry>.Denied(
                        new(SandboxBrokerRefusalReason.LedgerReuse, "claimed operation cannot be abandoned"));
                }

                _journal?.Append(new SandboxJournalRecord(
                    SandboxJournalKind.Indeterminate,
                    updated,
                    updated.PolicyEpoch,
                    now));
                return SandboxBrokerResult<SandboxLedgerEntry>.Success(updated);
            });
        }
    }

    /// <summary>Recovery hook: every unfinished intent not claimed by a live dispatch becomes
    /// indeterminate and can never be replayed as a fresh effect. The optional predicate lets a
    /// coordinator skip intents whose active dispatch lease is still held by another live
    /// process or broker instance; the whole recovery pass runs under the policy lock.</summary>
    internal IReadOnlyList<SandboxLedgerEntry> RecoverLedger(
        DateTimeOffset now,
        Func<SandboxLedgerEntry, bool>? shouldRecover = null)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                _journal?.Validate();
                _ledger.Refresh();
                var recovered = _ledger.MarkIndeterminate(shouldRecover);
                foreach (var entry in recovered)
                {
                    _journal?.Append(new SandboxJournalRecord(
                        SandboxJournalKind.Indeterminate,
                        entry,
                        _policyEpoch,
                        now));
                }

                return recovered;
            });
        }
    }

    /// <summary>Retires a host-owned single-use session after its terminal dispatch outcome and
    /// prunes expired approval tickets and plans that can no longer be used. Active sessions are
    /// never retired; every change runs under the shared policy lock so multiple broker instances
    /// cannot race. Returns true when the durable approval snapshot changed.</summary>
    internal bool RetireSessionAndPruneExpired(
        string? sessionId,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var changed = false;
                if (SandboxFieldValidation.IsField(
                        sessionId,
                        SandboxChannelLimits.Default.MaxFieldBytes)
                    && !_activeFlowSessions.Contains(sessionId!))
                {
                    if (_flowSessions.Remove(sessionId!))
                    {
                        _approvalsChanged = true;
                        changed = true;
                    }
                }

                var expiredApprovals = _approvals
                    .Where(pair => now >= pair.Value.ExpiresAt)
                    .Select(pair => pair.Key)
                    .ToArray();
                foreach (var token in expiredApprovals)
                {
                    if (_approvals.Remove(token))
                    {
                        _approvalsChanged = true;
                        changed = true;
                    }
                }

                var expiredPlans = _plans
                    .Where(pair => now >= pair.Value.ExpiresAt)
                    .Select(pair => pair.Key)
                    .ToArray();
                foreach (var handle in expiredPlans)
                {
                    if (_approvals.Values.Any(approval =>
                            string.Equals(
                                approval.PlanToken,
                                handle,
                                StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    if (_plans.Remove(handle))
                    {
                        _approvalsChanged = true;
                        changed = true;
                    }
                }

                return changed;
            });
        }
    }

    internal bool TryGetLedgerEntry(string operation, string step, out SandboxLedgerEntry entry)
    {
        lock (_gate)
        {
            _ledger.Refresh();
            return _ledger.TryGetEntry(operation, step, out entry);
        }
    }

    /// <summary>Issues one explicit child delegation restricted to the selected operation,
    /// resource, parent effective budget/deadline and child identity. Only one delegated edge is
    /// accepted: a child invocation with its own delegation record cannot delegate further.
    /// Self/cycle links and child identities already enrolled as a parent or child are refused.
    /// The handle is opaque and contains no authority outside host state.</summary>
    internal SandboxBrokerResult<SandboxDelegationHandle> IssueDelegation(
        SandboxInvocationBinding parentInvocation,
        SandboxAuthorityLayers parentLayers,
        SandboxDelegationRequest request,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                if (request is null || !request.IsWellFormed(SandboxChannelLimits.Default))
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "delegation request is invalid"));
                }

                if (parentLayers is null)
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "parent authority layers are missing"));
                }

                var parentCheck = EvaluateAuthorityLocked(
                    parentInvocation,
                    parentLayers,
                    request.Operation,
                    request.Resource,
                    now);
                if (!parentCheck.Succeeded)
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(parentCheck.Refusal!);

                if (string.Equals(
                        request.ChildInvocationId,
                        parentInvocation.InvocationId,
                        StringComparison.Ordinal)
                    || string.Equals(
                        request.ChildPrincipal,
                        parentInvocation.Principal,
                        StringComparison.Ordinal)
                    || string.Equals(
                        request.ChildSessionId,
                        parentInvocation.SessionId,
                        StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "a child delegation cannot reuse the parent invocation, session or principal"));
                }

                if (IsDelegatedChild(parentInvocation))
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDepth,
                            "only one delegated edge is supported; a child cannot delegate further"));
                }

                if (_delegations.Values.Any(record =>
                        string.Equals(
                            record.ChildInvocationId,
                            request.ChildInvocationId,
                            StringComparison.Ordinal)
                        || string.Equals(
                            record.ParentInvocationId,
                            request.ChildInvocationId,
                            StringComparison.Ordinal)))
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "child identity is already enrolled or would form a cycle"));
                }

                var parentEffective = parentCheck.Value!;
                var expiresAt = parentEffective.ExpiresAt is { } parentExpiry
                    && parentExpiry < request.ExpiresAt
                    ? parentExpiry
                    : request.ExpiresAt;
                if (now >= expiresAt)
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationExpired, "delegation deadline is expired"));
                }

                var maxCalls = parentEffective.MaxCalls is { } parentMax
                    && parentMax < request.MaxCalls
                    ? parentMax
                    : request.MaxCalls;
                if (maxCalls < 1)
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationBudget, "parent call budget is exhausted"));
                }

                var token = TryCreateToken(candidate =>
                    _resources.ContainsKey(candidate)
                    || _approvals.ContainsKey(candidate)
                    || _plans.ContainsKey(candidate)
                    || _delegations.ContainsKey(candidate));
                if (token is null)
                {
                    return SandboxBrokerResult<SandboxDelegationHandle>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "could not allocate a unique delegation handle"));
                }

                _delegations[token] = new SandboxDelegationRecord(
                    token,
                    parentInvocation.InvocationId,
                    parentInvocation.SessionId,
                    parentInvocation.Principal,
                    parentInvocation.ProfileId,
                    request.ChildInvocationId,
                    request.ChildSessionId,
                    request.ChildPrincipal,
                    request.ChildProfileId,
                    request.Operation,
                    request.Resource,
                    maxCalls,
                    expiresAt.ToUniversalTime(),
                    _policyEpoch);
                _approvalsChanged = true;
                return SandboxBrokerResult<SandboxDelegationHandle>.Success(
                    new SandboxDelegationHandle(token));
            });
        }
    }

    /// <summary>Evaluates one delegated child call under the broker lock. The child binding and
    /// both authority scopes must intersect the parent's selected operation/resource, the
    /// delegation must still be active at the current policy epoch and unexpired, and one call
    /// is charged against the delegation budget before success is returned.</summary>
    internal SandboxBrokerResult<SandboxEffectiveScope> EvaluateDelegatedAuthority(
        SandboxInvocationBinding childInvocation,
        SandboxDelegationHandle handle,
        SandboxAuthorityLayers childLayers,
        string operation,
        string resource,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(childInvocation);
                if (invocationRefusal is not null)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(invocationRefusal);
                }

                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_delegations.TryGetValue(handle.Value, out var record))
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationInvalid, "delegation handle is invalid"));
                }

                if (record.PolicyEpoch != _policyEpoch || childInvocation.PolicyEpoch != _policyEpoch)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(
                            SandboxBrokerRefusalReason.PolicyEpochMismatch,
                            "delegation policy epoch is stale"));
                }

                if (record.Revoked)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationRevoked, "delegation was revoked"));
                }

                if (!string.Equals(
                        record.ChildInvocationId,
                        childInvocation.InvocationId,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        record.ChildSessionId,
                        childInvocation.SessionId,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        record.ChildPrincipal,
                        childInvocation.Principal,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        record.ChildProfileId,
                        childInvocation.ProfileId,
                        StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "delegation handle belongs to another child invocation"));
                }

                if (!string.Equals(record.Operation, operation, StringComparison.Ordinal)
                    || !string.Equals(record.Resource, resource, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "delegated operation or resource does not match the handle"));
                }

                if (now >= record.ExpiresAt)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationExpired, "delegation is expired"));
                }

                if (record.UsedCalls >= record.MaxCalls)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(SandboxBrokerRefusalReason.DelegationBudget, "delegation budget is exhausted"));
                }

                if (childLayers is null)
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "child authority layers are missing"));
                }

                var childCheck = EvaluateAuthorityLocked(
                    childInvocation,
                    childLayers,
                    operation,
                    resource,
                    now);
                if (!childCheck.Succeeded)
                    return childCheck;

                var childEffective = childCheck.Value!;
                if (!childEffective.Operations.Contains(operation)
                    || !childEffective.Resources.Contains(resource))
                {
                    return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                        new(
                            SandboxBrokerRefusalReason.DelegationDenied,
                            "child scope does not cover the delegated operation and resource"));
                }

                var expiry = childEffective.ExpiresAt is { } childExpiry
                    && childExpiry < record.ExpiresAt
                    ? childExpiry
                    : record.ExpiresAt;
                var remaining = record.MaxCalls - record.UsedCalls;
                var maxCalls = childEffective.MaxCalls is { } childMax && childMax < remaining
                    ? childMax
                    : remaining;
                var effective = new SandboxEffectiveScope(
                    ImmutableHashSet.Create(StringComparer.Ordinal, operation),
                    ImmutableHashSet.Create(StringComparer.Ordinal, resource),
                    maxCalls,
                    expiry);
                record.UsedCalls++;
                _approvalsChanged = true;
                return SandboxBrokerResult<SandboxEffectiveScope>.Success(effective);
            });
        }
    }

    /// <summary>Revokes one delegation handle. Descendant child invocations are fenced
    /// immediately; later use is refused with the stable delegation.revoked code.</summary>
    internal bool RevokeDelegation(SandboxDelegationHandle? handle)
    {
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_delegations.TryGetValue(handle.Value, out var record))
                {
                    return false;
                }

                if (!record.Revoked)
                {
                    record.Revoked = true;
                    _approvalsChanged = true;
                }
                return true;
            });
        }
    }

    /// <summary>Revokes every delegation whose parent or child identity matches the supplied
    /// invocation. Used when an ancestor closes or its worker is cancelled.</summary>
    internal int RevokeDelegationsForInvocation(SandboxInvocationBinding? invocation)
    {
        if (invocation is null)
            return 0;
        lock (_gate)
        {
            return WithPolicyLock(() =>
            {
                var count = 0;
                foreach (var record in _delegations.Values)
                {
                    if ((string.Equals(
                             record.ParentInvocationId,
                             invocation.InvocationId,
                             StringComparison.Ordinal)
                         && string.Equals(
                             record.ParentPrincipal,
                             invocation.Principal,
                             StringComparison.Ordinal))
                        || (string.Equals(
                                record.ChildInvocationId,
                                invocation.InvocationId,
                                StringComparison.Ordinal)
                            && string.Equals(
                                record.ChildPrincipal,
                                invocation.Principal,
                                StringComparison.Ordinal)))
                    {
                        if (!record.Revoked)
                        {
                            count++;
                            record.Revoked = true;
                            _approvalsChanged = true;
                        }
                    }
                }

                return count;
            });
        }
    }

    private bool IsDelegatedChild(SandboxInvocationBinding invocation) =>
        _delegations.Values.Any(record =>
            string.Equals(
                record.ChildInvocationId,
                invocation.InvocationId,
                StringComparison.Ordinal)
            && string.Equals(
                record.ChildPrincipal,
                invocation.Principal,
                StringComparison.Ordinal));

    /// <summary>Host-serialized data-flow admission for one session call. The session taint
    /// defaults to public for the first host-admitted call and is persisted with the approval
    /// snapshot before the call may dispatch. A second call for the same live session id is
    /// refused while the first is in flight; no host lock is held across guest execution.
    /// Denials never update or persist taint.</summary>
    internal SandboxFlowDecision BeginFlowCall(
        string? sessionId,
        SandboxFlowRequest? request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var maxField = SandboxChannelLimits.Default.MaxFieldBytes;
        if (!SandboxFieldValidation.IsField(sessionId, maxField))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "session flow identity is missing or invalid");
        }

        lock (_gate)
        {
            if (_activeFlowSessions.Contains(sessionId!))
            {
                return SandboxFlowDecision.Deny(
                    SandboxBrokerRefusalReason.FlowDenied,
                    "session already has an active invocation; conflicting calls are refused");
            }

            var decision = WithPolicyLock(() =>
            {
                ct.ThrowIfCancellationRequested();
                var hasExisting = _flowSessions.TryGetValue(sessionId!, out var stored);
                var current = hasExisting ? stored!.Labels : SandboxFlowLabels.Public;
                var evaluated = SandboxFlowPolicy.Evaluate(current, request);
                if (!evaluated.Allowed)
                    return evaluated;
                if (!hasExisting)
                {
                    if (_flowSessions.Count >= SandboxFlowLimits.MaxSessions)
                    {
                        return SandboxFlowDecision.Deny(
                            SandboxBrokerRefusalReason.FlowDenied,
                            "flow session table is full");
                    }
                    _flowSessions[sessionId!] = new SandboxStoredFlowSession(
                        sessionId!,
                        evaluated.Result);
                    _approvalsChanged = true;
                }
                else if (stored!.Labels != evaluated.Result)
                {
                    _flowSessions[sessionId!] = new SandboxStoredFlowSession(
                        sessionId!,
                        evaluated.Result);
                    _approvalsChanged = true;
                }

                return evaluated;
            });
            ct.ThrowIfCancellationRequested();
            if (decision.Allowed)
                _activeFlowSessions.Add(sessionId!);
            return decision;
        }
    }

    /// <summary>Releases the in-flight session marker after the synchronous dispatch section or
    /// terminal completion. The durable taint remains in the approval snapshot.</summary>
    internal void EndFlowCall(string? sessionId)
    {
        if (sessionId is null)
            return;
        lock (_gate)
        {
            _activeFlowSessions.Remove(sessionId);
        }
    }

    private SandboxBrokerResult<SandboxEffectiveScope> EvaluateAuthorityLocked(
        SandboxInvocationBinding? invocation,
        SandboxAuthorityLayers layers,
        string operation,
        string resource,
        DateTimeOffset now)
    {
        var invocationRefusal = ValidateInvocationLocked(invocation);
        if (invocationRefusal is not null)
            return SandboxBrokerResult<SandboxEffectiveScope>.Denied(invocationRefusal);
        var effective = layers.Intersect();
        if (effective.IsEmpty)
        {
            return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                new(SandboxBrokerRefusalReason.ScopeDenied, "effective authority scope is empty"));
        }

        if (effective.ExpiresAt is { } expiresAt && now >= expiresAt)
        {
            return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                new(SandboxBrokerRefusalReason.GrantExpired, "effective authority scope is expired"));
        }

        if (!effective.Operations.Contains(operation)
            || !effective.Resources.Contains(resource))
        {
            return SandboxBrokerResult<SandboxEffectiveScope>.Denied(
                new(SandboxBrokerRefusalReason.ScopeDenied, "operation or resource is outside effective scope"));
        }

        return SandboxBrokerResult<SandboxEffectiveScope>.Success(effective);
    }

    private SandboxBrokerRefusal? ValidateInvocationLocked(SandboxInvocationBinding? invocation)
    {
        if (invocation is null || !invocation.IsWellFormed(SandboxChannelLimits.Default))
        {
            return new(SandboxBrokerRefusalReason.InvalidRequest, "invocation binding is invalid");
        }

        if (invocation.PolicyEpoch != _policyEpoch)
        {
            return new(
                SandboxBrokerRefusalReason.PolicyEpochMismatch,
                "invocation policy epoch does not match the current epoch");
        }

        return null;
    }

    private SandboxBrokerRefusal? ValidateApprovalLocked(
        SandboxApprovalTicket? ticket,
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now,
        out ApprovalRecord? approval)
    {
        approval = null;
        if (ticket is null || string.IsNullOrEmpty(ticket.Value))
            return new(SandboxBrokerRefusalReason.ApprovalMissing, "approval ticket is missing");
        if (!_approvals.TryGetValue(ticket.Value, out var record))
            return new(SandboxBrokerRefusalReason.ApprovalMissing, "approval ticket is missing");

        if (invocation.PolicyEpoch != _policyEpoch || record.PolicyEpoch != _policyEpoch)
        {
            return new(
                SandboxBrokerRefusalReason.PolicyEpochMismatch,
                "approval ticket policy epoch is stale");
        }

        if (!string.Equals(record.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
            || !string.Equals(record.SessionId, invocation.SessionId, StringComparison.Ordinal)
            || !string.Equals(record.Principal, invocation.Principal, StringComparison.Ordinal))
        {
            return new(
                SandboxBrokerRefusalReason.ApprovalChanged,
                "approval ticket is bound to another invocation");
        }

        if (!SandboxFieldValidation.IsDigest(planDigest)
            || !string.Equals(record.PlanDigest, planDigest, StringComparison.Ordinal))
        {
            return new(
                SandboxBrokerRefusalReason.ApprovalChanged,
                "approval ticket is bound to another plan digest");
        }

        if (now >= record.ExpiresAt)
            return new(SandboxBrokerRefusalReason.ApprovalExpired, "approval ticket is expired");
        if (record.Consumed)
            return new(SandboxBrokerRefusalReason.ApprovalReused, "approval ticket was already consumed");
        if (record.PlanToken is { } planToken)
        {
            if (!_plans.TryGetValue(planToken, out var plan)
                || plan.State != SandboxPlanState.Approved
                || plan.PolicyEpoch != _policyEpoch
                || !string.Equals(plan.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
                || !string.Equals(plan.SessionId, invocation.SessionId, StringComparison.Ordinal)
                || !string.Equals(plan.Principal, invocation.Principal, StringComparison.Ordinal)
                || !string.Equals(plan.PlanDigest, planDigest, StringComparison.Ordinal))
            {
                return new(
                    SandboxBrokerRefusalReason.ApprovalChanged,
                    "approval ticket no longer matches its approved plan");
            }

            if (now >= plan.ExpiresAt)
                return new(SandboxBrokerRefusalReason.ApprovalExpired, "approved plan is expired");
        }

        approval = record;
        return null;
    }

    private SandboxBrokerRefusal? ValidatePlanLocked(
        PlanRecord plan,
        SandboxInvocationBinding invocation,
        string planDigest,
        DateTimeOffset now)
    {
        if (invocation.PolicyEpoch != _policyEpoch || plan.PolicyEpoch != _policyEpoch)
        {
            return new(
                SandboxBrokerRefusalReason.PolicyEpochMismatch,
                "plan policy epoch is stale");
        }

        if (!string.Equals(plan.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
            || !string.Equals(plan.SessionId, invocation.SessionId, StringComparison.Ordinal)
            || !string.Equals(plan.Principal, invocation.Principal, StringComparison.Ordinal))
        {
            return new(
                SandboxBrokerRefusalReason.ApprovalChanged,
                "plan belongs to another invocation");
        }

        if (!SandboxFieldValidation.IsDigest(planDigest)
            || !string.Equals(plan.PlanDigest, planDigest, StringComparison.Ordinal))
        {
            return new(
                SandboxBrokerRefusalReason.ApprovalChanged,
                "plan digest does not match host state");
        }

        if (now >= plan.ExpiresAt)
            return new(SandboxBrokerRefusalReason.ApprovalExpired, "plan is expired");
        return null;
    }

    private void ThrowIfCancelledAfterApprovalConsumption(
        ApprovalRecord approval,
        CancellationToken ct)
    {
        if (!ct.IsCancellationRequested)
            return;
        // Cancellation arrived after the approval snapshot write consumed the ticket/committed
        // the plan. Restore the unconsumed/approved snapshot before throwing so a pre-worker
        // cancellation leaves no consumed ticket and no ledger claim.
        RestoreApprovalLocked(approval);
        _approvalsChanged = true;
        FlushApprovalStateLocked();
        ct.ThrowIfCancellationRequested();
    }

    private void RestoreApprovalLocked(ApprovalRecord approval)
    {
        approval.Consumed = false;
        if (approval.PlanToken is { } token
            && _plans.TryGetValue(token, out var plan)
            && plan.State == SandboxPlanState.Committed)
        {
            plan.State = SandboxPlanState.Approved;
        }
    }

    private void MarkPlanCommitted(ApprovalRecord approval)
    {
        if (approval.PlanToken is { } token
            && _plans.TryGetValue(token, out var plan)
            && plan.State == SandboxPlanState.Approved)
        {
            plan.State = SandboxPlanState.Committed;
        }
    }

    /// <summary>Records one completed checkpoint boundary from a selected resource handle under
    /// the policy lock. The checkpoint joins the current session taint with the resource labels,
    /// refuses downgrade or secret boundary crossing, and binds the current epoch and lifetime to
    /// the source handle.</summary>
    internal SandboxBrokerResult<SandboxCheckpointHandle> RecordCheckpoint(
        SandboxInvocationBinding invocation,
        SandboxCheckpointRequest request,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() => WithCheckpointStateLocked(() =>
            {
                var limits = SandboxChannelLimits.Default;
                if (request is null || !request.IsWellFormed(limits))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "checkpoint request is invalid"));
                }

                if (!SandboxFlowPolicy.TryNormalize(request.FlowLabels, out _))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.FlowLabelMissing, "checkpoint flow labels are missing or invalid"));
                }

                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(invocationRefusal);

                if (request.Resource is null
                    || !_resources.TryGetValue(request.Resource.Value, out var resource))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ResourceInvalid, "checkpoint source resource handle is unknown"));
                }

                if (!string.Equals(resource.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
                    || !string.Equals(resource.SessionId, invocation.SessionId, StringComparison.Ordinal)
                    || !string.Equals(resource.Principal, invocation.Principal, StringComparison.Ordinal)
                    || !string.Equals(resource.Operation, request.Operation, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ResourceScope, "checkpoint source resource belongs to another scope"));
                }

                if (!_flowSessions.TryGetValue(invocation.SessionId, out var session))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.FlowLabelMissing, "checkpoint session has no admitted flow labels"));
                }

                if (!SandboxFlowPolicy.TryJoin(
                        [session.Labels, resource.FlowLabels],
                        out var sourceLabels))
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.FlowLabelMissing, "checkpoint source flow labels are invalid"));
                }

                var derived = SandboxFlowPolicy.Derive(sourceLabels, request.FlowLabels);
                if (!derived.Allowed)
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(
                            derived.RefusalReason!.Value,
                            derived.Detail ?? "checkpoint flow labels were refused"));
                }

                var expiresAt = resource.ExpiresAt is { } resourceExpiry
                    && resourceExpiry < request.ExpiresAt
                    ? resourceExpiry
                    : request.ExpiresAt;
                if (now >= expiresAt)
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointExpired, "checkpoint expiry is not in the future"));
                }

                if (_checkpoints.Count >= SandboxFileCheckpointStore.MaxCheckpoints)
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "checkpoint table is full"));
                }

                var token = TryCreateToken(candidate => IsAnyHandleInUse(candidate));
                if (token is null)
                {
                    return SandboxBrokerResult<SandboxCheckpointHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "could not allocate a unique checkpoint handle"));
                }

                _checkpoints[token] = new SandboxStoredCheckpoint(
                    token,
                    invocation.InvocationId,
                    invocation.SessionId,
                    invocation.Principal,
                    invocation.ProfileId,
                    request.Operation,
                    resource.ObjectIdentity,
                    request.Sequence,
                    request.ContentDigest,
                    request.PayloadBytes,
                    derived.Result,
                    _policyEpoch,
                    now.ToUniversalTime(),
                    expiresAt.ToUniversalTime());
                _checkpointsChanged = true;
                return SandboxBrokerResult<SandboxCheckpointHandle>.Success(
                    new SandboxCheckpointHandle(token));
            }));
        }
    }

    /// <summary>Reads one checkpoint back to its own invocation after rechecking epoch, identity,
    /// expiry and the current session flow labels.</summary>
    internal SandboxBrokerResult<SandboxResumedCheckpoint> ReadCheckpoint(
        SandboxCheckpointHandle handle,
        SandboxInvocationBinding invocation,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() => WithCheckpointStateLocked(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(invocationRefusal);
                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_checkpoints.TryGetValue(handle.Value, out var checkpoint))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointInvalid, "checkpoint handle is unknown"));
                }

                if (checkpoint.PolicyEpoch != _policyEpoch)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.PolicyEpochMismatch, "checkpoint policy epoch is stale"));
                }

                if (!string.Equals(checkpoint.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
                    || !string.Equals(checkpoint.SessionId, invocation.SessionId, StringComparison.Ordinal)
                    || !string.Equals(checkpoint.Principal, invocation.Principal, StringComparison.Ordinal)
                    || !string.Equals(checkpoint.ProfileId, invocation.ProfileId, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointInvalid, "checkpoint belongs to another invocation scope"));
                }

                if (now >= checkpoint.ExpiresAt)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointExpired, "checkpoint is expired"));
                }

                if (!_flowSessions.TryGetValue(invocation.SessionId, out var session))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.FlowLabelMissing, "checkpoint session has no admitted flow labels"));
                }
                if (!SandboxFlowPolicy.AtLeast(session.Labels, checkpoint.FlowLabels))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.FlowDowngrade, "checkpoint flow labels are not covered by the session"));
                }

                return SandboxBrokerResult<SandboxResumedCheckpoint>.Success(ToResumedCheckpoint(checkpoint));
            }));
        }
    }

    /// <summary>Issues one single-use continuation for a fresh invocation and session. The fresh
    /// session taint must cover the checkpoint labels, fresh authority must allow the checkpoint
    /// operation/source, and only one continuation may ever reference a checkpoint.</summary>
    internal SandboxBrokerResult<SandboxContinuationHandle> IssueContinuation(
        SandboxCheckpointHandle checkpointHandle,
        SandboxInvocationBinding freshInvocation,
        SandboxAuthorityLayers layers,
        SandboxContinuationRequest request,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() => WithCheckpointStateLocked(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(freshInvocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(invocationRefusal);
                if (checkpointHandle is null
                    || string.IsNullOrEmpty(checkpointHandle.Value)
                    || !_checkpoints.TryGetValue(checkpointHandle.Value, out var checkpoint))
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointInvalid, "checkpoint handle is unknown"));
                }

                if (now >= checkpoint.ExpiresAt)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointExpired, "checkpoint is expired"));
                }

                if (string.Equals(freshInvocation.InvocationId, checkpoint.InvocationId, StringComparison.Ordinal)
                    || string.Equals(freshInvocation.SessionId, checkpoint.SessionId, StringComparison.Ordinal)
                    || !string.Equals(freshInvocation.Principal, checkpoint.Principal, StringComparison.Ordinal)
                    || !string.Equals(freshInvocation.ProfileId, checkpoint.ProfileId, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationInvalid, "continuation must use a fresh matching invocation"));
                }

                if (request is null || request.ExpiresAt <= now)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationExpired, "continuation expiry is not in the future"));
                }

                if (_continuations.Values.Any(record =>
                        string.Equals(record.CheckpointHandle, checkpoint.Handle, StringComparison.Ordinal)))
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationReplay, "checkpoint already has a continuation"));
                }

                var sessionCheck = ValidateContinuationSessionLocked(
                    freshInvocation.SessionId,
                    checkpoint.FlowLabels,
                    out var continuationLabels);
                if (sessionCheck is not null)
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(sessionCheck);

                if (layers is null)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "continuation authority layers are missing"));
                }

                var authority = EvaluateAuthorityLocked(
                    freshInvocation,
                    layers,
                    checkpoint.Operation,
                    checkpoint.SourceIdentity,
                    now);
                if (!authority.Succeeded)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(authority.Refusal!);
                }

                var expiresAt = request.ExpiresAt;
                if (checkpoint.ExpiresAt < expiresAt)
                    expiresAt = checkpoint.ExpiresAt;
                if (authority.Value!.ExpiresAt is { } authorityExpiry && authorityExpiry < expiresAt)
                    expiresAt = authorityExpiry;
                if (now >= expiresAt)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationExpired, "continuation expiry is exhausted"));
                }

                if (_continuations.Count >= SandboxFileCheckpointStore.MaxContinuations)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "continuation table is full"));
                }

                var token = TryCreateToken(candidate => IsAnyHandleInUse(candidate));
                if (token is null)
                {
                    return SandboxBrokerResult<SandboxContinuationHandle>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "could not allocate a unique continuation handle"));
                }

                _continuations[token] = new SandboxStoredContinuation(
                    token,
                    checkpoint.Handle,
                    freshInvocation.InvocationId,
                    freshInvocation.SessionId,
                    freshInvocation.Principal,
                    freshInvocation.ProfileId,
                    checkpoint.Operation,
                    checkpoint.SourceIdentity,
                    continuationLabels,
                    _policyEpoch,
                    now.ToUniversalTime(),
                    expiresAt.ToUniversalTime(),
                    Consumed: false,
                    Revoked: false);
                _checkpointsChanged = true;
                return SandboxBrokerResult<SandboxContinuationHandle>.Success(
                    new SandboxContinuationHandle(token));
            }));
        }
    }

    /// <summary>Consumes one continuation exactly once for its bound fresh invocation and
    /// rechecks current epoch, flow labels, expiry, revocation and authority before returning the
    /// checkpoint metadata to host code.</summary>
    internal SandboxBrokerResult<SandboxResumedCheckpoint> ConsumeContinuation(
        SandboxContinuationHandle handle,
        SandboxInvocationBinding invocation,
        SandboxAuthorityLayers layers,
        DateTimeOffset now)
    {
        lock (_gate)
        {
            return WithPolicyLock(() => WithCheckpointStateLocked(() =>
            {
                var invocationRefusal = ValidateInvocationLocked(invocation);
                if (invocationRefusal is not null)
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(invocationRefusal);
                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_continuations.TryGetValue(handle.Value, out var continuation))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationInvalid, "continuation handle is unknown"));
                }

                if (!string.Equals(continuation.InvocationId, invocation.InvocationId, StringComparison.Ordinal)
                    || !string.Equals(continuation.SessionId, invocation.SessionId, StringComparison.Ordinal)
                    || !string.Equals(continuation.Principal, invocation.Principal, StringComparison.Ordinal)
                    || !string.Equals(continuation.ProfileId, invocation.ProfileId, StringComparison.Ordinal))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationInvalid, "continuation belongs to another invocation scope"));
                }

                if (continuation.PolicyEpoch != _policyEpoch)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.PolicyEpochMismatch, "continuation policy epoch is stale"));
                }

                if (continuation.Revoked)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationInvalid, "continuation was revoked"));
                }

                if (continuation.Consumed)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationReplay, "continuation was already consumed"));
                }

                if (now >= continuation.ExpiresAt)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.ContinuationExpired, "continuation is expired"));
                }

                if (!_checkpoints.TryGetValue(continuation.CheckpointHandle, out var checkpoint))
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.CheckpointInvalid, "continuation checkpoint is missing"));
                }

                var sessionCheck = ValidateContinuationSessionLocked(
                    invocation.SessionId,
                    continuation.FlowLabels,
                    out _);
                if (sessionCheck is not null)
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(sessionCheck);

                if (layers is null)
                {
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(
                        new(SandboxBrokerRefusalReason.InvalidRequest, "continuation authority layers are missing"));
                }

                var authority = EvaluateAuthorityLocked(
                    invocation,
                    layers,
                    continuation.Operation,
                    continuation.SourceIdentity,
                    now);
                if (!authority.Succeeded)
                    return SandboxBrokerResult<SandboxResumedCheckpoint>.Denied(authority.Refusal!);

                _continuations[handle.Value] = continuation with { Consumed = true };
                _checkpointsChanged = true;
                return SandboxBrokerResult<SandboxResumedCheckpoint>.Success(
                    new SandboxResumedCheckpoint(
                        checkpoint.Operation,
                        checkpoint.SourceIdentity,
                        checkpoint.Sequence,
                        checkpoint.ContentDigest,
                        checkpoint.PayloadBytes,
                        continuation.FlowLabels,
                        continuation.ExpiresAt));
            }));
        }
    }

    /// <summary>Revokes one continuation while holding the policy lock. Returns false only when
    /// the handle is unknown; repeated revocation is idempotent.</summary>
    internal bool RevokeContinuation(SandboxContinuationHandle handle)
    {
        lock (_gate)
        {
            return WithPolicyLock(() => WithCheckpointStateLocked(() =>
            {
                if (handle is null
                    || string.IsNullOrEmpty(handle.Value)
                    || !_continuations.TryGetValue(handle.Value, out var record))
                {
                    return false;
                }

                if (!record.Revoked)
                {
                    _continuations[handle.Value] = record with { Revoked = true };
                    _checkpointsChanged = true;
                }
                return true;
            }));
        }
    }

    private SandboxBrokerRefusal? ValidateContinuationSessionLocked(
        string sessionId,
        SandboxFlowLabels required,
        out SandboxFlowLabels labels)
    {
        labels = SandboxFlowLabels.None;
        if (!_flowSessions.TryGetValue(sessionId, out var session))
            return new(SandboxBrokerRefusalReason.FlowLabelMissing, "continuation session has no admitted flow labels");
        if (!SandboxFlowPolicy.AtLeast(session.Labels, required))
            return new(SandboxBrokerRefusalReason.FlowDowngrade, "continuation session drops checkpoint flow sensitivity");
        labels = session.Labels;
        return null;
    }

    private static SandboxResumedCheckpoint ToResumedCheckpoint(SandboxStoredCheckpoint checkpoint) => new(
        checkpoint.Operation,
        checkpoint.SourceIdentity,
        checkpoint.Sequence,
        checkpoint.ContentDigest,
        checkpoint.PayloadBytes,
        checkpoint.FlowLabels,
        checkpoint.ExpiresAt);

    private bool IsAnyHandleInUse(string candidate) =>
        _resources.ContainsKey(candidate)
        || _approvals.ContainsKey(candidate)
        || _plans.ContainsKey(candidate)
        || _delegations.ContainsKey(candidate)
        || _checkpoints.ContainsKey(candidate)
        || _continuations.ContainsKey(candidate);

    private T WithCheckpointStateLocked<T>(Func<T> action)
    {
        if (_checkpointStore is null)
            return action();
        LoadCheckpointStateLocked();
        try
        {
            return action();
        }
        finally
        {
            if (_checkpointsChanged)
            {
                PersistCheckpointStateLocked();
                _checkpointsChanged = false;
            }
        }
    }

    private void LoadCheckpointStateLocked()
    {
        if (_checkpointStore is null)
            return;
        var snapshot = _checkpointStore.Read();
        _checkpoints.Clear();
        _continuations.Clear();
        foreach (var pair in snapshot.Checkpoints)
            _checkpoints[pair.Key] = pair.Value;
        foreach (var pair in snapshot.Continuations)
            _continuations[pair.Key] = pair.Value;
        _checkpointsChanged = false;
    }

    private void PersistCheckpointStateLocked()
    {
        if (_checkpointStore is null)
            return;
        var checkpoints = new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal);
        foreach (var pair in _checkpoints)
            checkpoints[pair.Key] = pair.Value;
        var continuations = new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal);
        foreach (var pair in _continuations)
            continuations[pair.Key] = pair.Value;
        _checkpointStore.Write(new SandboxCheckpointSnapshot(checkpoints, continuations));
    }

    private string? TryCreateToken(Func<string, bool> exists)
    {
        var maxFieldBytes = SandboxChannelLimits.Default.MaxFieldBytes;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var token = SandboxProtocol.NewOpaqueToken(_tokenGenerator);
            if (SandboxFieldValidation.IsField(token, maxFieldBytes) && !exists(token))
                return token;
        }

        return null;
    }

    private T WithPolicyLock<T>(Func<T> action)
    {
        if (_policyEpochStore is null)
            return WithApprovalStateLocked(action);
        return _policyEpochStore.ExecuteLocked(durableEpoch =>
        {
            if (durableEpoch > _policyEpoch)
                _policyEpoch = durableEpoch;
            return WithApprovalStateLocked(action);
        });
    }

    private T WithApprovalStateLocked<T>(Func<T> action)
    {
        if (_approvalStore is null)
            return action();
        LoadApprovalStateLocked();
        try
        {
            return action();
        }
        finally
        {
            FlushApprovalStateLocked();
        }
    }

    private void FlushApprovalStateLocked()
    {
        if (!_approvalsChanged)
            return;
        PersistApprovalStateLocked();
        _approvalsChanged = false;
    }

    private void LoadApprovalStateLocked()
    {
        if (_approvalStore is null)
            return;
        var snapshot = _approvalStore.Read();
        _resources.Clear();
        _approvals.Clear();
        _plans.Clear();
        _delegations.Clear();
        _flowSessions.Clear();
        foreach (var pair in snapshot.Resources)
        {
            var record = pair.Value;
            _resources[pair.Key] = new ResourceRecord
            {
                Operation = record.Operation,
                ObjectIdentity = record.ObjectIdentity,
                AccessMode = record.AccessMode,
                InvocationId = record.InvocationId,
                SessionId = record.SessionId,
                Principal = record.Principal,
                PolicyEpoch = record.PolicyEpoch,
                MaxUses = record.MaxUses,
                ExpiresAt = record.ExpiresAt,
                UsageCount = record.UsageCount,
                FlowLabels = record.FlowLabels,
            };
        }

        foreach (var pair in snapshot.Approvals)
        {
            var record = pair.Value;
            _approvals[pair.Key] = new ApprovalRecord
            {
                InvocationId = record.InvocationId,
                SessionId = record.SessionId,
                Principal = record.Principal,
                PlanDigest = record.PlanDigest,
                PolicyEpoch = record.PolicyEpoch,
                ExpiresAt = record.ExpiresAt,
                PlanToken = record.PlanToken,
                Consumed = record.Consumed,
            };
        }

        foreach (var pair in snapshot.Plans)
        {
            var record = pair.Value;
            _plans[pair.Key] = new PlanRecord
            {
                Handle = record.Handle,
                InvocationId = record.InvocationId,
                SessionId = record.SessionId,
                Principal = record.Principal,
                PlanDigest = record.PlanDigest,
                PolicyEpoch = record.PolicyEpoch,
                ExpiresAt = record.ExpiresAt,
                State = record.State,
            };
        }

        foreach (var pair in snapshot.Delegations)
        {
            var record = pair.Value;
            _delegations[pair.Key] = new SandboxDelegationRecord(
                record.Handle,
                record.ParentInvocationId,
                record.ParentSessionId,
                record.ParentPrincipal,
                record.ParentProfileId,
                record.ChildInvocationId,
                record.ChildSessionId,
                record.ChildPrincipal,
                record.ChildProfileId,
                record.Operation,
                record.Resource,
                record.MaxCalls,
                record.ExpiresAt,
                record.PolicyEpoch)
            {
                UsedCalls = record.UsedCalls,
                Revoked = record.Revoked,
            };
        }

        foreach (var pair in snapshot.FlowSessions)
            _flowSessions[pair.Key] = pair.Value;

        _approvalsChanged = false;
    }

    private void PersistApprovalStateLocked()
    {
        if (_approvalStore is null)
            return;
        var resources = new Dictionary<string, SandboxStoredResource>(StringComparer.Ordinal);
        foreach (var pair in _resources)
        {
            var record = pair.Value;
            resources[pair.Key] = new SandboxStoredResource(
                record.Operation,
                record.ObjectIdentity,
                record.AccessMode,
                record.InvocationId,
                record.SessionId,
                record.Principal,
                record.PolicyEpoch,
                record.MaxUses,
                record.UsageCount,
                record.ExpiresAt,
                record.FlowLabels);
        }

        var approvals = new Dictionary<string, SandboxStoredApproval>(StringComparer.Ordinal);
        foreach (var pair in _approvals)
        {
            var record = pair.Value;
            approvals[pair.Key] = new SandboxStoredApproval(
                record.InvocationId,
                record.SessionId,
                record.Principal,
                record.PlanDigest,
                record.PolicyEpoch,
                record.ExpiresAt,
                record.PlanToken,
                record.Consumed);
        }

        var plans = new Dictionary<string, SandboxStoredPlan>(StringComparer.Ordinal);
        foreach (var pair in _plans)
        {
            var record = pair.Value;
            plans[pair.Key] = new SandboxStoredPlan(
                record.Handle,
                record.InvocationId,
                record.SessionId,
                record.Principal,
                record.PlanDigest,
                record.PolicyEpoch,
                record.ExpiresAt,
                record.State);
        }

        var delegations = new Dictionary<string, SandboxStoredDelegation>(StringComparer.Ordinal);
        foreach (var pair in _delegations)
        {
            var record = pair.Value;
            delegations[pair.Key] = new SandboxStoredDelegation(
                record.Token,
                record.ParentInvocationId,
                record.ParentSessionId,
                record.ParentPrincipal,
                record.ParentProfileId,
                record.ChildInvocationId,
                record.ChildSessionId,
                record.ChildPrincipal,
                record.ChildProfileId,
                record.Operation,
                record.Resource,
                record.MaxCalls,
                record.UsedCalls,
                record.ExpiresAt,
                record.PolicyEpoch,
                record.Revoked);
        }

        var flowSessions = new Dictionary<string, SandboxStoredFlowSession>(StringComparer.Ordinal);
        foreach (var pair in _flowSessions)
            flowSessions[pair.Key] = pair.Value;
        _approvalStore.Write(new SandboxApprovalSnapshot(
            resources,
            approvals,
            plans,
            delegations,
            flowSessions));
    }

    private static DateTimeOffset? Earliest(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null)
            return right;
        if (right is null)
            return left;
        return left.Value <= right.Value ? left : right;
    }

    private sealed class ResourceRecord
    {
        internal required string Operation { get; init; }
        internal required string ObjectIdentity { get; init; }
        internal required string AccessMode { get; init; }
        internal required string InvocationId { get; init; }
        internal required string SessionId { get; init; }
        internal required string Principal { get; init; }
        internal required long PolicyEpoch { get; init; }
        internal required int MaxUses { get; init; }
        internal DateTimeOffset? ExpiresAt { get; init; }
        internal SandboxFlowLabels FlowLabels { get; init; } = SandboxFlowLabels.Public;
        internal int UsageCount { get; set; }
    }

    private sealed class ApprovalRecord
    {
        internal required string InvocationId { get; init; }
        internal required string SessionId { get; init; }
        internal required string Principal { get; init; }
        internal required string PlanDigest { get; init; }
        internal required long PolicyEpoch { get; init; }
        internal required DateTimeOffset ExpiresAt { get; init; }
        internal string? PlanToken { get; init; }
        internal bool Consumed { get; set; }
    }

    private sealed class PlanRecord
    {
        internal required string Handle { get; init; }
        internal required string InvocationId { get; init; }
        internal required string SessionId { get; init; }
        internal required string Principal { get; init; }
        internal required string PlanDigest { get; init; }
        internal required long PolicyEpoch { get; init; }
        internal required DateTimeOffset ExpiresAt { get; init; }
        internal SandboxPlanState State { get; set; }
    }
}
