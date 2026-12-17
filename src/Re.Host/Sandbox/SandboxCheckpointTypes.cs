namespace Re.Host.Sandbox;

/// <summary>Opaque host-issued checkpoint handle. The guest receives only this random token;
/// source identity, labels, digest and lifetime stay in host state.</summary>
internal sealed record SandboxCheckpointHandle(string Value);

/// <summary>Opaque host-issued continuation handle. It is bound to one fresh invocation/session
/// and consumed at most once.</summary>
internal sealed record SandboxContinuationHandle(string Value);

/// <summary>Host request to record one completed checkpoint boundary derived from a selected
/// resource handle. The host supplies declared labels; the broker joins session taint and
/// source labels and refuses downgrade, secret boundary crossing and invalid accounting.</summary>
internal sealed record SandboxCheckpointRequest(
    string Operation,
    SandboxResourceHandle? Resource,
    int Sequence,
    string ContentDigest,
    long PayloadBytes,
    SandboxFlowLabels FlowLabels,
    DateTimeOffset ExpiresAt)
{
    internal bool IsWellFormed(SandboxChannelLimits limits)
    {
        var maxFieldBytes = limits.MaxFieldBytes;
        return SandboxFieldValidation.IsField(Operation, maxFieldBytes)
            && Resource is not null
            && SandboxFieldValidation.IsField(Resource.Value, maxFieldBytes)
            && Sequence >= 1
            && SandboxFieldValidation.IsDigest(ContentDigest)
            && PayloadBytes >= 0
            && PayloadBytes <= SandboxFileCheckpointStore.MaxPayloadBytes;
    }
}

/// <summary>Host request to create a continuation from a checkpoint for a fresh invocation. The
/// operation and source identity come from the checkpoint; only the requested deadline can be
/// supplied, and it can only shorten the checkpoint lifetime.</summary>
internal sealed record SandboxContinuationRequest(DateTimeOffset ExpiresAt);

/// <summary>Validated checkpoint metadata returned to host code after reauthorization. No guest
/// payload or secret is carried in the broker record.</summary>
internal sealed record SandboxResumedCheckpoint(
    string Operation,
    string SourceIdentity,
    int Sequence,
    string ContentDigest,
    long PayloadBytes,
    SandboxFlowLabels FlowLabels,
    DateTimeOffset ExpiresAt);
