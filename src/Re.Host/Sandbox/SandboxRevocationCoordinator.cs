namespace Re.Host.Sandbox;

/// <summary>Result of acquiring all revocation-domain locks needed for one dispatch and
/// validating each domain under those locks. The caller must dispose a successful scope before
/// waiting on guest work; acquiring a scope never blocks while holding the profile authority
/// lock, keeping the canonical domain-before-profile lock order.</summary>
internal sealed record SandboxRevocationGateResult(
    SandboxRevocationLockScope? Scope,
    SandboxRevocationRefusal? Refusal)
{
    internal bool Succeeded => Scope is not null;

    internal static SandboxRevocationGateResult Success(SandboxRevocationLockScope scope) =>
        new(scope, null);

    internal static SandboxRevocationGateResult Denied(SandboxRevocationRefusal refusal) =>
        new(null, refusal);
}

/// <summary>Coordinates host-owned revocation watermarks with a broker's durable policy epoch.
/// Revocation admission acquires the affected domain lock before advancing the profile epoch,
/// so pending tickets, resources, invocations and in-flight operations are fenced by the same
/// durable transition. Dispatch callers acquire every involved domain in canonical order and
/// validate them before taking the profile authority lock or dispatching a worker.</summary>
internal sealed class SandboxBrokerRevocationCoordinator
{
    private readonly SandboxBroker _broker;
    private readonly SandboxRevocationState _revocations;

    internal SandboxBrokerRevocationCoordinator(
        SandboxBroker broker,
        SandboxRevocationState revocations)
    {
        _broker = broker ?? throw new ArgumentNullException(nameof(broker));
        _revocations = revocations ?? throw new ArgumentNullException(nameof(revocations));
    }

    internal SandboxRevocationState Revocations => _revocations;

    internal SandboxBroker Broker => _broker;

    /// <summary>Accepts one revocation metadata advance for its trust domain and advances the
    /// profile policy epoch before releasing the domain lock. An idempotent accepted sequence
    /// still advances the epoch so a crash between watermark persistence and epoch persistence
    /// is repaired by retrying the same verified metadata.</summary>
    internal SandboxRevocationAcceptResult ApplyRevocation(
        SandboxRevocationMetadata? metadata,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        if (metadata is null)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Invalid,
                "revocation metadata is missing"));
        }

        var acquired = _revocations.AcquireDomains([metadata.Domain]);
        if (!acquired.Succeeded)
            return SandboxRevocationAcceptResult.Denied(acquired.Refusal!);

        using var scope = acquired.Scope!;
        var accepted = _revocations.AcceptLocked(scope, metadata, now, deploymentDeadline);
        if (!accepted.Succeeded)
            return accepted;

        try
        {
            _broker.AdvancePolicyEpoch();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or InvalidOperationException)
        {
            return SandboxRevocationAcceptResult.Denied(new(
                SandboxRevocationRefusalReason.Unavailable,
                "revocation accepted but the profile policy epoch could not be advanced"));
        }

        return accepted;
    }

    /// <summary>Acquires all distinct domains in canonical ascending ordinal order and validates
    /// each domain under its lock. A refusal releases every lock already taken. The returned scope
    /// is held across only the short synchronous admission/dispatch section.</summary>
    internal SandboxRevocationGateResult AcquireDispatch(
        IEnumerable<string> domains,
        string? moduleId,
        DateTimeOffset now,
        DateTimeOffset? deploymentDeadline = null)
    {
        ArgumentNullException.ThrowIfNull(domains);
        var distinct = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in domains)
        {
            if (!SandboxRevocationDomain.IsValid(domain))
            {
                return SandboxRevocationGateResult.Denied(new(
                    SandboxRevocationRefusalReason.UnknownDomain,
                    "revocation domain is unknown or invalid"));
            }

            if (seen.Add(domain))
                distinct.Add(domain);
        }

        if (distinct.Count == 0)
        {
            return SandboxRevocationGateResult.Denied(new(
                SandboxRevocationRefusalReason.UnknownDomain,
                "at least one revocation domain is required for dispatch"));
        }

        distinct.Sort(StringComparer.Ordinal);
        var acquired = _revocations.AcquireDomains(distinct);
        if (!acquired.Succeeded)
            return SandboxRevocationGateResult.Denied(acquired.Refusal!);

        var scope = acquired.Scope!;
        foreach (var domain in scope.Domains)
        {
            var check = _revocations.CheckLocked(
                scope,
                domain,
                moduleId,
                now,
                deploymentDeadline);
            if (!check.Succeeded)
            {
                scope.Dispose();
                return SandboxRevocationGateResult.Denied(check.Refusal!);
            }
        }

        return SandboxRevocationGateResult.Success(scope);
    }
}
