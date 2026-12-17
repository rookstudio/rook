namespace Re.Host.Sandbox;

/// <summary>Stable, wire-facing refusal codes shared by the guest channel and host broker. Codes
/// are branchable by callers; free-form detail never changes the code.</summary>
internal static class SandboxRefusalCodes
{
    // Guest channel and protocol framing.
    internal const string ProtocolInvalid = "protocol.invalid";
    internal const string ProtocolTruncated = "protocol.truncated";
    internal const string ProtocolFrameTooLarge = "protocol.frame-too-large";
    internal const string ProtocolFieldTooLarge = "protocol.field-too-large";
    internal const string ProtocolStringTooLarge = "protocol.string-too-large";
    internal const string ProtocolCollectionTooLarge = "protocol.collection-too-large";
    internal const string ProtocolDepth = "protocol.depth";
    internal const string ProtocolSequence = "protocol.sequence";
    internal const string ProtocolTerminal = "protocol.terminal";
    internal const string ProtocolHandshake = "protocol.handshake";
    internal const string ProtocolUnexpected = "protocol.unexpected";

    // Host broker authority.
    internal const string RequestInvalid = "request.invalid";
    internal const string GrantScope = "grant.scope";
    internal const string GrantExpired = "grant.expired";
    internal const string ResourceInvalid = "resource.invalid";
    internal const string ResourceScope = "resource.scope";
    internal const string ResourceReplay = "resource.replay";
    internal const string ResourceExpired = "resource.expired";
    internal const string ResourceExhausted = "resource.exhausted";
    internal const string ApprovalMissing = "approval.missing";
    internal const string ApprovalChanged = "approval.changed";
    internal const string ApprovalExpired = "approval.expired";
    internal const string ApprovalReused = "approval.reused";
    internal const string PolicyEpoch = "policy.epoch";
    internal const string LedgerReuse = "ledger.reuse";
    internal const string LedgerPredecessor = "ledger.predecessor";

    // Host-owned per-domain revocation watermarks and domain locks.
    internal const string RevocationMissing = "revocation.missing";
    internal const string RevocationExpired = "revocation.expired";
    internal const string RevocationRevoked = "revocation.revoked";
    internal const string RevocationRolledBack = "revocation.rolled_back";
    internal const string RevocationClock = "revocation.clock";
    internal const string RevocationUnknownDomain = "revocation.unknown_domain";
    internal const string RevocationChanged = "revocation.changed";
    internal const string RevocationDigest = "revocation.digest";
    internal const string RevocationInvalid = "revocation.invalid";
    internal const string RevocationBusy = "revocation.busy";
    internal const string RevocationUnavailable = "revocation.unavailable";

    // Host-owned data-flow labels and fixed sinks.
    internal const string FlowDenied = "flow.denied";
    internal const string FlowLabelMissing = "flow.label-missing";
    internal const string FlowModeUnknown = "flow.mode-unknown";
    internal const string FlowSinkUnknown = "flow.sink-unknown";
    internal const string FlowSecretBoundary = "flow.secret-boundary";
    internal const string FlowPrivateMode = "flow.private-mode";
    internal const string FlowDowngrade = "flow.downgrade";
    internal const string FlowMode = "flow.mode";
    internal const string FlowSinkDenied = "flow.sink-denied";

    // Explicit one-edge delegation and descendant invalidation.
    internal const string DelegationInvalid = "delegation.invalid";
    internal const string DelegationDenied = "delegation.denied";
    internal const string DelegationDepth = "delegation.depth";
    internal const string DelegationExpired = "delegation.expired";
    internal const string DelegationBudget = "delegation.budget";
    internal const string DelegationRevoked = "delegation.revoked";

    // Durable checkpoint metadata and fresh-invocation continuations.
    internal const string CheckpointInvalid = "checkpoint.invalid";
    internal const string CheckpointExpired = "checkpoint.expired";
    internal const string ContinuationInvalid = "continuation.invalid";
    internal const string ContinuationExpired = "continuation.expired";
    internal const string ContinuationReplay = "continuation.replay";
}

/// <summary>Typed reasons a channel frame was refused before or during decoding.</summary>
internal enum SandboxChannelErrorReason
{
    InvalidFrame,
    TruncatedFrame,
    FrameTooLarge,
    FieldTooLarge,
    StringTooLarge,
    CollectionTooLarge,
    DepthExceeded,
    SequenceOutOfOrder,
    TerminalViolation,
    HandshakeMismatch,
    UnexpectedFrame,
}

/// <summary>One typed channel error. Detail is bounded, non-secret host text; Code is stable.</summary>
internal sealed record SandboxChannelError(SandboxChannelErrorReason Reason, string? Detail = null)
{
    internal string Code => Reason switch
    {
        SandboxChannelErrorReason.InvalidFrame => SandboxRefusalCodes.ProtocolInvalid,
        SandboxChannelErrorReason.TruncatedFrame => SandboxRefusalCodes.ProtocolTruncated,
        SandboxChannelErrorReason.FrameTooLarge => SandboxRefusalCodes.ProtocolFrameTooLarge,
        SandboxChannelErrorReason.FieldTooLarge => SandboxRefusalCodes.ProtocolFieldTooLarge,
        SandboxChannelErrorReason.StringTooLarge => SandboxRefusalCodes.ProtocolStringTooLarge,
        SandboxChannelErrorReason.CollectionTooLarge => SandboxRefusalCodes.ProtocolCollectionTooLarge,
        SandboxChannelErrorReason.DepthExceeded => SandboxRefusalCodes.ProtocolDepth,
        SandboxChannelErrorReason.SequenceOutOfOrder => SandboxRefusalCodes.ProtocolSequence,
        SandboxChannelErrorReason.TerminalViolation => SandboxRefusalCodes.ProtocolTerminal,
        SandboxChannelErrorReason.HandshakeMismatch => SandboxRefusalCodes.ProtocolHandshake,
        SandboxChannelErrorReason.UnexpectedFrame => SandboxRefusalCodes.ProtocolUnexpected,
        _ => throw new ArgumentOutOfRangeException(nameof(Reason), Reason, "unknown channel error reason"),
    };
}

/// <summary>Typed reasons the host broker refused authority or an effect.</summary>
internal enum SandboxBrokerRefusalReason
{
    InvalidRequest,
    ScopeDenied,
    GrantExpired,
    ResourceInvalid,
    ResourceScope,
    ResourceReplay,
    ResourceExpired,
    ResourceExhausted,
    ApprovalMissing,
    ApprovalChanged,
    ApprovalExpired,
    ApprovalReused,
    PolicyEpochMismatch,
    LedgerReuse,
    LedgerPredecessor,
    FlowDenied,
    FlowLabelMissing,
    FlowModeUnknown,
    FlowSinkUnknown,
    FlowSecretBoundary,
    FlowPrivateMode,
    FlowDowngrade,
    FlowMode,
    FlowSinkDenied,
    DelegationInvalid,
    DelegationDenied,
    DelegationDepth,
    DelegationExpired,
    DelegationBudget,
    DelegationRevoked,
    CheckpointInvalid,
    CheckpointExpired,
    ContinuationInvalid,
    ContinuationExpired,
    ContinuationReplay,
}

/// <summary>One typed broker refusal. Detail is bounded, non-secret host text; Code is stable.</summary>
internal sealed record SandboxBrokerRefusal(SandboxBrokerRefusalReason Reason, string? Detail = null)
{
    internal string Code => Reason switch
    {
        SandboxBrokerRefusalReason.InvalidRequest => SandboxRefusalCodes.RequestInvalid,
        SandboxBrokerRefusalReason.ScopeDenied => SandboxRefusalCodes.GrantScope,
        SandboxBrokerRefusalReason.GrantExpired => SandboxRefusalCodes.GrantExpired,
        SandboxBrokerRefusalReason.ResourceInvalid => SandboxRefusalCodes.ResourceInvalid,
        SandboxBrokerRefusalReason.ResourceScope => SandboxRefusalCodes.ResourceScope,
        SandboxBrokerRefusalReason.ResourceReplay => SandboxRefusalCodes.ResourceReplay,
        SandboxBrokerRefusalReason.ResourceExpired => SandboxRefusalCodes.ResourceExpired,
        SandboxBrokerRefusalReason.ResourceExhausted => SandboxRefusalCodes.ResourceExhausted,
        SandboxBrokerRefusalReason.ApprovalMissing => SandboxRefusalCodes.ApprovalMissing,
        SandboxBrokerRefusalReason.ApprovalChanged => SandboxRefusalCodes.ApprovalChanged,
        SandboxBrokerRefusalReason.ApprovalExpired => SandboxRefusalCodes.ApprovalExpired,
        SandboxBrokerRefusalReason.ApprovalReused => SandboxRefusalCodes.ApprovalReused,
        SandboxBrokerRefusalReason.PolicyEpochMismatch => SandboxRefusalCodes.PolicyEpoch,
        SandboxBrokerRefusalReason.LedgerReuse => SandboxRefusalCodes.LedgerReuse,
        SandboxBrokerRefusalReason.LedgerPredecessor => SandboxRefusalCodes.LedgerPredecessor,
        SandboxBrokerRefusalReason.FlowDenied => SandboxRefusalCodes.FlowDenied,
        SandboxBrokerRefusalReason.FlowLabelMissing => SandboxRefusalCodes.FlowLabelMissing,
        SandboxBrokerRefusalReason.FlowModeUnknown => SandboxRefusalCodes.FlowModeUnknown,
        SandboxBrokerRefusalReason.FlowSinkUnknown => SandboxRefusalCodes.FlowSinkUnknown,
        SandboxBrokerRefusalReason.FlowSecretBoundary => SandboxRefusalCodes.FlowSecretBoundary,
        SandboxBrokerRefusalReason.FlowPrivateMode => SandboxRefusalCodes.FlowPrivateMode,
        SandboxBrokerRefusalReason.FlowDowngrade => SandboxRefusalCodes.FlowDowngrade,
        SandboxBrokerRefusalReason.FlowMode => SandboxRefusalCodes.FlowMode,
        SandboxBrokerRefusalReason.FlowSinkDenied => SandboxRefusalCodes.FlowSinkDenied,
        SandboxBrokerRefusalReason.DelegationInvalid => SandboxRefusalCodes.DelegationInvalid,
        SandboxBrokerRefusalReason.DelegationDenied => SandboxRefusalCodes.DelegationDenied,
        SandboxBrokerRefusalReason.DelegationDepth => SandboxRefusalCodes.DelegationDepth,
        SandboxBrokerRefusalReason.DelegationExpired => SandboxRefusalCodes.DelegationExpired,
        SandboxBrokerRefusalReason.DelegationBudget => SandboxRefusalCodes.DelegationBudget,
        SandboxBrokerRefusalReason.DelegationRevoked => SandboxRefusalCodes.DelegationRevoked,
        SandboxBrokerRefusalReason.CheckpointInvalid => SandboxRefusalCodes.CheckpointInvalid,
        SandboxBrokerRefusalReason.CheckpointExpired => SandboxRefusalCodes.CheckpointExpired,
        SandboxBrokerRefusalReason.ContinuationInvalid => SandboxRefusalCodes.ContinuationInvalid,
        SandboxBrokerRefusalReason.ContinuationExpired => SandboxRefusalCodes.ContinuationExpired,
        SandboxBrokerRefusalReason.ContinuationReplay => SandboxRefusalCodes.ContinuationReplay,
        _ => throw new ArgumentOutOfRangeException(nameof(Reason), Reason, "unknown broker refusal reason"),
    };
}
