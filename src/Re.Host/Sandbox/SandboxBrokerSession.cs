namespace Re.Host.Sandbox;

internal enum SandboxBrokerSessionStatus
{
    Completed,
    ExistingSuccess,
    ExistingInFlight,
    ExistingIndeterminate,
    Refused,
    Failed,
    Cancelled,
    Indeterminate,
}

/// <summary>Outcome of one broker-fenced worker invocation. Only
/// <see cref="SandboxBrokerSessionStatus.Completed"/> and
/// <see cref="SandboxBrokerSessionStatus.ExistingSuccess"/> mean the guest returned a validated
/// terminal result and the ledger recorded success. Every other terminal outcome leaves the claim
/// indeterminate or is refused before dispatch.</summary>
internal sealed record SandboxBrokerSessionResult(
    SandboxBrokerSessionStatus Status,
    string? Value = null,
    SandboxBrokerRefusal? Refusal = null,
    SandboxLedgerEntry? Entry = null,
    string? GuestCode = null,
    string? GuestMessage = null,
    string? ProtocolError = null)
{
    internal bool Succeeded =>
        Status is SandboxBrokerSessionStatus.Completed
            or SandboxBrokerSessionStatus.ExistingSuccess;
}

/// <summary>Binds one broker invocation to one strict channel handshake and one worker dispatch.
/// The broker validates the effective authority, consumes the plan-bound single-use ticket and
/// records the intent before the transport is called. A worker result is accepted only when the
/// policy epoch is unchanged and the result is a bounded string; failures, cancellation, protocol
/// errors and epoch changes mark the intent indeterminate so it cannot be replayed as a fresh
/// effect. A duplicate request never dispatches the worker again.</summary>
internal sealed class SandboxBrokerSession
{
    private readonly SandboxBroker _broker;
    private readonly SandboxInvocationBinding _invocation;
    private readonly SandboxHandshake _handshake;
    private readonly ISandboxWorkerDispatcher _dispatcher;
    private int _active;

    internal SandboxBrokerSession(
        SandboxBroker broker,
        SandboxInvocationBinding invocation,
        SandboxHandshake handshake,
        ISandboxWorkerDispatcher dispatcher)
    {
        _broker = broker ?? throw new ArgumentNullException(nameof(broker));
        _invocation = invocation ?? throw new ArgumentNullException(nameof(invocation));
        _handshake = handshake ?? throw new ArgumentNullException(nameof(handshake));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    internal SandboxInvocationBinding Invocation => _invocation;
    internal SandboxHandshake Handshake => _handshake;

    internal Task<SandboxBrokerSessionResult> ExecuteAsync(
        SandboxOperationRequest request,
        SandboxAuthorityLayers authority,
        string workerOperation,
        DateTimeOffset now,
        CancellationToken ct = default,
        SandboxFlowRequest? flow = null) =>
        RunAsync(
            request,
            authority,
            workerOperation,
            now,
            delegation: null,
            flow,
            ct);

    /// <summary>Executes one child session call through a host-issued one-edge delegation
    /// handle. The delegation, child scope intersection, budget and expiry are evaluated under
    /// the broker policy lock before any ticket is consumed or transport is called.</summary>
    internal Task<SandboxBrokerSessionResult> ExecuteDelegatedAsync(
        SandboxDelegationHandle? delegation,
        SandboxOperationRequest request,
        SandboxAuthorityLayers childLayers,
        string workerOperation,
        DateTimeOffset now,
        CancellationToken ct = default,
        SandboxFlowRequest? flow = null) =>
        delegation is null
            ? Task.FromResult(Refused(
                SandboxBrokerRefusalReason.DelegationInvalid,
                "delegation handle is missing"))
            : RunAsync(
                request,
                childLayers,
                workerOperation,
                now,
                delegation,
                flow,
                ct);

    private async Task<SandboxBrokerSessionResult> RunAsync(
        SandboxOperationRequest request,
        SandboxAuthorityLayers authority,
        string workerOperation,
        DateTimeOffset now,
        SandboxDelegationHandle? delegation,
        SandboxFlowRequest? flow,
        CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _active, 1, 0) != 0)
        {
            return Refused(
                SandboxBrokerRefusalReason.FlowDenied,
                "session already has an active invocation; conflicting calls are refused");
        }

        try
        {
            return await ExecuteCoreAsync(
                    request,
                    authority,
                    workerOperation,
                    now,
                    delegation,
                    flow,
                    ct)
                .ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _active, 0);
        }
    }

    private async Task<SandboxBrokerSessionResult> ExecuteCoreAsync(
        SandboxOperationRequest request,
        SandboxAuthorityLayers authority,
        string workerOperation,
        DateTimeOffset now,
        SandboxDelegationHandle? delegation,
        SandboxFlowRequest? flow,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var limits = SandboxChannelLimits.Default;
        var resource = request?.Resource;
        if (request is null
            || !request.IsWellFormed(limits)
            || string.IsNullOrEmpty(resource))
        {
            return Refused(
                SandboxBrokerRefusalReason.InvalidRequest,
                "operation request is invalid");
        }
        if (authority is null)
        {
            return Refused(
                SandboxBrokerRefusalReason.InvalidRequest,
                "authority layers are missing");
        }
        if (!SandboxFieldValidation.IsField(workerOperation, limits.MaxFieldBytes))
        {
            return Refused(
                SandboxBrokerRefusalReason.InvalidRequest,
                "worker operation is invalid");
        }
        if (!_handshake.IsWellFormed(limits))
        {
            return Refused(
                SandboxBrokerRefusalReason.InvalidRequest,
                "channel handshake is invalid");
        }
        if (!string.Equals(
                _handshake.InvocationId,
                _invocation.InvocationId,
                StringComparison.Ordinal)
            || !string.Equals(
                _handshake.SessionId,
                _invocation.SessionId,
                StringComparison.Ordinal)
            || !string.Equals(
                _handshake.ProfileId,
                _invocation.ProfileId,
                StringComparison.Ordinal))
        {
            return Refused(
                SandboxBrokerRefusalReason.ScopeDenied,
                "channel handshake is bound to another invocation or profile");
        }

        ct.ThrowIfCancellationRequested();
        SandboxFlowDecision flowDecision;
        try
        {
            flowDecision = _broker.BeginFlowCall(_invocation.SessionId, flow, ct);
        }
        catch (OperationCanceledException)
        {
            RetireFlowSessionQuietly(now);
            throw;
        }

        if (!flowDecision.Allowed)
        {
            return Refused(
                flowDecision.RefusalReason!.Value,
                flowDecision.Detail ?? "data-flow labels refused this call");
        }

        var cancelled = false;
        try
        {
            return await ExecuteFlowAdmittedAsync(
                    request,
                    authority,
                    workerOperation,
                    now,
                    delegation,
                    resource,
                    limits,
                    flowDecision.Result,
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            throw;
        }
        finally
        {
            _broker.EndFlowCall(_invocation.SessionId);
            if (cancelled)
                RetireFlowSessionQuietly(now);
        }
    }

    private void RetireFlowSessionQuietly(DateTimeOffset now)
    {
        try
        {
            _broker.RetireSessionAndPruneExpired(_invocation.SessionId, now);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }
    }

    private async Task<SandboxBrokerSessionResult> ExecuteFlowAdmittedAsync(
        SandboxOperationRequest request,
        SandboxAuthorityLayers authority,
        string workerOperation,
        DateTimeOffset now,
        SandboxDelegationHandle? delegation,
        string resource,
        SandboxChannelLimits limits,
        SandboxFlowLabels flowLabels,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var permitted = delegation is null
            ? _broker.EvaluateAuthority(
                _invocation,
                authority,
                request.Operation,
                resource,
                now)
            : _broker.EvaluateDelegatedAuthority(
                _invocation,
                delegation,
                authority,
                request.Operation,
                resource,
                now);
        if (!permitted.Succeeded)
        {
            return new SandboxBrokerSessionResult(
                SandboxBrokerSessionStatus.Refused,
                Refusal: permitted.Refusal);
        }

        ct.ThrowIfCancellationRequested();
        var dispatch = new SandboxWorkerDispatchRequest(
            _handshake.ProfileId,
            _handshake.ProfileVersion,
            _handshake.DescriptorDigest,
            _handshake.InvocationId,
            _handshake.SessionId,
            workerOperation);
        if (!dispatch.IsWellFormed(limits))
        {
            return Refused(
                SandboxBrokerRefusalReason.InvalidRequest,
                "worker dispatch request is invalid");
        }

        Task<SandboxWorkerDispatchResult>? dispatchTask = null;
        Exception? startException = null;
        ct.ThrowIfCancellationRequested();
        var claim = _broker.BeginOperation(
            _invocation,
            request,
            now,
            _ =>
            {
                try
                {
                    dispatchTask = _dispatcher.InvokeAsync(dispatch, ct);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    startException = exception;
                }
            },
            flowLabels: flowLabels,
            ct: ct);
        if (!claim.Succeeded || claim.Value is null)
        {
            return new SandboxBrokerSessionResult(
                SandboxBrokerSessionStatus.Refused,
                Refusal: claim.Refusal);
        }
        if (claim.Value.Kind == SandboxOperationClaimKind.Existing)
        {
            var state = claim.Value.Entry.State;
            return state switch
            {
                SandboxLedgerState.Success => new SandboxBrokerSessionResult(
                    SandboxBrokerSessionStatus.ExistingSuccess,
                    Entry: claim.Value.Entry),
                SandboxLedgerState.Indeterminate => new SandboxBrokerSessionResult(
                    SandboxBrokerSessionStatus.ExistingIndeterminate,
                    Refusal: new SandboxBrokerRefusal(
                        SandboxBrokerRefusalReason.LedgerReuse,
                        "operation already ended indeterminate"),
                    Entry: claim.Value.Entry),
                _ => new SandboxBrokerSessionResult(
                    SandboxBrokerSessionStatus.ExistingInFlight,
                    Refusal: new SandboxBrokerRefusal(
                        SandboxBrokerRefusalReason.LedgerReuse,
                        "operation already has an in-flight claim"),
                    Entry: claim.Value.Entry),
            };
        }

        if (startException is OperationCanceledException)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Cancelled,
                now,
                guestCode: SandboxRefusalCodes.ProtocolTruncated).ConfigureAwait(false);
        }
        if (startException is not null)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Indeterminate,
                now,
                protocolError: "sandbox.worker-exception").ConfigureAwait(false);
        }
        if (dispatchTask is null)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Indeterminate,
                now,
                protocolError: SandboxRefusalCodes.ProtocolInvalid).ConfigureAwait(false);
        }

        SandboxWorkerDispatchResult? outcome;
        try
        {
            outcome = await dispatchTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Cancelled,
                now,
                guestCode: SandboxRefusalCodes.ProtocolTruncated).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Indeterminate,
                now,
                protocolError: "sandbox.worker-exception").ConfigureAwait(false);
        }

        if (outcome is null || !outcome.IsWellFormed(limits))
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Indeterminate,
                now,
                protocolError: SandboxRefusalCodes.ProtocolInvalid).ConfigureAwait(false);
        }

        if (outcome.Kind == SandboxWorkerDispatchKind.Result)
        {
            if (_broker.PolicyEpoch != claim.Value.Entry.PolicyEpoch)
            {
                var abandoned = await AbandonAsync(
                    claim.Value,
                    SandboxBrokerSessionStatus.Refused,
                    now,
                    protocolError: SandboxRefusalCodes.PolicyEpoch).ConfigureAwait(false);
                return abandoned with
                {
                    Refusal = new SandboxBrokerRefusal(
                        SandboxBrokerRefusalReason.PolicyEpochMismatch,
                        "policy epoch changed while the worker was running"),
                };
            }

            var completed = _broker.CompleteOperation(claim.Value, now);
            if (!completed.Succeeded || completed.Value is null)
            {
                return new SandboxBrokerSessionResult(
                    SandboxBrokerSessionStatus.Refused,
                    Refusal: completed.Refusal,
                    Entry: claim.Value.Entry);
            }
            return new SandboxBrokerSessionResult(
                SandboxBrokerSessionStatus.Completed,
                Value: outcome.Value,
                Entry: completed.Value);
        }

        if (outcome.Kind == SandboxWorkerDispatchKind.Failure)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Failed,
                now,
                guestCode: outcome.Code,
                guestMessage: outcome.Message).ConfigureAwait(false);
        }
        if (outcome.Kind == SandboxWorkerDispatchKind.Cancelled)
        {
            return await AbandonAsync(
                claim.Value,
                SandboxBrokerSessionStatus.Cancelled,
                now,
                guestCode: outcome.Code).ConfigureAwait(false);
        }

        return await AbandonAsync(
            claim.Value,
            SandboxBrokerSessionStatus.Indeterminate,
            now,
            protocolError: outcome.Code,
            guestMessage: outcome.Message).ConfigureAwait(false);
    }

    private async Task<SandboxBrokerSessionResult> AbandonAsync(
        SandboxOperationClaim claim,
        SandboxBrokerSessionStatus status,
        DateTimeOffset now,
        string? guestCode = null,
        string? guestMessage = null,
        string? protocolError = null)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        var abandoned = _broker.AbandonOperation(claim, now);
        return new SandboxBrokerSessionResult(
            status,
            Entry: abandoned.Value ?? claim.Entry,
            Refusal: abandoned.Succeeded ? null : abandoned.Refusal,
            GuestCode: guestCode,
            GuestMessage: guestMessage,
            ProtocolError: protocolError);
    }

    private static SandboxBrokerSessionResult Refused(
        SandboxBrokerRefusalReason reason,
        string detail) =>
        new(
            SandboxBrokerSessionStatus.Refused,
            Refusal: new SandboxBrokerRefusal(reason, detail));
}
