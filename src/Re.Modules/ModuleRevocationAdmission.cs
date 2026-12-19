namespace Re.Modules;

/// <summary>Typed admission result from a host-supplied revocation gate. A refusal carries a
/// stable code and bounded diagnostic; only an explicit admission may enter the loader.</summary>
internal sealed record ModuleRevocationAdmissionDecision(
    bool Admitted,
    string? Code,
    string? Detail)
{
    internal static ModuleRevocationAdmissionDecision Allow { get; } =
        new(true, null, null);

    internal static ModuleRevocationAdmissionDecision Deny(string code, string detail) =>
        new(false, code, detail);
}

/// <summary>Admission seam for verified revocation metadata. It is evaluated against a manifest
/// before dedupe, ordering, snapshot lookup or CLR probing. A null gate preserves the legacy
/// authority-null path until the coordinated cut.</summary>
internal interface IModuleRevocationAdmissionGate
{
    ModuleRevocationAdmissionDecision Check(
        ModuleManifest manifest,
        string? packageDigest,
        DateTimeOffset now);
}

/// <summary>One cryptographically verified enrollment and revocation document pair. Callers must
/// obtain <see cref="Verification"/> from <see cref="ModuleRevocationV2.Verify"/>; the gate
/// validates its structural evidence and timeliness again at each admission check.</summary>
internal sealed record ModuleVerifiedRevocationEvidence(
    ModuleDomainEnrollmentDocument Enrollment,
    ModuleRevocationV2Verification Verification);

/// <summary>Revocation admission gate built from verified schema-2 per-domain revocation
/// documents. For each domain the highest sequence wins; conflicting documents at the same
/// sequence fail closed. A stale enrollment or revocation document refuses admission, exact
/// id/version/digest entries revoke matching modules, and a digest-specific entry cannot be
/// cleared when the loader has no package digest.</summary>
internal sealed class ModuleRevocationV2AdmissionGate : IModuleRevocationAdmissionGate
{
    internal const string InvalidCode = "revocation.invalid";
    internal const string ExpiredCode = "revocation.expired";
    internal const string RevokedCode = "revocation.revoked";
    internal const string DigestUnavailableCode = "revocation.digest-unavailable";

    private readonly IReadOnlyList<DomainEvidence> _domains;
    private readonly TimeSpan _maxFutureSkew;
    private readonly DateTimeOffset? _deploymentDeadline;
    private readonly TimeSpan _expiryGrace;

    private ModuleRevocationV2AdmissionGate(
        IReadOnlyList<DomainEvidence> domains,
        TimeSpan maxFutureSkew,
        DateTimeOffset? deploymentDeadline,
        TimeSpan expiryGrace)
    {
        _domains = domains;
        _maxFutureSkew = maxFutureSkew;
        _deploymentDeadline = deploymentDeadline;
        _expiryGrace = expiryGrace;
    }

    internal static bool TryCreate(
        IReadOnlyList<ModuleVerifiedRevocationEvidence>? evidence,
        TimeSpan maxFutureSkew,
        out ModuleRevocationV2AdmissionGate? gate,
        out string? error,
        DateTimeOffset? deploymentDeadline = null,
        TimeSpan expiryGrace = default)
    {
        gate = null;
        error = null;
        if (maxFutureSkew < TimeSpan.Zero)
        {
            error = "Revocation admission max future skew must not be negative.";
            return false;
        }
        if (expiryGrace < TimeSpan.Zero)
        {
            error = "Revocation admission expiry grace must not be negative.";
            return false;
        }

        var domains = new Dictionary<string, DomainEvidence>(StringComparer.Ordinal);
        if (evidence is not null)
        {
            foreach (var item in evidence)
            {
                if (item is null
                    || item.Enrollment is null
                    || item.Verification is null
                    || item.Verification.Document is null
                    || item.Verification.Ownership is null)
                {
                    error = "Revocation evidence is missing an enrollment, document or ownership.";
                    return false;
                }

                var enrollment = item.Enrollment;
                var verification = item.Verification;
                var document = verification.Document;
                var ownership = verification.Ownership;
                if (!verification.SignatureVerified || !verification.DigestVerified)
                {
                    error = "Revocation evidence is not cryptographically verified.";
                    return false;
                }
                var enrollmentError = ModuleRevocationV2.ValidateEnrollment(enrollment, requireSignature: true);
                if (enrollmentError is not null)
                {
                    error = enrollmentError;
                    return false;
                }
                var documentError = ModuleRevocationV2.ValidateDocument(document, requireSignature: true);
                if (documentError is not null)
                {
                    error = documentError;
                    return false;
                }
                if (!string.Equals(document.Domain, ownership.Domain, StringComparison.Ordinal)
                    || !string.Equals(document.Signer, ownership.RevocationKeySha256, StringComparison.Ordinal))
                {
                    error = $"Revocation document for domain '{document.Domain}' does not match its verified ownership.";
                    return false;
                }
                var enrolled = enrollment.Domains.FirstOrDefault(candidate =>
                    string.Equals(candidate.Domain, ownership.Domain, StringComparison.Ordinal));
                if (enrolled is null
                    || !string.Equals(enrolled.Authority, ownership.Authority, StringComparison.Ordinal)
                    || !string.Equals(enrolled.PublisherKeySha256, ownership.PublisherKeySha256, StringComparison.Ordinal)
                    || !string.Equals(enrolled.RevocationKeySha256, ownership.RevocationKeySha256, StringComparison.Ordinal)
                    || !enrolled.Namespaces.SequenceEqual(ownership.Namespaces, StringComparer.Ordinal))
                {
                    error = $"Revocation ownership for domain '{ownership.Domain}' is not enrolled by the evidence.";
                    return false;
                }
                if (!string.Equals(
                        verification.Digest,
                        ModuleRevocationV2.ComputeDigest(document),
                        StringComparison.Ordinal))
                {
                    error = $"Revocation evidence digest for domain '{document.Domain}' does not match the document.";
                    return false;
                }
                foreach (var entry in document.Revoked)
                {
                    if (!ownership.Namespaces.Any(@namespace => IsWithinNamespace(entry.Id, @namespace)))
                    {
                        error = $"Revoked id '{entry.Id}' is outside the enrolled namespaces for domain '{document.Domain}'.";
                        return false;
                    }
                }

                var current = new DomainEvidence(enrollment, document, ownership);
                if (!domains.TryGetValue(document.Domain, out var existing)
                    || document.Sequence > existing.Document.Sequence)
                {
                    domains[document.Domain] = current;
                    continue;
                }
                if (document.Sequence == existing.Document.Sequence
                    && !string.Equals(
                        verification.Digest,
                        ModuleRevocationV2.ComputeDigest(existing.Document),
                        StringComparison.Ordinal))
                {
                    error = $"Conflicting revocation documents claim sequence {document.Sequence} for domain '{document.Domain}'.";
                    return false;
                }
            }
        }

        gate = new ModuleRevocationV2AdmissionGate(
            domains.Values.OrderBy(item => item.Document.Domain, StringComparer.Ordinal).ToArray(),
            maxFutureSkew,
            deploymentDeadline,
            expiryGrace);
        return true;
    }

    public ModuleRevocationAdmissionDecision Check(
        ModuleManifest manifest,
        string? packageDigest,
        DateTimeOffset now)
    {
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            return ModuleRevocationAdmissionDecision.Deny(InvalidCode, "module manifest identity is invalid");
        }

        foreach (var domain in _domains)
        {
            var enrollmentTimeliness = ModuleRevocationV2.CheckTimeliness(
                domain.Enrollment.IssuedAt,
                domain.Enrollment.ExpiresAt,
                now,
                _maxFutureSkew,
                _deploymentDeadline);
            if (enrollmentTimeliness is not null)
            {
                return ModuleRevocationAdmissionDecision.Deny(
                    ExpiredCode,
                    $"domain '{domain.Document.Domain}' enrollment is not timely: {enrollmentTimeliness}");
            }
            var documentTimeliness = ModuleRevocationV2.CheckTimeliness(
                domain.Document.IssuedAt,
                domain.Document.ExpiresAt,
                now,
                _maxFutureSkew,
                _deploymentDeadline,
                _expiryGrace);
            if (documentTimeliness is not null)
            {
                return ModuleRevocationAdmissionDecision.Deny(
                    ExpiredCode,
                    $"revocation document for domain '{domain.Document.Domain}' is not timely: {documentTimeliness}");
            }

            foreach (var entry in domain.Document.Revoked)
            {
                if (!string.Equals(entry.Id, manifest.Id, StringComparison.Ordinal))
                    continue;
                if (entry.Version is not null
                    && !string.Equals(entry.Version, manifest.Version, StringComparison.Ordinal))
                {
                    continue;
                }
                if (entry.Sha256 is not null)
                {
                    if (packageDigest is null)
                    {
                        return ModuleRevocationAdmissionDecision.Deny(
                            DigestUnavailableCode,
                            $"module '{manifest.Id}' has a digest-specific revocation in domain "
                            + $"'{domain.Document.Domain}' that cannot be cleared without the package digest");
                    }
                    if (!string.Equals(entry.Sha256, packageDigest, StringComparison.Ordinal))
                        continue;
                }

                return ModuleRevocationAdmissionDecision.Deny(
                    RevokedCode,
                    $"module '{manifest.Id}' version '{manifest.Version}' is revoked by domain "
                    + $"'{domain.Document.Domain}' sequence {domain.Document.Sequence}: {entry.Reason}");
            }
        }

        return ModuleRevocationAdmissionDecision.Allow;
    }

    private static bool IsWithinNamespace(string moduleId, string @namespace) =>
        string.Equals(moduleId, @namespace, StringComparison.Ordinal)
        || (moduleId.Length > @namespace.Length
            && moduleId.StartsWith(@namespace, StringComparison.Ordinal)
            && moduleId[@namespace.Length] is '.' or '/');

    private sealed record DomainEvidence(
        ModuleDomainEnrollmentDocument Enrollment,
        ModuleRevocationV2Document Document,
        ModuleDomainOwnership Ownership);
}
