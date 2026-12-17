namespace Re.Host.Sandbox;

/// <summary>Host-owned trust-domain identifier rules and state path layout for durable
/// revocation watermarks. State is keyed only by trust domain under the host root so profiles and
/// containers share one cross-profile sequence and lock set.</summary>
internal static class SandboxRevocationDomain
{
    internal const int MaxBytes = 128;

    // Equivalent to \A[a-z][a-z0-9]*(?:[./-][a-z0-9]+)*\z over ASCII.
    internal static bool IsValid(string? domain)
    {
        if (string.IsNullOrEmpty(domain) || domain.Length > MaxBytes)
            return false;
        if (domain[0] is not (>= 'a' and <= 'z'))
            return false;
        for (var index = 1; index < domain.Length; index++)
        {
            var character = domain[index];
            if (IsLowerOrDigit(character))
                continue;
            if (character is not ('.' or '/' or '-'))
                return false;
            index++;
            if (index >= domain.Length || !IsLowerOrDigit(domain[index]))
                return false;
        }

        return true;
    }

    private static bool IsLowerOrDigit(char character) =>
        character is >= 'a' and <= 'z' or >= '0' and <= '9';
}

/// <summary>Canonical on-disk paths for per-domain revocation state and its exclusive lock file.
/// Domain identifiers cannot contain '!', so replacing '/' produces a flat, traversal-free name.</summary>
internal static class SandboxRevocationPaths
{
    internal const string DirectoryName = "domains";

    internal static string StatePath(string root, string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!SandboxRevocationDomain.IsValid(domain))
            throw new ArgumentException($"Invalid revocation domain '{domain}'.", nameof(domain));
        var escaped = domain.Replace('/', '!');
        return Path.Combine(Path.GetFullPath(root), DirectoryName, escaped + ".json");
    }

    internal static string LockPath(string root, string domain) =>
        StatePath(root, domain) + ".lock";
}

/// <summary>Bounds shared by revocation metadata validation and the durable state file.</summary>
internal static class SandboxRevocationPolicy
{
    internal const int SchemaVersion = 1;
    internal const int MaxDocumentBytes = 512 * 1024;
    internal const int MaxRevokedEntries = 512;
    internal const int MaxRevokedIdBytes = SandboxProtocol.DefaultMaxFieldBytes;
    internal const int MaxJsonDepth = 8;
    internal static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(60);
}

/// <summary>One revocation document offered for admission to a trust domain. Digest is the
/// canonical payload digest already verified by the trust layer; this store enforces sequence,
/// digest consistency, clock and freshness rules against the durable watermark.</summary>
internal sealed record SandboxRevocationMetadata(
    string Domain,
    long Sequence,
    string Digest,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Revoked);

/// <summary>Durable per-domain watermark. The revoked id list is stored sorted ordinally and
/// unique; an optional deployment deadline can tighten expiry but never extend it.</summary>
internal sealed record SandboxRevocationWatermark(
    string Domain,
    long Sequence,
    string Digest,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<string> Revoked,
    DateTimeOffset? DeploymentDeadline = null);

/// <summary>Typed reasons a revocation admission, read, check or lock acquisition was refused.</summary>
internal enum SandboxRevocationRefusalReason
{
    Invalid,
    UnknownDomain,
    Missing,
    Expired,
    Revoked,
    RolledBack,
    Changed,
    Digest,
    Clock,
    Busy,
    Unavailable,
}

/// <summary>One typed revocation refusal. Detail is fixed, bounded host text; Code is stable.</summary>
internal sealed record SandboxRevocationRefusal(SandboxRevocationRefusalReason Reason, string? Detail = null)
{
    internal string Code => Reason switch
    {
        SandboxRevocationRefusalReason.Invalid => SandboxRefusalCodes.RevocationInvalid,
        SandboxRevocationRefusalReason.UnknownDomain => SandboxRefusalCodes.RevocationUnknownDomain,
        SandboxRevocationRefusalReason.Missing => SandboxRefusalCodes.RevocationMissing,
        SandboxRevocationRefusalReason.Expired => SandboxRefusalCodes.RevocationExpired,
        SandboxRevocationRefusalReason.Revoked => SandboxRefusalCodes.RevocationRevoked,
        SandboxRevocationRefusalReason.RolledBack => SandboxRefusalCodes.RevocationRolledBack,
        SandboxRevocationRefusalReason.Changed => SandboxRefusalCodes.RevocationChanged,
        SandboxRevocationRefusalReason.Digest => SandboxRefusalCodes.RevocationDigest,
        SandboxRevocationRefusalReason.Clock => SandboxRefusalCodes.RevocationClock,
        SandboxRevocationRefusalReason.Busy => SandboxRefusalCodes.RevocationBusy,
        SandboxRevocationRefusalReason.Unavailable => SandboxRefusalCodes.RevocationUnavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(Reason), Reason, "unknown revocation refusal reason"),
    };
}

internal enum SandboxRevocationAcceptOutcome
{
    Accepted,
    Existing,
}

/// <summary>Outcome of admitting revocation metadata. Existing means the identical sequence and
/// digest were already durable, so no write occurred.</summary>
internal sealed record SandboxRevocationAcceptResult(
    bool Succeeded,
    SandboxRevocationAcceptOutcome? Outcome,
    SandboxRevocationWatermark? Watermark,
    SandboxRevocationRefusal? Refusal)
{
    internal static SandboxRevocationAcceptResult Accepted(SandboxRevocationWatermark watermark) =>
        new(true, SandboxRevocationAcceptOutcome.Accepted, watermark, null);

    internal static SandboxRevocationAcceptResult Existing(SandboxRevocationWatermark watermark) =>
        new(true, SandboxRevocationAcceptOutcome.Existing, watermark, null);

    internal static SandboxRevocationAcceptResult Denied(SandboxRevocationRefusal refusal) =>
        new(false, null, null, refusal);
}

internal sealed record SandboxRevocationReadResult(
    bool Succeeded,
    SandboxRevocationWatermark? Watermark,
    SandboxRevocationRefusal? Refusal)
{
    internal static SandboxRevocationReadResult Success(SandboxRevocationWatermark watermark) =>
        new(true, watermark, null);

    internal static SandboxRevocationReadResult Denied(SandboxRevocationRefusal refusal) =>
        new(false, null, refusal);
}

/// <summary>Result of checking a trust domain and optional module id. Succeeded means the
/// watermark exists, is fresh at the supplied time and does not revoke the module id.</summary>
internal sealed record SandboxRevocationCheckResult(
    bool Succeeded,
    SandboxRevocationWatermark? Watermark,
    SandboxRevocationRefusal? Refusal)
{
    internal static SandboxRevocationCheckResult Success(SandboxRevocationWatermark watermark) =>
        new(true, watermark, null);

    internal static SandboxRevocationCheckResult Denied(SandboxRevocationRefusal refusal) =>
        new(false, null, refusal);
}
