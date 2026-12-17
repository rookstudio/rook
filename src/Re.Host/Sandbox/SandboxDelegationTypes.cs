namespace Re.Host.Sandbox;

/// <summary>Opaque host-issued handle for one delegated child edge. The guest receives only
/// the random token; the host keeps the parent, selected operation/resource, budget and expiry.
/// One delegated edge is the current limit; deeper chains are refused until concurrent
/// revocation coverage is qualified.</summary>
internal sealed record SandboxDelegationHandle(string Value);

/// <summary>Host request to link a child invocation to a parent invocation for one selected
/// operation and resource. The host chooses the child identity, selected object, budget and
/// expiry; the child cannot widen any of them later.</summary>
internal sealed record SandboxDelegationRequest(
    string ChildInvocationId,
    string ChildSessionId,
    string ChildPrincipal,
    string ChildProfileId,
    string Operation,
    string Resource,
    int MaxCalls,
    DateTimeOffset ExpiresAt)
{
    internal bool IsWellFormed(SandboxChannelLimits limits)
    {
        var maxFieldBytes = limits.MaxFieldBytes;
        return SandboxFieldValidation.IsField(ChildInvocationId, maxFieldBytes)
            && SandboxFieldValidation.IsField(ChildSessionId, maxFieldBytes)
            && SandboxFieldValidation.IsField(ChildPrincipal, maxFieldBytes)
            && SandboxFieldValidation.IsField(ChildProfileId, maxFieldBytes)
            && SandboxFieldValidation.IsField(Operation, maxFieldBytes)
            && SandboxFieldValidation.IsField(Resource, maxFieldBytes)
            && MaxCalls > 0;
    }
}

/// <summary>Host-side delegation record. Mutable usage and revocation counters are only read
/// or written while the broker policy lock is held.</summary>
internal sealed class SandboxDelegationRecord
{
    internal SandboxDelegationRecord(
        string token,
        string parentInvocationId,
        string parentSessionId,
        string parentPrincipal,
        string parentProfileId,
        string childInvocationId,
        string childSessionId,
        string childPrincipal,
        string childProfileId,
        string operation,
        string resource,
        int maxCalls,
        DateTimeOffset expiresAt,
        long policyEpoch)
    {
        Token = token;
        ParentInvocationId = parentInvocationId;
        ParentSessionId = parentSessionId;
        ParentPrincipal = parentPrincipal;
        ParentProfileId = parentProfileId;
        ChildInvocationId = childInvocationId;
        ChildSessionId = childSessionId;
        ChildPrincipal = childPrincipal;
        ChildProfileId = childProfileId;
        Operation = operation;
        Resource = resource;
        MaxCalls = maxCalls;
        ExpiresAt = expiresAt;
        PolicyEpoch = policyEpoch;
    }

    internal string Token { get; }
    internal string ParentInvocationId { get; }
    internal string ParentSessionId { get; }
    internal string ParentPrincipal { get; }
    internal string ParentProfileId { get; }
    internal string ChildInvocationId { get; }
    internal string ChildSessionId { get; }
    internal string ChildPrincipal { get; }
    internal string ChildProfileId { get; }
    internal string Operation { get; }
    internal string Resource { get; }
    internal int MaxCalls { get; }
    internal DateTimeOffset ExpiresAt { get; }
    internal long PolicyEpoch { get; }
    internal int UsedCalls { get; set; }
    internal bool Revoked { get; set; }
}
