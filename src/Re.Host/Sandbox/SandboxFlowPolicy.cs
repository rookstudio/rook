namespace Re.Host.Sandbox;

/// <summary>Host-assigned data sensitivity labels. Public is implicit when no sensitive label
/// is present; private and secret may combine. A guest cannot clear, relabel or fabricate
/// labels. Unknown or empty sets are invalid and deny release.</summary>
[Flags]
internal enum SandboxFlowLabels
{
    None = 0,
    Public = 1 << 0,
    Private = 1 << 1,
    Secret = 1 << 2,
}

/// <summary>Host-declared operation data-flow mode.</summary>
internal enum SandboxFlowMode
{
    Pure,
    PublicLookup,
    PrivateOffline,
    Draft,
}

/// <summary>Destination that receives an operation result.</summary>
internal enum SandboxFlowSink
{
    HostView,
    Public,
    Network,
    External,
    Shared,
}

/// <summary>Labels and fixed destination supplied by the host for one invocation call. Missing
/// labels are refused; callers cannot omit inputs, outputs, mode or sink to get a default.</summary>
internal sealed record SandboxFlowRequest(
    SandboxFlowLabels Input,
    SandboxFlowLabels Output,
    SandboxFlowMode Mode,
    SandboxFlowSink Sink,
    bool External = false);

/// <summary>One host data-flow decision. Allowed carries the joined session taint that must be
/// persisted with the session, results, derived cache/checkpoint/journal state and nested calls.
/// Denied carries a stable flow refusal code and bounded detail.</summary>
internal sealed record SandboxFlowDecision(
    bool Allowed,
    SandboxFlowLabels Result,
    SandboxBrokerRefusalReason? RefusalReason,
    string? Detail)
{
    internal static SandboxFlowDecision Permit(SandboxFlowLabels result) =>
        new(true, result, null, null);

    internal static SandboxFlowDecision Deny(
        SandboxBrokerRefusalReason reason,
        string detail) =>
        new(false, SandboxFlowLabels.None, reason, detail);
}

/// <summary>Host-only data-flow label algebra matching the finite sandbox model. Labels taint by
/// union; a later call can never clear sensitivity; secret data never crosses a guest boundary;
/// and private or secret results never reach a non-host-view sink. Missing, empty or unknown
/// labels deny.</summary>
internal static class SandboxFlowLimits
{
    internal const int MaxSessions = 4096;
}

internal static class SandboxFlowPolicy
{
    private const SandboxFlowLabels KnownLabels =
        SandboxFlowLabels.Public | SandboxFlowLabels.Private | SandboxFlowLabels.Secret;

    private const SandboxFlowLabels SensitiveLabels =
        SandboxFlowLabels.Private | SandboxFlowLabels.Secret;

    /// <summary>Normalizes one label set into its canonical form. A sensitive label subsumes
    /// public; combinations such as private+secret remain combined so derived joins never lose
    /// either sensitivity.</summary>
    internal static bool TryNormalize(
        SandboxFlowLabels labels,
        out SandboxFlowLabels normalized)
    {
        normalized = SandboxFlowLabels.None;
        if (labels == SandboxFlowLabels.None || (labels & ~KnownLabels) != 0)
            return false;
        normalized = (labels & SensitiveLabels) != 0
            ? labels & SensitiveLabels
            : SandboxFlowLabels.Public;
        return true;
    }

    /// <summary>Joins any number of label sets and normalizes the union. Any missing/unknown
    /// set makes the join invalid.</summary>
    internal static bool TryJoin(
        IReadOnlyList<SandboxFlowLabels> labels,
        out SandboxFlowLabels joined)
    {
        joined = SandboxFlowLabels.None;
        if (labels is null || labels.Count == 0)
            return false;
        var union = SandboxFlowLabels.None;
        foreach (var label in labels)
        {
            if (!TryNormalize(label, out var normalized))
                return false;
            union |= normalized;
        }
        return TryNormalize(union, out joined);
    }

    /// <summary>True when <paramref name="declared"/> carries at least every sensitivity in
    /// <paramref name="required"/>. A public requirement is satisfied by any valid label.</summary>
    internal static bool AtLeast(
        SandboxFlowLabels declared,
        SandboxFlowLabels required)
    {
        if (!TryNormalize(declared, out var normalizedDeclared)
            || !TryNormalize(required, out var normalizedRequired))
        {
            return false;
        }
        if (normalizedRequired == SandboxFlowLabels.Public)
            return true;
        return (normalizedRequired & ~normalizedDeclared) == 0;
    }

    /// <summary>Validates one operation crossing from session+input through to output and the
    /// fixed sink. The returned result is the new session taint; the caller must persist it
    /// before releasing any input or output data.</summary>
    internal static SandboxFlowDecision Evaluate(
        SandboxFlowLabels session,
        SandboxFlowRequest? request)
    {
        if (request is null
            || !TryNormalize(session, out var normalizedSession)
            || !TryNormalize(request.Input, out var inputs)
            || !TryNormalize(request.Output, out var output))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "data-flow labels are missing or invalid");
        }

        if (!Enum.IsDefined(request.Mode))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowModeUnknown,
                "data-flow mode is unknown");
        }

        if (!Enum.IsDefined(request.Sink))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSinkUnknown,
                "data-flow sink is unknown");
        }

        if (HasSecret(normalizedSession) || HasSecret(inputs) || HasSecret(output))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSecretBoundary,
                "secret data cannot cross the guest boundary");
        }

        if (request.Mode == SandboxFlowMode.PublicLookup
            && (inputs & SensitiveLabels) != 0)
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowPrivateMode,
                "private input is not permitted in public-lookup mode");
        }

        if (!TryJoin([normalizedSession, inputs], out var effective))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "effective data-flow label is missing");
        }

        if (HasSecret(effective))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSecretBoundary,
                "secret data cannot cross the guest boundary");
        }

        if (!AtLeast(output, effective))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowDowngrade,
                "operation output would drop private sensitivity");
        }

        if (request.External
            && request.Mode is SandboxFlowMode.Pure or SandboxFlowMode.PrivateOffline)
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowMode,
                "external call is not permitted in this data-flow mode");
        }

        if (!TryJoin([effective, output], out var result))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "result data-flow label is missing");
        }

        if (HasSecret(result))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSecretBoundary,
                "secret data cannot cross the guest boundary");
        }

        if (request.Sink != SandboxFlowSink.HostView
            && result != SandboxFlowLabels.Public)
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSinkDenied,
                "private data cannot reach a non-host sink");
        }

        return SandboxFlowDecision.Permit(result);
    }

    /// <summary>Validates a derived blob, cache row, error, progress event, checkpoint, journal
    /// entry or continuation. A derived value must declare at least the session taint; secret
    /// derived values never leave the host boundary.</summary>
    internal static SandboxFlowDecision Derive(
        SandboxFlowLabels session,
        SandboxFlowLabels claimed)
    {
        if (!TryNormalize(session, out var normalizedSession)
            || !TryNormalize(claimed, out var normalizedClaimed))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "derived data-flow labels are missing or invalid");
        }

        if (!AtLeast(normalizedClaimed, normalizedSession))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowDowngrade,
                "derived data would drop session sensitivity");
        }

        if (!TryJoin([normalizedSession, normalizedClaimed], out var result))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowLabelMissing,
                "derived data-flow label is missing");
        }

        if (HasSecret(result))
        {
            return SandboxFlowDecision.Deny(
                SandboxBrokerRefusalReason.FlowSecretBoundary,
                "secret derived data cannot cross the guest boundary");
        }

        return SandboxFlowDecision.Permit(result);
    }

    private static bool HasSecret(SandboxFlowLabels labels) =>
        (labels & SandboxFlowLabels.Secret) != 0;
}
